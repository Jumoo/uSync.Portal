import { LitElement, css, html, nothing } from 'lit';
import { keyed } from 'lit/directives/keyed.js';
import { html as staticHtml, unsafeStatic } from 'lit/static-html.js';

import type { Site } from '../api.js';
import { extensions, loadElement, siteViewApplies, type ManifestSiteView } from '../extensions/registry.js';
import { shortVersion, siteStates, statusLevel, syncLevel, type SiteState } from '../site-state.js';

// the tab stays put when you open another site, if that site has it too.
let lastView: string | undefined;

/** The open site: name, version and status in the header, a tab per feature below. */
export class SiteCardElement extends LitElement {
  static properties = {
    site: { attribute: false },
    allSites: { attribute: false },
    _view: { state: true },
    _reloads: { state: true },
    _loadError: { state: true },
  };

  /** bumped by the Refresh button, so the open view reloads too */
  declare _reloads: number;

  declare site: Site;
  declare allSites: Site[];
  /** alias of the open view */
  declare _view?: string;
  declare _loadError?: string;

  #onChange = (e: Event) => {
    if ((e as CustomEvent<string>).detail === this.site?.id) this.requestUpdate();
  };
  #onSiteChanged = () => this.refresh();
  #onExtensions = () => this.requestUpdate();

  constructor() {
    super();
    this._reloads = 0;
  }

  get #state(): SiteState {
    return siteStates.get(this.site.id);
  }

  connectedCallback() {
    super.connectedCallback();
    siteStates.addEventListener('change', this.#onChange);
    this.addEventListener('site-changed', this.#onSiteChanged);
    extensions.addEventListener('change', this.#onExtensions);
  }

  disconnectedCallback() {
    siteStates.removeEventListener('change', this.#onChange);
    this.removeEventListener('site-changed', this.#onSiteChanged);
    extensions.removeEventListener('change', this.#onExtensions);
    super.disconnectedCallback();
  }

  /** the views this site has, in tab order */
  get #views() {
    return extensions.byType('siteView').filter((v) => siteViewApplies(v, this.site));
  }

  willUpdate(changed: Map<string, unknown>) {
    if (changed.has('site')) {
      this._view = this.#views.some((v) => v.alias === lastView) ? lastView : undefined;
      this._loadError = undefined;
    }
  }

  refresh() {
    return siteStates.load(this.site);
  }

  #setView(alias: string) {
    this._view = lastView = alias;
    this._loadError = undefined;
  }

  #statusTag() {
    const s = statusLevel(this.#state);
    return html`<uui-tag look=${s.label === 'checking…' ? 'placeholder' : 'primary'} color=${s.color}>${s.label}</uui-tag>`;
  }

  /** In step with its branch? Only for sites with a deploy block. */
  #syncTag() {
    const deploy = this.#state.deploy;
    const summary = syncLevel(this.#state);
    if (!deploy || !summary) return nothing;
    return html`<uui-tag look="secondary" color=${summary.color} title=${summary.title}>${summary.long}</uui-tag>`;
  }

  /** The open view's element, once its module has loaded. */
  #renderView(view: ManifestSiteView) {
    if (!customElements.get(view.elementName)) {
      loadElement(view).then(
        () => this.requestUpdate(),
        (e) => (this._loadError = `Could not load ${view.meta.label}: ${e?.message ?? e}`),
      );
      return this._loadError ? html`<p class="error">${this._loadError}</p>` : html`<uui-loader-bar></uui-loader-bar>`;
    }
    const tag = unsafeStatic(view.elementName);
    // every view gets the same context; see SiteViewContext.
    return staticHtml`<${tag} .site=${this.site} .state=${this.#state} .allSites=${this.allSites}
      ?fresh=${this._reloads > 0}></${tag}>`;
  }

  render() {
    const views = this.#views;
    const state = this.#state;
    const version = shortVersion(state);
    const current = views.find((v) => v.alias === this._view) ?? views[0];
    return html`
      <header>
        <div class="title">
          <div class="name-row">
            <h1>${this.site.name}</h1>
            ${version ? html`<span class="version">v${version}</span>` : nothing}
            ${this.#statusTag()}
            ${this.#syncTag()}
          </div>
          <div class="links">
            <a href=${this.site.url} target="_blank" rel="noopener">${this.site.url}</a>
            <a href=${this.site.backofficeUrl ?? `${this.site.url.replace(/\/$/, '')}/umbraco`} target="_blank" rel="noopener">Backoffice</a>
          </div>
        </div>
        <uui-tab-group class="views" aria-label="Site views">
          ${views.map(
            (v) => html`<uui-tab label=${v.meta.label} ?active=${v === current} @click=${() => this.#setView(v.alias)}>
              <uui-icon slot="icon" name=${v.meta.icon}></uui-icon>${v.meta.label}
            </uui-tab>`,
          )}
        </uui-tab-group>
      </header>
      <div class="body">
        ${state.statusError ? html`<p class="error">${state.statusError}</p>` : nothing}
        ${!current
          ? nothing
          : current.meta.ownBox
            ? keyed(`${current.alias}:${this._reloads}`, this.#renderView(current))
            : html`<uui-box headline=${current.meta.label}>${keyed(`${current.alias}:${this._reloads}`, this.#renderView(current))}</uui-box>`}
      </div>
      <footer>
        <span class="muted">${state.loading ? 'Checking…' : state.checkedAt ? `Checked ${state.checkedAt.toLocaleTimeString()}` : ''}</span>
        <uui-button look="primary" label="Refresh" .state=${state.loading ? 'waiting' : undefined} ?disabled=${state.loading}
          @click=${() => { this._reloads++; this.refresh(); }}>
          <uui-icon name="sync"></uui-icon> Refresh
        </uui-button>
      </footer>
    `;
  }

  static styles = css`
    :host {
      display: flex;
      flex-direction: column;
      height: 100%;
      min-height: 0;
    }
    /* like a backoffice workspace: name and links on the left, the views on the right */
    header {
      flex: none;
      display: flex;
      align-items: stretch;
      gap: var(--uui-size-space-4);
      min-height: 70px;
      /* the views run to the edge of the page, like the backoffice */
      padding: 0 0 0 var(--uui-size-layout-1);
      background: var(--uui-color-surface);
      border-bottom: 1px solid var(--uui-color-border);
    }
    .title {
      flex: 1;
      min-width: 0;
      display: flex;
      flex-direction: column;
      justify-content: center;
      gap: 2px;
    }
    .name-row {
      display: flex;
      align-items: center;
      flex-wrap: wrap;
      gap: var(--uui-size-space-3);
    }
    h1 {
      font-size: 18px;
      font-weight: 700;
      margin: 0;
    }
    .version {
      color: var(--uui-color-text-alt);
    }
    .links {
      display: flex;
      gap: var(--uui-size-space-4);
      font-size: 12px;
    }
    .links a {
      color: var(--uui-color-interactive);
    }
    .views {
      flex: none;
      --uui-tab-divider: var(--uui-color-border);
    }
    .views uui-tab {
      /* size to the label; the group moves what doesn't fit into its overflow menu */
      flex: none;
      min-width: 70px;
    }
    /* like a workspace footer: actions bottom right */
    footer {
      flex: none;
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: var(--uui-size-space-4);
      height: 54px;
      padding: 0 var(--uui-size-space-4) 0 var(--uui-size-layout-1);
      background: var(--uui-color-surface);
      border-top: 1px solid var(--uui-color-border);
    }
    .muted {
      color: var(--uui-color-text-alt);
      font-size: 12px;
    }
    .body {
      flex: 1;
      overflow-y: auto;
      padding: var(--uui-size-layout-1);
    }
    .error {
      color: var(--uui-color-danger-standalone);
    }
    @media (max-width: 1100px) {
      /* no bottom padding: the active tab's underline sits on the header's border, as on one row */
      header {
        flex-wrap: wrap;
        row-gap: var(--uui-size-space-2);
        padding: var(--uui-size-space-3) var(--uui-size-space-4) 0;
      }
      .title {
        flex-basis: 100%;
      }
      /* the tab group's own style is height: 100%, the whole header once it wraps; size it to the tabs */
      .views {
        flex: 1 1 100%;
        height: auto;
      }
    }
  `;
}

customElements.define('uds-site-card', SiteCardElement);
