import { LitElement, css, html, nothing, svg } from 'lit';

import { api, describeError, safeHref, shortSha, sleep, syncSummary, type CommitInfo, type DeployState, type Site } from '../../api.js';
import { confirmAction, notify } from '../../ui.js';
import { panelStyles } from '../shared-styles.js';

interface Run {
  id: string;
  title?: string;
  status: string;
  conclusion?: string | null;
  actor?: string;
  sha?: string;
  createdAt: string;
  url: string;
  /** for a run queued a while: why it hasn't started, when the provider can tell */
  waiting?: string | null;
}

const when = (iso?: string) => (iso ? new Date(iso).toLocaleString() : '');

/** "3 minutes", for how long a run has waited. */
const minutesSince = (iso: string) => {
  const m = Math.max(0, Math.round((Date.now() - new Date(iso).getTime()) / 60000));
  return m < 1 ? 'under a minute' : `${m} minute${m === 1 ? '' : 's'}`;
};
/** A run queued longer than this hasn't been picked up: say so. Matches the server's QueuedTooLong. */
const QUEUED_TOO_LONG = 60_000;

/**
 * Is the site running the head of its branch, what a deploy would bring in, the Deploy
 * button and the recent runs. Sites with no workflow (a dev copy) only get the first part.
 */
// UUI's essential icon set has no up arrow; this is the same stroke style as the header icons.
const promoteIcon = svg`<path d="M12 19V5M5 12l7-7 7 7"/>`;

export class DeployPanelElement extends LitElement {
  static properties = {
    site: { attribute: false },
    _state: { state: true },
    _stateError: { state: true },
    _runs: { state: true },
    _runsError: { state: true },
    _deploying: { state: true },
    _promoting: { state: true },
    _cancelling: { state: true },
  };

  declare site: Site;
  declare _state?: DeployState;
  declare _stateError?: string;
  declare _runs?: Run[];
  declare _runsError?: string;
  declare _deploying: boolean;
  declare _promoting: boolean;
  declare _cancelling: boolean;

  #following = false;

  constructor() {
    super();
    this._deploying = false;
    this._promoting = false;
    this._cancelling = false;
  }

  get #canDeploy() {
    return !!this.site.deploy?.workflow;
  }

  /** A run that hasn't finished: while there is one, nobody can start another. */
  get #activeRun() {
    return this._runs?.find((r) => r.status !== 'completed');
  }

  connectedCallback() {
    super.connectedCallback();
    this.#loadState();
    if (this.#canDeploy) {
      // a deploy someone started earlier (here, on another screen or on the provider) is still going: follow it.
      this.#loadRuns().then(() => {
        if (this.#activeRun) this.#follow();
      });
    }
  }

  async #loadState() {
    const result = await api<DeployState>(`sites/${this.site.id}/deploy/state`);
    if (result.ok) {
      this._state = result.body;
      this._stateError = undefined;
    } else {
      this._stateError = describeError(result);
    }
  }

  async #loadRuns() {
    const result = await api<{ runs: Run[] }>(`sites/${this.site.id}/deploy/runs`);
    if (result.ok) {
      this._runs = result.body.runs;
      this._runsError = undefined;
    } else {
      this._runsError = describeError(result);
    }
    return this._runs;
  }

  async #deploy() {
    const d = this.site.deploy!;
    const behind = this._state?.compare?.behindBy;
    const ok = await confirmAction({
      headline: `Deploy ${this.site.name}`,
      message: `This starts ${d.workflow} in ${d.repo} on ${d.ref}${behind ? `, bringing in ${behind} commit${behind === 1 ? '' : 's'}` : ''}.`,
      confirmLabel: 'Deploy',
    });
    if (!ok) return;

    this._deploying = true;
    const before = this._runs?.[0]?.id;
    const result = await api(`sites/${this.site.id}/deploy`, { method: 'POST' });
    if (!result.ok) {
      this._deploying = false;
      notify('Deploy failed to start', describeError(result), 'danger');
      // a 409 is a deploy already going: show it, and follow it.
      if (result.status === 409 && (await this.#loadRuns()) && this.#activeRun) this.#follow();
      return;
    }
    notify('Deploy requested', `${d.repo} · ${d.workflow}`);
    await this.#follow(before);
    this._deploying = false;
  }

  /**
   * Polls the runs until none is queued or running, then says how the newest one went.
   * Starting a deploy doesn't always say which run it started (GitHub doesn't), so after a
   * deploy `before` is the newest run from before it, and a new run has to show up first.
   */
  async #follow(before?: string) {
    if (this.#following) return;
    this.#following = true;
    try {
      for (let i = 0; i < 360 && this.isConnected; i++) {
        await sleep(i < 10 ? 3000 : 10000);
        const runs = await this.#loadRuns();
        const run = runs?.[0];
        if (!run || run.id === before || this.#activeRun) continue;

        const good = run.conclusion === 'success';
        notify(`Deploy ${run.conclusion}`, this.site.name, good ? 'positive' : run.conclusion === 'cancelled' ? 'default' : 'danger');
        // let the card re-read status and sync state, so the new commit and uSync's startup import show.
        if (good) {
          await this.#loadState();
          this.dispatchEvent(new CustomEvent('site-changed', { bubbles: true, composed: true }));
        }
        break;
      }
    } finally {
      this.#following = false;
    }
  }

  async #cancel(run: Run) {
    const ok = await confirmAction({
      headline: `Cancel ${run.title ?? `run #${run.id}`}`,
      message: run.status === 'queued'
        ? `This run hasn't started, so cancelling it changes nothing on ${this.site.name}.`
        : `This run has started. Cancelling it part way can leave ${this.site.name} half deployed: check the site after, and deploy again if needed.`,
      confirmLabel: 'Cancel run',
      color: 'danger',
    });
    if (!ok) return;

    this._cancelling = true;
    const result = await api(`sites/${this.site.id}/deploy/runs/${encodeURIComponent(run.id)}/cancel`, { method: 'POST' });
    this._cancelling = false;
    if (!result.ok) {
      notify('Cancel failed', describeError(result), 'danger');
      return;
    }
    notify('Cancelling the run', run.title ?? `#${run.id}`);
    // the provider takes a moment to stop it; following the runs says when it has.
    await this.#loadRuns();
    if (this.#activeRun) this.#follow();
  }

  /** The run that's holding Deploy up: what it is, a Cancel button, and why it hasn't started if it's stuck. */
  #renderActive(run: Run) {
    const queued = run.status !== 'in_progress';
    const stuck = queued && Date.now() - new Date(run.createdAt).getTime() > QUEUED_TOO_LONG;
    return html`<div class="active">
      <p class="active-run">
        <uui-tag look="primary" color="warning">${queued ? 'queued' : 'running'}</uui-tag>
        <span><a href=${safeHref(run.url) ?? '#'} target="_blank" rel="noopener">${run.title ?? `#${run.id}`}</a>
          <span class="muted">· started ${when(run.createdAt)}. Deploy is off until it finishes.</span></span>
        <uui-button compact look="outline" color="danger" label="Cancel run" .state=${this._cancelling ? 'waiting' : undefined}
          ?disabled=${this._cancelling} @click=${() => this.#cancel(run)}>Cancel</uui-button>
      </p>
      ${stuck
        ? html`<p class="stuck" role="status">
            <uui-icon name="alert"></uui-icon>
            <span><strong>Queued for ${minutesSince(run.createdAt)} and not started.</strong>
              ${run.waiting ?? 'Nothing has picked it up: check the runner or agent that runs this deploy is online.'}</span>
          </p>`
        : nothing}
    </div>`;
  }

  async #promote() {
    const p = this._state?.promote;
    const to = this.site.deploy!.ref;
    const count = p?.compare?.behindBy ?? 0;
    if (!p?.head) return;
    const ok = await confirmAction({
      headline: `Promote ${p.from} to ${to}`,
      message: `This moves ${to} up to ${p.from} at ${shortSha(p.head.sha)}, bringing in ${count} commit${count === 1 ? '' : 's'}. It doesn't deploy: ${this.site.name} keeps running what it runs until you press Deploy.`,
      confirmLabel: 'Promote',
    });
    if (!ok) return;

    this._promoting = true;
    const result = await api(`sites/${this.site.id}/deploy/promote`, { method: 'POST', body: { sha: p.head.sha } });
    this._promoting = false;
    if (!result.ok) {
      notify('Promote failed', describeError(result), 'danger');
    } else {
      notify('Promoted', `${to} is now at ${shortSha(p.head.sha)}. Deploy to put it live.`, 'positive');
    }
    await this.#loadState();
    this.dispatchEvent(new CustomEvent('site-changed', { bubbles: true, composed: true }));
  }

  #renderPromote() {
    const p = this._state?.promote;
    const to = this.site.deploy?.ref;
    if (!p) return nothing;
    const c = p.compare;
    const waiting = c?.behindBy ?? 0;
    const blocked = (c?.aheadBy ?? 0) > 0;

    return html`
      <uui-box headline="Promote from ${p.from}">
        <uui-button slot="header-actions" look="primary" color="positive" label="Promote" .state=${this._promoting ? 'waiting' : undefined}
          ?disabled=${this._promoting || this._deploying || !!this.#activeRun || !waiting || blocked || !!p.error} @click=${() => this.#promote()}>
          <svg class="btn-icon" viewBox="0 0 24 24" aria-hidden="true">${promoteIcon}</svg> Promote
        </uui-button>
        <p class="target">${p.from} <span aria-hidden="true">→</span> ${to}</p>
        ${p.error
          ? html`<p class="error">${p.error}</p>`
          : blocked
            ? html`<p class="error">${to} has ${c!.aheadBy} commit${c!.aheadBy === 1 ? '' : 's'} that ${p.from} doesn't, so it can't be fast-forwarded. Merge by hand.</p>`
            : waiting
              ? html`<p class="muted">${p.from} has ${waiting} commit${waiting === 1 ? '' : 's'} that ${to} doesn't
                    ${c?.url ? html`· <a href=${safeHref(c.url) ?? '#'} target="_blank" rel="noopener">compare on ${this._state?.provider}</a>` : nothing}</p>
                  ${this.#renderCommits(c!.commits ?? [], `Waiting to promote from ${p.from}`)}
                  ${waiting > (c!.commits?.length ?? 0) ? html`<p class="muted">and ${waiting - c!.commits!.length} more</p>` : nothing}`
              : html`<p class="muted">${to} already has everything on ${p.from}.</p>`}
      </uui-box>
    `;
  }

  /** Same columns and look as the runs table. */
  #renderCommits(commits: CommitInfo[], label: string) {
    return html`<uui-table aria-label=${label}>
      <uui-table-head>
        <uui-table-head-cell>Commit</uui-table-head-cell>
        <uui-table-head-cell>Message</uui-table-head-cell>
        <uui-table-head-cell>Author</uui-table-head-cell>
        <uui-table-head-cell>When</uui-table-head-cell>
      </uui-table-head>
      ${commits.map(
        (c) => html`<uui-table-row>
          <uui-table-cell><a href=${safeHref(c.url) ?? '#'} target="_blank" rel="noopener"><code>${shortSha(c.sha)}</code></a></uui-table-cell>
          <uui-table-cell>${c.message}</uui-table-cell>
          <uui-table-cell class="muted">${c.author}</uui-table-cell>
          <uui-table-cell class="muted">${when(c.date)}</uui-table-cell>
        </uui-table-row>`,
      )}
    </uui-table>`;
  }

  #renderState() {
    if (this._stateError) return html`<p class="error">${this._stateError}</p>`;
    const s = this._state;
    if (!s) return html`<uui-loader-bar></uui-loader-bar>`;

    const summary = syncSummary(s);
    const r = s.running;
    const c = s.compare;

    return html`
      <dl class="state">
        <dt>Running</dt>
        <dd>
          ${r?.commit
            ? html`<code>${shortSha(r.commit)}</code>
                ${r.source === 'deploy'
                  ? html`<span class="muted">${r.deployedAt ? html`deployed ${when(r.deployedAt)}` : html`built ${when(r.builtAt)}`} from ${r.branch}
                      ${r.runUrl ? html`· <a href=${safeHref(r.runUrl) ?? '#'} target="_blank" rel="noopener">run #${r.runNumber}</a>` : nothing}
                      ${r.actor ? html`· ${r.actor}` : nothing}</span>`
                  : html`<span class="muted">local build (${r.environment})</span>`}`
            : html`<span class="error">${s.runningError ?? 'unknown'}</span>`}
        </dd>
        <dt>${s.branch}</dt>
        <dd>
          ${s.head
            ? html`<a href=${safeHref(s.head.url) ?? '#'} target="_blank" rel="noopener"><code>${shortSha(s.head.sha)}</code></a>
                ${s.head.message} <span class="muted">· ${s.head.author} · ${when(s.head.date)}</span>`
            : html`<span class="error">${s.headError}</span>`}
        </dd>
        <dt>State</dt>
        <dd>
          <uui-tag look="primary" color=${summary.color}>${summary.label}</uui-tag>
          ${c?.error ? html`<span class="muted">${c.error}</span>` : nothing}
          ${c?.url && c.status !== 'identical' ? html`<a href=${safeHref(c.url) ?? '#'} target="_blank" rel="noopener">compare on ${this._state?.provider}</a>` : nothing}
        </dd>
      </dl>
      ${c?.behindBy && c.commits?.length
        ? html`<p class="label">Waiting to deploy</p>
            ${this.#renderCommits(c.commits, 'Waiting to deploy')}
            ${c.behindBy > c.commits.length ? html`<p class="muted">and ${c.behindBy - c.commits.length} more</p>` : nothing}`
        : nothing}
      ${c?.aheadBy ? html`<p class="muted">This site has ${c.aheadBy} commit${c.aheadBy === 1 ? '' : 's'} that ${s.branch} doesn't.</p>` : nothing}
    `;
  }

  #renderRuns() {
    if (this._runsError) return html`<p class="error">${this._runsError}</p>`;
    if (!this._runs) return html`<uui-loader-bar></uui-loader-bar>`;
    if (!this._runs.length) return html`<p class="empty">No runs yet.</p>`;
    return html`<uui-table aria-label="Recent runs">
      <uui-table-head>
        <uui-table-head-cell>Result</uui-table-head-cell>
        <uui-table-head-cell>Run</uui-table-head-cell>
        <uui-table-head-cell>Commit</uui-table-head-cell>
        <uui-table-head-cell>When</uui-table-head-cell>
      </uui-table-head>
      ${this._runs.map(
        (run) => html`<uui-table-row>
          <uui-table-cell><uui-tag look="secondary" color=${runColor(run)}>${run.conclusion ?? run.status}</uui-tag></uui-table-cell>
          <uui-table-cell><a href=${safeHref(run.url) ?? '#'} target="_blank" rel="noopener">${run.title ?? `#${run.id}`}</a></uui-table-cell>
          <uui-table-cell class="muted">${run.sha} · ${run.actor}</uui-table-cell>
          <uui-table-cell class="muted">${when(run.createdAt)}</uui-table-cell>
        </uui-table-row>`,
      )}
    </uui-table>`;
  }

  render() {
    const d = this.site.deploy;
    const canDeploy = this.#canDeploy && !!d;
    const promote = canDeploy ? this.#renderPromote() : nothing;
    const active = this.#activeRun;
    const busy = this._deploying || !!active;
    return html`
      <div class="pair ${promote === nothing ? 'single' : ''}">
        ${promote}
        <uui-box headline="Deploy">
          ${canDeploy
            ? html`<uui-button slot="header-actions" look="primary" color="positive" label="Deploy" .state=${busy ? 'waiting' : undefined}
                  ?disabled=${busy} @click=${() => this.#deploy()}>
                  <uui-icon name="play"></uui-icon> Deploy
                </uui-button>
                <p class="target">${d!.repo} · ${d!.workflow} <span class="muted">@ ${d!.ref}</span></p>
                ${active ? this.#renderActive(active) : nothing}`
            : html`<p class="muted">This site tracks ${d?.ref} but has no deploy workflow.</p>`}
          ${this.#renderState()}
        </uui-box>
      </div>
      ${canDeploy ? html`<uui-box headline="Recent runs">${this.#renderRuns()}</uui-box>` : nothing}
    `;
  }

  static styles = [
    panelStyles,
    css`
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
      .state {
        display: grid;
        grid-template-columns: max-content 1fr;
        gap: var(--uui-size-space-2) var(--uui-size-space-5);
        margin: 0 0 var(--uui-size-space-4);
      }
      .state dt {
        color: var(--uui-color-text-alt);
      }
      .state dd {
        margin: 0;
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: var(--uui-size-space-2);
      }
      code {
        font-size: 12px;
      }
      .active {
        margin: 0 0 var(--uui-size-space-4);
      }
      .active-run {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: var(--uui-size-space-3);
        margin: 0;
      }
      .active-run uui-button {
        margin-left: auto;
      }
      .stuck {
        display: flex;
        align-items: flex-start;
        gap: var(--uui-size-space-3);
        margin: var(--uui-size-space-3) 0 0;
        padding: var(--uui-size-space-3) var(--uui-size-space-4);
        border-radius: var(--uui-border-radius);
        background: var(--uui-color-warning);
        color: var(--uui-color-warning-contrast);
      }
      .stuck uui-icon {
        flex: none;
        margin-top: 2px;
      }
      .label {
        font-weight: 700;
        margin: var(--uui-size-space-3) 0 var(--uui-size-space-2);
      }

      /* promote then deploy, left to right: the order they happen in */
      .pair {
        display: grid;
        grid-template-columns: repeat(2, minmax(0, 1fr));
        gap: var(--uui-size-layout-1);
        align-items: stretch;
      }
      .pair.single {
        grid-template-columns: minmax(0, 1fr);
      }
      .target {
        margin: 0 0 var(--uui-size-space-4);
        padding-bottom: var(--uui-size-space-3);
        border-bottom: 1px solid var(--uui-color-border);
        font-weight: 700;
      }
      @media (max-width: 1000px) {
        .pair {
          grid-template-columns: minmax(0, 1fr);
        }
      }
      :host {
        display: flex;
        flex-direction: column;
        gap: var(--uui-size-layout-1);
      }
    `,
  ];
}

function runColor(run: Run) {
  if (run.status !== 'completed') return 'warning';
  if (run.conclusion === 'success') return 'positive';
  if (run.conclusion === 'skipped' || run.conclusion === 'cancelled') return 'default';
  return 'danger';
}

customElements.define('uds-deploy-panel', DeployPanelElement);
