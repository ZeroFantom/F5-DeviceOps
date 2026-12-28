import { useEffect, useState } from 'react';
import { AlertTriangle, CheckCircle2, CircleHelp, Info, RefreshCw, ShieldAlert } from 'lucide-react';
import { ApiError, type Session } from '../../../shared/api/api';
import type { PageProps } from '../../../shared/hooks/useResource';
import { date } from '../../../shared/stations/TelemetryUi';
import { NavAction } from '../../../shared/ui/WorkspaceUi';
import { updateDiagnosis } from '../../deployment/updateDiagnosis';
import { recoveryHistory, recoveryTitle, type StationEvent } from '../../diagnostics/recoveryEvents';
import type { Pc } from '../types';
import { evidenceTimes, inspectStation, stationFindings, type Finding, type Inspection } from './checkup';
import './station-checkup.css';

const icons = { error: ShieldAlert, warning: AlertTriangle, info: Info, unknown: CircleHelp, ok: CheckCircle2 };
const requestTimeout = 12_000;
const reportLifetime = 60_000;

function FindingLine({ row }: { row: Finding }) {
  const Icon = icons[row.severity];
  return (
    <li data-level={row.severity}>
      <Icon aria-hidden size={18} />
      <div>
        <strong>{row.evidence}</strong>
        {row.observedAt && <small> · {date(row.observedAt)}</small>}
        <p>{row.action}</p>
      </div>
    </li>
  );
}

function RecoveryLog({ events, id }: { events: StationEvent[] | null; id: string }) {
  const rows = recoveryHistory(events ?? []);
  return (
    <details className="station-recovery-log">
      <summary>Журнал восстановления</summary>
      {!events ? <p>Журнал недоступен. Повторите проверку позже.</p> : rows.length ? (
        <ul>{rows.map((event) => (
          <li key={event.id}>
            <small>{date(event.at)} · {event.source}</small>
            <span>{recoveryTitle(event.code)}{event.jobId && ' · № ' + event.jobId.slice(0, 8)}</span>
          </li>
        ))}</ul>
      ) : <p>Событий восстановления среди последних 100 записей нет.</p>}
      <NavAction to={'#events?pc=' + encodeURIComponent(id)}>Все события ПК</NavAction>
    </details>
  );
}

function Result({ data, pc }: { data: Inspection; pc: Pc }) {
  const { report, releases, policy, transition, events } = data;
  const rows = stationFindings(pc, report);
  const update = updateDiagnosis({
    station: pc, releases, stale: !policy || !transition,
    decision: policy?.persistence?.decision, transition, now: Date.parse(report?.evaluatedAt ?? '') || Date.now(),
  });
  const Icon = icons[update.level];
  return (
    <>
      {!report && <p role="alert">Сервер не вернул отчёт по этому ПК. Показаны только доступные сведения.</p>}
      <div className="station-check-samples">
        {evidenceTimes(pc, report).map(({ label, state, at }) => (
          <div key={label}>
            <strong>{label}</strong>
            <small>{state}{at && ' · ' + date(at)}</small>
          </div>
        ))}
      </div>
      {rows.length ? (
        <div>
          <ul className="station-check-findings">{rows.slice(0, 3).map((row) => <FindingLine key={row.code} row={row} />)}</ul>
          {rows.length > 3 && (
            <details>
              <summary>Ещё рекомендаций · {rows.length - 3}</summary>
              <ul className="station-check-findings">{rows.slice(3).map((row) => <FindingLine key={row.code} row={row} />)}</ul>
            </details>
          )}
        </div>
      ) : report && <p>В доступных данных отклонений не обнаружено.</p>}
      <div className="station-check-update" data-level={update.level}>
        <Icon size={18} aria-hidden />
        <div><strong>Обновление F5 · {update.title}</strong><p>{update.next}</p></div>
        <NavAction to={'#releases?pc=' + encodeURIComponent(pc.id)}>Открыть обновления</NavAction>
      </div>
      <RecoveryLog events={events} id={pc.id} />
    </>
  );
}

interface Snapshot {
  data: Inspection;
  session: Session;
  station: string;
  expired: boolean;
}

/** Обрабатывает один запрос оператора. При переключении станции или сессии предыдущие ответы недоступны. */
export function StationCheckup({ pc, fresh, session, onExpire }: PageProps & { pc: Pc; fresh: boolean }) {
  const [revision, repeat] = useState(0);
  const [snapshot, setSnapshot] = useState<Snapshot | null>(null);
  const id = pc.id;
  useEffect(() => {
    const controller = new AbortController();
    let closed = false;
    const timeout = window.setTimeout(() => controller.abort(), requestTimeout);
    const expiry = window.setTimeout(() => setSnapshot((s) => s && { ...s, expired: true }), reportLifetime);
    inspectStation(id, session, controller.signal).then((data) => {
      if (!closed) setSnapshot({ data, station: id, session, expired: false });
    }).catch((error) => {
      if (!closed && error instanceof ApiError && error.status === 401) onExpire();
    }).finally(() => window.clearTimeout(timeout));
    return () => {
      closed = true;
      controller.abort();
      window.clearTimeout(timeout);
      window.clearTimeout(expiry);
    };
  }, [session, onExpire, id, revision]);

  const result = snapshot?.session === session && snapshot.station === id ? snapshot : null;
  const stale = result?.expired || !fresh;
  return (
    <section className="station-check" aria-label="Самодиагностика станции">
      <header>
        <div>
          <h3>Самодиагностика · {pc.name}</h3>
          <small role="status">{stale ? 'Данные устарели. Запросите новый отчёт.'
            : !result ? 'Сверяем отчёты станции…'
            : (result.data.report ? date(result.data.report.evaluatedAt) + ' · ' : '') + 'Проверка по отчётам без запуска команд'}</small>
        </div>
        <button type="button" className="secondary" disabled={!result}
          onClick={() => { setSnapshot(null); repeat((n) => n + 1); }}>
          <RefreshCw size={15} aria-hidden /> Проверить снова
        </button>
      </header>
      {result && !stale && <Result data={result.data} pc={pc} />}
    </section>
  );
}
