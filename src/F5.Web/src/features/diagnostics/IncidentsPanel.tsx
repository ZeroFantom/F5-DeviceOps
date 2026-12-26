import { useResource, type PageProps, useFleet } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { timing } from '../../config/runtime';
import { downloadJson } from '../../shared/files/download';
import { useEffect, useState } from 'react';
import { Download, Info, Monitor, Search, SlidersHorizontal, TriangleAlert } from 'lucide-react';
import { DataTable } from '../../shared/ui/DataTable';
import { Pagination } from '../../shared/ui/AdminUi';
import { SelectField } from '../../shared/ui/WorkspaceUi';
import { StationSelect, date } from '../../shared/stations/TelemetryUi';
import { PeripheralFindings } from '../hardware/peripherals/PeripheralFindings';
import {
  EventTime,
  EventType,
  EventProcess,
  JobAttribution,
  events,
  hex,
  origins,
  type RestartDetail,
} from './RestartDetails';
import { stationFromHash } from '../stations/StationWorkspace';

interface Row {
  stationId: string;
  stationName: string;
  detail: RestartDetail;
}
interface PeripheralReport {
  rows: {
    stationId: string;
    stationName: string;
    evidence: {
      at: string;
      kind: string;
      device?: string | null;
      errorCode?: number | null;
      jobId?: string | null;
      findings?: { key: string; state: string }[] | null;
    };
  }[];
  total: number;
}
interface Coverage {
  stations: number;
  missing: number;
  stale: number;
  limited: number;
}
interface Report {
  rows: Row[];
  total: number;
  limit: number;
  offset: number;
  from: string;
  coverage?: Coverage;
  affectedStations?: number;
  wmiRequests?: number;
  linkedJobs?: number;
}
const stationInLink = () => {
  const id = stationFromHash();
  return /^[a-f0-9]{32}$/.test(id) ? id : '';
};
const emptyFilter = { kind: '', origin: '', process: '', reason: '' };
const eventChoices = [
  { value: '', label: 'Все события' },
  ...Object.entries(events).map(([value, label]) => ({ value, label: value + ' · ' + label })),
];
const originChoices = [
  { value: '', label: 'Все источники' },
  ...Object.entries(origins).map(([value, label]) => ({ value, label })),
];
const rangeChoices = [
  { value: '1', label: '24 часа' },
  { value: '3', label: '3 дня' },
  { value: '7', label: '7 дней' },
];

// Local-only support extract. Deliberately omit club names, station IDs, operator names,
// arbitrary process names, job IDs, user-entered reasons and command results.
function saveReport(report: Report) {
  const pcs = new Map<string, number>();
  const rows = report.rows.map(({ stationId, detail }) => {
    if (!pcs.has(stationId)) pcs.set(stationId, pcs.size + 1);
    const e = detail.evidence;
    return {
      pc: pcs.get(stationId),
      at: e.at,
      bootAt: e.bootAt,
      eventId: e.eventId,
      process:
        e.process && ['wmiprvse.exe', 'shutdown.exe', 'winlogon.exe', 'svchost.exe'].includes(e.process)
          ? e.process
          : e.process
            ? 'other'
            : null,
      reason: e.reasonCode == null ? null : hex(e.reasonCode),
      bugCheck: e.bugCheckCode == null ? null : hex(e.bugCheckCode),
      linkedToJob: !!detail.jobState,
    };
  });
  const payload = {
    from: report.from,
    offset: report.offset,
    total: report.total,
    coverage: report.coverage,
    rows,
  };
  downloadJson('F5-incidents-' + (report.offset + 1) + '.json', payload);
}
function CoverageLine({ report: r }: { report: Report }) {
  const c = r.coverage;
  if (!c || !c.stations)
    return <p className="incident-hint">Период с {date(r.from)}. Нет данных об охвате журнала.</p>;
  const gaps = c.missing + c.stale + c.limited;
  return (
    <details className={'incident-help' + (gaps ? ' has-gaps' : '')}>
      <summary>
        {gaps ? <TriangleAlert size={15} /> : <Info size={15} />}
        {gaps
          ? 'Неполные данные по ' + gaps + ' из ' + c.stations + ' ПК'
          : 'Фоновая проверка журнала охватила ' + c.stations + ' ПК'}
        <span>С {date(r.from)}</span>
      </summary>
      <p>
        Нет отчёта · {c.missing}. Старше 20 минут или часы расходятся · {c.stale}. Короткая история,
        неизвестное начало или лимит выборки · {c.limited}.
      </p>
      <p>
        Охват считается по фоновым проверкам System для выбранных ПК и периода. Фильтры событий на него не
        влияют. За семь дней сохраняется до 500 записей на ПК. При обрыве связи часть событий может
        потеряться.
      </p>
    </details>
  );
}
export function IncidentsPanel(props: PageProps) {
  const fleet = useFleet<Station>(props, 30000);
  const [id, setId] = useState(stationInLink),
    [days, setDays] = useState('7'),
    [limit, setLimit] = useState(50);
  const [page, setPage] = useState(0),
    [peripheralPage, setPeripheralPage] = useState(0);
  const [filter, setFilter] = useState(emptyFilter);
  const [process, setProcess] = useState(''),
    [reason, setReason] = useState(''),
    [validation, setValidation] = useState('');
  const [expanded, setExpanded] = useState(false);
  const { kind, origin } = filter;
  function station(value: string) {
    setId(value);
    setPage(0);
    setPeripheralPage(0);
    const hash = '#incidents' + (value ? '?pc=' + encodeURIComponent(value) : '');
    if (location.hash !== hash) history.replaceState(history.state, '', hash);
  }
  function period(value: string) {
    setDays(value);
    setPage(0);
    setPeripheralPage(0);
  }
  useEffect(() => {
    const change = () => {
      if (location.hash.split('?')[0] === '#incidents') station(stationInLink());
    };
    window.addEventListener('hashchange', change);
    return () => window.removeEventListener('hashchange', change);
  }, []);
  function change(patch: Partial<typeof filter>) {
    setFilter((old) => ({ ...old, ...patch }));
    setPage(0);
  }
  function clear() {
    change(emptyFilter);
    setProcess('');
    setReason('');
    setValidation('');
    setExpanded(false);
  }
  function apply() {
    const name = process.trim().toLowerCase(),
      code = reason.trim();
    if (name && !/^[a-z0-9_.-]{1,128}\.exe$/.test(name)) {
      setValidation('Введите только имя файла с расширением .exe.');
      return;
    }
    if (code && (!/^(?:0x[a-f0-9]{1,8}|[0-9]{1,10})$/i.test(code) || Number(code) > 4294967295)) {
      setValidation('Введите код от 0 до 4294967295 или до восьми цифр после 0x.');
      return;
    }
    setValidation('');
    change({ process: name, reason: code ? String(Number(code)) : '', kind: name || code ? '1074' : kind });
  }
  const common = { days, ...(id ? { id } : {}) };
  const query = new URLSearchParams({ ...common, limit: String(limit), offset: String(page * limit) });
  if (kind) query.set('eventId', kind);
  if (origin) query.set('origin', origin);
  if (filter.process) query.set('process', filter.process);
  if (filter.reason) query.set('reasonCode', filter.reason);
  const data = useResource<Report>('/incidents?' + query.toString(), props, timing.poll.background),
    r = data.data;
  const peripheralQuery = new URLSearchParams({
    ...common,
    limit: '50',
    offset: String(peripheralPage * 50),
  });
  const peripheral = useResource<PeripheralReport>(
      '/peripheral-incidents?' + peripheralQuery.toString(),
      props,
      timing.poll.background,
    ),
    pr = peripheral.data;
  useEffect(() => {
    if (r && page > 0 && page * limit >= r.total) setPage(Math.max(0, Math.ceil(r.total / limit) - 1));
  }, [r, page, limit]);
  useEffect(() => {
    if (pr && peripheralPage > 0 && peripheralPage * 50 >= pr.total)
      setPeripheralPage(Math.max(0, Math.ceil(pr.total / 50) - 1));
  }, [pr, peripheralPage]);
  const [lastTotal, setLastTotal] = useState(0);
  const [lastPeripheralTotal, setLastPeripheralTotal] = useState(0);
  useEffect(() => { if (r) setLastTotal(r.total); }, [r]);
  useEffect(() => { if (pr) setLastPeripheralTotal(pr.total); }, [pr]);
  const wmi = filter.process === 'wmiprvse.exe';
  const active = !!(kind || origin || filter.process || filter.reason);
  return (
    <div className="settings-stack incident-workspace">
      <section className="panel incident-overview">
        <div className="section-heading">
          <div>
            <h2>Перезагрузки Windows</h2>
            <p>Одна перезагрузка может оставить несколько записей.</p>
          </div>
        </div>
        <div className="incident-filters">
          <StationSelect stations={fleet.data || []} all history value={id} onChange={station} />
          <SelectField label="Период" value={days} onChange={period} options={rangeChoices} />
          <SelectField
            label="Событие"
            value={kind}
            onChange={(v) => {
              if (v !== '1074') {
                setProcess('');
                setReason('');
                setValidation('');
                change({ kind: v, process: '', reason: '' });
              } else change({ kind: v });
            }}
            options={eventChoices}
          />
          <SelectField
            label="Источник задания"
            value={origin}
            onChange={(v) => change({ origin: v })}
            options={originChoices}
          />
        </div>
        <div className="incident-tools">
          <button
            className="secondary"
            aria-pressed={wmi}
            onClick={() => {
              if (wmi) {
                change({ kind: filter.reason ? '1074' : '', process: '' });
                setProcess('');
                setValidation('');
                return;
              }
              change({ kind: '1074', process: 'wmiprvse.exe' });
              setProcess('wmiprvse.exe');
              setReason(filter.reason ? hex(Number(filter.reason)) : '');
              setValidation('');
            }}
          >
            Запросы WMI
          </button>
          <button
            className="secondary"
            aria-expanded={expanded}
            aria-controls="incident-search"
            onClick={() => setExpanded(!expanded)}
          >
            <SlidersHorizontal size={15} />
            Процесс и код
          </button>
          {!expanded && filter.process && !wmi && <code>{filter.process}</code>}
          {!expanded && filter.reason && <code>{hex(Number(filter.reason))}</code>}
          {active && (
            <button className="secondary" onClick={clear}>
              Сбросить фильтры событий
            </button>
          )}
        </div>
        <div id="incident-search" hidden={!expanded}>
          <form
            className="incident-search"
            onSubmit={(e) => {
              e.preventDefault();
              apply();
            }}
          >
            <label>
              Имя процесса
              <input
                type="text"
                value={process}
                maxLength={132}
                placeholder="wmiprvse.exe"
                onChange={(e) => setProcess(e.target.value)}
              />
            </label>
            <label>
              Код причины User32
              <input
                type="text"
                value={reason}
                maxLength={10}
                placeholder="0x50001"
                onChange={(e) => setReason(e.target.value)}
              />
            </label>
            <button type="submit">
              <Search size={16} />
              Применить
            </button>
          </form>
          {validation && <p role="alert">{validation}</p>}
        </div>
        {(data.error || fleet.error) && (
          <p role="alert">
            {data.error || fleet.error}
            {r && ' Показана последняя полученная выборка.'}
          </p>
        )}
          <>
            <dl className="incident-totals">
              <div>
                <dt>Всего записей</dt>
                <dd>{r?.total ?? '—'}</dd>
              </div>
              <div>
                <dt>ПК с событиями</dt>
                <dd>{r?.affectedStations ?? '—'}</dd>
              </div>
              <div>
                <dt>Запросов WMI</dt>
                <dd>{r?.wmiRequests ?? '—'}</dd>
              </div>
              <div>
                <dt>Связано с заданиями F5</dt>
                <dd>{r?.linkedJobs ?? '—'}</dd>
              </div>
            </dl>
            <div className="incident-coverage-slot">{r ? <CoverageLine report={r} /> : <p className="incident-hint">{data.loading ? 'Загрузка данных об охвате…' : 'Нет данных об охвате.'}</p>}</div>
          </>
      </section>
      <section className="panel incident-results" aria-busy={data.loading}>
        <div className="section-heading">
          <h3>События Windows</h3>
          <button
            className="secondary"
            disabled={!r?.rows.length || !!data.error || data.loading}
            onClick={() => r && saveReport(r)}
          >
            <Download size={15} />
            Сводка страницы
          </button>
        </div>
        <>
            {(wmi || r?.rows.some((x) => x.detail.evidence.process === 'wmiprvse.exe')) && (
              <p className="incident-wmi">
                <Info size={16} />
                <span>
                  wmiprvse.exe — посредник WMI. Возможный инициатор указан при единственном совпадении по
                  времени с локальным запросом выключения или перезагрузки.
                </span>
              </p>
            )}
            <DataTable
                listOnly
                paged
                pageKey={query.toString()}
                loading={data.loading && !r}
                emptyLabel={data.error ? 'Отчёт недоступен.' : 'По выбранным условиям записей нет. Проверьте период и доступность журнала.'}
                columns={['Время записи', 'Станция', 'Событие', 'Процесс', 'Задание F5']}
              >
                {r?.rows.map((x) => {
                  const e = x.detail.evidence;
                  return (
                    <tr key={x.stationId + ':' + e.provider + ':' + e.recordId + ':' + e.at}>
                      <td>
                        <EventTime event={e} />
                      </td>
                      <td>
                        <a className="incident-pc" href={'#stations?pc=' + encodeURIComponent(x.stationId)}>
                          <Monitor size={14} />
                          {x.stationName}
                        </a>
                      </td>
                      <td>
                        <EventType event={e} />
                      </td>
                      <td>
                        <EventProcess event={e} />
                      </td>
                      <td>
                        <JobAttribution detail={x.detail} />
                      </td>
                    </tr>
                  );
                })}
              </DataTable>

            <div className="incident-paging">
              <SelectField
                label="На странице"
                value={String(limit)}
                options={[10, 25, 50, 100, 200].map((n) => ({ label: String(n), value: String(n) }))}
                onChange={(v) => {
                  setLimit(Number(v));
                  setPage(0);
                }}
              />
              <Pagination
                label="Страницы событий Windows"
                page={page}
                size={limit}
                total={r?.total ?? lastTotal}
                disabled={!r}
                onPage={setPage}
              />
            </div>
            <details className="incident-help">
              <summary>Как читать отчёт и что попадает в сводку</summary>
              <p>
                1074 фиксирует запрос. Время событий 41 и 6008 может отличаться от времени сбоя. Время запуска
                относится к загрузке Windows, при которой появилась запись. Связь с заданием F5 проверяется по
                его ID и времени.
              </p>
              <p>
                В JSON попадает только текущая страница. Вместо названий ПК используются номера. Имена
                сотрудников, тексты заданий и их ID исключены. Сохраняются время, коды событий и стандартные
                имена процессов Windows.
              </p>
            </details>
          </>
      </section>
      <section className="panel incident-results peripheral-history">
        <h3>Инциденты периферии</h3>
        <p>
          Здесь действуют только фильтры станции и периода. Показаны повторные ошибки устройств и замечания
          оператора.
        </p>
        {peripheral.error && <p role="alert">{peripheral.error}</p>}
          <>
              <DataTable listOnly paged pageKey={peripheralQuery.toString()} loading={peripheral.loading && !pr}
                emptyLabel={peripheral.error ? 'Отчёт недоступен.' : 'За выбранный период замечаний нет.'}
                columns={['Время', 'ПК', 'Свидетельство', 'Детали']}>
                {pr?.rows.map((x, i) => (
                  <tr key={x.stationId + ':' + x.evidence.at + ':' + i}>
                    <td>{date(x.evidence.at)}</td>
                    <td>{x.stationName}</td>
                    <td>
                      {x.evidence.kind === 'operator-issue'
                        ? 'Замечания оператора'
                        : 'Повторный код ошибки PnP'}
                    </td>
                    <td>
                      {x.evidence.device || 'Локальный тест'}
                      {x.evidence.errorCode != null && <div>Код PnP: {x.evidence.errorCode}</div>}
                      <PeripheralFindings findings={x.evidence.findings} />
                    </td>
                  </tr>
                ))}
              </DataTable>
            {((pr?.total ?? lastPeripheralTotal) > 50) && (
              <Pagination
                label="Страницы инцидентов периферии"
                page={peripheralPage}
                size={50}
                total={pr?.total ?? lastPeripheralTotal}
                disabled={!pr}
                onPage={setPeripheralPage}
              />
            )}
          </>
      </section>
    </div>
  );
}
