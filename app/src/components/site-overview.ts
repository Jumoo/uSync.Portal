import { LitElement, css, html } from 'lit';
import { repeat } from 'lit/directives/repeat.js';

import type { Site } from '../api.js';
import { siteStates, statusLevel } from '../site-state.js';

/**
 * The landing page: a card per site, grouped as in sites.json, with the same status the list
 * shows. Fires `select` with the site id, like the list does.
 */
export class SiteOverviewElement extends LitElement {
  static properties = {
    sites: { attribute: false },
  };

  declare sites: Site[];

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

  #card(site: Site) {
    const status = statusLevel(siteStates.get(site.id));
    const host = site.url.replace(/^https?:\/\//, '').replace(/\/$/, '');

    return html`<li>
      <button @click=${() => this.#select(site.id)}>
        <span class="name">${site.name}</span>
        <span class="url" title=${site.url}>${host}</span>
        <span class="status"><span class="dot ${status.color}"></span>${status.label}</span>
      </button>
    </li>`;
  }

  render() {
    const groups = Map.groupBy(this.sites ?? [], (s) => s.group ?? 'Sites');
    return html`${repeat(
      groups,
      ([group]) => group,
      ([group, sites]) => html`
        <section>
          <h2>${group}</h2>
          <ul>${repeat(sites, (s) => s.id, (s) => this.#card(s))}</ul>
        </section>
      `,
    )}`;
  }

  static styles = css`
    :host {
      display: block;
    }
    section + section {
      margin-top: var(--uui-size-layout-2);
    }
    h2 {
      font-size: 11px;
      font-weight: 700;
      text-transform: uppercase;
      letter-spacing: 0.06em;
      color: var(--uui-color-text-alt);
      margin: 0 0 var(--uui-size-space-3);
    }
    ul {
      list-style: none;
      margin: 0;
      padding: 0;
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(240px, 1fr));
      gap: var(--uui-size-space-4);
    }
    button {
      all: unset;
      box-sizing: border-box;
      display: flex;
      flex-direction: column;
      gap: var(--uui-size-space-1);
      width: 100%;
      height: 100%;
      padding: var(--uui-size-space-5);
      cursor: pointer;
      background: var(--uui-color-surface);
      border: 1px solid var(--uui-color-border);
      border-radius: var(--uui-border-radius);
      box-shadow: var(--uui-shadow-depth-1);
    }
    button:hover {
      border-color: var(--uui-color-border-emphasis);
      background: var(--uui-color-surface-emphasis);
    }
    button:focus-visible {
      outline: 2px solid var(--uui-color-focus);
      outline-offset: 2px;
    }
    .name,
    .url {
      white-space: nowrap;
      overflow: hidden;
      text-overflow: ellipsis;
    }
    .name {
      font-weight: 700;
      font-size: 15px;
    }
    .url {
      font-size: 12px;
      color: var(--uui-color-text-alt);
    }
    .status {
      display: inline-flex;
      align-items: center;
      gap: var(--uui-size-space-2);
      margin-top: var(--uui-size-space-3);
      font-size: 13px;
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
  `;
}

customElements.define('uds-site-overview', SiteOverviewElement);
