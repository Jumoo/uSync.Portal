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

  async load(site: Site) {
    this.#set(site.id, { ...this.get(site.id), loading: true });

    const deploy = has(site, 'deploy') && site.deploy ? api<DeployState>(`sites/${site.id}/deploy/state`) : Promise.resolve(null);
    const [result, deployState] = await Promise.all([api<SiteStatus>(`sites/${site.id}/status`), deploy]);

    this.#set(site.id, {
      loading: false,
      status: result.ok ? result.body : this.get(site.id).status,
      statusError: result.ok ? undefined : describeError(result),
      deploy: deployState?.ok ? deployState.body : undefined,
      checkedAt: new Date(),
    });
  }

  #set(id: string, state: SiteState) {
    this.#states.set(id, state);
    this.dispatchEvent(new CustomEvent('change', { detail: id }));
  }
}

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
