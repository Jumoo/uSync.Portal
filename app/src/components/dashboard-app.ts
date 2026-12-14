import { LitElement, css, html, nothing, svg } from 'lit';

import { keyed } from 'lit/directives/keyed.js';
import { unsafeSVG } from 'lit/directives/unsafe-svg.js';

// The uSync logo from the uSync backoffice client (fill and stroke are currentColor).
import uSyncLogo from '../usync-logo.svg?raw';

import { api, describeError, type Site } from '../api.js';
import './portal-about.js';
import { loadServerExtensions } from '../extensions/registry.js';
import { siteStates } from '../site-state.js';
import { getTheme, toggleTheme, type Theme } from '../theme.js';

// UUI's icon set has no sun or moon, so these two are drawn here (24px, stroke icons).
const sunIcon = svg`<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.93 4.93l1.41 1.41M17.66 17.66l1.41 1.41M2 12h2M20 12h2M4.93 19.07l1.41-1.41M17.66 6.34l1.41-1.41"/>`;
const moonIcon = svg`<path d="M20.5 14.5A8.5 8.5 0 0 1 9.5 3.5a8.5 8.5 0 1 0 11 11z"/>`;
import './activity-list.js';
import './site-card.js';
import './site-list.js';
import './site-overview.js';

// the open site is in the address (#/site/<id>), so a reload or a shared link keeps it.
// no site in the address is the landing page.
const siteFromHash = () => decodeURIComponent(location.hash.match(/^#\/site\/(.+)$/)?.[1] ?? '');
/** #/activity: the Activity page, every site's history. */
const activityInHash = () => location.hash === '#/activity';

interface LoginProvider {
  id: string;
  name: string;
}

interface Me {
  signedIn: boolean;
  name?: string;
  provider?: string;
  isAdmin: boolean;
  providers: LoginProvider[];
}

/** The header's name and icon, from Portal:Brand in the portal's settings. */
interface Brand {
  name: string;
  nameSuffix: string;
  icon?: string | null;
}

const loginUrl = (provider: string) => `/auth/login?provider=${encodeURIComponent(provider)}&returnUrl=/`;

/** The page: header bar, the sites down the left, the open site on the right. */
export class DashboardAppElement extends LitElement {
  static properties = {
    _sites: { state: true },
    _error: { state: true },
    _me: { state: true },
    _signedOut: { state: true },
    _theme: { state: true },
    _selected: { state: true },
    _activity: { state: true },
    _brand: { state: true },
  };

  declare _selected?: string;
  declare _activity: boolean;

  #onHash = () => {
    this._activity = activityInHash();
    const id = siteFromHash();
    if (!id) this._selected = undefined;
    else if (this._sites?.some((s) => s.id === id)) this._selected = id;
  };

  #select(id: string) {
    this._selected = id;
    this._activity = false;
    history.replaceState(null, '', `#/site/${encodeURIComponent(id)}`);
  }

  /** back to the landing page */
  #home(e: Event) {
    e.preventDefault();
    this._selected = undefined;
    this._activity = false;
    history.replaceState(null, '', location.pathname + location.search);
  }

  #showActivity(e: Event) {
    e.preventDefault();
    this._selected = undefined;
    this._activity = true;
    history.replaceState(null, '', '#/activity');
  }

  declare _theme: Theme;

  constructor() {
    super();
    this._theme = getTheme();
    this._activity = activityInHash();
  }

  #toggleTheme() {
    this._theme = toggleTheme();
  }

  declare _sites?: Site[];
  declare _error?: string;
  declare _me?: Me;
  declare _signedOut?: boolean;
  declare _brand?: Brand;

  connectedCallback() {
    super.connectedCallback();
    window.addEventListener('hashchange', this.#onHash);
    this.#loadBrand();
    this.#load();
  }

  async #loadBrand() {
    const result = await api<Brand>('brand');
    this._brand = result.ok ? result.body : { name: 'uSync', nameSuffix: '.Portal' };
    document.title = `${this._brand.name}${this._brand.nameSuffix}`;
  }

  /** the configured icon, or the uSync logo; nothing until the brand has loaded, so it doesn't flash. */
  #logo() {
    const b = this._brand;
    if (!b) return nothing;
    return b.icon ? html`<img src=${b.icon} alt="" />` : unsafeSVG(uSyncLogo);
  }

  #name() {
    const b = this._brand;
    return b ? html`${b.name}${b.nameSuffix ? html`<span class="logo-part">${b.nameSuffix}</span>` : nothing}` : nothing;
  }

  disconnectedCallback() {
    window.removeEventListener('hashchange', this.#onHash);
    siteStates.stopPolling();
    super.disconnectedCallback();
  }

  async #load() {
    const me = await api<Me>('me');
    if (!me.ok) {
      this._error = `Could not reach uSync.Portal: ${describeError(me)}`;
      return;
    }
    this._me = me.body;

    if (!me.body.signedIn) {
      // one way in: go straight there, like the old SWA redirect did.
      if (me.body.providers.length === 1 && !this._signedOut) location.href = loginUrl(me.body.providers[0].id);
      return;
    }
    if (!me.body.isAdmin) return;

    // component views from the server; the site card redraws as they arrive.
    loadServerExtensions();

    const sites = await api<Site[]>('sites');
    if (!sites.ok) {
      this._error = `Could not load sites: ${describeError(sites)}`;
      return;
    }
    this._sites = sites.body;
    const fromHash = siteFromHash();
    this._selected = sites.body.some((s) => s.id === fromHash) ? fromHash : undefined;
    // every site's status up front, for the list; the open site reads the same copy.
    for (const site of sites.body) siteStates.load(site);
    // and keep them current: a site going down or coming back shows within a minute.
    siteStates.startPolling(sites.body);
  }

  async #signOut() {
    await api('/auth/logout', { method: 'POST' });
    siteStates.stopPolling();
    this._sites = undefined;
    this._signedOut = true;
    await this.#load();
  }

  #renderSignIn() {
    const me = this._me!;
    return html`<uui-box class="gate" headline=${this._signedOut ? 'Signed out' : 'Sign in'}>
      <p>Sign in to manage the sites.</p>
      <div class="providers">
        ${me.providers.map(
          (p) => html`<uui-button look="primary" label="Sign in with ${p.name}" href=${loginUrl(p.id)}>Sign in with ${p.name}</uui-button>`,
        )}
      </div>
    </uui-box>`;
  }

  #renderNoAccess() {
    return html`<uui-box class="gate" headline="No access">
      <p>You're signed in as <strong>${this._me!.name}</strong>, but you aren't one of uSync.Portal's admins.</p>
      <p class="muted">Who is let in is set by <code>Auth:Access</code> in uSync.Portal's settings.</p>
      <uui-button look="primary" label="Sign out" @click=${() => this.#signOut()}>Sign out</uui-button>
    </uui-box>`;
  }

  render() {
    const me = this._me;
    const selected = this._sites?.find((s) => s.id === this._selected);

    return html`
      <header>
        <span class="logo">
          ${me?.isAdmin
            ? html`<button class="logo-mark" popovertarget="portal-about" title="About uSync.Portal" aria-label="About uSync.Portal">
                  ${this.#logo()}
                </button>
                <uui-popover-container id="portal-about" placement="bottom-start" margin="8"
                  @toggle=${(e: ToggleEvent) => e.newState === 'open' && this.renderRoot.querySelector('uds-portal-about')?.load()}>
                  <div class="about"><uds-portal-about></uds-portal-about></div>
                </uui-popover-container>`
            : html`<span class="logo-mark" aria-hidden="true">${this.#logo()}</span>`}
          ${this._sites
            ? html`<a class="home" href="/" title="All sites" @click=${(e: Event) => this.#home(e)}>${this.#name()}</a>`
            : html`<span>${this.#name()}</span>`}
        </span>
        ${me?.provider === 'dev' ? html`<uui-tag look="primary" color="warning">local dev login</uui-tag>` : nothing}
        <span class="spacer"></span>
        ${this._sites
          ? html`<a class="header-link ${this._activity ? 'active' : ''}" href="#/activity" @click=${(e: Event) => this.#showActivity(e)}
              aria-current=${this._activity ? 'page' : 'false'}><uui-icon name="clipboard"></uui-icon>Activity</a>`
          : nothing}
        <uui-button class="theme" compact look="primary"
          label=${this._theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme'}
          title=${this._theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme'}
          @click=${() => this.#toggleTheme()}>
          <svg viewBox="0 0 24 24" aria-hidden="true">${this._theme === 'dark' ? sunIcon : moonIcon}</svg>
        </uui-button>
        ${me?.signedIn
          ? html`<span class="user"><uui-icon name="lock"></uui-icon>${me.name} (${me.provider})</span>
              <uui-button look="primary" compact label="Sign out" @click=${() => this.#signOut()}>Sign out</uui-button>`
          : nothing}
      </header>
      ${this._sites
        ? html`<div class="split">
            <nav aria-label="Sites">
              <uds-site-list .sites=${this._sites} .selected=${this._selected}
                @select=${(e: CustomEvent<string>) => this.#select(e.detail)}></uds-site-list>
            </nav>
            <main>
              ${selected
                ? keyed(selected.id, html`<uds-site-card .site=${selected} .allSites=${this._sites}></uds-site-card>`)
                : this._activity
                  ? html`<section class="activity">
                      <h1>Activity</h1>
                      <p class="muted">What people have done to the sites from the portal, newest first.</p>
                      <uui-box><uds-activity-list .sites=${this._sites}
                        @select=${(e: CustomEvent<string>) => this.#select(e.detail)}></uds-activity-list></uui-box>
                    </section>`
                : this._sites.length
                  ? html`<uds-site-overview .sites=${this._sites}
                      @select=${(e: CustomEvent<string>) => this.#select(e.detail)}></uds-site-overview>`
                  : html`<p class="muted">No sites in sites.json.</p>`}
            </main>
          </div>`
        : html`<main>
            ${me && !me.signedIn ? this.#renderSignIn() : nothing}
            ${me?.signedIn && !me.isAdmin ? this.#renderNoAccess() : nothing}
            ${this._error ? html`<p class="error">${this._error}</p>` : nothing}
            ${!this._error && (!me || me.isAdmin) ? html`<uui-loader-bar></uui-loader-bar>` : nothing}
          </main>`}
    `;
  }

  static styles = css`
    :host {
      display: flex;
      flex-direction: column;
      height: 100vh;
    }
    header {
      flex: none;
      display: flex;
      align-items: center;
      gap: var(--uui-size-space-4);
      height: 60px;
      padding: 0 var(--uui-size-layout-1);
      background: var(--uui-color-header-surface);
      color: var(--uui-color-header-contrast);
    }
    .logo {
      display: flex;
      align-items: center;
      gap: var(--uui-size-space-3);
      font-size: 18px;
      font-weight: 700;
      letter-spacing: 0.01em;
    }
    .logo-mark {
      display: flex;
      padding: 0;
      border: none;
      background: none;
      color: inherit;
    }
    button.logo-mark {
      cursor: pointer;
      border-radius: var(--uui-border-radius);
    }
    button.logo-mark:focus-visible {
      outline: 2px solid var(--uui-color-focus);
      outline-offset: 2px;
    }
    .logo-mark {
      min-width: 32px;
      min-height: 32px;
    }
    .logo-mark svg,
    .logo-mark img {
      display: block;
      width: 32px;
      height: 32px;
    }
    .logo-mark img {
      width: auto;
      max-width: 120px;
      object-fit: contain;
    }
    .about {
      padding: var(--uui-size-space-5);
      background: var(--uui-color-surface);
      color: var(--uui-color-text);
      border-radius: var(--uui-border-radius);
      box-shadow: var(--uui-shadow-depth-3);
      font-weight: 400;
      letter-spacing: normal;
    }
    a.home {
      color: inherit;
      text-decoration: none;
      border-radius: var(--uui-border-radius);
    }
    a.home:hover {
      text-decoration: underline;
    }
    a.home:focus-visible {
      outline: 2px solid var(--uui-color-focus);
      outline-offset: 2px;
    }
    .logo-part {
      font-weight: 400;
      opacity: 0.8;
    }
    .spacer {
      flex: 1;
    }
    .theme svg {
      width: 18px;
      height: 18px;
      fill: none;
      stroke: currentColor;
      stroke-width: 2;
      stroke-linecap: round;
      stroke-linejoin: round;
    }
    .user {
      display: inline-flex;
      align-items: center;
      gap: var(--uui-size-space-2);
      opacity: 0.85;
    }
    .split {
      flex: 1;
      min-height: 0;
      display: grid;
      grid-template-columns: 300px 1fr;
    }
    nav {
      overflow-y: auto;
      background: var(--uui-color-surface);
      border-right: 1px solid var(--uui-color-border);
      padding-bottom: var(--uui-size-space-5);
    }
    main {
      overflow-y: auto;
      padding: var(--uui-size-layout-1);
    }
    .activity h1 {
      margin: 0 0 var(--uui-size-space-2);
      font-size: var(--uui-type-h4-size, 1.5rem);
    }
    .header-link {
      display: inline-flex;
      align-items: center;
      gap: var(--uui-size-space-2);
      padding: var(--uui-size-space-2) var(--uui-size-space-3);
      border-radius: var(--uui-border-radius);
      color: inherit;
      text-decoration: none;
    }
    .header-link:hover,
    .header-link.active {
      background: rgb(255 255 255 / 0.12);
    }
    /* the open site fills the pane and scrolls its own body under a fixed header */
    .split main {
      overflow: hidden;
      padding: 0;
      display: flex;
      flex-direction: column;
    }
    .split main > uds-site-card {
      flex: 1;
      min-height: 0;
    }
    .split main > uds-site-overview,
    .split main > .activity,
    .split main > p {
      overflow-y: auto;
      padding: var(--uui-size-layout-1);
    }
    @media (max-width: 800px) {
      .split {
        grid-template-columns: 1fr;
        grid-template-rows: auto 1fr;
      }
      nav {
        max-height: 40vh;
        border-right: none;
        border-bottom: 1px solid var(--uui-color-border);
      }
    }
    .error {
      color: var(--uui-color-danger-standalone);
    }
    .gate {
      max-width: 480px;
      margin: var(--uui-size-layout-3) auto;
    }
    .providers {
      display: flex;
      flex-direction: column;
      gap: var(--uui-size-space-3);
    }
    .muted {
      color: var(--uui-color-text-alt);
    }
  `;
}

customElements.define('uds-dashboard-app', DashboardAppElement);
