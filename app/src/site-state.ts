import { api, describeError, has, syncSummary, type DeployState, type Site, type SiteStatus } from './api.js';

/** What the list and the open site both show: status, version and branch state. */
export interface SiteState {
  loading: boolean;
  status?: SiteStatus;
  statusError?: string;
  deploy?: DeployState;
  /** when the last load finished */
  checkedAt?: Date;
}

/**
 * One copy of each site's state, shared by the site list and the open site, so switching
 * sites shows what's known straight away and the list stays current after a refresh.
 */
class SiteStateStore extends EventTarget {
  #states = new Map<string, SiteState>();

  get(id: string): SiteState {
    return this.#states.get(id) ?? { loading: false };
  }

  /**
   * Checks the site again. A background check (polling) doesn't show "Checking…", doesn't keep
   * the session alive, and only asks for deploy state when `withDeploy` says so.
   */
  async load(site: Site, options: { background?: boolean; withDeploy?: boolean } = {}) {
    const { background = false, withDeploy = true } = options;
    const before = this.get(site.id);
    if (!background) this.#set(site.id, { ...before, loading: true });

    const deploy = withDeploy && has(site, 'deploy') && site.deploy
      ? api<DeployState>(`sites/${site.id}/deploy/state`, { background })
      : Promise.resolve(undefined);
    const [result, deployState] = await Promise.all([api<SiteStatus>(`sites/${site.id}/status`, { background }), deploy]);

    // signed out (the session ended): leave what's shown and stop polling.
    if (result.status === 401) {
      this.stopPolling();
      if (!background) this.#set(site.id, { ...this.get(site.id), loading: false });
      return;
    }

    const current = this.get(site.id);
    this.#set(site.id, {
      loading: background ? current.loading : false,
      status: result.ok ? result.body : current.status,
      statusError: result.ok ? undefined : describeError(result),
      // a check that skipped deploy keeps the last deploy state.
      deploy: deployState === undefined ? current.deploy : deployState.ok ? deployState.body : undefined,
      checkedAt: new Date(),
    });
  }

  #sites: Site[] = [];
  #timer?: ReturnType<typeof setTimeout>;
  #polls = 0;
  #lastRound = 0;

  /**
   * Keeps every site's status current: checks them all every `everyMs` while the page is
   * visible, and deploy state every `deployEvery` rounds (it costs calls to GitHub or Azure
   * DevOps). A hidden tab stops checking, and checks at once when shown again if a round is due.
   */
  startPolling(sites: Site[], everyMs = POLL_MS, deployEvery = DEPLOY_EVERY) {
    this.stopPolling();
    this.#sites = sites;
    this.#lastRound = Date.now();
    const schedule = (delay: number) => {
      clearTimeout(this.#timer);
      this.#timer = setTimeout(round, delay);
    };
    const round = async () => {
      if (document.hidden) return;
      this.#lastRound = Date.now();
      const withDeploy = ++this.#polls % deployEvery === 0;
      await Promise.all(this.#sites.map((s) => this.load(s, { background: true, withDeploy })));
      if (this.#onVisible) schedule(everyMs);
    };
    this.#onVisible = () => {
      if (document.hidden) {
        clearTimeout(this.#timer);
        return;
      }
      schedule(Math.max(0, everyMs - (Date.now() - this.#lastRound)));
    };
    document.addEventListener('visibilitychange', this.#onVisible);
    schedule(everyMs);
  }

  stopPolling() {
    clearTimeout(this.#timer);
    if (this.#onVisible) document.removeEventListener('visibilitychange', this.#onVisible);
    this.#onVisible = undefined;
  }

  #onVisible?: () => void;

  #set(id: string, state: SiteState) {
    this.#states.set(id, state);
    this.dispatchEvent(new CustomEvent('change', { detail: id }));
  }
}

/** How often the page re-checks every site, and how many of those rounds include deploy state. */
const POLL_MS = 60_000;
const DEPLOY_EVERY = 5;

export const siteStates = new SiteStateStore();

export type Level = 'positive' | 'warning' | 'danger' | 'default';

/** Up, down or unknown, for the status tag and the list's dot. */
export function statusLevel(state: SiteState): { label: string; color: Level } {
  if (state.statusError) return { label: 'dashboard error', color: 'danger' };
  const s = state.status;
  if (!s) return { label: 'checking…', color: 'default' };
  const label = s.label || s.state;
  return { label, color: s.state === 'up' ? 'positive' : s.state === 'degraded' ? 'warning' : 'danger' };
}

/** "17.8.2" from "17.8.2+6081291". */
export function shortVersion(state: SiteState) {
  return state.status?.version ? state.status.version.split('+')[0] : undefined;
}

/**
 * The badge for the list and header. A server that has deployed all of its own branch can
 * still have commits waiting on the branch it's promoted from; that's not "up to date".
 */
export function syncLevel(state: SiteState) {
  const deploy = state.deploy;
  if (!deploy) return undefined;
  const summary = syncSummary(deploy);
  const waiting = deploy.promote?.compare?.behindBy ?? 0;
  if (summary.color === 'positive' && waiting && deploy.promote) {
    return {
      label: `${waiting} to promote`,
      /** the header names the branch the count is about */
      long: `${deploy.promote.from}: ${waiting} to promote`,
      color: 'default' as const,
      title: `${deploy.branch} is deployed; ${deploy.promote.from} has ${waiting} commit${waiting === 1 ? '' : 's'} to promote`,
    };
  }
  return { ...summary, long: `${deploy.branch}: ${summary.label}`, title: `Against ${deploy.branch}` };
}
