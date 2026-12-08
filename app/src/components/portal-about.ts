import { LitElement, css, html, nothing } from 'lit';

import { api, describeError } from '../api.js';

interface PortalInfo {
  version?: string;
  commit?: string;
  site?: string;
  siteVersion?: string;
  environment: string;
  hosting: string;
  runtime: string;
  os: string;
  architecture: string;
  machine: string;
  contentRoot: string;
  started: string;
  sites: number;
  logins: string[];
  components: { name: string; package: string; version?: string }[];
}

/** The portal's version and install details: the box the header logo opens. Loads each time it opens. */
export class PortalAboutElement extends LitElement {
  static properties = {
    _info: { state: true },
    _error: { state: true },
  };

  declare _info?: PortalInfo;
  declare _error?: string;

  async load() {
    this._error = undefined;
    const result = await api<PortalInfo>('portal');
    if (result.ok) this._info = result.body;
    else this._error = describeError(result);
  }

  render() {
    if (this._error) return html`<p class="error">Could not load the portal details: ${this._error}</p>`;
    const i = this._info;
    if (!i) return html`<uui-loader-bar></uui-loader-bar>`;

    const row = (label: string, value: unknown) =>
      value === undefined || value === null || value === '' ? nothing : html`<dt>${label}</dt><dd>${value}</dd>`;

    return html`
      <h2>uSync.Portal <span class="version">${i.version ?? 'unknown version'}</span></h2>
      <dl>
        ${row('Commit', i.commit ? html`<code title=${i.commit}>${i.commit.slice(0, 7)}</code>` : undefined)}
        ${row('Site', i.site ? `${i.site} ${i.siteVersion ?? ''}` : undefined)}
        ${row('Environment', i.environment)}
        ${row('Hosting', i.hosting)}
        ${row('Runtime', `${i.runtime} (${i.architecture})`)}
        ${row('OS', i.os)}
        ${row('Machine', i.machine)}
        ${row('Folder', html`<code>${i.contentRoot}</code>`)}
        ${row('Started', new Date(i.started).toLocaleString())}
        ${row('Sites', i.sites)}
        ${row('Sign-in', i.logins.join(', ') || 'none')}
      </dl>
      <h3>Components</h3>
      <ul>
        ${i.components.map((c) => html`<li title=${c.name}>${c.package} <span class="muted">${c.version ?? ''}</span></li>`)}
      </ul>
    `;
  }

  static styles = css`
    :host {
      display: block;
      min-width: 320px;
      max-width: 440px;
      font-size: 13px;
    }
    h2 {
      margin: 0 0 var(--uui-size-space-4);
      font-size: 16px;
    }
    .version {
      font-weight: 400;
      color: var(--uui-color-text-alt);
    }
    h3 {
      margin: var(--uui-size-space-5) 0 var(--uui-size-space-2);
      font-size: 13px;
    }
    dl {
      display: grid;
      grid-template-columns: max-content 1fr;
      gap: var(--uui-size-space-1) var(--uui-size-space-4);
      margin: 0;
    }
    dt {
      color: var(--uui-color-text-alt);
    }
    dd {
      margin: 0;
      overflow-wrap: anywhere;
    }
    ul {
      margin: 0;
      padding-left: 1.2em;
    }
    .muted {
      color: var(--uui-color-text-alt);
    }
    .error {
      color: var(--uui-color-danger);
      margin: 0;
    }
  `;
}

customElements.define('uds-portal-about', PortalAboutElement);

declare global {
  interface HTMLElementTagNameMap {
    'uds-portal-about': PortalAboutElement;
  }
}
