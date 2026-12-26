import { useEffect, useState } from 'react';
import { timing } from '../../config/runtime';
import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { date, number } from '../../shared/stations/TelemetryUi';
import './station-activity-hint.css';

type HintState = 'likely-occupied' | 'likely-idle' | 'unknown';
interface Hint {
  id: string;
  name: string;
  state: HintState;
  reason: string;
  usageAt: string | null;
  hardwareAt: string | null;
  validUntil: string | null;
  samples: number;
  spanSeconds: number;
  cpuPeak: number | null;
  gpuPeak: number | null;
}
interface Report { at: string; page: number; total: number; pageSize: number; rows: Hint[] }
const labels: Record<HintState, string> = {
  'likely-occupied': 'Вероятно занят', 'likely-idle': 'Вероятно простаивает', unknown: 'Неизвестно',
};
const reasons: Record<string, string> = {
  'foreground-game': 'Распознана активная игра в переднем плане',
  'low-stable-load': 'Низкая стабильная нагрузка; сейчас известная игра и активное приложение не наблюдаются',
  'connection-incomplete': 'Нет полной связи с Agent и Service',
  'usage-stale': 'Нет свежего отчёта об активности',
  'desktop-unavailable': 'Рабочий стол недоступен или заблокирован',
  'hardware-missing': 'Нет измерений оборудования',
  'hardware-stale': 'Измерения оборудования устарели',
  'load-missing': 'Неполные измерения CPU/GPU',
  'game-without-active-foreground': 'Игра наблюдается, но нет активной игры на переднем плане',
  'foreground-app': 'Приложение на переднем плане, занятость неясна',
  'insufficient-history': 'Недостаточно непрерывных измерений за несколько минут',
  'load-not-low-stable': 'Нагрузка высокая или нестабильная, причина неизвестна',
};

/** An independent read-only view. Nothing here participates in station selection or scheduling. */
export function StationActivityHint({ stationId, ...props }: PageProps & { stationId: string }) {
  const [open, setOpen] = useState(false);
  return <section className="panel station-activity-hint">
    <details open={open} onToggle={(event) => setOpen(event.currentTarget.open)}>
      <summary>Предполагаемая занятость ПК</summary>
      <p>Ориентир по уже имеющейся телеметрии, не данные LANGAME. Не подтверждает свободное место или разрешение на обновление, перезапуск, бронирование и расчёт оплаты. AFK, браузер и фоновая работа могут исказить оценку; проверьте место лично.</p>
      {open && <ActivityRows key={stationId} stationId={stationId} {...props} />}
    </details>
  </section>;
}
function ActivityRows({ stationId, ...props }: PageProps & { stationId: string }) {
  const [page, setPage] = useState(0);
  const resource = useResource<Report>('/analytics/station-activity?' + new URLSearchParams({ page: String(page), ...(stationId ? { id: stationId } : {}) }), props, timing.poll.operations);
  const report = resource.data;
  // Use elapsed monotonic time since receipt, not the operator PC's wall clock.
  const [receipt, setReceipt] = useState<{ report: Report; start: number } | null>(null);
  const [tick, setTick] = useState(0);
  useEffect(() => {
    if (!report) return;
    const start = performance.now();
    setReceipt({ report, start });
    setTick(start);
    const update = () => setTick(performance.now());
    const timer = window.setInterval(update, 1000);
    document.addEventListener('visibilitychange', update);
    return () => { window.clearInterval(timer); document.removeEventListener('visibilitychange', update); };
  }, [report]);
  const elapsed = receipt?.report === report ? Math.max(0, tick - receipt.start) : Infinity;
  // Include a small response-age allowance; expired data must never look live.
  const asOf = Date.parse(report?.at || '') + elapsed + 2000;
  return <>
    <div className="toolbar station-activity-toolbar">
      <span>{report ? 'Сводка на ' + date(report.at) : 'Сводка ещё не получена'}</span>
      <button className="secondary" type="button" onClick={resource.refresh}>Обновить</button>
    </div>
    {resource.error && <p role="alert">Не удалось получить свежую оценку: {resource.error}</p>}
    {resource.loading && !report && <p role="status">Чтение телеметрии…</p>}
    {report && !report.rows.length && <p>Нет зарегистрированных станций.</p>}
    {report && report.rows.length > 0 && <div className="station-activity-table" role="region" aria-label="Оценки станций" tabIndex={0}>
      <table>
        <thead><tr><th scope="col">Станция</th><th scope="col">Оценка и причина</th><th scope="col">Измерения нагрузки</th><th scope="col">Последние отчёты</th></tr></thead>
        <tbody>{report.rows.map(row => {
          const expired = !!resource.error || !Number.isFinite(asOf) || elapsed > 20000 ||
            (row.state !== 'unknown' && (!row.validUntil || !Number.isFinite(Date.parse(row.validUntil)) || asOf > Date.parse(row.validUntil)));
          const state = expired ? 'unknown' : row.state;
          return <tr key={row.id}>
            <th scope="row">{row.name}</th>
            <td><strong className="station-activity-state" data-state={state}>{labels[state]}</strong><small>{expired ? 'Оценка устарела или обновление не удалось' : reasons[row.reason] || 'Причина не определена'}</small></td>
            <td><span>Пик CPU {number(row.cpuPeak, '%')} · GPU {number(row.gpuPeak, '%')}</span><small>{row.samples} замеров · {number(row.spanSeconds / 60, ' мин')}</small></td>
            <td><span>Активность: {date(row.usageAt)}</span><small>Нагрузка: {date(row.hardwareAt)}</small></td>
          </tr>;
        })}</tbody>
      </table>
    </div>}
    {report && report.total > report.pageSize && <nav aria-label="Страницы оценок" className="toolbar station-activity-toolbar">
      <button type="button" className="secondary" disabled={report.page === 0 || resource.loading} onClick={() => setPage(report.page - 1)}>Назад</button>
      <span>Страница {report.page + 1} из {Math.ceil(report.total / report.pageSize)} · {report.total} ПК</span>
      <button type="button" className="secondary" disabled={(report.page + 1) * report.pageSize >= report.total || resource.loading} onClick={() => setPage(report.page + 1)}>Далее</button>
    </nav>}
  </>;
}
