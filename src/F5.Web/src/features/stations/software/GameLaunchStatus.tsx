import { useEffect, useState } from 'react';
import { date } from '../../../shared/stations/TelemetryUi';
import type { ScanSource } from './SoftwareScan';

type LaunchJob = ScanSource['jobs'][number];

const terminalGame: Record<string, string> = {
  completed: 'Запуск завершён',
  failed: 'Ошибка запуска',
  declined: 'Запуск отклонён',
  cancelled: 'Запуск отменён',
  expired: 'Срок запуска истёк',
};

/** Lock between POST and the matching fleet update. Never show another launch as the result of this request. */
export function useGameLaunchStatus(jobs: LaunchJob[], matches: (kind: string) => boolean) {
  const [submitted, setSubmitted] = useState('');
  const [waiting, setWaiting] = useState('');
  const launches = jobs.filter((job) => matches(job.kind));
  const active = launches.find((job) => job.state === 'queued' || job.state === 'delivered');
  const reported = launches.find((job) => job.id === waiting);
  useEffect(() => {
    if (active && !waiting) setSubmitted(active.id);
    if (reported) setWaiting('');
  }, [waiting, active?.id, reported?.id]);
  const terminal = waiting || active ? undefined : submitted
    ? launches.find((job) => job.id === submitted)
    : launches.at(-1);
  function track(id: string) {
    setSubmitted(id);
    setWaiting(id);
  }
  return { track, waiting: !!waiting, active, terminal };
}

export function GameOutcome({ job, title }: { job?: LaunchJob; title: string }) {
  if (!job || !terminalGame[job.state]) return null;
  return (
    <section className="game-outcome" role="status" data-ok={job.state === 'completed'}>
      <b>{title} · {terminalGame[job.state]}</b>
      {job.result && <span>{job.result}</span>}
      <small>
        Задание {job.id.slice(0, 8)}
        {job.created && ' · ' + date(job.updated || job.created)}
      </small>
    </section>
  );
}
