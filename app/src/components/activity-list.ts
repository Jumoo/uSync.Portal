import { LitElement, css, html, nothing } from 'lit';

import { api, describeError, type Site } from '../api.js';
import { panelStyles } from './shared-styles.js';

export interface ActivityEntry {
  at: string;
  user?: string | null;
  provider?: string | null;
  site: string;
  action: string;
}

const ago = (iso: string) => {
  const seconds = Math.round((Date.now() - new Date(iso).getTime()) / 1000);
  if (seconds < 60) return 'just now';
  const minutes = Math.round(seconds / 60);
  if (minutes < 60) return `${minutes} min ago`;
  const hours = Math.round(minutes / 60);
  if (hours < 24) return `${hours} h ago`;
  return new Date(iso).toLocaleDateString();
};

/**
 * What people have done to the sites from the portal, newest first: deploys, promotes,
 * cancels, uSync and IIS changes. Give it `site` for one site's history, or leave it out for
 * every site, with `sites` to show their names.
 */
export class ActivityListElement extends LitElement {
  static properties = {
    site: { type: String },
    sites: { attribute: false },
    _items: { state: true },
    _error: { state: true },
  };

  declare site?: string;
  declare sites?: Site[];
  declare _items?: ActivityEntry[];
  declare _error?: string;

  connectedCallback() {
    super.connectedCallback();
    this.load();
  }

  async load() {
    const query = new URLSearchParams({ take: '200' });
    if (this.site) query.set('site', this.site);
    const result = await api<{ items: ActivityEntry[] }>(`/api/activity?${query}`);
    if (result.ok) {
      this._items = result.body.items;
      this._error = undefined;
    } else {
      this._error = describeError(result);
    }
  }

  #siteName(id: string) {
    return this.sites?.find((s) => s.id === id)?.name ?? id;
  }

  #select(id: string) {
    this.dispatchEvent(new CustomEvent('select', { detail: id, bubbles: true, composed: true }));
  }

  render() {
    if (this._error) return html`<p class="error">${this._error}</p>`;
    if (!this._items) return html`<uui-loader-bar></uui-loader-bar>`;
    if (!this._items.length)
      return html`<p class="empty">Nothing yet. Deploys, promotes, uSync runs and IIS changes made here show up as they happen.</p>`;

    const allSites = !this.site;
    return html`<uui-table aria-label="Activity">
      <uui-table-head>
        <uui-table-head-cell class="when">When</uui-table-head-cell>
        <uui-table-head-cell class="who">Who</uui-table-head-cell>
        ${allSites ? html`<uui-table-head-cell class="site">Site</uui-table-head-cell>` : nothing}
        <uui-table-head-cell>What</uui-table-head-cell>
      </uui-table-head>
      ${this._items.map(
        (e) => html`<uui-table-row>
          <uui-table-cell class="when" title=${new Date(e.at).toLocaleString()}>${ago(e.at)}</uui-table-cell>
          <uui-table-cell class="who">${e.user ?? 'unknown'}${e.provider ? html` <span class="muted">(${e.provider})</span>` : nothing}</uui-table-cell>
          ${allSites
            ? html`<uui-table-cell class="site">
                ${this.sites?.some((s) => s.id === e.site)
                  ? html`<a href="#/site/${encodeURIComponent(e.site)}" @click=${(ev: Event) => { ev.preventDefault(); this.#select(e.site); }}>${this.#siteName(e.site)}</a>`
                  : html`<span class="muted">${e.site}</span>`}
              </uui-table-cell>`
            : nothing}
          <uui-table-cell class="what">${e.action}</uui-table-cell>
        </uui-table-row>`,
      )}
    </uui-table>`;
  }

  static styles = [
    panelStyles,
    css`
      .when {
        width: 110px;
        white-space: nowrap;
      }
      .who {
        width: 220px;
      }
      .site {
        width: 200px;
      }
      .what {
        word-break: break-word;
      }
    `,
  ];
}

customElements.define('uds-activity-list', ActivityListElement);
