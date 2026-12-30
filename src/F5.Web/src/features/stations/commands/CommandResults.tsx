import { ArrowUpRight } from 'lucide-react';
import type { Ref } from 'react';
import { date } from '../../../shared/stations/TelemetryUi';
import { GameLaunchStatus } from '../../games/GameLaunchStatus';
import { CancelJobButton, gameLaunch, Progress } from '../JobProgress';
import { inProgress, jobStatus } from '../jobs';
import type { BatchResult, CancelJob, Job, Pc } from '../types';
import { BatchProgress } from './BatchProgress';
import { names } from './catalog';
import { resolveOutcome } from './outcomes';

export interface CommandReceipt {
  form: string;
  command: string;
  receivedAt: string;
  rows: BatchResult[];
}

interface Props {
  receipt: CommandReceipt;
  stations: readonly Pc[];
  fresh: boolean;
  awaiting: Readonly<Record<string, string>>;
  busy: boolean;
  cancel?: CancelJob;
  onOpen: (id: string) => void;
  heading: Ref<HTMLHeadingElement>;
}

function mouseSetup(first: Job, job?: Job) {
  if (first.state !== 'completed') {
    return inProgress(first) ? 'Проверка G HUB перед подсветкой мыши' : 'Подсветка мыши не запускалась';
  }
  return 'G HUB · ' + (first.result || 'Проверка завершена') +
    (job ? ' · Подсветка мыши ' + first.mouseAfterGHub?.color : ' · Не удалось подтвердить задание подсветки');
}

function JobDetail({ job }: { job: Job }) {
  return (
    <>
      {gameLaunch(job) ? (
        <GameLaunchStatus job={job} />
      ) : inProgress(job) && (
        <>
          {job.progress && job.progress !== job.result && <p className="job-result">{job.progress}</p>}
          <Progress job={job} />
        </>
      )}
      {job.result && <p className="job-result">{job.result}</p>}
    </>
  );
}

/** Подсказка дополняет короткий код, если сервер не прислал более точное объяснение. */
const guidance = new Map([
  ['busy', 'Проверьте активное задание в карточке ПК.'],
  ['release-applying', 'Дождитесь завершения обновления F5 на станции.'],
  ['offline', 'Проверьте подключение агента.'],
  ['service-offline', 'Проверьте подключение службы F5.'],
  ['unknown', 'Перед повтором проверьте историю команд на ПК.'],
  ['uncertain', 'Перед повтором проверьте историю команд на ПК.'],
]);

/** Сохраняет порядок квитанций и показывает действия только для актуальных станций. */
export function CommandResults({ receipt, stations, fresh, awaiting, busy, cancel, onOpen, heading }: Props) {
  const byId = new Map(stations.map((station) => [station.id, station]));
  const { command, rows, receivedAt } = receipt;
  const entries = rows.map((row) => {
    const station = byId.get(row.id);
    const { state, job, first } = resolveOutcome(
      row, command, station?.jobs || [], fresh, awaiting[row.id] === row.jobId,
    );
    const detail = row.detail || (!job && !first && guidance.get(state));
    return {
      id: row.id,
      name: station?.name,
      jobId: row.jobId,
      command,
      state,
      label: job && jobStatus(job),
      detail: (
        <>
          {detail && <small>{detail}</small>}
          {first?.mouseAfterGHub && <small>{mouseSetup(first, job)}</small>}
          {state === 'queued' && !job && <small>Ожидаем запись задания в истории</small>}
          {job && <JobDetail job={job} />}
        </>
      ),
      actions: fresh && station && (
        <>
          {job && <CancelJobButton station={station} job={job} cancel={cancel} compact={rows.length > 1} />}
          <button type="button" className="secondary batch-open" disabled={busy}
            aria-label={'Открыть ПК · ' + station.name} onClick={() => onOpen(station.id)}>
            Открыть ПК <ArrowUpRight size={14} aria-hidden />
          </button>
        </>
      ),
    };
  });
  return (
    <section className="settings-card batch-results" aria-label="Результат отправки">
      <div className="batch-heading">
        <h3 ref={heading} tabIndex={-1}>Результат отправки</h3>
        <small>{names.get(command)} · Ответ получен {date(receivedAt)}</small>
      </div>
      <BatchProgress key={receivedAt} rows={entries} />
    </section>
  );
}
