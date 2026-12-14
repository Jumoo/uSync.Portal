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
    /** from a deploy-info.json the deploy wrote */
    deployedAt?: string;
    /** from the build stamp (uSync.Portal.Umbraco.Agent): when CI built what the site runs */
    builtAt?: string;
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

/**
 * A link from site or provider data, only if it's http(s). Lit doesn't check href values, so a
 * javascript: link in a site's answer would otherwise run (the CSP blocks it too).
 */
export function safeHref(url?: string | null): string | undefined {
  if (!url) return undefined;
  try {
    const parsed = new URL(url, location.href);
    return parsed.protocol === 'https:' || parsed.protocol === 'http:' ? parsed.href : undefined;
  } catch {
    return undefined;
  }
}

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
  /** the site type from sites.json: "umbraco", "http", or one a component adds */
  type: string;
  /** the site type's name for people, e.g. "Umbraco" */
  typeName: string;
  /** links for the header besides the url: the type's (Umbraco: Backoffice) and the site's own */
  links: { label: string; url: string }[];
  features: string[];
  deploy?: DeployInfo | null;
}

export interface ApiResult<T> {
  ok: boolean;
  status: number;
  body: T;
}

/** Sent on requests the page makes by itself (polling), so they don't keep an idle session alive. */
export const backgroundHeader = 'X-Portal-Background';

export async function api<T = any>(
  path: string,
  options: { method?: string; body?: unknown; background?: boolean } = {},
): Promise<ApiResult<T>> {
  // X-Dashboard: the server refuses state-changing calls without it (cross-site forms can't send it).
  const headers: Record<string, string> = { 'Content-Type': 'application/json', 'X-Dashboard': '1' };
  if (options.background) headers[backgroundHeader] = '1';
  const response = await fetch(path.startsWith('/') ? path : `/api/${path}`, {
    method: options.method ?? 'GET',
    headers,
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

export const isType = (site: Site, type: string) => site.type.toLowerCase() === type.toLowerCase();

// --- response shapes we read ----------------------------------------------------

export interface PartResult<T> {
  ok: boolean;
  statusCode: number;
  body: T;
}

/** GET sites/{id}/status: the same shape for every site type. */
export interface SiteStatus {
  state: 'up' | 'degraded' | 'down';
  /** a word for the status tag: "Run", "Healthy", "down (503)" */
  label?: string | null;
  /** as the site reports it, e.g. 17.8.2+6081291 */
  version?: string | null;
  error?: string | null;
  responseMs?: number | null;
  /** more for the Info view, from the site type and other components */
  facts: StatusFact[];
}

export interface StatusFact {
  label: string;
  value: string;
  color?: 'positive' | 'warning' | 'danger';
}
