import { limits } from '../../../config/runtime.ts';
import { ApiError, messageOf } from '../../../shared/api/api.ts';
import type { BatchResult } from '../types';

type Station = { id: string; name: string };

/** Freeze the exact recipients for confirmation. Never substitute newly available PCs during dispatch. */
export function prepareTargets<T extends Station>(
  selection: readonly string[],
  stations: readonly T[],
  issue: (p: T) => string | null | undefined,
) {
  const ready: T[] = [],
    skipped: BatchResult[] = [];
  const byId = new Map(stations.map((s) => [s.id, s]));
  for (const id of new Set(selection)) {
    const pc = byId.get(id);
    const reason = pc && issue(pc);
    if (!pc || reason)
      skipped.push({ id, jobId: null, status: pc ? 'skipped' : 'not-found', detail: reason || undefined });
    else ready.push(pc);
  }
  return {
    ready,
    skipped,
    ids: ready.map((pc) => pc.id),
    names: ready.map((pc) => pc.name).join(', '),
    omitted: skipped.length
      ? '\nБудут пропущены · ' + skipped.map((r) => byId.get(r.id)?.name || r.id).join(', ')
      : '',
  };
}

/** Limit parallel requests to station-specific APIs. Each ID is visited at most once, even after a timeout. */
export async function perStation<T extends { id: string }, R>(
  items: readonly T[],
  action: (item: T) => Promise<R>,
  failed: (item: T, reason: string) => R,
  onExpire: () => void,
  signal?: AbortSignal,
) {
  if (items.length > limits.stationBatch || new Set(items.map((row) => row.id)).size !== items.length)
    throw Error('Проверьте количество ПК и повторяющиеся станции.');
  const result = new Array<R>(items.length);
  let index = 0,
    expired = false;
  async function next() {
    while (index < items.length) {
      const row = index++,
        item = items[row];
      if (expired || signal?.aborted) {
        result[row] = failed(item, 'Отправка остановлена.');
        continue;
      }
      try {
        result[row] = await action(item);
      } catch (error) {
        if (error instanceof ApiError && error.status === 401 && !expired) {
          expired = true;
          onExpire();
        }
        result[row] = failed(item, messageOf(error));
      }
    }
  }
  await Promise.all(Array.from({ length: Math.min(items.length, 6) }, next));
  return result;
}

export type BatchGroup = 'done' | 'pending' | 'skipped' | 'errors' | 'unconfirmed';

const refusals = new Set([
  'failed', 'declined', 'cancelled', 'expired', 'busy', 'offline', 'service-offline',
  'old-service', 'old-agent', 'automation-not-ready', 'not-ready', 'firmware-unavailable',
  'network-profile-not-ready', 'warp-profile-not-ready', 'admin-required', 'region-blocked',
  'release-applying', 'queue-failed',
]);

/** Только известный итог закрывает строку. Передача команды и потеря связи не доказывают исход. */
export function batchGroup(state: string): BatchGroup {
  if (state === 'completed') return 'done';
  if (state === 'queued' || state === 'delivered' || state === 'sending') return 'pending';
  if (state === 'skipped' || state === 'not-found') return 'skipped';
  return refusals.has(state) ? 'errors' : 'unconfirmed';
}

export function batchProgress(states: readonly string[]) {
  const counts = { total: states.length, done: 0, pending: 0, skipped: 0, errors: 0, unconfirmed: 0 };
  for (const state of states) counts[batchGroup(state)]++;
  return counts;
}
