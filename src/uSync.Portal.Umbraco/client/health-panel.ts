// Lit and the portal helpers come from the portal itself (see app/src/sdk.ts), never bundled here.
import { api, css, describeError, html, LitElement, nothing, panelStyles, safeHref, type Site } from '@usync/portal';

type ResultType = 'Success' | 'Warning' | 'Error' | 'Info';

interface CheckResult {
  message: string;
  resultType: ResultType;
  readMoreLink?: string | null;
}

interface CheckInfo {
  id: string;
  name: string;
  description?: string | null;
}

interface GroupRun {
  checks: { id: string; results?: CheckResult[] | null }[];
}

/** A group's last run: results by check id, or why it failed. */
type RunResult = Record<string, CheckResult[]> | string;

const ICONS: Record<ResultType, string> = { Success: 'check', Warning: 'alert', Error: 'wrong', Info: 'info' };
const TAG_COLORS: Record<ResultType, string> = { Success: 'positive', Warning: 'warning', Error: 'danger', Info: 'default' };
const ORDER: ResultType[] = ['Error', 'Warning', 'Success', 'Info'];

/**
 * Like the backoffice's Health Check dashboard: the groups side by side, each with a summary of
 * its last run; pick one to see its checks below, run them and read the results.
 */
export class HealthPanelElement extends LitElement {
  static properties = {
    site: { attribute: false },
    _groups: { state: true },
    _error: { state: true },
    _selected: { state: true },
    _checks: { state: true },
    _results: { state: true },
    _running: { state: true },
    _runningAll: { state: true },
  };

  declare site: Site;
  declare _groups?: string[];
  declare _error?: string;
  declare _selected?: string;
  declare _checks: Record<string, CheckInfo[] | string>;
  declare _results: Record<string, RunResult>;
  declare _running: Set<string>;
  declare _runningAll: boolean;

  constructor() {
    super();
    this._checks = {};
    this._results = {};
    this._running = new Set();
    this._runningAll = false;
  }

  connectedCallback() {
    super.connectedCallback();
    this.#load();
  }

  async #load() {
    const result = await api<{ items: { name: string }[] }>(`sites/${this.site.id}/health`);
    if (result.ok) this._groups = result.body.items.map((g) => g.name);
    else this._error = describeError(result);
  }

  async #loadChecks(group: string) {
    if (this._checks[group]) return;
    const result = await api<{ checks: CheckInfo[] }>(`sites/${this.site.id}/health/${encodeURIComponent(group)}`);
    this._checks = { ...this._checks, [group]: result.ok ? result.body.checks : describeError(result) };
  }

  #select(group: string) {
    this._selected = this._selected === group ? undefined : group;
    if (this._selected) this.#loadChecks(group);
  }

  async #run(group: string) {
    this._running = new Set(this._running).add(group);
    const result = await api<GroupRun>(`sites/${this.site.id}/health/${encodeURIComponent(group)}/check`, { method: 'POST' });
    const running = new Set(this._running);
    running.delete(group);
    this._running = running;
    this._results = {
      ...this._results,
      [group]: result.ok ? Object.fromEntries(result.body.checks.map((c) => [c.id, c.results ?? []])) : describeError(result),
    };
  }

  /** One group at a time, in order, so the site isn't hit with every check at once. */
  async #runAll() {
    this._runningAll = true;
    try {
      for (const group of this._groups ?? []) await this.#run(group);
    } finally {
      this._runningAll = false;
    }
  }

  #counts(run: RunResult) {
    const counts: Partial<Record<ResultType, number>> = {};
    if (typeof run !== 'string') {
      for (const r of Object.values(run).flat()) counts[r.resultType] = (counts[r.resultType] ?? 0) + 1;
    }
    return counts;
  }

  #renderSummary(group: string) {
    if (this._running.has(group)) return html`<span class="summary muted"><uui-loader-circle></uui-loader-circle> Checking…</span>`;
    const run = this._results[group];
    if (run === undefined) return html`<span class="summary muted">Not checked yet</span>`;
    if (typeof run === 'string') return html`<span class="summary error">Couldn't run</span>`;
    const counts = this.#counts(run);
    return html`<span class="summary">
      ${ORDER.filter((t) => counts[t]).map(
        (t) => html`<uui-tag look="primary" color=${TAG_COLORS[t]} title="${counts[t]} ${t.toLowerCase()}">
          <uui-icon name=${ICONS[t]}></uui-icon> ${counts[t]}
        </uui-tag>`,
      )}
    </span>`;
  }

  /** The worst result in the group's last run, for the card's edge. */
  #worst(group: string): ResultType | undefined {
    const run = this._results[group];
    if (run === undefined) return undefined;
    if (typeof run === 'string') return 'Error';
    const counts = this.#counts(run);
    return ORDER.find((t) => counts[t]);
  }

  #renderGroups() {
    if (this._error) return html`<p class="error">${this._error}</p>`;
    if (!this._groups) return html`<uui-loader-bar></uui-loader-bar>`;
    if (!this._groups.length) return html`<p class="empty">This site has no health checks.</p>`;

    return html`<div class="groups">
      ${this._groups.map(
        (group) => html`<button type="button" class="group ${this.#worst(group) ?? ''}" aria-pressed=${this._selected === group}
          @click=${() => this.#select(group)}>
          <span class="group-name">${group}</span>
          ${this.#renderSummary(group)}
        </button>`,
      )}
    </div>`;
  }

  #renderResults(results: CheckResult[] | undefined) {
    if (!results) return nothing;
    if (!results.length) return html`<p class="muted small">No results.</p>`;
    return html`<ul class="results">
      ${results.map(
        (r) => html`<li class=${r.resultType}>
          <uui-icon name=${ICONS[r.resultType] ?? 'info'}></uui-icon>
          <span>${stripTags(r.message)}
            ${safeHref(r.readMoreLink) ? html`<a href=${safeHref(r.readMoreLink)} target="_blank" rel="noopener">Read more</a>` : nothing}</span>
        </li>`,
      )}
    </ul>`;
  }

  #renderDetail(group: string) {
    const checks = this._checks[group];
    const run = this._results[group];
    const running = this._running.has(group);

    let body;
    if (checks === undefined) body = html`<uui-loader-bar></uui-loader-bar>`;
    else if (typeof checks === 'string') body = html`<p class="error">${checks}</p>`;
    else if (!checks.length) body = html`<p class="empty">No checks in this group.</p>`;
    else
      body = html`<div class="checks">
        ${checks.map(
          (c) => html`<div class="check">
            <div class="check-head">
              <strong>${c.name}</strong>
              ${c.description ? html`<span class="muted">${c.description}</span>` : nothing}
            </div>
            ${typeof run === 'object' ? this.#renderResults(run[c.id]) : nothing}
          </div>`,
        )}
      </div>`;

    return html`<uui-box headline=${group} class="detail">
      <uui-button slot="header-actions" look="primary" color="positive" label="Perform checks"
        .state=${running ? 'waiting' : undefined} ?disabled=${running || this._runningAll} @click=${() => this.#run(group)}>
        <uui-icon name="play"></uui-icon> Perform checks
      </uui-button>
      ${typeof run === 'string' ? html`<p class="error">${run}</p>` : nothing}
      ${body}
    </uui-box>`;
  }

  render() {
    return html`
      <uui-box headline="Health checks">
        <uui-button slot="header-actions" look="secondary" label="Run all checks"
          .state=${this._runningAll ? 'waiting' : undefined} ?disabled=${!this._groups?.length || this._runningAll || this._running.size > 0}
          @click=${() => this.#runAll()}>
          <uui-icon name="sync"></uui-icon> Run all
        </uui-button>
        ${this.#renderGroups()}
      </uui-box>
      ${this._selected ? this.#renderDetail(this._selected) : nothing}
    `;
  }

  static styles = [
    panelStyles,
    css`
      :host {
        display: flex;
        flex-direction: column;
        gap: var(--uui-size-layout-1);
      }
      .groups {
        display: grid;
        grid-template-columns: repeat(auto-fill, minmax(200px, 1fr));
        gap: var(--uui-size-space-4);
      }
      .group {
        display: flex;
        flex-direction: column;
        align-items: flex-start;
        justify-content: space-between;
        gap: var(--uui-size-space-3);
        min-height: 84px;
        padding: var(--uui-size-space-4) var(--uui-size-space-5);
        font: inherit;
        color: inherit;
        text-align: left;
        cursor: pointer;
        background: var(--uui-color-surface-alt);
        border: 1px solid var(--uui-color-border);
        border-left: 4px solid var(--uui-color-border-emphasis);
        border-radius: var(--uui-border-radius);
        transition: border-color 120ms, box-shadow 120ms;
      }
      .group:hover {
        border-color: var(--uui-color-interactive-emphasis);
      }
      .group:focus-visible {
        outline: 2px solid var(--uui-color-focus);
        outline-offset: 2px;
      }
      .group[aria-pressed='true'] {
        border-color: var(--uui-color-interactive-emphasis);
        box-shadow: 0 0 0 1px var(--uui-color-interactive-emphasis);
      }
      .group.Success {
        border-left-color: var(--uui-color-positive);
      }
      .group.Warning {
        border-left-color: var(--uui-color-warning);
      }
      .group.Error {
        border-left-color: var(--uui-color-danger);
      }
      .group[aria-pressed='true'].Success,
      .group[aria-pressed='true'].Warning,
      .group[aria-pressed='true'].Error {
        border-top-color: var(--uui-color-interactive-emphasis);
        border-right-color: var(--uui-color-interactive-emphasis);
        border-bottom-color: var(--uui-color-interactive-emphasis);
      }
      .group-name {
        font-weight: 700;
      }
      .summary {
        display: inline-flex;
        align-items: center;
        flex-wrap: wrap;
        gap: var(--uui-size-space-3);
        font-size: 12px;
      }
      .summary uui-loader-circle {
        font-size: 1.2em;
      }
      .summary uui-tag uui-icon {
        color: inherit;
      }
      .checks {
        display: flex;
        flex-direction: column;
      }
      .check {
        padding: var(--uui-size-space-4) 0;
        border-top: 1px solid var(--uui-color-border);
      }
      .check:first-child {
        border-top: none;
        padding-top: 0;
      }
      .check-head {
        display: flex;
        flex-direction: column;
        gap: 2px;
      }
      .check-head .muted {
        font-size: 12px;
      }
      .small {
        font-size: 12px;
        margin: var(--uui-size-space-2) 0 0;
      }
      .results {
        list-style: none;
        margin: var(--uui-size-space-3) 0 0;
        padding: 0;
        display: flex;
        flex-direction: column;
        gap: var(--uui-size-space-2);
        font-size: 13px;
      }
      .results li {
        display: flex;
        gap: var(--uui-size-space-3);
        align-items: flex-start;
        padding: var(--uui-size-space-3) var(--uui-size-space-4);
        border-radius: var(--uui-border-radius);
        background: var(--uui-color-surface-alt);
        border-left: 3px solid var(--uui-color-border-emphasis);
      }
      .results li uui-icon {
        flex: none;
        margin-top: 2px;
      }
      .results li a {
        margin-left: var(--uui-size-space-2);
      }
      .results li.Success {
        border-left-color: var(--uui-color-positive);
      }
      .results li.Warning {
        border-left-color: var(--uui-color-warning);
      }
      .results li.Error {
        border-left-color: var(--uui-color-danger);
      }
      .Success uui-icon {
        color: var(--uui-color-positive-standalone);
      }
      .Warning uui-icon {
        color: var(--uui-color-warning-standalone);
      }
      .Error uui-icon {
        color: var(--uui-color-danger-standalone);
      }
      .Info uui-icon {
        color: var(--uui-color-interactive);
      }
    `,
  ];
}

function stripTags(value: string) {
  return new DOMParser().parseFromString(value ?? '', 'text/html').body.textContent ?? '';
}

customElements.define('uds-health-panel', HealthPanelElement);
