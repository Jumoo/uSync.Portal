import { api, describeError, sleep } from '@usync/portal';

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

/** Follow a Publisher run until it finishes. onProgress gets the raw status too, for its percentage and counts. */
export async function followPipeline(siteId: string, statusPath: string, onProgress: (label: string, status?: PipelineStatus) => void,
): Promise<{ done: boolean; failed: boolean; label: string; status?: PipelineStatus }> {
  for (let i = 0; i < 300; i++) {
    await sleep(2000);
    const s = await api<PipelineStatus>(`sites/${siteId}/publisher/status?path=${encodeURIComponent(statusPath)}`);
    if (!s.ok) return { done: true, failed: true, label: describeError(s) };
    const state = describePipeline(s.body);
    onProgress(state.label, s.body);
    if (state.done) return { ...state, status: s.body };
  }
  return { done: false, failed: true, label: 'Gave up waiting' };
}
