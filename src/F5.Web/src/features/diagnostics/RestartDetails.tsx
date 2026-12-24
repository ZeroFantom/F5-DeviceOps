import { date } from '../../shared/stations/TelemetryUi';

export interface Evidence {
  recordId: number;
  at: string;
  provider: string;
  eventId: number;
  process?: string | null;
  jobId?: string | null;
  eventProcessId?: number | null;
  wmiClientPid?: number | null;
  wmiClientProcess?: string | null;
  bugCheckCode?: number | null;
  reasonCode?: number | null;
  bootAt?: string | null;
}
export interface RestartDetail {
  evidence: Evidence;
  origin?: string | null;
  actor?: string | null;
  jobState?: string | null;
  restartConsent?: string | null;
  restartReason?: string | null;
  jobResult?: string | null;
}
export const events: Record<number, string> = {
  41: 'Некорректное завершение',
  6008: 'Неожиданное выключение',
  1074: 'Запрос выключения или перезагрузки',
  1001: 'Отчёт о системной ошибке',
};
export const origins: Record<string, string> = {
  telegram: 'Telegram',
  'admin-api': 'Веб / REST',
  'local-service': 'Локальная служба',
  unknown: 'Не установлен',
};
const jobs: Record<string, string> = {
  delivered: 'Доставлено',
  completed: 'Выполнено',
  failed: 'Ошибка',
  declined: 'Отклонено',
};
export const hex = (code: number) => '0x' + code.toString(16).toUpperCase();

export function EventType({ event: e }: { event: Evidence }) {
  return (
    <div className="restart-type">
      <span className="restart-id" data-kind={e.eventId}>
        {e.eventId}
      </span>
      <span>{events[e.eventId] || e.provider}</span>
      {e.bugCheckCode != null && e.bugCheckCode !== 0 && (
        <strong>BugCheck: {'0x' + e.bugCheckCode.toString(16).toUpperCase().padStart(8, '0')}</strong>
      )}
      {e.reasonCode != null && <strong>Код причины {hex(e.reasonCode)}</strong>}
    </div>
  );
}

export function EventTime({ event: e }: { event: Evidence }) {
  return (
    <>
      <time dateTime={e.at}>{date(e.at)}</time>
      {e.bootAt && (
        <small className="cell-detail">
          Запуск Windows <br />
          {date(e.bootAt)}
        </small>
      )}
    </>
  );
}

export function EventProcess({ event: e }: { event: Evidence }) {
  if (e.eventId !== 1074) return <>—</>;
  const wmi = e.process === 'wmiprvse.exe';
  return (
    <div className="restart-process">
      {wmi && e.wmiClientPid && (
        <>
          <small>Возможный инициатор WMI</small>
          <code>
            {e.wmiClientProcess || 'Имя неизвестно'} · PID {e.wmiClientPid}
          </code>
        </>
      )}
      <code>{e.process || 'Процесс неизвестен'}</code>
      {e.eventProcessId && <small>PID события · {e.eventProcessId}</small>}
      {wmi && !e.wmiClientPid && <small>Инициатор WMI неизвестен</small>}
    </div>
  );
}

export function JobAttribution({ detail: x }: { detail: RestartDetail }) {
  return (
    <>
      {x.jobState ? (
        <>
          <strong>{origins[x.origin || 'unknown'] || 'Не установлен'}</strong>
          {x.actor && <div>{x.actor}</div>}
          <div>{jobs[x.jobState] || x.jobState}</div>
          {x.restartConsent && (
            <div>{x.restartConsent === 'urgent' ? 'Срочная перезагрузка' : 'Запрос согласия'}</div>
          )}
        </>
      ) : (
        <span className="cell-detail">Связь с F5 не установлена</span>
      )}
      {(x.evidence.jobId || x.restartReason || x.jobResult) && (
        <details className="restart-job">
          <summary>Детали задания</summary>
          {x.evidence.jobId && <code>{x.evidence.jobId}</code>}
          {x.restartReason && <p>{x.restartReason}</p>}
          {x.jobResult && <p>{x.jobResult}</p>}
        </details>
      )}
    </>
  );
}
