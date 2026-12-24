import { type PageProps } from '../../../shared/hooks/useResource';
import { askConfirm } from '../../../shared/ui/ActionDialog';
import { DataTable } from '../../../shared/ui/DataTable';
import { useEffect, useRef, useState } from 'react';
import { writeAdmin, ApiError, messageOf } from '../../../shared/api/api';
import { bytes, date } from '../../../shared/stations/TelemetryUi';
import './processes.css';

interface Process {
  pid: number;
  name: string;
  startedUtcTicks: string;
  memoryBytes: number;
  canClose: boolean;
}
interface StartupItem {
  id: string;
  name: string;
  source: string;
  enabled: boolean | null;
  canChange?: boolean;
  restriction?: string | null;
}
const sources: Record<string, string> = {
  run: 'Пользователь · Run',
  folder: 'Пользователь · папка автозагрузки',
  'machine-run': 'Все пользователи · Run',
  'machine-run32': 'Все пользователи · Run32',
  'common-folder': 'Все пользователи · папка автозагрузки',
  msix: 'Пользователь · пакет MSIX',
};
const limits: Record<string, string> = {
  shared: 'Общая запись Windows',
  package: 'Приложение объявило запуск. Проверьте состояние в параметрах Windows.',
  unknown: 'Формат отметки Windows не распознан',
  protected: 'Системная или неподтверждённая программа',
  unverified: 'Не подтверждены путь, параметры запуска или подпись',
  session: 'Нужен свободный рабочий стол и разрешение агента',
  folder: 'Файлы и ярлыки доступны для просмотра',
  access: 'Нет доступа к отметке автозагрузки',
};
function editable(item: StartupItem) {
  return (
    (item.source === 'run' ||
      (item.source === 'machine-run' && item.name.toLowerCase() === 'logitech g hub')) &&
    item.enabled != null &&
    item.canChange === true &&
    !item.restriction
  );
}
interface Snapshot {
  serverNow?: string;
  localAt?: number;
  startup?: StartupItem[] | null;
  at: string | null;
  processes: Process[];
  result: string | null;
  pending: boolean;
}
interface Props extends PageProps {
  pcId: string;
  pcName: string;
  online: boolean;
  startup?: boolean;
}
interface Lease {
  id: string;
  pending: Promise<void> | null;
  latest: Snapshot | null;
  closing: boolean;
}
const lifetime = 12_000;
function fresh(data: Snapshot | null) {
  if (!data?.at) return false;
  const age = Date.now() - (data.localAt ?? Date.parse(data.at));
  return age >= -lifetime && age < lifetime;
}
function closable(p: Process) {
  return (
    p.canClose === true &&
    Number.isSafeInteger(p.pid) &&
    p.pid > 0 &&
    typeof p.startedUtcTicks === 'string' &&
    /^[1-9]\d{0,18}$/.test(p.startedUtcTicks)
  );
}

export function ProcessesPanel({ pcId, pcName, online, session, onExpire, startup = false }: Props) {
  const lease = useRef<Lease | null>(null);
  const [running, setRunning] = useState(false),
    [busy, setBusy] = useState(false),
    [data, setData] = useState<Snapshot | null>(null);
  const [error, setError] = useState(''),
    [query, setQuery] = useState(''),
    [allowedOnly, setAllowedOnly] = useState(false);
  const path = '/agents/' + encodeURIComponent(pcId) + '/process-view';
  function release() {
    const l = lease.current;
    lease.current = null;
    if (!l) return;
    // Finish the in-flight renewal first so it cannot re-open a released view.
    const end = () => writeAdmin(path + '/stop', session, { leaseId: l.id }).catch(() => {});
    void (l.pending || Promise.resolve()).then(end, end);
  }
  function stop() {
    release();
    setRunning(false);
    setData(null);
    setBusy(false);
    setQuery('');
    setAllowedOnly(false);
  }
  useEffect(() => {
    const hidden = () => {
      if (document.hidden) stop();
      else if (startup) start();
    };
    document.addEventListener('visibilitychange', hidden);
    return () => {
      document.removeEventListener('visibilitychange', hidden);
      release();
    };
  }, [pcId, session, online, startup]);
  useEffect(() => {
    if (!online) stop();
    else if (startup) start();
  }, [online, startup, pcId, session]);
  useEffect(() => {
    if (!data?.at || !fresh(data)) return;
    // A hung refresh must not keep old process rows actionable.
    const timer = window.setTimeout(
      () => setData((previous) => (previous === data ? null : previous)),
      (data.localAt ?? Date.parse(data.at)) + lifetime - Date.now(),
    );
    return () => window.clearTimeout(timer);
  }, [data]);
  useEffect(() => {
    const current = lease.current;
    if (!running || !current) return;
    const poll = () => {
      if (lease.current !== current || current.pending || current.closing || document.hidden) return;
      current.pending = (async () => {
        try {
          const started = Date.now();
          const next = await writeAdmin<Snapshot>(path, session, {
            leaseId: current.id,
            startup: startup || undefined,
          });
          // Use the server's sample age and include the request round trip conservatively.
          if (next.at && next.serverNow)
            next.localAt = started - (Date.parse(next.serverNow) - Date.parse(next.at));
          if (lease.current !== current) return;
          current.latest = next;
          setData(next);
          setError('');
        } catch (e) {
          if (lease.current !== current) return;
          current.latest = null;
          setData(null);
          setError(messageOf(e));
          if (e instanceof ApiError && e.status === 401) {
            stop();
            onExpire();
          } else if (e instanceof ApiError && e.status === 409) stop();
        } finally {
          current.pending = null;
        }
      })();
    };
    poll();
    const timer = window.setInterval(poll, startup ? 2000 : 750);
    return () => window.clearInterval(timer);
  }, [running, pcId, session, onExpire]);
  function start() {
    if (lease.current || !online || document.hidden) return;
    const id = Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) =>
      b.toString(16).padStart(2, '0'),
    ).join('');
    lease.current = { id, pending: null, closing: false, latest: null };
    setError('');
    setData(null);
    setRunning(true);
  }
  async function close(p: Process) {
    const l = lease.current;
    if (!online || !l || l.closing || document.hidden || !closable(p) || !fresh(data) || data?.pending)
      return;
    l.closing = true;
    setBusy(true);
    setError('');
    try {
      if (l.pending) await l.pending;
      if (lease.current !== l || document.hidden) return;
      // A PID may have been reused between the click and the most recent refresh.
      const latest = l.latest;
      if (
        !fresh(latest) ||
        latest?.pending !== false ||
        !latest.processes.some(
          (row) =>
            row.pid === p.pid &&
            row.startedUtcTicks === p.startedUtcTicks &&
            row.name === p.name &&
            closable(row),
        )
      ) {
        setError('Список изменился. Выберите процесс ещё раз.');
        return;
      }
      if (
        !(await askConfirm(
          'Закрыть окно ' +
            p.name +
            ' (PID ' +
            p.pid +
            ') на ' +
            pcName +
            '? Несохранённые данные могут быть потеряны.',
        ))
      )
        return;
      if (lease.current !== l || document.hidden) return;
      if (!fresh(latest)) {
        setError('Список устарел. Дождитесь обновления.');
        return;
      }
      l.pending = writeAdmin<void>(path + '/close', session, {
        leaseId: l.id,
        pid: p.pid,
        startedUtcTicks: p.startedUtcTicks,
      });
      await l.pending;
      if (lease.current === l) {
        l.latest = { ...latest, pending: true, result: null };
        setData(l.latest);
      }
    } catch (e) {
      if (lease.current !== l) return;
      l.latest = null;
      setData(null);
      setError(messageOf(e));
      if (e instanceof ApiError && e.status === 401) {
        stop();
        onExpire();
      }
    } finally {
      l.pending = null;
      l.closing = false;
      if (lease.current === l) setBusy(false);
    }
  }
  const live = online && running && fresh(data),
    all = live && data ? data.processes : [];
  const text = query.trim().toLowerCase();
  async function toggle(item: StartupItem) {
    const current = lease.current;
    if (!current || current.closing || !live || data?.pending || !editable(item) || document.hidden) return;
    current.closing = true;
    setBusy(true);
    setError('');
    try {
      if (current.pending) await current.pending;
      if (lease.current !== current || document.hidden) return;
      const last = current.latest;
      if (
        !fresh(last) ||
        last?.pending !== false ||
        !last.startup?.some((x) => x.id === item.id && x.enabled === item.enabled && editable(x))
      ) {
        setError('Список изменился. Дождитесь обновления.');
        return;
      }
      if (item.source === 'machine-run') {
        if (
          !(await askConfirm(
            (item.enabled ? 'Отключить' : 'Включить') +
              ' автозагрузку Logitech G HUB для всех пользователей на ' +
              pcName +
              '?',
          ))
        )
          return;
        if (lease.current !== current || document.hidden) return;
        if (!fresh(last)) {
          setError('Список устарел. Дождитесь обновления.');
          return;
        }
      }
      current.pending = writeAdmin<void>(path + '/startup', session, {
        leaseId: current.id,
        id: item.id,
        enabled: !item.enabled,
      });
      await current.pending;
      if (lease.current === current) {
        current.latest = { ...last, pending: true, result: null };
        setData(current.latest);
      }
    } catch (e) {
      if (lease.current === current) {
        setError(messageOf(e));
        if (e instanceof ApiError && e.status === 401) {
          stop();
          onExpire();
        }
      }
    } finally {
      current.pending = null;
      current.closing = false;
      if (lease.current === current) setBusy(false);
    }
  }
  if (startup) {
    const entries = live ? data?.startup : null;
    const filtered = entries?.filter(
      (x) =>
        (!allowedOnly || editable(x)) &&
        (x.name + ' ' + (sources[x.source] || '')).toLowerCase().includes(text),
    );
    return (
      <section className="settings-card process-list">
        <header className="process-controls">
          <div>
            <h3>Автозагрузка · {pcName}</h3>
            <small>
              Изменения действуют со следующего входа в Windows. Запущенные приложения продолжат работать.
            </small>
          </div>
          <input
            type="search"
            aria-label="Поиск в автозагрузке"
            placeholder="Приложение или источник"
            value={query}
            onChange={(e) => setQuery(e.target.value)}
          />
          <button
            type="button"
            className="secondary"
            aria-pressed={allowedOnly}
            onClick={() => setAllowedOnly(!allowedOnly)}
          >
            Можно изменить
          </button>
        </header>
        {error && <p role="alert">{error}</p>}
        <small role="status">
          {!online
            ? 'Агент не в сети'
            : !running
              ? 'Просмотр остановлен'
              : !live
                ? 'Ожидаем ответ ПК'
                : data?.pending
                  ? 'Ожидаем подтверждение ПК'
                  : data?.result ||
                    (!entries
                      ? 'Нет данных. Проверьте версию агента Windows.'
                      : 'Обновлено · ' + date(data?.at))}
        </small>
        {!running && online && <button onClick={start}>Повторить подключение</button>}
        {entries && (
          <small>
            Показано {filtered?.length} из {entries.length} · можно изменить {entries.filter(editable).length}
            . До 256 записей. Задачи MSIX загружаются отдельно.
          </small>
        )}
        {filtered?.length === 0 && (
          <p>{entries?.length ? 'Нет записей по фильтру.' : 'Записи не обнаружены.'}</p>
        )}
        {filtered?.map((item) => (
          <div className="startup-item" key={item.id}>
            <div>
              <strong>{item.name}</strong>
              <small>{sources[item.source] || 'Неизвестный источник'}</small>
              {!editable(item) && (
                <small>
                  Только просмотр ·{' '}
                  {limits[item.restriction || ''] || 'Агент не подтвердил возможность изменения'}
                </small>
              )}
            </div>
            {!editable(item) ? (
              <span className="startup-state" data-on={item.enabled === true}>
                {item.enabled == null ? 'Состояние неизвестно' : item.enabled ? 'Включено' : 'Выключено'}
              </span>
            ) : (
              <button
                className="secondary"
                role="switch"
                aria-label={'Автозагрузка · ' + item.name}
                aria-checked={item.enabled === true}
                disabled={busy || !!data?.pending}
                onClick={() => void toggle(item)}
              >
                {item.enabled ? 'Включено' : 'Выключено'}
              </button>
            )}
          </div>
        ))}
      </section>
    );
  }
  const rows = all
    .filter(
      (p) =>
        (!allowedOnly || closable(p)) &&
        (p.name.toLowerCase().includes(text) || String(p.pid).includes(text)),
    )
    .sort((a, b) => Number(closable(b)) - Number(closable(a)) || b.memoryBytes - a.memoryBytes);
  return (
    <section className="settings-card process-list" aria-label={'Активные процессы · ' + pcName}>
      <header className="process-controls">
        <div>
          <h3>Активные процессы</h3>
          <strong>{pcName}</strong>
        </div>
        {running ? (
          <button type="button" className="secondary" onClick={stop}>
            Остановить просмотр
          </button>
        ) : (
          <button type="button" disabled={!online} onClick={start}>
            Начать просмотр
          </button>
        )}
      </header>
      {error && <p role="alert">{error}</p>}
      <small role="status">
        {!online
          ? 'Агент не в сети'
          : !running
            ? 'Просмотр завершится при уходе со страницы.'
            : !live
              ? 'Ожидаем свежий ответ агента'
              : data?.pending
                ? 'Закрытие выполняется'
                : data?.result || 'Обновлено · ' + date(data?.at)}
      </small>
      {running && (
        <>
          <div className="process-controls">
            <input
              type="search"
              aria-label="Поиск процесса"
              placeholder="Имя или PID"
              value={query}
              onChange={(e) => setQuery(e.target.value)}
            />
            <button
              type="button"
              className="secondary"
              aria-pressed={allowedOnly}
              onClick={() => setAllowedOnly(!allowedOnly)}
            >
              Можно закрыть
            </button>
          </div>
          {live && (
            <small>
              Показано {rows.length} из {all.length} · можно закрыть {all.filter(closable).length} · {pcName}
            </small>
          )}
          {live &&
            (rows.length ? (
              <DataTable listOnly initialSize={6} columns={['Процесс', 'Действие']}>
                {rows.map((p) => (
                  <tr key={p.pid + ':' + p.startedUtcTicks}>
                    <td>
                      <strong>{p.name}</strong>
                      <small>
                        PID {p.pid} · {bytes(p.memoryBytes)}
                      </small>
                    </td>
                    <td>
                      {closable(p) ? (
                        <button
                          type="button"
                          className="secondary"
                          aria-label={'Закрыть окно ' + p.name + ' · PID ' + p.pid}
                          disabled={busy || !!data?.pending}
                          onClick={() => void close(p)}
                        >
                          Закрыть окно
                        </button>
                      ) : (
                        <small>Только просмотр</small>
                      )}
                    </td>
                  </tr>
                ))}
              </DataTable>
            ) : (
              <p>{all.length ? 'Нет совпадений' : 'Нет процессов для показа'}</p>
            ))}
        </>
      )}
    </section>
  );
}
