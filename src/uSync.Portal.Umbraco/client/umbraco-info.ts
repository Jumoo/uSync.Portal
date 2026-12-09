// Lit and the portal helpers come from the portal itself (see app/src/sdk.ts), never bundled here.
import { api, css, describeError, html, LitElement, nothing, panelStyles, type PartResult, type Site } from '@usync/portal';

/** GET sites/{id}/details: each part is the site's own answer, and any can fail alone. */
interface SiteDetails {
  system: PartResult<{ items: { name: string; data: string }[] }>;
  languages: PartResult<{ items: { isoCode: string; name: string; isDefault: boolean }[] }>;
  packages: PartResult<{ name: string; version?: string }[]>;
  logs: PartResult<{ information: number; debug: number; warning: number; error: number; fatal: number }>;
  modelsBuilder: PartResult<{ mode: string; outOfDateModels: boolean; lastError?: string | null }>;
  webhooks: PartResult<{ total: number }>;
}

/**
 * The Umbraco box in the Info view: the server the site runs on, and its languages, packages,
 * last day's log counts, models builder and webhooks, from the Management API.
 */
export class UmbracoInfoElement extends LitElement {
  static properties = {
    site: { attribute: false },
    _details: { state: true },
    _error: { state: true },
  };

  declare site: Site;
  declare _details?: SiteDetails;
  declare _error?: string;

  connectedCallback() {
    super.connectedCallback();
    this.#load();
  }

  async #load() {
    const result = await api<SiteDetails>(`sites/${this.site.id}/details`);
    if (result.ok) this._details = result.body;
    else this._error = describeError(result);
  }

  #system() {
    const items = this._details?.system?.ok ? this._details.system.body.items : [];
    return new Map(items.map((i) => [i.name, i.data]));
  }

  #server(d: SiteDetails) {
    const system = this.#system();
    const row = (label: string, key: string) => (system.get(key) ? html`<dt>${label}</dt><dd>${system.get(key)}</dd>` : nothing);
    const mb = d.modelsBuilder;

    return html`<dl>
      ${row('Server OS', 'Server OS')}
      ${row('Framework', 'Server Framework')}
      ${row('Web server', 'Current Webserver')}
      ${row('Database', 'Database Provider')}
      ${row('Server role', 'Current Server Role')}
      ${row('Culture', 'Current Culture')}
      ${row('Debug mode', 'Debug Mode')}
      ${mb?.ok
        ? html`<dt>Models builder</dt>
            <dd>${mb.body.mode}${mb.body.outOfDateModels ? html` <uui-tag color="warning" look="secondary">out of date</uui-tag>` : nothing}
              ${mb.body.lastError ? html` <uui-tag color="danger" look="secondary" title=${mb.body.lastError}>error</uui-tag>` : nothing}</dd>`
        : nothing}
      ${d.system && !d.system.ok ? html`<dt>System</dt><dd class="muted">not available (${d.system.statusCode})</dd>` : nothing}
    </dl>`;
  }

  #content(d: SiteDetails) {
    const languages = d.languages?.ok ? d.languages.body.items : undefined;
    // the backoffice itself is in the manifest list too; it's the version in the Site box.
    const packages = d.packages?.ok ? d.packages.body.filter((p) => !p.name.startsWith('@umbraco-cms/')) : undefined;
    const logs = d.logs?.ok ? d.logs.body : undefined;

    return html`<dl>
      <dt>Languages</dt>
      <dd>${languages
        ? languages.map((l, i) => html`${i ? ', ' : ''}${l.name}${l.isDefault ? html` <span class="muted">(default)</span>` : nothing}`)
        : html`<span class="muted">not available</span>`}</dd>
      <dt>Packages</dt>
      <dd>${packages
        ? packages.length
          ? html`<span class="tags">${packages.map((p) => html`<uui-tag look="secondary">${p.name}${p.version ? ` ${p.version.replace(/^(\d+\.\d+\.\d+)\.0$/, '$1')}` : ''}</uui-tag>`)}</span>`
          : html`<span class="muted">none</span>`
        : html`<span class="muted">not available</span>`}</dd>
      <dt>Log, last 24h</dt>
      <dd>${logs
        ? html`<span class="tags">
            <uui-tag look="secondary" color=${logs.error + logs.fatal ? 'danger' : 'default'}>${logs.error + logs.fatal} errors</uui-tag>
            <uui-tag look="secondary" color=${logs.warning ? 'warning' : 'default'}>${logs.warning} warnings</uui-tag>
            <span class="muted">${logs.information} information</span>
          </span>`
        : html`<span class="muted">not available</span>`}</dd>
      <dt>Webhooks</dt>
      <dd>${d.webhooks?.ok ? d.webhooks.body.total : html`<span class="muted">not available</span>`}</dd>
    </dl>`;
  }

  render() {
    const d = this._details;
    if (!d) return this._error ? html`<p class="error">${this._error}</p>` : html`<uui-loader-bar></uui-loader-bar>`;
    return html`<div class="columns">
      <section><h4>Server</h4>${this.#server(d)}</section>
      <section><h4>Content and packages</h4>${this.#content(d)}</section>
    </div>`;
  }

  static styles = [
    panelStyles,
    css`
      .columns {
        display: grid;
        grid-template-columns: repeat(2, minmax(260px, 1fr));
        gap: var(--uui-size-layout-1);
      }
      h4 {
        margin: 0 0 var(--uui-size-space-3);
        font-size: 13px;
        color: var(--uui-color-text-alt);
        font-weight: 600;
      }
      dl {
        display: grid;
        grid-template-columns: max-content 1fr;
        gap: var(--uui-size-space-2) var(--uui-size-space-5);
        margin: 0;
      }
      dt {
        color: var(--uui-color-text-alt);
      }
      dd {
        margin: 0;
      }
      .tags {
        display: inline-flex;
        flex-wrap: wrap;
        align-items: center;
        gap: var(--uui-size-space-2);
      }
      @media (max-width: 900px) {
        .columns {
          grid-template-columns: 1fr;
        }
      }
    `,
  ];
}

customElements.define('uds-umbraco-info', UmbracoInfoElement);
