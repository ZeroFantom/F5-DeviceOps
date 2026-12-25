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

/** Count live jobs and immediate refusals separately from successful completion. */
export function batchProgress(states: readonly string[]) {
  const total = states.length;
  const done = states.filter((s) => s === 'completed').length;
  const pending = states.filter((s) => s === 'queued' || s === 'delivered' || s === 'sending').length;
  const skipped = states.filter((s) => s === 'skipped' || s === 'not-found').length;
  return { total, done, pending, skipped, errors: total - done - pending - skipped };
}
