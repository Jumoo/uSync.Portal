// Lit and the portal helpers come from the portal itself (see app/src/sdk.ts), never bundled here.
import { LitElement, api, css, html, nothing, type PartResult, type Site, type SiteState } from '@usync/portal';

interface Details {
  packages?: PartResult<{ name: string; version?: string }[]>;
  logs?: PartResult<{ information: number; debug: number; warning: number; error: number; fatal: number }>;
}

/**
 * The landing page table's Umbraco columns. Both read the site's details (the same call the
 * Info view's Umbraco box makes), fetched once per site per page load and shared.
 */
const details = new Map<string, Promise<Details | undefined>>();
const load = (site: Site) => {
  let d = details.get(site.id);
  if (!d) {
    d = api<Details>(`sites/${site.id}/details`).then((r) => (r.ok ? r.body : undefined));
    details.set(site.id, d);
  }
  return d;
};

/** "17.6.4" from "17.6.4.0". */
const version = (v?: string) => v?.replace(/^(\d+\.\d+\.\d+)\.0$/, '$1');

abstract class DetailsCell extends LitElement {
  static properties = {
    site: { attribute: false },
    state: { attribute: false },
    _details: { state: true },
    _done: { state: true },
  };

  declare site: Site;
  declare state?: SiteState;
  declare _details?: Details;
  declare _done: boolean;

  #loadedFor?: string;

  constructor() {
    super();
    this._done = false;
  }

  updated() {
    // a down site has no details to give: don't wait on it.
    if (!this.site || this.#loadedFor === this.site.id || this.state?.status?.state === 'down') return;
    this.#loadedFor = this.site.id;
    load(this.site).then((d) => {
      this._details = d;
      this._done = true;
    });
  }

  protected none() {
    return html`<span class="muted">${this._done || this.state?.status?.state === 'down' ? '–' : '…'}</span>`;
  }

  static styles = css`
    :host {
      display: flex;
      flex-direction: column;
      align-items: flex-start;
      gap: 4px;
      font-size: 12px;
    }
    uui-tag {
      white-space: nowrap;
    }
    .more {
      cursor: help;
      text-decoration: underline dotted;
    }
    .muted {
      color: var(--uui-color-text-alt);
    }
    uui-tag {
      font-size: 11px;
    }
  `;
}

/** Errors and warnings logged in the last 24 hours. */
class UmbracoErrorsCell extends DetailsCell {
  render() {
    const logs = this._details?.logs?.ok ? this._details.logs.body : undefined;
    if (!logs) return this.none();
    const errors = logs.error + logs.fatal;
    const count = (n: number, word: string) => `${n} ${word}${n === 1 ? '' : 's'}`;
    return html`<uui-tag look="secondary" color=${errors ? 'danger' : 'default'}>${count(errors, 'error')}</uui-tag>
      <uui-tag look="secondary" color=${logs.warning ? 'warning' : 'default'}>${count(logs.warning, 'warning')}</uui-tag>`;
  }
}

/** The site's packages and their versions, for seeing which sites still need an upgrade. */
class UmbracoPackagesCell extends DetailsCell {
  render() {
    // the backoffice itself is in the list too; its version is in the Version column.
    const packages = this._details?.packages?.ok
      ? this._details.packages.body.filter((p) => !p.name.startsWith('@umbraco-cms/'))
      : undefined;
    if (!packages) return this.none();
    if (!packages.length) return html`<span class="muted">none</span>`;
    const label = (p: { name: string; version?: string }) => `${p.name}${p.version ? ` ${version(p.version)}` : ''}`;
    // a few in full, the rest on hover: a site can have a dozen.
    const shown = packages.slice(0, 3);
    const rest = packages.slice(3);
    return html`${shown.map((p) => html`<uui-tag look="secondary">${p.name}${p.version ? html` <b>${version(p.version)}</b>` : nothing}</uui-tag>`)}
      ${rest.length ? html`<span class="muted more" title=${rest.map(label).join('\n')}>+${rest.length} more</span>` : nothing}`;
  }
}

customElements.define('uds-umbraco-errors-cell', UmbracoErrorsCell);
customElements.define('uds-umbraco-packages-cell', UmbracoPackagesCell);
