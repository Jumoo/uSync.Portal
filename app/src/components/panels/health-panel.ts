import { LitElement, css, html, nothing } from 'lit';

import { api, describeError, safeHref, type Site } from '../../api.js';
import { panelStyles } from '../shared-styles.js';

interface CheckResult {
  message: string;
  resultType: 'Success' | 'Warning' | 'Error' | 'Info';
  readMoreLink?: string | null;
}

interface GroupResult {
  checks: { id: string; results: CheckResult[] }[];
}

const ICONS: Record<string, string> = { Success: 'check', Warning: 'alert', Error: 'wrong', Info: 'info' };

export class HealthPanelElement extends LitElement {
  static properties = {
    site: { attribute: false },
    _groups: { state: true },
    _error: { state: true },
    _results: { state: true },
    _running: { state: true },
    _runningAll: { state: true },
  };

  declare site: Site;
  declare _groups?: string[];
  declare _error?: string;
  declare _results: Record<string, CheckResult[] | string>;
  declare _running?: string;
  declare _runningAll: boolean;

  constructor() {
    super();
    this._results = {};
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

  async #run(group: string) {
    this._running = group;
    const result = await api<GroupResult>(`sites/${this.site.id}/health/${encodeURIComponent(group)}/check`, { method: 'POST' });
    this._running = undefined;
    this._results = {
      ...this._results,
      [group]: result.ok ? result.body.checks.flatMap((c) => c.results) : describeError(result),
    };
  }

  /** one group at a time, in order, so the site isn't hit with every check at once */
  async #runAll() {
    this._runningAll = true;
    try {
      for (const group of this._groups ?? []) await this.#run(group);
    } finally {
      this._runningAll = false;
    }
  }

  #renderResults(results: CheckResult[] | string | undefined) {
    if (results === undefined) return nothing;
    if (typeof results === 'string') return html`<p class="error">${results}</p>`;
    return html`<ul>
      ${results.map(
        (r) => html`<li class=${r.resultType}>
          <uui-icon name=${ICONS[r.resultType] ?? 'info'}></uui-icon>
          <span>${stripTags(r.message)}</span>
          ${safeHref(r.readMoreLink) ? html`<a href=${safeHref(r.readMoreLink)} target="_blank" rel="noopener">more</a>` : nothing}
        </li>`,
      )}
    </ul>`;
  }

  #groups() {
    if (this._error) return html`<p class="error">${this._error}</p>`;
    if (!this._groups) return html`<uui-loader-bar></uui-loader-bar>`;

    return this._groups.map(
      (group) => html`
        <div class="group">
          <div class="row">
            <strong>${group}</strong>
            <uui-button compact look="secondary" label="Run ${group} checks" .state=${this._running === group ? 'waiting' : undefined}
              ?disabled=${!!this._running} @click=${() => this.#run(group)}>Run</uui-button>
          </div>
          ${this.#renderResults(this._results[group])}
        </div>
      `,
    );
  }

  render() {
    return html`<uui-box headline="Checks">
      <uui-button slot="header-actions" compact look="primary" label="Run all checks"
        .state=${this._runningAll ? 'waiting' : undefined} ?disabled=${!this._groups?.length || !!this._running}
        @click=${() => this.#runAll()}>Run all</uui-button>
      ${this.#groups()}
    </uui-box>`;
  }

  static styles = [
    panelStyles,
    css`
      :host {
        display: block;
      }
      .group {
        border-bottom: 1px solid var(--uui-color-divider);
      }
      .group:last-child {
        border-bottom: none;
      }
      ul {
        list-style: none;
        margin: 0 0 var(--uui-size-space-3);
        padding: 0;
        font-size: 13px;
      }
      li {
        display: flex;
        gap: var(--uui-size-space-2);
        align-items: baseline;
        margin: var(--uui-size-space-1) 0;
      }
      li uui-icon {
        flex: none;
        position: relative;
        top: 2px;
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
    `,
  ];
}

function stripTags(value: string) {
  return new DOMParser().parseFromString(value ?? '', 'text/html').body.textContent ?? '';
}

customElements.define('uds-health-panel', HealthPanelElement);
