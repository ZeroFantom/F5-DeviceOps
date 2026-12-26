import type { Job } from '../types.ts';

export const failureLifetimeMs = 30_000;

/** Latest failure is a transient fleet indicator, not an acknowledgement or a history filter.
 * A missing update timestamp may use creation time; a malformed update never does. */
export function recentFailure(jobs: readonly Job[], now: number) {
  if (!Number.isFinite(now) || jobs.some(job => job.state === 'queued' || job.state === 'delivered'))
    return null;
  const job = jobs.at(-1);
  if (!job || job.state !== 'failed') return null;
  const stamp = job.updated ?? job.created;
  const at = typeof stamp === 'string' && stamp.trim() ? Date.parse(stamp) : NaN;
  if (!Number.isFinite(at) || at > now || now - at >= failureLifetimeMs) return null;
  return { job, expiresAt: at + failureLifetimeMs };
}

/** A relative label describes the age of an observation, never its connection status. */
export function seenAge(value: string | null | undefined, now: number) {
  const at = typeof value === 'string' && value.trim() ? Date.parse(value) : NaN;
  const seconds = Math.floor((now - at) / 1000);
  if (!Number.isFinite(seconds) || seconds < 0) return null;
  if (seconds < 1) return 'только что';
  if (seconds < 60) return seconds + ' с назад';
  const minutes = Math.floor(seconds / 60);
  if (minutes < 60) return minutes + ' мин назад';
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return hours + ' ч назад';
  return Math.floor(hours / 24) + ' д назад';
}
