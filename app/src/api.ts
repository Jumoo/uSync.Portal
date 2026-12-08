// Everything goes through /api: the ASP.NET app holds the secrets and talks to the sites.

export interface DeployInfo {
  repo: string;
  /** missing for a site that only tracks a branch (a dev copy) */
  workflow?: string | null;
  /** the branch the site tracks and deploys from */
  ref: string;
  /** the branch ref is promoted (fast-forwarded) from, e.g. main for release/live */
  promoteFrom?: string | null;
}

export interface CommitInfo {
  sha: string;
  message?: string;
  author?: string;
  date?: string;
  url?: string;
}

/** GET sites/{id}/deploy/state */
export interface CompareInfo {
  /** the provider's own word; use behindBy/aheadBy instead */
  status: 'identical' | 'behind' | 'ahead' | 'diverged' | 'unknown';
  behindBy?: number;
  aheadBy?: number;
  commits?: CommitInfo[];
  url?: string;
  error?: string;
}

export interface DeployState {
  /** the deploy provider's name, e.g. GitHub */
  provider: string;
  repo: string;
  branch: string;
  canDeploy: boolean;
  running: {
    source: 'deploy' | 'build';
    commit?: string | null;
    branch?: string;
    target?: string;
    runNumber?: string;
    runUrl?: string;
    actor?: string;
    deployedAt?: string;
    environment?: string;
  } | null;
  runningError?: string | null;
  head: CommitInfo | null;
  headError?: string | null;
  compare: CompareInfo | null;
  /** only when the site has promoteFrom: that branch's head, compared with this branch's */
  promote?: {
    from: string;
    head: CommitInfo | null;
    /** behindBy: commits a promote brings in; aheadBy: commits that block a fast-forward */
    compare?: CompareInfo | null;
    error?: string | null;
  } | null;
}

export const shortSha = (sha?: string | null) => (sha ? sha.slice(0, 7) : '?');

/** A one-word view of a deploy state, for tags. */
export function syncSummary(state: DeployState): { label: string; color: 'positive' | 'warning' | 'danger' | 'default' } {
  const c = state.compare;
  if (state.runningError || !state.running?.commit) return { label: 'commit unknown', color: 'default' };
  if (state.headError || !c) return { label: 'branch unknown', color: 'danger' };
  if (c.status === 'unknown') return { label: `not on ${state.provider}`, color: 'default' };
  // go by the counts, not the provider's status word.
  const behind = c.behindBy ?? 0;
  const ahead = c.aheadBy ?? 0;
  if (behind && ahead) return { label: 'diverged', color: 'danger' };
  if (behind) return { label: `${behind} behind`, color: 'warning' };
  if (ahead) return { label: `${ahead} ahead`, color: 'default' };
  return { label: 'up to date', color: 'positive' };
}

export interface Site {
  id: string;
  name: string;
  group?: string;
  url: string;
  backofficeUrl?: string;
  features: string[];
  deploy?: DeployInfo | null;
}

export interface ApiResult<T> {
  ok: boolean;
  status: number;
  body: T;
}

export async function api<T = any>(path: string, options: { method?: string; body?: unknown } = {}): Promise<ApiResult<T>> {
  const response = await fetch(path.startsWith('/') ? path : `/api/${path}`, {
    method: options.method ?? 'GET',
    // X-Dashboard: the server refuses state-changing calls without it (cross-site forms can't send it).
    headers: { 'Content-Type': 'application/json', 'X-Dashboard': '1' },
    body: options.body === undefined ? undefined : JSON.stringify(options.body),
  });

  const text = await response.text();
  let body: any = null;
  try {
    body = text ? JSON.parse(text) : null;
  } catch {
    body = text;
  }
  return { ok: response.ok, status: response.status, body };
}

export function describeError(result: ApiResult<any>): string {
  const detail = result.body?.title ?? result.body?.detail ?? (typeof result.body === 'string' ? result.body : '');
  return `${result.status} ${detail}`.trim();
}

export const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

export const has = (site: Site, feature: string) => site.features.includes(feature);

// --- response shapes we read ----------------------------------------------------

export interface PartResult<T> {
  ok: boolean;
  statusCode: number;
  body: T;
}

export interface SiteStatus {
  status: PartResult<{ serverStatus?: string }>;
  information: PartResult<{ version?: string; runtimeMode?: string }>;
  usyncStartup: PartResult<UsyncStartup> | null;
}

export interface UsyncStartup {
  state: string;
  completedUtc?: string | null;
  itemsProcessed: number;
  changes: number;
  errors: number;
}

/** Jumoo processing PipelineStatus */
export interface PipelineStatus {
  status: string;
  complete: boolean;
  succeeded: boolean;
  error?: string | null;
  progress?: { action?: string; percentage?: number };
  summary?: { counts?: { items: number; changes: number; errors: number } };
}

export function describePipeline(p: PipelineStatus) {
  if (!p.complete) {
    return { done: false, failed: false, label: p.progress?.action ? `${p.status} (${p.progress.action})` : p.status };
  }
  const c = p.summary?.counts;
  const counts = c ? `${c.items} items, ${c.changes} changes, ${c.errors} errors` : '';
  return { done: true, failed: !p.succeeded, label: [p.status, counts, p.error].filter(Boolean).join(' · ') };
}

/** Follow a Publisher run until it finishes. */
export async function followPipeline(siteId: string, statusPath: string, onProgress: (label: string) => void) {
  for (let i = 0; i < 300; i++) {
    await sleep(2000);
    const s = await api<PipelineStatus>(`sites/${siteId}/publisher/status?path=${encodeURIComponent(statusPath)}`);
    if (!s.ok) return { done: true, failed: true, label: describeError(s) };
    const state = describePipeline(s.body);
    onProgress(state.label);
    if (state.done) return state;
  }
  return { done: false, failed: true, label: 'Gave up waiting' };
}
