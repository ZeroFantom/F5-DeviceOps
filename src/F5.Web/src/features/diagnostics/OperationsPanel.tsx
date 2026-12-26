import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { timing } from '../../config/runtime';
import { useEffect, useState } from 'react';
import { AlertCircle, CheckCircle2, Clock3, HelpCircle, Search } from 'lucide-react';
import { Pagination } from '../../shared/ui/AdminUi';
import { SelectField } from '../../shared/ui/WorkspaceUi';
import { date } from '../../shared/stations/TelemetryUi';
import { DataTable } from '../../shared/ui/DataTable';
import './operations.css';

interface Operation {
  id: string;
  kind: string;
  stage: string;
  percent: number | null;
  status: string;
  updated: string;
}
interface History {
  rows: Operation[];
  total: number;
  offset: number;
  limit: number;
  counts: Record<string, number>;
}
const statuses: Record<string, string> = {
  running: 'В работе',
  completed: 'Завершено',
  failed: 'Ошибка',
  unknown: 'Исход неизвестен',
};
const icons: Record<string, typeof Clock3> = {
  running: Clock3,
  completed: CheckCircle2,
  failed: AlertCircle,
  unknown: HelpCircle,
};
const kinds: Record<string, string> = {
  'remote-deployment': 'Удалённое развёртывание',
  'langame-vpn-toggle': 'Отправка переключения VPN',
  'storage-init': 'Настройка хранилища',
  'storage-browse': 'Чтение каталога',
  'storage-mkdir': 'Создание папки',
  'storage-upload': 'Загрузка файла',
  'storage-download': 'Скачивание файла',
};
const options = [
  { value: '', label: 'Все типы' },
  ...Object.entries(kinds).map(([value, label]) => ({ value, label })),
];

export function OperationsPanel(props: PageProps) {
  const [status, setStatus] = useState(''),
    [kind, setKind] = useState('');
  const [input, setInput] = useState(''),
    [query, setQuery] = useState('');
  const [limit, setLimit] = useState(50),
    [page, setPage] = useState(0);
  useEffect(() => {
    if (input.trim() === query) return;
    const timer = window.setTimeout(() => {
      setQuery(input.trim());
      setPage(0);
    }, 350);
    return () => window.clearTimeout(timer);
  }, [input, query]);
  const params = new URLSearchParams({ limit: String(limit), offset: String(page * limit) });
  if (status) params.set('status', status);
  if (kind) params.set('kind', kind);
  if (query) params.set('query', query);
  const result = useResource<History>('/operations/history?' + params, props, timing.poll.job),
    report = result.data;
  useEffect(() => {
    if (report && page > 0 && report.total <= page * limit)
      setPage(Math.max(0, Math.ceil(report.total / limit) - 1));
  }, [report, page, limit]);
  const total = report && Object.values(report.counts).reduce((sum, n) => sum + n, 0);
  // Keep only count metadata in the viewport while fetching a different page.
  // Never reuse prior page rows for actions under the new query.
  const [lastTotal, setLastTotal] = useState(0);
  const [lastUnknown, setLastUnknown] = useState(0);
  useEffect(() => { if (report) { setLastTotal(report.total); setLastUnknown(report.counts.unknown || 0); } }, [report]);

  const reset = () => {
    setStatus('');
    setKind('');
    setInput('');
    setQuery('');
    setPage(0);
  };
  return (
    <section className="panel operation-history" aria-busy={result.loading}>
      <div className="section-heading">
        <div>
          <h2>Операции сервера</h2>
          <p>
            История развёртывания и работы с хранилищем. Сервер не повторяет прерванные операции
            автоматически.
          </p>
        </div>
      </div>
      <div className="operation-filters">
        <label>
          Поиск по истории
          <span>
            <Search size={16} />
            <input
              aria-label="Поиск операций"
              type="search"
              maxLength={100}
              placeholder="Тип, этап или ID"
              value={input}
              onChange={(e) => setInput(e.target.value)}
            />
          </span>
        </label>
        <SelectField
          label="Тип операции"
          value={kind}
          onChange={(v) => {
            setKind(v);
            setPage(0);
          }}
          options={options}
        />
        <SelectField
          label="На странице"
          value={String(limit)}
          onChange={(v) => {
            setLimit(Number(v));
            setPage(0);
          }}
          options={[10, 25, 50, 100, 200].map((n) => ({ value: String(n), label: String(n) }))}
        />
      </div>
      <div className="operation-counts" role="group" aria-label="Статус операции">
        {Object.entries({ '': 'Все', ...statuses }).map(([key, title]) => {
          const Icon = icons[key];
          return (
            <button
              key={key}
              type="button"
              className="secondary"
              aria-pressed={status === key}
              data-status={key}
              onClick={() => {
                setStatus(key);
                setPage(0);
              }}
            >
              {Icon && <Icon size={15} />} {title}{' '}
              <strong>{(key ? report?.counts[key] : total) ?? '—'}</strong>
            </button>
          );
        })}
        {(status || input || kind) && (
          <button className="secondary" onClick={reset}>
            Сбросить
          </button>
        )}
      </div>
      {result.error && (
        <p role="alert">
          {result.error}
          {report && ' Показана последняя полученная страница.'}
        </p>
      )}
      {(report?.counts.unknown ?? lastUnknown) > 0 && (!status || status === 'unknown') && (
        <p className="operation-warning">
          <HelpCircle size={16} />
          После перезапуска сервера часть результатов неизвестна. Проверьте состояние ПК или хранилища перед
          повторной попыткой.
        </p>
      )}
      <DataTable listOnly paged pageKey={params.toString()} loading={result.loading && !report}
        emptyLabel={result.error ? 'Отчёт недоступен.' : status || query || kind ? 'Нет операций по фильтру.' : 'В журнале пока нет операций.'}
        columns={['Обновление', 'Операция', 'Статус', 'Этап']}>
                {report?.rows.map((x) => (
                  <tr key={x.id}>
                    <td>
                      <time dateTime={x.updated}>{date(x.updated)}</time>
                    </td>
                    <td>
                      <strong>{kinds[x.kind] || x.kind}</strong>
                      <code>{x.id}</code>
                    </td>
                    <td>
                      <span className="operation-status" data-status={x.status}>
                        {statuses[x.status] || x.status}
                      </span>
                      {x.status === 'running' && (
                        <div className="operation-progress">
                          <progress aria-label="Прогресс операции" max={100} value={x.percent ?? undefined} />
                          {x.percent != null && x.percent + '%'}
                        </div>
                      )}
                    </td>
                    <td>{x.stage}</td>
                  </tr>
                ))}
      </DataTable>
      <Pagination label="Страницы операций" page={page} size={limit} total={report?.total ?? lastTotal}
        onPage={setPage} disabled={!report} />

    </section>
  );
}
