import { LitElement, css, html, nothing } from 'lit';
import { repeat } from 'lit/directives/repeat.js';

import type { Site } from '../api.js';
import { shortVersion, siteStates, statusLevel, syncLevel } from '../site-state.js';

/**
 * The sites down the left, grouped as in sites.json. Each row is a fixed height whatever the
 * site reports, so nothing moves as statuses come in. Fires `select` with the site id.
 */
export class SiteListElement extends LitElement {
  static properties = {
    sites: { attribute: false },
    selected: {},
  };

  declare sites: Site[];
  declare selected?: string;

  #onChange = () => this.requestUpdate();

  connectedCallback() {
    super.connectedCallback();
    siteStates.addEventListener('change', this.#onChange);
  }

  disconnectedCallback() {
    siteStates.removeEventListener('change', this.#onChange);
    super.disconnectedCallback();
  }

  #select(id: string) {
    this.dispatchEvent(new CustomEvent('select', { detail: id }));
  }

  #row(site: Site) {
    const state = siteStates.get(site.id);
    const status = statusLevel(state);
    const sync = syncLevel(state);
    const version = shortVersion(state);
    const host = site.url.replace(/^https?:\/\//, '').replace(/\/$/, '');

    return html`<li>
      <button class=${site.id === this.selected ? 'selected' : ''} aria-current=${site.id === this.selected ? 'true' : 'false'}
        @click=${() => this.#select(site.id)}>
        <span class="dot ${status.color}" title=${status.label}></span>
        <span class="text">
          <span class="name">${site.name}</span>
          <span class="sub">${host}${version ? html` · v${version}` : nothing}</span>
        </span>
        ${sync
          ? html`<uui-tag look="secondary" color=${sync.color} title=${sync.title}>${sync.label}</uui-tag>`
          : nothing}
      </button>
    </li>`;
  }

  render() {
    const groups = Map.groupBy(this.sites ?? [], (s) => s.group ?? 'Sites');
    return html`${repeat(
      groups,
      ([group]) => group,
      ([group, sites]) => html`
        <h2>${group}</h2>
        <ul>${repeat(sites, (s) => s.id, (s) => this.#row(s))}</ul>
      `,
    )}`;
  }

  static styles = css`
    :host {
      display: block;
    }
    h2 {
      font-size: 11px;
      font-weight: 700;
      text-transform: uppercase;
      letter-spacing: 0.06em;
      color: var(--uui-color-text-alt);
      margin: var(--uui-size-space-5) var(--uui-size-space-4) var(--uui-size-space-2);
    }
    ul {
      list-style: none;
      margin: 0;
      padding: 0;
    }
    button {
      all: unset;
      box-sizing: border-box;
      display: flex;
      align-items: center;
      gap: var(--uui-size-space-3);
      width: 100%;
      height: 52px;
      padding: 0 var(--uui-size-space-4);
      cursor: pointer;
      border-left: 3px solid transparent;
    }
    button:hover {
      background: var(--uui-color-surface-emphasis);
    }
    button:focus-visible {
      outline: 2px solid var(--uui-color-focus);
      outline-offset: -2px;
    }
    button.selected {
      background: var(--uui-color-current);
      border-left-color: var(--uui-color-current-emphasis, var(--uui-color-interactive-emphasis));
    }
    .dot {
      flex: none;
      width: 10px;
      height: 10px;
      border-radius: 50%;
      background: var(--uui-color-border-emphasis);
    }
    .dot.positive {
      background: var(--uui-color-positive);
    }
    .dot.warning {
      background: var(--uui-color-warning);
    }
    .dot.danger {
      background: var(--uui-color-danger);
    }
    .text {
      flex: 1;
      min-width: 0;
      display: flex;
      flex-direction: column;
    }
    .name,
    .sub {
      white-space: nowrap;
      overflow: hidden;
      text-overflow: ellipsis;
    }
    .name {
      font-weight: 700;
    }
    .sub {
      font-size: 12px;
      color: var(--uui-color-text-alt);
    }
    uui-tag {
      flex: none;
      font-size: 11px;
    }
  `;
}

customElements.define('uds-site-list', SiteListElement);
