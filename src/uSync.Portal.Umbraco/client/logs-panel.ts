// Lit and the portal helpers come from the portal itself (see app/src/sdk.ts), never bundled here.
import { api, css, describeError, html, LitElement, nothing, panelStyles, type Site } from '@usync/portal';

interface LogEntry {
  timestamp: string;
  level: string;
  messageTemplate?: string;
  renderedMessage?: string;
  properties?: { name: string; value: string }[];
  exception?: string | null;
}

type Levels = Record<'verbose' | 'debug' | 'information' | 'warning' | 'error' | 'fatal', number>;

const LEVELS = ['Fatal', 'Error', 'Warning', 'Information', 'Debug', 'Verbose'] as const;
const PERIODS = [
  { value: '1h', label: 'Last hour' },
  { value: '24h', label: 'Last 24 hours' },
  { value: '7d', label: 'Last 7 days' },
  { value: '30d', label: 'Last 30 days' },
  { value: 'all', label: 'Everything' },
];
const PAGE = 50;

const levelColor = (level: string) =>
  level === 'Error' || level === 'Fatal' ? 'danger' : level === 'Warning' ? 'warning' : 'default';

const prop = (e: LogEntry, name: string) => e.properties?.find((p) => p.name === name)?.value?.replace(/^"|"$/g, '');

/** The site's log: level filters with counts, a search, saved searches, and a page of entries. */
export class LogsPanelElement extends LitElement {
  static properties = {
    site: { attribute: false },
    _since: { state: true },
    _levels: { state: true },
    _search: { state: true },
    _counts: { state: true },
    _searches: { state: true },
    _entries: { state: true },
    _total: { state: true },
    _skip: { state: true },
    _loading: { state: true },
    _error: { state: true },
    _open: { state: true },
  };

  declare site: Site;
  declare _since: string;
  declare _levels: Set<string>;
  declare _search: string;
  declare _counts?: Levels;
  declare _searches?: { name: string; query: string }[];
  declare _entries?: LogEntry[];
  declare _total: number;
  declare _skip: number;
  declare _loading: boolean;
  declare _error?: string;
  declare _open: Set<number>;

  constructor() {
    super();
    this._since = '24h';
    // most of the time you want to know what went wrong.
    this._levels = new Set(['Fatal', 'Error', 'Warning']);
    this._search = '';
    this._total = 0;
    this._skip = 0;
    this._loading = false;
    this._open = new Set();
  }

  connectedCallback() {
    super.connectedCallback();
    this.#reload();
    api<{ items: { name: string; query: string }[] }>(`sites/${this.site.id}/logs/searches`).then((r) => {
      if (r.ok) this._searches = r.body.items;
    });
  }

  #reload() {
    this._skip = 0;
    this.#loadCounts();
    this.#loadEntries();
  }

  async #loadCounts() {
    const r = await api<Levels>(`sites/${this.site.id}/logs/levels?since=${this._since}`);
    this._counts = r.ok ? r.body : undefined;
  }

  async #loadEntries() {
    this._loading = true;
    const query = new URLSearchParams({
      since: this._since,
      skip: String(this._skip),
      take: String(PAGE),
      levels: [...this._levels].join(','),
    });
    if (this._search.trim()) query.set('search', this._search.trim());

    const r = await api<{ total: number; items: LogEntry[] }>(`sites/${this.site.id}/logs?${query}`);
    this._loading = false;
    this._open = new Set();
    if (r.ok) {
      this._entries = r.body.items;
      this._total = r.body.total;
      this._error = undefined;
    } else {
      this._entries = undefined;
      this._error = describeError(r);
    }
  }

  #toggleLevel(level: string) {
    const next = new Set(this._levels);
    if (next.has(level)) next.delete(level);
    else next.add(level);
    this._levels = next;
    this._skip = 0;
    this.#loadEntries();
  }

  #toggleRow(i: number) {
    const next = new Set(this._open);
    if (next.has(i)) next.delete(i);
    else next.add(i);
    this._open = next;
  }

  #page(delta: number) {
    this._skip = Math.max(0, this._skip + delta * PAGE);
    this.#loadEntries();
  }

  #filters() {
    const count = (level: string) => this._counts?.[level.toLowerCase() as keyof Levels];
    return html`
      <div slot="header-actions" class="filters">
        <uui-select label="Period" .options=${PERIODS.map((p) => ({ name: p.label, value: p.value, selected: p.value === this._since }))}
          @change=${(e: Event) => {
            this._since = (e.target as HTMLSelectElement).value;
            this.#reload();
          }}></uui-select>
        <span class="levels" role="group" aria-label="Levels">
          ${LEVELS.map(
            (level) => html`<uui-button compact look=${this._levels.has(level) ? 'primary' : 'outline'}
              color=${levelColor(level)} label="${level} (${count(level) ?? '?'})" aria-pressed=${this._levels.has(level)}
              @click=${() => this.#toggleLevel(level)}>
              ${level} <span class="count">${count(level) ?? '–'}</span>
            </uui-button>`,
          )}
        </span>
      </div>
      <form class="row search" @submit=${(e: Event) => {
        e.preventDefault();
        this._skip = 0;
        this.#loadEntries();
      }}>
        <uui-input label="Search" placeholder="Text, or a filter expression such as Has(@Exception)" .value=${this._search}
          @input=${(e: Event) => (this._search = (e.target as HTMLInputElement).value)}></uui-input>
        ${this._searches?.length
          ? html`<uui-select label="Saved searches" placeholder="Saved searches"
              .options=${this._searches.map((s) => ({ name: s.name, value: s.query }))}
              @change=${(e: Event) => {
                this._search = (e.target as HTMLSelectElement).value;
                this._skip = 0;
                this.#loadEntries();
              }}></uui-select>`
          : nothing}
        <uui-button type="submit" look="primary" label="Search">Search</uui-button>
      </form>
    `;
  }

  #entries() {
    if (this._error) return html`<p class="error">${this._error}</p>`;
    if (!this._entries) return html`<uui-loader-bar></uui-loader-bar>`;
    if (!this._levels.size) return html`<p class="empty">Pick at least one level.</p>`;
    if (!this._entries.length) return html`<p class="empty">Nothing logged that matches.</p>`;

    return html`
      <uui-table aria-label="Log entries">
        <uui-table-head>
          <uui-table-head-cell class="time">When</uui-table-head-cell>
          <uui-table-head-cell class="level">Level</uui-table-head-cell>
          <uui-table-head-cell>Message</uui-table-head-cell>
          <uui-table-head-cell class="source">Source</uui-table-head-cell>
        </uui-table-head>
        ${this._entries.map((e, i) => this.#entry(e, i))}
      </uui-table>
      <div class="row pager">
        <span class="muted">${this._skip + 1}–${this._skip + this._entries.length} of ${this._total}</span>
        <uui-button compact look="outline" label="Newer" ?disabled=${this._skip === 0 || this._loading} @click=${() => this.#page(-1)}>Newer</uui-button>
        <uui-button compact look="outline" label="Older" ?disabled=${this._skip + PAGE >= this._total || this._loading} @click=${() => this.#page(1)}>Older</uui-button>
      </div>
    `;
  }

  #entry(e: LogEntry, i: number) {
    const open = this._open.has(i);
    const source = prop(e, 'SourceContext');
    const extra = (e.properties ?? []).filter((p) => !['SourceContext', 'ProcessId', 'ProcessName', 'ThreadId', 'ApplicationId', 'MachineName', 'Log4NetLevel'].includes(p.name));

    return html`<uui-table-row class=${open ? 'open' : ''} @click=${() => this.#toggleRow(i)}>
      <uui-table-cell class="time muted">${new Date(e.timestamp).toLocaleString()}</uui-table-cell>
      <uui-table-cell class="level"><uui-tag look="secondary" color=${levelColor(e.level)}>${e.level}</uui-tag></uui-table-cell>
      <uui-table-cell class="message">
        <span class=${open ? '' : 'clip'}>${e.renderedMessage ?? e.messageTemplate}</span>
        ${e.exception && !open ? html`<span class="muted"> · exception</span>` : nothing}
        ${open
          ? html`<div class="detail" @click=${(ev: Event) => ev.stopPropagation()}>
              ${e.exception ? html`<pre>${e.exception}</pre>` : nothing}
              ${extra.length
                ? html`<dl>${extra.map((p) => html`<dt>${p.name}</dt><dd>${p.value}</dd>`)}</dl>`
                : nothing}
            </div>`
          : nothing}
      </uui-table-cell>
      <uui-table-cell class="source muted" title=${source ?? ''}>${source?.split('.').pop()}</uui-table-cell>
    </uui-table-row>`;
  }

  render() {
    return html`<uui-box headline="Logs">${this.#filters()}${this.#entries()}</uui-box>`;
  }

  static styles = [
    panelStyles,
    css`
      .filters {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        justify-content: flex-end;
        gap: var(--uui-size-space-3);
      }
      .levels {
        display: flex;
        flex-wrap: wrap;
        gap: var(--uui-size-space-2);
      }
      .count {
        opacity: 0.75;
        margin-left: var(--uui-size-space-1);
        font-variant-numeric: tabular-nums;
      }
      .search uui-input {
        flex: 1;
        min-width: 240px;
      }
      uui-table-row {
        cursor: pointer;
      }
      uui-table-row:hover {
        background: var(--uui-color-surface-emphasis);
      }
      uui-table-row.open {
        background: var(--uui-color-surface-alt);
      }
      /* an open entry is tall; keep its time, level and source on the first line */
      uui-table-row.open uui-table-cell {
        vertical-align: top;
      }
      .time {
        width: 170px;
        white-space: nowrap;
      }
      .level {
        width: 100px;
      }
      .source {
        width: 200px;
        white-space: nowrap;
        overflow: hidden;
        text-overflow: ellipsis;
        max-width: 200px;
      }
      .message .clip {
        display: -webkit-box;
        -webkit-line-clamp: 2;
        -webkit-box-orient: vertical;
        overflow: hidden;
        word-break: break-word;
      }
      .detail {
        margin-top: var(--uui-size-space-3);
        cursor: auto;
      }
      pre {
        margin: 0 0 var(--uui-size-space-3);
        padding: var(--uui-size-space-3);
        font-size: 12px;
        white-space: pre-wrap;
        word-break: break-word;
        max-height: 320px;
        overflow: auto;
        background: var(--uui-color-surface);
        border: 1px solid var(--uui-color-border);
        border-radius: var(--uui-border-radius);
      }
      dl {
        display: grid;
        grid-template-columns: max-content 1fr;
        gap: var(--uui-size-space-1) var(--uui-size-space-4);
        margin: 0;
        font-size: 12px;
      }
      dt {
        color: var(--uui-color-text-alt);
      }
      dd {
        margin: 0;
        word-break: break-word;
      }
      .pager {
        justify-content: flex-end;
      }
    `,
  ];
}

customElements.define('uds-logs-panel', LogsPanelElement);
