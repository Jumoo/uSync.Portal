// Lit and the portal helpers come from the portal itself (see app/src/sdk.ts), never bundled here.
import { LitElement, api, confirmAction, css, describeError, html, nothing, notify, panelStyles, sleep, type Site } from '@usync/portal';

/** uSync's own shapes, as its management API sends them. */
interface SyncActionButton {
  key: string;
  label: string;
  look: string;
  color: string;
  force: boolean;
  clean: boolean;
  file: boolean;
  children: SyncActionButton[];
}

interface SyncActionGroup {
  key: string;
  icon: string;
  groupName: string;
  buttons: SyncActionButton[];
  lastSync?: string | null;
}

interface HandlerSummary {
  icon: string;
  name: string;
  status: 'Pending' | 'Processing' | 'Complete' | 'Error';
  changes: number;
  inError?: boolean;
}

interface SyncChange {
  success: boolean;
  name: string;
  path: string;
  oldValue: string;
  newValue: string;
  change: string;
}

interface SyncActionView {
  key: string;
  name: string;
  handler: string;
  itemType: string;
  change: string;
  success: boolean;
  details: SyncChange[];
  message?: string | null;
}

interface PerformResponse {
  requestId: string;
  status?: HandlerSummary[] | null;
  actions?: SyncActionView[] | null;
  complete: boolean;
  inBackground?: boolean;
  operationId?: string | null;
  message?: string | null;
}

interface StatusResponse {
  operationId: string;
  action?: string | null;
  operationStatus: string;
  complete: boolean;
  status?: HandlerSummary[] | null;
  actions?: SyncActionView[] | null;
  message?: string | null;
}

interface RunningResponse {
  operationId?: string | null;
  action?: string | null;
}

interface SyncSet {
  name: string;
}

interface Run {
  action: string;
  group: string;
  label: string;
}

/** Changes that mean something went wrong. */
const FAILED = new Set(['Fail', 'ImportFail', 'Mismatch', 'ParentMissing']);
/** Changes that aren't worth listing unless asked. */
const QUIET = new Set(['NoChange', 'Hidden', 'Removed']);

const actionLabel = (b: SyncActionButton) =>
  b.force ? `${b.key} (force)` : b.clean ? `${b.key} (clean)` : b.key;

const verb = (action: string) => (action === 'Report' ? 'Reported' : action === 'Import' ? 'Imported' : 'Exported');

const changeColor = (change: string) =>
  FAILED.has(change) ? 'danger' : QUIET.has(change) ? 'default' : change === 'Delete' ? 'warning' : 'positive';

const formatDate = (value?: string | null) => {
  if (!value) return 'never';
  const d = new Date(value);
  return Number.isNaN(d.getTime()) || d.getFullYear() < 2000 ? 'never' : d.toLocaleString();
};

export class USyncPanelElement extends LitElement {
  static properties = {
    site: { attribute: false },
    _sets: { state: true },
    _set: { state: true },
    _groups: { state: true },
    _error: { state: true },
    _run: { state: true },
    _summaries: { state: true },
    _actions: { state: true },
    _result: { state: true },
    _showAll: { state: true },
    _open: { state: true },
  };

  declare site: Site;
  declare _sets: string[];
  declare _set: string;
  declare _groups?: SyncActionGroup[];
  declare _error?: string;
  /** the run going on the site, started here or found running */
  declare _run?: Run;
  declare _summaries: HandlerSummary[];
  declare _actions?: SyncActionView[];
  /** the last run's outcome line, and whether it failed */
  declare _result?: { label: string; failed: boolean };
  declare _showAll: boolean;
  /** key of the result row showing its details */
  declare _open?: string;

  #disconnected = false;

  constructor() {
    super();
    this._sets = [];
    this._set = 'Default';
    this._summaries = [];
    this._showAll = false;
  }

  connectedCallback() {
    super.connectedCallback();
    this.#disconnected = false;
    this.#loadSets();
    this.#load();
    this.#reattach();
  }

  disconnectedCallback() {
    super.disconnectedCallback();
    // stop following a run; it carries on on the site, and the view picks it up again when reopened.
    this.#disconnected = true;
  }

  async #loadSets() {
    const result = await api<SyncSet[]>(`sites/${this.site.id}/usync/sets`);
    if (result.ok && Array.isArray(result.body)) this._sets = result.body.map((s) => s.name);
  }

  async #load() {
    const result = await api<SyncActionGroup[]>(`sites/${this.site.id}/usync/actions?set=${encodeURIComponent(this._set)}`);
    if (result.ok) {
      this._groups = result.body ?? [];
      this._error = undefined;
    } else {
      this._error = describeError(result);
    }
  }

  /** A background run already going on the site (from here, the backoffice or a reload): follow it. */
  async #reattach() {
    const running = await api<RunningResponse>(`sites/${this.site.id}/usync/running`);
    const operationId = running.ok ? running.body?.operationId : undefined;
    if (!operationId || this._run) return;

    const action = running.body?.action ?? 'Sync';
    this.#begin({ action, group: '', label: `${action} (already running)` });
    await this.#finish(await this.#follow(operationId));
  }

  async #perform(group: SyncActionGroup, button: SyncActionButton) {
    const action = button.key;
    const label = `${actionLabel(button)} ${group.groupName}`;

    if (action !== 'Report') {
      const ok = await confirmAction({
        headline: label,
        message: action === 'Import'
          ? `Import ${group.groupName.toLowerCase()} from the uSync folder into ${this.site.name}?${button.force ? ' Force imports every item, changed or not.' : ''}`
          : `Export ${group.groupName.toLowerCase()} from ${this.site.name} to its uSync folder?${button.clean ? ' Clean empties the folder first.' : ''}`,
        confirmLabel: actionLabel(button),
        color: action === 'Import' ? 'positive' : 'default',
      });
      if (!ok) return;
    }

    this.#begin({ action, group: group.key, label });

    const body = { action, group: group.key, set: this._set, force: button.force, clean: button.clean };
    let requestId = '';
    let outcome: { failed: boolean; message?: string | null } = { failed: true, message: 'Gave up' };

    // uSync's default mode: one request per handler, until it says it's complete.
    for (let step = 0; step <= 100; step++) {
      const result = await api<PerformResponse>(`sites/${this.site.id}/usync/perform`, {
        method: 'POST',
        body: { ...body, requestId, stepNumber: step },
      });
      if (!result.ok) {
        outcome = { failed: true, message: describeError(result) };
        break;
      }

      const r = result.body;
      // background mode: the site runs every step itself, so follow its operation instead.
      if (r.inBackground && r.operationId) {
        outcome = await this.#follow(r.operationId);
        break;
      }

      this.#show(r.status, r.actions);
      requestId = r.requestId;
      if (r.complete) {
        // a run that couldn't start (or failed) is complete with a message and no work done.
        outcome = { failed: !!r.message && !r.status?.length, message: r.message };
        break;
      }
    }

    await this.#finish(outcome);
  }

  /** Polls a background run until it's done. */
  async #follow(operationId: string) {
    for (let i = 0; i < 1800 && !this.#disconnected; i++) {
      await sleep(1000);
      const s = await api<StatusResponse>(`sites/${this.site.id}/usync/status?operationId=${encodeURIComponent(operationId)}`);
      if (!s.ok) return { failed: true, message: describeError(s) };

      this.#show(s.body.status, s.body.actions);
      if (s.body.complete) {
        return { failed: s.body.operationStatus !== 'Success', message: s.body.message };
      }
    }
    return { failed: !this.#disconnected, message: this.#disconnected ? undefined : 'Gave up waiting' };
  }

  #begin(run: Run) {
    this._run = run;
    this._summaries = [];
    this._actions = undefined;
    this._result = undefined;
    this._open = undefined;
  }

  #show(status?: HandlerSummary[] | null, actions?: SyncActionView[] | null) {
    if (status?.length) this._summaries = status;
    if (actions) this._actions = actions;
  }

  async #finish(outcome: { failed: boolean; message?: string | null }) {
    const run = this._run;
    if (!run || this.#disconnected) return;

    const actions = this._actions ?? [];
    const changes = actions.filter((a) => !QUIET.has(a.change)).length;
    const errors = actions.filter((a) => !a.success || FAILED.has(a.change)).length;
    const failed = outcome.failed || errors > 0;

    const counts = `${actions.length} items, ${changes} ${run.action === 'Report' ? 'to change' : 'changes'}, ${errors} errors`;
    const label = [outcome.failed ? 'Failed' : `${verb(run.action)}`, counts, outcome.message].filter(Boolean).join(' · ');

    this._result = { label, failed };
    this._run = undefined;
    notify(`${run.label} on ${this.site.name}`, label, failed ? 'danger' : 'positive');

    // last sync dates move after an import or export.
    if (run.action !== 'Report') await this.#load();
  }

  #changeSet(e: Event) {
    this._set = (e.target as HTMLSelectElement).value;
    this._groups = undefined;
    this.#load();
  }

  #renderButton(group: SyncActionGroup, button: SyncActionButton) {
    const busy = !!this._run;
    const running = this._run?.group === group.key && this._run.action === button.key;
    // zip download and upload are the backoffice's, for admins only.
    const extras = button.children.filter((c) => !c.file);
    const id = `more-${group.key}-${button.key}`;

    const main = html`<uui-button compact look=${button.look || 'primary'} color=${button.color || 'default'}
      label="${button.key} ${group.groupName}" ?disabled=${busy} .state=${running ? 'waiting' : undefined}
      @click=${() => this.#perform(group, button)}>${button.key}</uui-button>`;

    if (!extras.length) return main;

    return html`<uui-button-group>
      ${main}
      <uui-button compact look=${button.look || 'primary'} color=${button.color || 'default'}
        label="More ${button.key.toLowerCase()} options" popovertarget=${id} ?disabled=${busy}>
        <uui-symbol-expand></uui-symbol-expand>
      </uui-button>
    </uui-button-group>
    <uui-popover-container id=${id} placement="bottom-end">
      <div class="menu">
        ${extras.map((x) => html`<uui-menu-item label=${actionLabel(x)}
          @click-label=${() => this.#perform(group, x)}></uui-menu-item>`)}
      </div>
    </uui-popover-container>`;
  }

  #renderGroups() {
    if (this._error) return html`<p class="error">${this._error}</p>`;
    if (!this._groups) return html`<uui-loader-bar></uui-loader-bar>`;
    if (!this._groups.length) return html`<p class="empty">uSync has no handler groups for this set.</p>`;

    // one column per action (Report, Import, Export…), so each sits in the same place on every row.
    const keys = [...new Set(this._groups.flatMap((g) => g.buttons.map((b) => b.key)))];

    return html`<uui-table aria-label="uSync handler groups">
      <uui-table-head>
        <uui-table-head-cell>Group</uui-table-head-cell>
        <uui-table-head-cell>Last sync</uui-table-head-cell>
        ${keys.map((k) => html`<uui-table-head-cell class="action"><span class="visually-hidden">${k}</span></uui-table-head-cell>`)}
      </uui-table-head>
      ${this._groups.map((g) => html`<uui-table-row>
        <uui-table-cell class="name">${g.groupName}</uui-table-cell>
        <uui-table-cell class="muted">${formatDate(g.lastSync)}</uui-table-cell>
        ${keys.map((k) => {
          const b = g.buttons.find((x) => x.key === k);
          return html`<uui-table-cell class="action">${b ? this.#renderButton(g, b) : nothing}</uui-table-cell>`;
        })}
      </uui-table-row>`)}
    </uui-table>`;
  }

  #renderSets() {
    if (this._sets.length < 2) return nothing;
    return html`<uui-select slot="header-actions" label="Handler set" .value=${this._set}
      .options=${this._sets.map((s) => ({ name: s, value: s, selected: s === this._set }))}
      ?disabled=${!!this._run} @change=${this.#changeSet}></uui-select>`;
  }

  #renderProgress() {
    if (!this._summaries.length && !this._run) return nothing;
    return html`<div class="handlers">
      ${this._summaries.map((h) => html`<uui-tag look=${h.status === 'Processing' ? 'primary' : 'secondary'}
        color=${h.status === 'Error' || h.inError ? 'danger' : h.status === 'Complete' && h.changes ? 'positive' : 'default'}
        title=${h.status}>${h.name}${h.changes ? html` <b>${h.changes}</b>` : nothing}</uui-tag>`)}
    </div>
    ${this._run ? html`<uui-loader-bar></uui-loader-bar>` : nothing}`;
  }

  #renderDetails(a: SyncActionView) {
    if (!a.details.length) return html`<div class="details ${a.message ? '' : 'muted'}">${a.message || 'No details.'}</div>`;
    return html`<div class="details">
      ${a.message ? html`<p>${a.message}</p>` : nothing}
      <uui-table aria-label="Changes to ${a.name}">
        <uui-table-head>
          <uui-table-head-cell>Property</uui-table-head-cell>
          <uui-table-head-cell>Change</uui-table-head-cell>
          <uui-table-head-cell>Old</uui-table-head-cell>
          <uui-table-head-cell>New</uui-table-head-cell>
        </uui-table-head>
        ${a.details.map((d) => html`<uui-table-row>
          <uui-table-cell>${d.path || d.name}</uui-table-cell>
          <uui-table-cell>${d.change}</uui-table-cell>
          <uui-table-cell class="value">${d.oldValue}</uui-table-cell>
          <uui-table-cell class="value">${d.newValue}</uui-table-cell>
        </uui-table-row>`)}
      </uui-table>
    </div>`;
  }

  #renderResults() {
    if (!this._actions && !this._result) return nothing;

    const all = this._actions ?? [];
    const shown = this._showAll ? all : all.filter((a) => !QUIET.has(a.change) || !a.success);

    return html`<uui-box headline=${this._run ? `${this._run.label}…` : 'Results'}>
      <uui-toggle slot="header-actions" label="Show unchanged" .checked=${this._showAll}
        @change=${(e: Event) => (this._showAll = (e.target as HTMLInputElement).checked)}></uui-toggle>
      ${this._result ? html`<p class=${this._result.failed ? 'error' : 'muted'}>${this._result.label}</p>` : nothing}
      ${shown.length
        ? html`<uui-table aria-label="uSync results">
            <uui-table-head>
              <uui-table-head-cell>Item</uui-table-head-cell>
              <uui-table-head-cell>Type</uui-table-head-cell>
              <uui-table-head-cell>Change</uui-table-head-cell>
              <uui-table-head-cell></uui-table-head-cell>
            </uui-table-head>
            ${shown.map((a) => {
              const id = `${a.handler}:${a.key}:${a.name}`;
              const open = this._open === id;
              return html`<uui-table-row>
                  <uui-table-cell>${a.name}${a.message && !open ? html`<div class="muted small">${a.message}</div>` : nothing}</uui-table-cell>
                  <uui-table-cell class="muted">${a.itemType}</uui-table-cell>
                  <uui-table-cell><uui-tag look="secondary" color=${a.success ? changeColor(a.change) : 'danger'}>${a.change}</uui-tag></uui-table-cell>
                  <uui-table-cell class="actions">${a.details.length || a.message
                    ? html`<uui-button compact look="placeholder" label=${open ? 'Hide details' : 'Details'}
                        @click=${() => (this._open = open ? undefined : id)}>${open ? 'Hide' : 'Details'}</uui-button>`
                    : nothing}</uui-table-cell>
                </uui-table-row>
                ${open ? html`<uui-table-row><uui-table-cell colspan="4">${this.#renderDetails(a)}</uui-table-cell></uui-table-row>` : nothing}`;
            })}
          </uui-table>`
        : html`<p class="empty">${all.length ? `Nothing changed in ${all.length} items.` : 'No items.'}</p>`}
    </uui-box>`;
  }

  render() {
    return html`<uui-box headline="uSync">
        ${this.#renderSets()}
        ${this.#renderGroups()}
        ${this.#renderProgress()}
      </uui-box>
      ${this.#renderResults()}`;
  }

  static styles = [
    panelStyles,
    css`
      :host {
        display: flex;
        flex-direction: column;
        gap: var(--uui-size-layout-1);
      }
      .name {
        font-weight: 700;
      }
      .actions {
        width: 1%;
        white-space: nowrap;
        text-align: right;
      }
      .actions > * + * {
        margin-left: var(--uui-size-space-2);
      }
      /* each action column is as wide as its widest button, and every button fills it */
      .action {
        width: 1%;
        white-space: nowrap;
        padding-left: var(--uui-size-space-1);
        padding-right: var(--uui-size-space-1);
      }
      .action > uui-button,
      .action > uui-button-group {
        width: 100%;
      }
      .action > uui-button-group > uui-button:first-child {
        flex: 1;
      }
      .visually-hidden {
        position: absolute;
        width: 1px;
        height: 1px;
        overflow: hidden;
        clip: rect(0 0 0 0);
        white-space: nowrap;
      }
      .menu {
        min-width: 180px;
        padding: var(--uui-size-space-2) 0;
        background: var(--uui-color-surface);
        border-radius: var(--uui-border-radius);
        box-shadow: var(--uui-shadow-depth-3);
      }
      .handlers {
        display: flex;
        flex-wrap: wrap;
        gap: var(--uui-size-space-2);
        margin-top: var(--uui-size-space-4);
      }
      .small {
        font-size: 12px;
      }
      .details {
        padding: var(--uui-size-space-3) 0;
      }
      .value {
        max-width: 320px;
        overflow-wrap: anywhere;
        font-family: monospace;
        font-size: 12px;
      }
      uui-toggle {
        font-size: 13px;
      }
    `,
  ];
}

customElements.define('uds-usync-panel', USyncPanelElement);
