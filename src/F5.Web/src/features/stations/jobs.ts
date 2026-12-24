import type { Job, Pc } from './types';
import { jobStates, names } from './commands/catalog';

export function inProgress(job: Job): job is Job & { state: 'queued' | 'delivered' } {
  return job.state === 'queued' || job.state === 'delivered';
}
/** Prefer an executing command when the server also includes queued follow-up work. */
export function currentJob(pc: Pc) {
  return (
    pc.jobs.find((j): j is Job & { state: 'delivered' } => j.state === 'delivered') ??
    pc.jobs.find(inProgress)
  );
}
export const activeState = (pc: Pc) => currentJob(pc)?.state;
export const jobStatus = (job: Job) =>
  inProgress(job) && job.cancelRequested
    ? 'Отмена запрошена'
    : job.state === 'queued' && job.waitForDesktop
      ? 'Ожидаем рабочий стол'
      : jobStates[job.state] || job.state;
export const jobTitle = (job: Job) =>
  job.mouseAfterGHub
    ? 'G HUB перед подсветкой мыши · ' + job.mouseAfterGHub.color
    : names.get(job.kind) || job.kind;
export const active = (pc: Pc) => !!activeState(pc);
