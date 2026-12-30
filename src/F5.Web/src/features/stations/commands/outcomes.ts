import { commandId } from '../../../config/commands.ts';
import type { BatchResult, Job } from '../types';

interface Outcome {
  state: string;
  first?: Job;
  job?: Job;
}

/** Сверяет квитанцию с историей одного ПК. Подготовка G HUB сама по себе не подтверждает цвет мыши. */
export function resolveOutcome(
  row: BatchResult,
  command: string,
  jobs: readonly Job[],
  fresh: boolean,
  awaiting = false,
): Outcome {
  if (row.status !== 'queued' && row.status !== 'delivered') return { state: row.status };
  if (!fresh) return { state: 'stale' };
  const first = jobs.find((job) =>
    job.id === row.jobId && (job.kind === command ||
      (command === commandId.RgbMouse && job.kind === commandId.UpdateGhub && job.mouseAfterGHub)),
  );
  if (!first) {
    const missing = row.jobId && awaiting && !jobs.some((job) => job.id === row.jobId);
    return { state: missing ? row.status : 'unknown' };
  }
  const follow = command === commandId.RgbMouse && first.state === 'completed' && first.mouseAfterGHub;
  const job = follow
    ? jobs.find((next) => next.id === follow.jobId && next.kind === commandId.RgbMouse)
    : first;
  return { first, job, state: job?.state || 'unknown' };
}
