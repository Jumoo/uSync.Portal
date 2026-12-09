// Lit and the portal helpers come from the portal itself (see app/src/sdk.ts), never bundled here.
import { LitElement, api, confirmAction, css, describeError, html, nothing, notify, panelStyles, svg, type Site } from '@usync/portal';

import { followPipeline, type PipelineStatus } from './pipeline.js';

interface PublisherServer {
  alias: string;
  name: string;
  url: string;
  enabled: boolean;
  pullEnabled: boolean;
}

type Part = 'settings' | 'content' | 'media';
type Scope = Part | 'all';
type Direction = 'push' | 'pull';

// UUI's essential icon set has no up or down arrow; same stroke style as the deploy panel's promote icon.
const pushIcon = svg`<path d="M12 19V5M5 12l7-7 7 7"/>`;
const pullIcon = svg`<path d="M12 5v14M5 12l7 7 7-7"/>`;

const GROUPS: { scope: Scope; name: string; detail: string }[] = [
  { scope: 'settings', name: 'Settings', detail: 'Document types, data types, templates, languages, dictionary' },
  { scope: 'content', name: 'Content', detail: 'Every page' },
  { scope: 'media', name: 'Media', detail: 'Every media item and its files' },
  { scope: 'all', name: 'All', detail: 'Settings, then media, then content' },
];

// "All" is three Publisher runs, in dependency order: content needs its types,
// and media should be there before the content that points at it.
const PARTS: Record<Scope, Part[]> = {
  settings: ['settings'],
  content: ['content'],
  media: ['media'],
  all: ['settings', 'media', 'content'],
};

/** One part of a run (settings, media or content) as the progress box shows it. */
interface Step {
  part: Part;
  state: 'waiting' | 'running' | 'done' | 'failed';
  label: string;
  percentage?: number;
  counts?: { items: number; changes: number; errors: number };
}

/** The run going, or the last one: what the progress box shows. */
interface Activity {
  title: string;
  direction: Direction;
  steps: Step[];
  startedAt: Date;
  finishedAt?: Date;
  failed?: boolean;
}

const STEP_COLORS: Record<Step['state'], string> = { waiting: 'default', running: 'warning', done: 'positive', failed: 'danger' };
const STEP_LABELS: Record<Step['state'], string> = { waiting: 'Waiting', running: 'Running', done: 'Done', failed: 'Failed' };

const scopeLabel = (scope: Scope) => (scope === 'all' ? 'settings, media and content' : scope);

export class PublisherPanelElement extends LitElement {
  static properties = {
    site: { attribute: false },
    allSites: { attribute: false },
    _servers: { state: true },
    _error: { state: true },
    _running: { state: true },
    _activity: { state: true },
    _linking: { state: true },
  };

  declare site: Site;
  declare allSites: Site[];
  declare _servers?: PublisherServer[];
  declare _error?: string;
  /** `${alias}:${scope}:${direction}` of the run going, so its button spins */
  declare _running?: string;
  declare _activity?: Activity;
  declare _linking?: string;

  connectedCallback() {
    super.connectedCallback();
    this.#load();
  }

  async #load() {
    const result = await api<PublisherServer[]>(`sites/${this.site.id}/publisher/servers`);
    if (result.ok) {
      this._servers = (result.body ?? []).filter((s) => s.enabled);
      this._error = undefined;
    } else {
      this._error = describeError(result);
    }
  }

  async #sync(server: PublisherServer, scope: Scope, direction: Direction) {
    const what = scopeLabel(scope);
    const label = direction === 'push'
      ? `Push ${what} from ${this.site.name} to ${server.name}`
      : `Pull ${what} from ${server.name} into ${this.site.name}`;

    const ok = await confirmAction({
      headline: direction === 'push' ? `Push ${what}` : `Pull ${what}`,
      message: `${label}?`,
      confirmLabel: direction === 'push' ? 'Push' : 'Pull',
    });
    if (!ok) return;

    this._running = `${server.alias}:${scope}:${direction}`;
    const parts = PARTS[scope];
    this._activity = {
      title: label,
      direction,
      startedAt: new Date(),
      steps: parts.map((part) => ({ part, state: 'waiting', label: '' })),
    };

    let failed = false;
    for (const [i, part] of parts.entries()) {
      this.#setStep(i, { state: 'running', label: 'Starting…' });
      const result = await this.#run(server, direction, part, (text, status) =>
        this.#setStep(i, { label: text, percentage: status?.progress?.percentage, counts: status?.summary?.counts }),
      );
      this.#setStep(i, { state: result.failed ? 'failed' : 'done', label: result.label, percentage: undefined, counts: result.status?.summary?.counts });
      if (result.failed) {
        failed = true;
        break;
      }
    }

    this._running = undefined;
    this._activity = { ...this._activity!, finishedAt: new Date(), failed };
    notify(label, failed ? 'Failed: see the progress box' : 'Done', failed ? 'danger' : 'positive');
  }

  #setStep(index: number, change: Partial<Step>) {
    const a = this._activity!;
    this._activity = { ...a, steps: a.steps.map((s, i) => (i === index ? { ...s, ...change } : s)) };
  }

  async #run(server: PublisherServer, direction: Direction, scope: Part, onProgress: (label: string, status?: PipelineStatus) => void) {
    const start = await api<{ dashboardStatusPath?: string }>(`sites/${this.site.id}/publisher/sync`, {
      method: 'POST',
      body: { server: server.alias, direction, scope },
    });

    if (!start.ok || !start.body?.dashboardStatusPath) {
      return { failed: true, label: start.ok ? 'No status to follow' : describeError(start), status: undefined };
    }
    return followPipeline(this.site.id, start.body.dashboardStatusPath, onProgress);
  }

  async #link(other: Site) {
    this._linking = other.id;
    const result = await api(`sites/${this.site.id}/publisher/link`, { method: 'POST', body: { targetId: other.id } });
    this._linking = undefined;
    if (result.ok) {
      notify(`${other.name} added as a Publisher server`, this.site.name, 'positive');
      await this.#load();
    } else {
      notify('Could not add the server', describeError(result), 'danger');
    }
  }

  #renderServer(server: PublisherServer) {
    const anyBusy = !!this._running;
    const button = (scope: Scope, direction: Direction, name: string) => {
      const key = `${server.alias}:${scope}:${direction}`;
      const push = direction === 'push';
      return html`<uui-button look=${push ? 'primary' : 'secondary'} color=${push ? 'positive' : 'default'}
        label="${push ? 'Push' : 'Pull'} ${name.toLowerCase()} ${push ? 'to' : 'from'} ${server.name}"
        .state=${this._running === key ? 'waiting' : undefined} ?disabled=${anyBusy}
        @click=${() => this.#sync(server, scope, direction)}>
        <svg class="btn-icon" viewBox="0 0 24 24" aria-hidden="true">${push ? pushIcon : pullIcon}</svg> ${push ? 'Push' : 'Pull'}
      </uui-button>`;
    };

    return html`
      <section class="server">
        <div class="row">
          <uui-icon name="link"></uui-icon>
          <strong>${server.name}</strong>
          <span class="muted">${server.url}</span>
        </div>
        <uui-table aria-label="Sync with ${server.name}">
          ${GROUPS.map(
            (g) => html`<uui-table-row>
              <uui-table-cell class="name">${g.name}</uui-table-cell>
              <uui-table-cell class="muted">${g.detail}</uui-table-cell>
              <uui-table-cell class="actions">
                <div class="buttons">
                  ${button(g.scope, 'push', g.name)}
                  ${server.pullEnabled ? button(g.scope, 'pull', g.name) : nothing}
                </div>
              </uui-table-cell>
            </uui-table-row>`,
          )}
        </uui-table>
      </section>
    `;
  }

  #addMenu() {
    const linked = new Set((this._servers ?? []).map((s) => s.alias));
    const others = this.allSites.filter((s) => s.id !== this.site.id && !linked.has(s.id) && s.features.includes('publisher'));
    if (!others.length) return nothing;

    return html`
      <uui-button slot="header-actions" compact look="secondary" label="Add server" popovertarget="add-server">
        Add server <uui-symbol-expand></uui-symbol-expand>
      </uui-button>
      <uui-popover-container id="add-server" placement="bottom-end">
        <div class="menu">
          ${others.map(
            (o) => html`<uui-menu-item label=${o.name} .loading=${this._linking === o.id}
              @click-label=${() => this.#link(o)}></uui-menu-item>`,
          )}
        </div>
      </uui-popover-container>
    `;
  }

  #body() {
    if (this._error) return html`<p class="error">${this._error}</p>`;
    if (!this._servers) return html`<uui-loader-bar></uui-loader-bar>`;
    if (!this._servers.length) return html`<p class="empty">No Publisher servers set up on this site. Add one from the menu above.</p>`;
    return this._servers.map((s) => this.#renderServer(s));
  }

  #renderActivity(a: Activity) {
    const running = !a.finishedAt;
    const state = running ? 'running' : a.failed ? 'failed' : 'done';
    const took = a.finishedAt ? Math.round((a.finishedAt.getTime() - a.startedAt.getTime()) / 1000) : undefined;
    return html`<uui-box headline=${a.title} class="activity">
      <div slot="header-actions" class="activity-actions">
        <uui-tag look="primary" color=${STEP_COLORS[state]}>${running ? 'Running' : a.failed ? 'Failed' : 'Finished'}</uui-tag>
        ${running ? nothing : html`<uui-button compact look="secondary" label="Close" @click=${() => (this._activity = undefined)}>
            <uui-icon name="remove"></uui-icon>
          </uui-button>`}
      </div>
      <ol class="steps">
        ${a.steps.map(
          (step) => html`<li class=${step.state}>
            <div class="step-head">
              <strong>${step.part[0].toUpperCase() + step.part.slice(1)}</strong>
              <uui-tag look="secondary" color=${STEP_COLORS[step.state]}>${STEP_LABELS[step.state]}</uui-tag>
            </div>
            ${step.state === 'running'
              ? step.percentage !== undefined
                ? html`<uui-progress-bar progress=${step.percentage}></uui-progress-bar>`
                : html`<uui-loader-bar></uui-loader-bar>`
              : nothing}
            ${step.counts && step.state !== 'running'
              ? html`<div class="counts">
                  <span><strong>${step.counts.items}</strong> items</span>
                  <span><strong>${step.counts.changes}</strong> changes</span>
                  <span class=${step.counts.errors ? 'error' : ''}><strong>${step.counts.errors}</strong> errors</span>
                </div>`
              : nothing}
            ${step.label && step.state !== 'waiting' ? html`<div class="muted step-label">${step.label}</div>` : nothing}
          </li>`,
        )}
      </ol>
      <p class="muted when">
        Started ${a.startedAt.toLocaleTimeString()}${took !== undefined ? html` · took ${took < 60 ? `${took}s` : `${Math.floor(took / 60)}m ${took % 60}s`}` : nothing}
      </p>
    </uui-box>`;
  }

  render() {
    return html`<uui-box headline="Publisher">
        ${this.#addMenu()}
        ${this.#body()}
      </uui-box>
      ${this._activity ? this.#renderActivity(this._activity) : nothing}`;
  }

  static styles = [
    panelStyles,
    css`
      :host {
        display: flex;
        flex-direction: column;
        gap: var(--uui-size-layout-1);
      }
      .activity-actions {
        display: flex;
        align-items: center;
        gap: var(--uui-size-space-3);
      }
      .steps {
        list-style: none;
        margin: 0;
        padding: 0;
        display: flex;
        flex-direction: column;
      }
      .steps li {
        display: flex;
        flex-direction: column;
        gap: var(--uui-size-space-2);
        padding: var(--uui-size-space-4) 0 var(--uui-size-space-4) var(--uui-size-space-4);
        border-left: 3px solid var(--uui-color-border-emphasis);
        border-top: 1px solid var(--uui-color-border);
      }
      .steps li:first-child {
        border-top: none;
      }
      .steps li.running {
        border-left-color: var(--uui-color-warning);
      }
      .steps li.done {
        border-left-color: var(--uui-color-positive);
      }
      .steps li.failed {
        border-left-color: var(--uui-color-danger);
      }
      .steps li.waiting {
        opacity: 0.6;
      }
      .step-head {
        display: flex;
        align-items: center;
        gap: var(--uui-size-space-3);
      }
      .counts {
        display: flex;
        flex-wrap: wrap;
        gap: var(--uui-size-space-5);
        font-size: 13px;
      }
      .step-label {
        font-size: 12px;
      }
      .steps uui-loader-bar,
      .steps uui-progress-bar {
        margin: 0;
        max-width: 480px;
      }
      .when {
        font-size: 12px;
        margin: var(--uui-size-space-3) 0 0;
      }
      .server + .server {
        margin-top: var(--uui-size-layout-1);
      }
      .name {
        width: 120px;
        font-weight: 700;
      }
      .actions {
        width: 1%;
        white-space: nowrap;
      }
      .buttons {
        display: flex;
        justify-content: flex-end;
        gap: var(--uui-size-space-3);
      }
      .buttons uui-button {
        min-width: 100px;
      }
      .btn-icon {
        width: 1em;
        height: 1em;
        fill: none;
        stroke: currentColor;
        stroke-width: 2.5;
        stroke-linecap: round;
        stroke-linejoin: round;
        vertical-align: -0.125em;
      }
      .menu {
        min-width: 220px;
        padding: var(--uui-size-space-2) 0;
        background: var(--uui-color-surface);
        border-radius: var(--uui-border-radius);
        box-shadow: var(--uui-shadow-depth-3);
      }
    `,
  ];
}

customElements.define('uds-publisher-panel', PublisherPanelElement);
