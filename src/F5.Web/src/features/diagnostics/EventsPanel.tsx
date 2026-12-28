import { useResource, type PageProps, useFleet } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { timing } from '../../config/runtime';
import { Sections } from '../../shared/charts/Timeline';
import './diagnostic-view.css';
import { DataTable } from '../../shared/ui/DataTable';
import { SelectField, choices } from '../../shared/ui/WorkspaceUi';
import { useState } from 'react';
import { StationSelect, date } from '../../shared/stations/TelemetryUi';
import { recoveryTitle, type StationEvent as EventRow } from './recoveryEvents';
interface StationIssue {
  id: string;
  stationId: string;
  component: string;
  at: string;
  receivedAt: string;
  severity: string;
  code: string;
  jobId: string | null;
  recommendation: string;
}
interface ServerIssue {
  id: string;
  at: string;
  severity: string;
  code: string;
  component: string;
  context: string;
  errorId: string | null;
  status: number | null;
  recommendation: string;
}
interface ServerIssues {
  entries: ServerIssue[];
  droppedSinceStart: number;
  retentionDays: number;
  maxEntries: number;
}
interface Worker {
  name: string;
  state: string;
  changedAt: string;
  failureCount: number;
  lastFailureAt: string | null;
  lastCode: string | null;
  recommendation: string | null;
}
type Issue = StationIssue | ServerIssue;
const titles: Record<string, string> = {
  'worker-started': 'Исполнитель автоматизации запущен',
  'worker-stopped': 'Исполнитель автоматизации остановлен',
  'worker-job-started': 'Исполнитель принял задание',
  'worker-verified': 'Установочный пакет проверен',
  'worker-job-completed': 'Исполнитель завершил задание',
  'worker-review': 'Требуется ручная проверка автоматизации',
  'rgb-restore-board-failed': 'Плата · MSI Center и OpenRGB не восстановили цвет',
  'rgb-restore-dram-failed': 'Память · MSI Center и OpenRGB не восстановили цвет',
  'chrome-driver-ready': 'ChromeDriver готов к работе',
  'chrome-driver-failed': 'Не удалось подготовить ChromeDriver',
  'rgb-sdk-failed': 'Не удалось подготовить SDK Logitech или Visual C++',
  'rgb-sdk-reboot': 'Visual C++ · нужна перезагрузка',
  'rgb-package-failed': 'Подготовка OpenRGB или PawnIO не завершена',
  'rgb-pawn-reboot': 'PawnIO · нужна перезагрузка',
  'rgb-switch-failed': 'Не удалось переключить подсветку ПК',
  'rgb-mouse-failed': 'G HUB · не удалось изменить цвет мыши',
  'rgb-restore-mouse-failed': 'Не удалось восстановить цвет мыши за 3 попытки',
  'rgb-keyboard-failed': 'Redragon · не удалось изменить цвет клавиатуры',
  'rgb-restore-keyboard-failed': 'Redragon · не удалось восстановить цвет клавиатуры',
  'rgb-storage-failed': 'Ошибка сохранения настроек подсветки',

  'heartbeat-registration-rejected': 'Сервер отклонил регистрацию',
  'heartbeat-transport-failed': 'Нет ответа от сервера',
  'updater-failed': 'Не удалось обновить клиент',
  'component-spool-delivery-failed': 'Не подтверждена доставка событий',
  'ipc-upstream-failed': 'Служба не передала данные',
  'realtime-unavailable': 'Канал уведомлений недоступен',
  API_RESPONSE_FAILURE: 'Ошибка ответа API',
  NAS_NETWORK_FAILED: 'Нет связи с NAS',
};
function IssueList({ items, names }: { items: Issue[]; names: Map<string, string> }) {
  const groups = new Map<string, Issue[]>();
  for (const x of items) {
    const key = JSON.stringify([
      x.severity,
      x.component,
      x.code,
      x.recommendation,
      'stationId' in x ? x.stationId : [x.context, x.status],
    ]);
    const group = groups.get(key) ?? [];
    group.push(x);
    groups.set(key, group);
  }
  const ordered = Array.from(groups, ([key, events]) => {
    events.sort((a, b) => Date.parse(b.at) - Date.parse(a.at));
    return { key, events, latest: events[0] };
  }).sort((a, b) => Date.parse(b.latest.at) - Date.parse(a.latest.at));
  return (
    <>
      <small>
        Групп · {groups.size}　Событий · {items.length} из последних 100
      </small>
      {ordered.map(({ key, events, latest: x }) => (
        <article className="issue-card" data-level={x.severity} key={key}>
          <header>
            <strong>
              {'stationId' in x ? (names.get(x.stationId) || x.stationId) + ' · ' + x.component : x.component}
            </strong>
            <b>{x.severity === 'error' ? 'Ошибка' : 'Предупреждение'}</b>
            <time>{date(x.at)}</time>
          </header>
          <h3>{eventTitle(x.code)}</h3>
          {'context' in x && (
            <small>
              {x.context} {x.status && '· HTTP ' + x.status}
            </small>
          )}
          <p>{x.recommendation}</p>
          <details>
            <summary>История · {events.length}</summary>
            <small>
              {'stationId' in x ? x.severity : x.component} / {x.code}
            </small>
            {events.map((e) => (
              <div key={e.id}>
                {date(e.at)} ·{' '}
                {'receivedAt' in e
                  ? 'Получено ' + date(e.receivedAt) + (e.jobId ? ' · Задание ' + e.jobId : '')
                  : 'ID ' + (e.errorId || e.id)}
              </div>
            ))}
          </details>
        </article>
      ))}
    </>
  );
}
export function DiagnosticsPanel(props: PageProps) {
  const stations = useFleet<Station>(props),
    fleet = stations.data || [];
  const [station, setStation] = useState(''),
    [component, setComponent] = useState(''),
    [severity, setSeverity] = useState('');
  const stationIssues = useResource<StationIssue[]>(
    '/diagnostics/stations?' +
      new URLSearchParams({
        limit: '100',
        ...(station ? { stationId: station } : {}),
        ...(component ? { component } : {}),
        ...(severity ? { severity } : {}),
      }),
    props,
    timing.poll.background,
  );
  const server = useResource<ServerIssues>(
    '/diagnostics/errors?limit=100' + (severity ? '&severity=' + severity : ''),
    props,
    timing.poll.background,
  );
  const workers = useResource<Worker[]>('/diagnostics/workers', props, timing.poll.background);
  const names = new Map(fleet.map((s) => [s.id, s.name]));
  const [view, setView] = useState('Станции');
  const local = view === 'Станции',
    background = view === 'Фоновые задачи';
  const current = local ? stationIssues : background ? workers : server;
  const items = local ? stationIssues.data : server.data?.entries;
  return (
    <section className="panel diagnostic-view">
      <h2>Централизованная диагностика</h2>
      <Sections
        label="Источник диагностики"
        items={['Станции', 'Сервер', 'Фоновые задачи']}
        value={view}
        onChange={setView}
      />
      {local && (
        <>
          {stations.error && <p role="alert">{stations.error}</p>}
          {stations.data && (
            <div className="diagnostic-counts">
              <span>На связи · {fleet.filter((s) => s.online && s.serviceOnline).length}</span>
              <span>Только Service · {fleet.filter((s) => !s.online && s.serviceOnline).length}</span>
              <span>Только Agent · {fleet.filter((s) => s.online && !s.serviceOnline).length}</span>
              <span>Нет связи · {fleet.filter((s) => !s.online && !s.serviceOnline).length}</span>
            </div>
          )}
        </>
      )}
      {!background && (
        <div className="toolbar">
          {local && (
            <>
              <StationSelect
                history
                stations={fleet}
                label="Станция"
                empty="Все ПК"
                value={station}
                onChange={setStation}
                disabled={!!stations.error}
              />
              <SelectField
                label="Компонент"
                value={component}
                onChange={setComponent}
                options={[
                  { value: '', label: 'Все' },
                  ...['agent', 'service', 'worker', 'updater'].map((x) => ({ value: x, label: x })),
                ]}
              />
            </>
          )}
          <SelectField
            label="Уровень"
            value={severity}
            onChange={setSeverity}
            options={choices([
              ['', 'Все'],
              ['warning', 'Предупреждения'],
              ['error', 'Ошибки'],
            ])}
          />
        </div>
      )}
      {current.error && <p role="alert">{current.error}</p>}
      {current.loading && <p>Загрузка…</p>}
      {background ? (
        <>
          <small>Сбои с запуска сервера. Работа задачи не гарантирует доступность зависимости.</small>
          <div className="worker-cards">
            {workers.data?.map((x) => (
              <article key={x.name} className="issue-card" data-level={x.failureCount ? 'warning' : 'ok'}>
                <header>
                  <strong>{x.name}</strong>
                  <b>{x.state}</b>
                </header>
                <small>
                  С {date(x.changedAt)} · Сбоев {x.failureCount}
                </small>
                {x.lastCode && (
                  <div>
                    {x.lastCode} · {date(x.lastFailureAt)}
                  </div>
                )}
                {x.recommendation && <p>{x.recommendation}</p>}
              </article>
            ))}
          </div>
          {workers.data?.length === 0 && <p>Нет фоновых задач.</p>}
        </>
      ) : (
        <>
          {!local && server.data && (
            <small>
              Хранение · {server.data.retentionDays} дней, до {server.data.maxEntries} событий. Потеряно с
              запуска · {server.data.droppedSinceStart}.
            </small>
          )}
          {items &&
            (items.length ? <IssueList items={items} names={names} /> : <p>Нет событий по фильтру.</p>)}
        </>
      )}
    </section>
  );
}
function eventTitle(code: string) {
  const step = code.match(/^worker-step-([1-9]|[1-3]\d|40)$/);
  if (step) return 'Шаг автоматизации №' + step[1];
  if (code === 'download-suspected-cheat') return 'Подозрение на чит в загрузках';
  if (code === 'download-alert-dismissed') return 'Отметка о загрузке снята';
  return recoveryTitle(code) || titles[code] || code;
}
export function EventsPanel(props: PageProps) {
  const fleet = useFleet<Station>(props),
    [id, setId] = useState(() => {
      const station = new URLSearchParams(location.hash.split('?')[1]).get('pc') ?? '';
      return /^[a-f0-9]{32}$/i.test(station) ? station : '';
    }),
    [limit, setLimit] = useState(200),
    [query, setQuery] = useState(''),
    [source, setSource] = useState('');
  const data = useResource<EventRow[]>(
    (id ? '/agents/' + encodeURIComponent(id) + '/events' : '/events') + '?limit=' + limit,
    props,
    timing.poll.operations,
  );
  const rows = data.data || [],
    sources = [...new Set(rows.map((x) => x.source))].sort();
  const visible = rows.filter(
    (x) =>
      (!source || source === x.source) &&
      [x.code, eventTitle(x.code), x.source, x.jobId || ''].some((v) =>
        v.toLowerCase().includes(query.toLowerCase()),
      ),
  );
  return (
    <div className="settings-stack">
      <section className="panel">
        <div className="section-heading">
          <div>
            <h2>Журнал событий</h2>
            <p>События сервера и отдельных ПК за последние семь дней.</p>
          </div>
        </div>
        <div className="toolbar">
          <StationSelect
            history
            stations={fleet.data || []}
            label="Источник"
            value={id}
            empty="Сервер"
            onChange={(v) => {
              setId(v);
              setSource('');
            }}
            disabled={!!fleet.error}
          />
          <SelectField
            label="Компонент"
            value={source}
            onChange={setSource}
            options={[{ value: '', label: 'Все' }, ...sources.map((s) => ({ value: s, label: s }))]}
          />
          <SelectField
            label="Лимит"
            value={String(limit)}
            onChange={(v) => setLimit(Number(v))}
            options={[100, 200, 500, 1000, 2000].map((n) => ({ value: String(n), label: String(n) }))}
          />
          <input
            aria-label="Поиск событий"
            placeholder="Код или ID задания"
            value={query}
            onChange={(e) => setQuery(e.target.value)}
          />
        </div>
        {(data.error || fleet.error) && <p role="alert">{data.error || fleet.error}</p>}
        {data.loading ? (
          <p role="status">Загрузка…</p>
        ) : (
          <>
            <DataTable listOnly columns={['Время', 'Компонент', 'Код', 'Задание']}>
              {visible.map((x, i) => (
                <tr key={x.id + i}>
                  <td>{date(x.at)}</td>
                  <td>{x.source}</td>
                  <td title={x.code}>{eventTitle(x.code)}</td>
                  <td>{x.jobId || '—'}</td>
                </tr>
              ))}
            </DataTable>
            {!visible.length && <p>Нет событий по фильтру.</p>}
          </>
        )}
      </section>
    </div>
  );
}
