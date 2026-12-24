import { CircleStop } from 'lucide-react';
import { GameLaunchStatus } from '../games/GameLaunchStatus';
import { gtaLaunch } from './commands/DesktopApps';
import type { Job, Pc, CancelJob } from './types';
import { inProgress, jobStatus, jobTitle } from './jobs';

/** Prefer explicit step counters. A missing percentage renders indeterminate progress. */
export function Progress({ job }: { job: Job }) {
  if (!['queued', 'delivered', 'completed'].includes(job.state)) return null;
  const progress = job.state === 'delivered' ? job.progress : undefined;
  const step = progress?.match(/(?:^|[\s:·])шаг\s+(\d{1,3})\s*(?:\/|из)\s*(\d{1,3})(?!\d)/i);
  if (step) {
    const current = Number(step[1]),
      total = Number(step[2]);
    if (current > 0 && current <= total) {
      const caption = 'Шаг сценария ' + current + ' из ' + total;
      return (
        <>
          <small>{caption}</small>
          <progress aria-label={jobStatus(job)} aria-valuetext={caption} max={total} value={current} />
        </>
      );
    }
  }
  const percent = progress?.match(/(?:^|\D)(\d{1,3})%/);
  const value =
    job.state === 'completed'
      ? 100
      : job.state === 'queued'
        ? 0
        : percent
          ? Math.min(99, Number(percent[1]))
          : undefined;
  return <progress aria-label={jobStatus(job)} max={100} value={value} />;
}
export function CancelJobButton({
  station,
  job,
  cancel,
  compact,
}: {
  station: Pc;
  job: Job;
  cancel?: CancelJob;
  compact?: boolean;
}) {
  if (!inProgress(job) || job.cancelRequested) return null;
  return (
    <button
      type="button"
      className="secondary station-job-cancel"
      disabled={!cancel}
      aria-label={compact ? 'Отменить задание на ' + station.name : 'Отменить задание'}
      title={'Отменить «' + jobTitle(job) + '» на ' + station.name}
      onClick={() => void cancel?.(station, job)}
    >
      <CircleStop size={15} aria-hidden="true" />
      {compact ? 'Отменить' : 'Отменить задание'}
    </button>
  );
}
export function gameLaunch(job: Job) {
  return gtaLaunch(job.kind) && inProgress(job);
}
export function CurrentJob({
  station,
  job,
  cancel,
  compact = false,
}: {
  station: Pc;
  job: Job;
  cancel?: CancelJob;
  compact?: boolean;
}) {
  return (
    <div className="station-job-current">
      {!compact && gameLaunch(job) ? (
        <GameLaunchStatus job={job} />
      ) : (
        <div className="station-job-summary" data-pending={job.cancelRequested}>
          <strong role="status">{jobStatus(job)}</strong>
          <small>{jobTitle(job)}</small>
          <Progress job={job} />
        </div>
      )}
      <CancelJobButton station={station} job={job} cancel={cancel} compact />
    </div>
  );
}
