import { useEffect, useState } from 'react';
import { Clock3, HardDrive, Layers3 } from 'lucide-react';
import { gtaPlus } from '../stations/commands/DesktopApps';
import './GameLaunchStatus.css';

interface LaunchJob {
  kind: string;
  created: string;
  state: string;
  progress?: string | null;
  cancelRequested?: boolean;
}

// Before the first timed service report, show only time since submission.
function QueueClock({ created }: { created: string }) {
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(timer);
  }, []);
  const seconds = Math.floor((now - Date.parse(created)) / 1000);
  if (!Number.isFinite(seconds) || seconds < 0) return null;
  const time =
    String(Math.floor(seconds / 60)).padStart(2, '0') + ':' + String(seconds % 60).padStart(2, '0');
  return (
    <span role="timer">
      <Clock3 aria-hidden size={15} />С отправки <b>{time}</b>
    </span>
  );
}

export function GameLaunchStatus({ job }: { job: LaunchJob }) {
  const queued = job.state === 'queued',
    stopping = job.cancelRequested,
    enhanced = job.kind === gtaPlus;
  const report = queued ? '' : job.progress?.trim().replace(/^VODKA\s*·\s*/i, '') || '';
  // Never convert elapsed time or disk I/O into a completion percentage.
  const timed = report.match(/^(.+?)\s*·\s*((?:\d+:)?\d{2}:[0-5]\d)(?:\s*·\s*(.+))?$/);
  const phase = stopping
    ? 'Отмена запрошена'
    : queued
      ? 'В очереди'
      : timed?.[1] || report || 'Ожидаем ответ агента';
  return (
    <section
      className="game-launch"
      aria-label={enhanced ? 'Расширенный запуск GTA 6 через VODKA' : 'Запуск GTA 6 через VODKA'}
      data-waiting={queued || stopping}
    >
      <div className="game-launch-title">
        <span className="game-launch-icon" aria-hidden>
          <Layers3 size={21} />
        </span>
        <div>
          <span>GTA 6 · {enhanced ? 'Расширенный запуск' : 'VODKA'}</span>
          <strong role="status">{phase}</strong>
        </div>
      </div>
      {!stopping && (
        <div className="game-launch-metrics">
          {timed ? (
            <span role="timer">
              <Clock3 aria-hidden size={15} />
              Прошло <b>{timed[2]}</b>
            </span>
          ) : (
            <QueueClock created={job.created} />
          )}
          {timed?.[3] && (
            <span>
              <HardDrive aria-hidden size={15} />
              {timed[3]}
            </span>
          )}
        </div>
      )}
      <div className="game-launch-activity" role="progressbar" aria-label={phase} />
    </section>
  );
}
