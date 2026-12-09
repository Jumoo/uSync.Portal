import { LitElement, css, html, nothing } from 'lit';
import { html as staticHtml, unsafeStatic } from 'lit/static-html.js';

import { shortSha, type Site } from '../../api.js';
import { appliesTo, extensions, loadElement, type ManifestInfoSection } from '../../extensions/registry.js';
import { statusLevel, type SiteState } from '../../site-state.js';
import { panelStyles } from '../shared-styles.js';

// the server's screenshot is 1280x800; shown at 30%.
const THUMB_WIDTH = 384;
const THUMB_HEIGHT = 240;

/**
 * The Info view, for every site type: a live thumbnail of the home page, and the site's status,
 * version, commit and facts from the shared site state. Components add boxes after these
 * (infoSection extensions), such as Umbraco's server and packages.
 */
export class InfoPanelElement extends LitElement {
  static properties = {
    site: { attribute: false },
    state: { attribute: false },
    allSites: { attribute: false },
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
  declare allSites: Site[];

  #onExtensions = () => this.requestUpdate();

  connectedCallback() {
    super.connectedCallback();
    extensions.addEventListener('change', this.#onExtensions);
    this.#loadThumbnail();
  }

  disconnectedCallback() {
    extensions.removeEventListener('change', this.#onExtensions);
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
    const status = this.state?.status;
    const level = statusLevel(this.state ?? { loading: true });
    const deploy = this.state?.deploy;

    return html`<dl>
      <dt>Type</dt>
      <dd>${this.site.typeName}</dd>
      <dt>Status</dt>
      <dd>
        <uui-tag look="secondary" color=${level.color}>${level.label}</uui-tag>
        ${status?.responseMs != null ? html` <span class="muted">${status.responseMs} ms</span>` : nothing}
        ${status?.error ? html`<div class="muted">${status.error}</div>` : nothing}
      </dd>
      <dt>Version</dt>
      <dd>${status?.version ?? '–'}</dd>
      ${deploy
        ? html`<dt>Commit</dt>
            <dd>${deploy.running?.commit
              ? `${shortSha(deploy.running.commit)} (${deploy.running.source === 'deploy' ? `deployed from ${deploy.running.branch}` : 'local build'})`
              : '–'}</dd>`
        : nothing}
      ${(status?.facts ?? []).map(
        (f) => html`<dt>${f.label}</dt>
          <dd>${f.color ? html`<uui-tag look="secondary" color=${f.color}>${f.value}</uui-tag>` : f.value}</dd>`,
      )}
    </dl>`;
  }

  /** the boxes components add for this site */
  get #sections() {
    return extensions.byType('infoSection').filter((s) => appliesTo(s, this.site));
  }

  #section(section: ManifestInfoSection) {
    if (!customElements.get(section.elementName)) {
      loadElement(section).then(
        () => this.requestUpdate(),
        (e) => console.warn(`uSync.Portal: could not load ${section.alias}`, e),
      );
      return html`<uui-loader-bar></uui-loader-bar>`;
    }
    const tag = unsafeStatic(section.elementName);
    return staticHtml`<${tag} .site=${this.site} .state=${this.state} .allSites=${this.allSites} ?fresh=${this.fresh}></${tag}>`;
  }

  render() {
    return html`
      <div class="layout ${this._thumb === 'off' ? 'no-preview' : ''}">
        ${this._thumb === 'off' ? nothing : html`<uui-box headline="Home page" class="preview">${this.#thumbnail()}</uui-box>`}
        <uui-box headline="Site">${this.#site()}</uui-box>
        ${this.#sections.map(
          (s) => html`<uui-box headline=${s.meta.label} class=${s.meta.wide ? 'wide' : ''}>${this.#section(s)}</uui-box>`,
        )}
      </div>
    `;
  }

  static styles = [
    panelStyles,
    css`
      .layout {
        display: grid;
        grid-template-columns: max-content minmax(260px, 1fr);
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
        grid-template-columns: minmax(260px, 1fr);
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

customElements.define('uds-info-panel', InfoPanelElement);
