import { LitElement, css, html, nothing } from 'lit';
import { repeat } from 'lit/directives/repeat.js';

import type { Site } from '../api.js';
import { appliesTo, extensions, loadElement, type ManifestOverviewColumn } from '../extensions/registry.js';
import { shortVersion, siteStates, statusLevel, syncLevel, type SiteState } from '../site-state.js';

type View = 'cards' | 'table';
type SortKey = 'site' | 'status' | 'version' | 'response' | 'deploy' | 'certificate';

const viewKey = 'uds-overview-view';

/** "17.10.2" sorts after "17.9.0". Sites with no version go last. */
const compareVersions = (a?: string, b?: string) => {
  if (!a || !b) return a ? -1 : b ? 1 : 0;
  const pa = a.split(/[.-]/).map((p) => parseInt(p, 10) || 0);
  const pb = b.split(/[.-]/).map((p) => parseInt(p, 10) || 0);
  for (let i = 0; i < Math.max(pa.length, pb.length); i++) {
    const d = (pa[i] ?? 0) - (pb[i] ?? 0);
    if (d) return d;
  }
  return 0;
};

/** The certificate fact the portal adds for https sites (CertificateStatus). */
const certificate = (state: SiteState) => state.status?.facts.find((f) => f.label === 'Certificate');
const certificateRank = (state: SiteState) => {
  const c = certificate(state);
  return !c ? 3 : c.color === 'danger' ? 0 : c.color === 'warning' ? 1 : 2;
};

const statusRank = (state: SiteState) =>
  state.statusError ? 0 : !state.status ? 4 : state.status.state === 'down' ? 1 : state.status.state === 'degraded' ? 2 : 3;

/**
 * The landing page: every site, grouped as in sites.json, as cards or as a table. The table
 * adds version, response time and deploy state side by side, plus any columns components
 * register (overviewColumn), and sorts by any of them. Fires `select` with the site id, like
 * the list does.
 */
export class SiteOverviewElement extends LitElement {
  static properties = {
    sites: { attribute: false },
    _view: { state: true },
    _sort: { state: true },
  };

  declare sites: Site[];
  declare _view: View;
  declare _sort: { key: SortKey; descending: boolean };

  /** one element per extension column and site, kept between renders */
  #cells = new Map<string, HTMLElement & { site?: Site; state?: SiteState }>();

  constructor() {
    super();
    this._view = localStorage.getItem(viewKey) === 'table' ? 'table' : 'cards';
    this._sort = { key: 'site', descending: false };
  }

  #onChange = () => this.requestUpdate();

  connectedCallback() {
    super.connectedCallback();
    siteStates.addEventListener('change', this.#onChange);
    extensions.addEventListener('change', this.#onChange);
  }

  disconnectedCallback() {
    siteStates.removeEventListener('change', this.#onChange);
    extensions.removeEventListener('change', this.#onChange);
    super.disconnectedCallback();
  }

  #setView(view: View) {
    this._view = view;
    localStorage.setItem(viewKey, view);
  }

  #sortBy(key: SortKey) {
    this._sort = { key, descending: this._sort.key === key ? !this._sort.descending : false };
  }

  #compare(a: Site, b: Site) {
    const sa = siteStates.get(a.id);
    const sb = siteStates.get(b.id);
    switch (this._sort.key) {
      case 'status':
        return statusRank(sa) - statusRank(sb);
      case 'version':
        return compareVersions(shortVersion(sa), shortVersion(sb));
      case 'response':
        return (sa.status?.responseMs ?? Infinity) - (sb.status?.responseMs ?? Infinity);
      case 'certificate':
        return certificateRank(sa) - certificateRank(sb);
      case 'deploy':
        return (syncLevel(sa)?.label ?? '~').localeCompare(syncLevel(sb)?.label ?? '~');
      default:
        return a.name.localeCompare(b.name);
    }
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

  #columns() {
    const columns = extensions.byType('overviewColumn').filter((c) => (this.sites ?? []).some((s) => appliesTo(c, s)));
    // render again once a column's element is defined; only then, or this would loop.
    for (const c of columns) {
      if (!customElements.get(c.elementName)) loadElement(c).then(() => this.requestUpdate(), () => undefined);
    }
    return columns;
  }

  /** An extension column's cell: its element, made once per site and given the site's latest state. */
  #cell(column: ManifestOverviewColumn, site: Site) {
    if (!appliesTo(column, site) || !customElements.get(column.elementName)) return nothing;
    const key = `${column.alias}|${site.id}`;
    let cell = this.#cells.get(key);
    if (!cell) {
      cell = document.createElement(column.elementName);
      this.#cells.set(key, cell);
    }
    cell.site = site;
    cell.state = siteStates.get(site.id);
    return cell;
  }

  #head(key: SortKey, label: string, className = '') {
    const active = this._sort.key === key;
    return html`<uui-table-head-cell class=${className}
      aria-sort=${active ? (this._sort.descending ? 'descending' : 'ascending') : 'none'}>
      <button class="sort ${active ? 'active' : ''}" @click=${() => this.#sortBy(key)}>
        ${label}${active ? html`<span aria-hidden="true">${this._sort.descending ? ' ▾' : ' ▴'}</span>` : nothing}
      </button>
    </uui-table-head-cell>`;
  }

  #table() {
    const columns = this.#columns();
    const order = (a: Site, b: Site) => (this._sort.descending ? -1 : 1) * this.#compare(a, b) || a.name.localeCompare(b.name);
    const sites = [...(this.sites ?? [])].sort(order);

    return html`<uui-table aria-label="Sites">
      <uui-table-head>
        ${this.#head('site', 'Site')}
        ${this.#head('status', 'Status')}
        ${this.#head('version', 'Version')}
        ${this.#head('response', 'Response', 'num')}
        ${this.#head('deploy', 'Deploy')}
        ${this.#head('certificate', 'Certificate')}
        ${columns.map((c) => html`<uui-table-head-cell>${c.meta.label}</uui-table-head-cell>`)}
      </uui-table-head>
      ${repeat(sites, (s) => s.id, (site) => {
        const state = siteStates.get(site.id);
        const status = statusLevel(state);
        const sync = syncLevel(state);
        const ms = state.status?.responseMs;
        return html`<uui-table-row>
          <uui-table-cell>
            <a class="site" href="#/site/${encodeURIComponent(site.id)}"
              @click=${(e: Event) => { e.preventDefault(); this.#select(site.id); }}>${site.name}</a>
            <div class="small muted">${site.group ?? ''}</div>
          </uui-table-cell>
          <uui-table-cell><span class="status"><span class="dot ${status.color}"></span>${status.label}</span></uui-table-cell>
          <uui-table-cell>${shortVersion(state) ?? html`<span class="muted">–</span>`}</uui-table-cell>
          <uui-table-cell class="num">${ms != null ? `${ms} ms` : html`<span class="muted">–</span>`}</uui-table-cell>
          <uui-table-cell>${sync
            ? html`<uui-tag look="secondary" color=${sync.color} title=${sync.title}>${sync.label}</uui-tag>`
            : html`<span class="muted">–</span>`}</uui-table-cell>
          <uui-table-cell>${this.#certificate(state)}</uui-table-cell>
          ${columns.map((c) => html`<uui-table-cell>${this.#cell(c, site)}</uui-table-cell>`)}
        </uui-table-row>`;
      })}
    </uui-table>`;
  }

  #certificate(state: SiteState) {
    const c = certificate(state);
    if (!c) return html`<span class="muted">–</span>`;
    // "expires 2027-03-15 (in 90 days)": the date alone, unless it needs attention.
    const short = c.color === 'positive' ? c.value.replace(/^expires (\S+).*$/, '$1') : c.value.replace(/^expires /, '');
    return html`<uui-tag look="secondary" color=${c.color ?? 'default'} title=${c.value}>${short}</uui-tag>`;
  }

  #switch() {
    return html`<div class="bar">
      <uui-button-group role="group" aria-label="Show sites as">
        <uui-button compact look=${this._view === 'cards' ? 'primary' : 'outline'} label="Cards"
          aria-pressed=${this._view === 'cards'} @click=${() => this.#setView('cards')}>Cards</uui-button>
        <uui-button compact look=${this._view === 'table' ? 'primary' : 'outline'} label="Table"
          aria-pressed=${this._view === 'table'} @click=${() => this.#setView('table')}>Table</uui-button>
      </uui-button-group>
    </div>`;
  }

  render() {
    return html`${this.#switch()}${this._view === 'table' ? html`<uui-box>${this.#table()}</uui-box>` : this.#cards()}`;
  }

  #cards() {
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
    .bar {
      display: flex;
      justify-content: flex-end;
      margin-bottom: var(--uui-size-space-4);
    }
    uui-table {
      font-size: 13px;
    }
    uui-table-cell.num,
    uui-table-head-cell.num {
      text-align: right;
      font-variant-numeric: tabular-nums;
      white-space: nowrap;
    }
    .sort {
      all: unset;
      cursor: pointer;
      font-weight: inherit;
    }
    .sort:hover,
    .sort.active {
      color: var(--uui-color-interactive-emphasis);
    }
    .sort:focus-visible {
      outline: 2px solid var(--uui-color-focus);
    }
    a.site {
      font-weight: 700;
      color: var(--uui-color-interactive);
    }
    .small {
      font-size: 11px;
    }
    .muted {
      color: var(--uui-color-text-alt);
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
      font-size: 13px;
    }
    button .status {
      margin-top: var(--uui-size-space-3);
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
