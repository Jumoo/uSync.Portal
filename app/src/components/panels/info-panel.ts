import { LitElement, css, html, nothing } from 'lit';

import { api, describeError, shortSha, type PartResult, type Site, type UsyncStartup } from '../../api.js';
import type { SiteState } from '../../site-state.js';
import { panelStyles } from '../shared-styles.js';

/** GET sites/{id}/details: each part is the site's own answer, and any can fail alone. */
interface SiteDetails {
  system: PartResult<{ items: { name: string; data: string }[] }>;
  languages: PartResult<{ items: { isoCode: string; name: string; isDefault: boolean }[] }>;
  packages: PartResult<{ name: string; version?: string }[]>;
  logs: PartResult<{ information: number; debug: number; warning: number; error: number; fatal: number }>;
  modelsBuilder: PartResult<{ mode: string; outOfDateModels: boolean; lastError?: string | null }>;
  webhooks: PartResult<{ total: number }>;
}

// the server's screenshot is 1280x800; shown at 30%.
const THUMB_WIDTH = 384;
const THUMB_HEIGHT = 240;

/**
 * The Info view: a live thumbnail of the home page, and what the site says about itself.
 * Status, version and commit come from the shared site state; the rest loads here.
 */
export class InfoPanelElement extends LitElement {
  static properties = {
    site: { attribute: false },
    state: { attribute: false },
    _details: { state: true },
    _error: { state: true },
    _thumb: { state: true },
    fresh: { type: Boolean },
  };

  /** set by the Refresh button: take a new screenshot rather than the cached one */
  declare fresh: boolean;
  /**
   * The home page picture: loading (a new screenshot takes a second or two), an object URL,
   * 'none' when it couldn't be taken, or 'off' when Thumbnails:Enabled is false (no box at all).
   */
  declare _thumb: 'loading' | 'none' | 'off' | { url: string };

  constructor() {
    super();
    this._thumb = 'loading';
  }

  declare site: Site;
  declare state: SiteState;
  declare _details?: SiteDetails;
  declare _error?: string;

  connectedCallback() {
    super.connectedCallback();
    this.#load();
    this.#loadThumbnail();
  }

  disconnectedCallback() {
    if (typeof this._thumb === 'object') URL.revokeObjectURL(this._thumb.url);
    super.disconnectedCallback();
  }

  /** fetched rather than an img src, so a 204 (thumbnails turned off) can drop the box. */
  async #loadThumbnail() {
    try {
      const response = await fetch(`/api/sites/${encodeURIComponent(this.site.id)}/thumbnail${this.fresh ? '?fresh=true' : ''}`, {
        credentials: 'same-origin',
      });
      if (response.status === 204) this._thumb = 'off';
      else if (!response.ok) this._thumb = 'none';
      else this._thumb = { url: URL.createObjectURL(await response.blob()) };
    } catch {
      this._thumb = 'none';
    }
  }

  async #load() {
    const result = await api<SiteDetails>(`sites/${this.site.id}/details`);
    if (result.ok) this._details = result.body;
    else this._error = describeError(result);
  }

  #thumbnail() {
    const t = this._thumb;
    return html`<a class="thumb" href=${this.site.url} target="_blank" rel="noopener" title="Open ${this.site.url}">
      ${t === 'loading'
        ? html`<span class="placeholder loading"><uui-loader-circle></uui-loader-circle>Taking a screenshot…</span>`
        : typeof t === 'object'
          ? html`<img src=${t.url} alt="The home page of ${this.site.name}" />`
          : html`<span class="placeholder">No preview</span>`}
    </a>`;
  }

  #site() {
    const info = this.state?.status?.information;
    const startup = this.state?.status?.usyncStartup;
    const deploy = this.state?.deploy;
    const system = this.#system();
    const mb = this._details?.modelsBuilder;

    return html`<dl>
      <dt>Version</dt>
      <dd>${info?.ok ? info.body.version : '–'}</dd>
      <dt>Runtime mode</dt>
      <dd>${info?.ok ? info.body.runtimeMode : '–'}</dd>
      ${deploy
        ? html`<dt>Commit</dt>
            <dd>${deploy.running?.commit
              ? `${shortSha(deploy.running.commit)} (${deploy.running.source === 'deploy' ? `deployed from ${deploy.running.branch}` : 'local build'})`
              : '–'}</dd>`
        : nothing}
      ${startup
        ? html`<dt>uSync startup</dt>
            <dd>${startup.ok ? describeStartup(startup.body) : `error ${startup.statusCode}`}</dd>`
        : nothing}
      ${mb?.ok
        ? html`<dt>Models builder</dt>
            <dd>${mb.body.mode}${mb.body.outOfDateModels ? html` <uui-tag color="warning" look="secondary">out of date</uui-tag>` : nothing}
              ${mb.body.lastError ? html` <uui-tag color="danger" look="secondary" title=${mb.body.lastError}>error</uui-tag>` : nothing}</dd>`
        : nothing}
      ${system.get('Debug Mode') ? html`<dt>Debug mode</dt><dd>${system.get('Debug Mode')}</dd>` : nothing}
    </dl>`;
  }

  #system() {
    const items = this._details?.system?.ok ? this._details.system.body.items : [];
    return new Map(items.map((i) => [i.name, i.data]));
  }

  #server() {
    const d = this._details;
    if (!d) return this._error ? html`<p class="error">${this._error}</p>` : html`<uui-loader-bar></uui-loader-bar>`;
    const system = this.#system();
    const row = (label: string, key: string) => (system.get(key) ? html`<dt>${label}</dt><dd>${system.get(key)}</dd>` : nothing);

    return html`<dl>
      ${row('Server OS', 'Server OS')}
      ${row('Framework', 'Server Framework')}
      ${row('Web server', 'Current Webserver')}
      ${row('Database', 'Database Provider')}
      ${row('Server role', 'Current Server Role')}
      ${row('Culture', 'Current Culture')}
      ${d.system && !d.system.ok ? html`<dt>System</dt><dd class="muted">not available (${d.system.statusCode})</dd>` : nothing}
    </dl>`;
  }

  #content() {
    const d = this._details;
    if (!d) return nothing;
    const languages = d.languages?.ok ? d.languages.body.items : undefined;
    // the backoffice itself is in the manifest list too; it's the version above.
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
    return html`
      <div class="layout ${this._thumb === 'off' ? 'no-preview' : ''}">
        ${this._thumb === 'off' ? nothing : html`<uui-box headline="Home page" class="preview">${this.#thumbnail()}</uui-box>`}
        <uui-box headline="Site">${this.#site()}</uui-box>
        <uui-box headline="Server">${this.#server()}</uui-box>
        <uui-box headline="Content and packages" class="wide">${this.#content()}</uui-box>
      </div>
    `;
  }

  static styles = [
    panelStyles,
    css`
      .layout {
        display: grid;
        grid-template-columns: max-content repeat(2, minmax(260px, 1fr));
        gap: var(--uui-size-layout-1);
        align-items: stretch;
      }
      .thumb {
        display: grid;
        place-items: center;
        width: ${THUMB_WIDTH}px;
        height: ${THUMB_HEIGHT}px;
        overflow: hidden;
        border: 1px solid var(--uui-color-border);
        border-radius: var(--uui-border-radius);
        background: var(--uui-color-surface-alt);
        text-decoration: none;
      }
      .thumb:hover {
        border-color: var(--uui-color-interactive-emphasis);
      }
      .thumb > * {
        grid-area: 1 / 1;
      }
      .loading {
        display: flex;
        flex-direction: column;
        align-items: center;
        gap: var(--uui-size-space-3);
        font-size: 12px;
      }
      .loading uui-loader-circle {
        font-size: 2em;
      }
      .thumb img {
        width: 100%;
        height: 100%;
        object-fit: cover;
        object-position: top;
      }
      .placeholder {
        color: var(--uui-color-text-alt);
      }
      .layout.no-preview {
        grid-template-columns: repeat(2, minmax(260px, 1fr));
      }
      .wide {
        grid-column: 1 / -1;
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
        .layout {
          grid-template-columns: 1fr;
        }
        .wide {
          grid-column: auto;
        }
      }
    `,
  ];
}

function describeStartup(s: UsyncStartup) {
  if (s.state === 'NotConfigured') return 'import at startup is off';
  const when = s.completedUtc ? ` · ${new Date(s.completedUtc).toLocaleString()}` : '';
  return `${s.state}: ${s.itemsProcessed} items, ${s.changes} changes, ${s.errors} errors${when}`;
}

customElements.define('uds-info-panel', InfoPanelElement);
