// Lit and the portal helpers come from the portal itself (see app/src/sdk.ts), never bundled here.
import { api, describeError, html, LitElement, nothing, notify, panelStyles, sleep, type Site } from '@usync/portal';

interface IndexInfo {
  name: string;
  documentCount?: number;
  canRebuild: boolean;
  healthStatus?: { status?: string; message?: string | null };
}

export class IndexPanelElement extends LitElement {
  static properties = {
    site: { attribute: false },
    _indexes: { state: true },
    _error: { state: true },
    _rebuilding: { state: true },
  };

  declare site: Site;
  declare _indexes?: IndexInfo[];
  declare _error?: string;
  declare _rebuilding: Set<string>;

  constructor() {
    super();
    this._rebuilding = new Set();
  }

  connectedCallback() {
    super.connectedCallback();
    this.#load();
  }

  async #load() {
    const result = await api<{ items: IndexInfo[] }>(`sites/${this.site.id}/indexes`);
    if (result.ok) {
      this._indexes = result.body.items;
      this._error = undefined;
    } else {
      this._error = describeError(result);
    }
  }

  async #rebuild(name: string) {
    this._rebuilding = new Set(this._rebuilding).add(name);
    const result = await api(`sites/${this.site.id}/indexes/${encodeURIComponent(name)}/rebuild`, { method: 'POST' });

    if (result.ok) {
      notify(`Rebuilding ${name}`, this.site.name);
      // the rebuild runs on the site; reload the counts a few times while it does.
      for (let i = 0; i < 8; i++) {
        await sleep(2000);
        await this.#load();
      }
    } else {
      notify(`Rebuild of ${name} failed`, describeError(result), 'danger');
    }

    const next = new Set(this._rebuilding);
    next.delete(name);
    this._rebuilding = next;
  }

  render() {
    if (this._error) return html`<p class="error">${this._error}</p>`;
    if (!this._indexes) return html`<uui-loader-bar></uui-loader-bar>`;

    return html`
      <uui-table aria-label="Examine indexes">
        <uui-table-head>
          <uui-table-head-cell>Index</uui-table-head-cell>
          <uui-table-head-cell>Docs</uui-table-head-cell>
          <uui-table-head-cell>Health</uui-table-head-cell>
          <uui-table-head-cell></uui-table-head-cell>
        </uui-table-head>
        ${this._indexes.map((index) => {
          const healthy = index.healthStatus?.status === 'Healthy';
          const busy = this._rebuilding.has(index.name);
          return html`
            <uui-table-row>
              <uui-table-cell>${index.name}</uui-table-cell>
              <uui-table-cell class="num">${index.documentCount ?? '?'}</uui-table-cell>
              <uui-table-cell>
                <uui-tag color=${healthy ? 'positive' : 'warning'} look="secondary" title=${index.healthStatus?.message ?? ''}>
                  ${index.healthStatus?.status ?? '?'}
                </uui-tag>
              </uui-table-cell>
              <uui-table-cell>
                ${index.canRebuild
                  ? html`<uui-button compact look="secondary" label="Rebuild ${index.name}" .state=${busy ? 'waiting' : undefined}
                      ?disabled=${busy} @click=${() => this.#rebuild(index.name)}>Rebuild</uui-button>`
                  : nothing}
              </uui-table-cell>
            </uui-table-row>
          `;
        })}
      </uui-table>
    `;
  }

  static styles = panelStyles;
}

customElements.define('uds-index-panel', IndexPanelElement);
