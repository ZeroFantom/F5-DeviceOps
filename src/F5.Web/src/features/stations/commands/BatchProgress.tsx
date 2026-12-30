import { useId, useState, type ReactNode } from 'react';
import { CircleCheck, CircleDashed, CircleHelp, CircleMinus, ListFilter, TriangleAlert } from 'lucide-react';
import { CopyText } from '../../../shared/ui/CopyText';
import { batchGroup, batchProgress, type BatchGroup } from './targets';
import { jobStates } from './catalog';
import './batch.css';

interface BatchEntry {
  id: string;
  name?: string;
  state: string;
  label?: string;
  jobId?: string | null;
  command?: string;
  detail?: ReactNode;
  actions?: ReactNode;
}

const groups = {
  done: { title: 'Готово', icon: CircleCheck, empty: 'Пока нет успешно завершённых заданий.' },
  pending: { title: 'В работе', icon: CircleDashed, empty: 'В очереди и в работе заданий нет.' },
  errors: { title: 'Сбои и отказы', icon: TriangleAlert, empty: 'Сбоев и отказов нет.' },
  skipped: { title: 'Пропущено', icon: CircleMinus, empty: 'Пропущенных ПК нет.' },
  unconfirmed: { title: 'Без итога', icon: CircleHelp, empty: 'Нет ПК с неизвестным результатом.' },
} as const satisfies Record<BatchGroup, { title: string; icon: typeof CircleCheck; empty: string }>;
const order = Object.keys(groups) as BatchGroup[];
const filters = ['total', ...order] as const;
type Filter = (typeof filters)[number];

/** Фильтр изменяет только видимые строки. Сводка и общий прогресс всегда относятся ко всей отправке. */
export function BatchProgress({ rows }: { rows: readonly BatchEntry[] }) {
  const [filter, setFilter] = useState<Filter>('total');
  const listId = useId();
  const counts = batchProgress(rows.map((row) => row.state));
  const { total, pending, unconfirmed } = counts;
  const settled = total - pending - unconfirmed;
  const visible = rows.filter((row) => filter === 'total' || batchGroup(row.state) === filter);
  const names = visible.map((row) => row.name);
  const summary = 'Обработано ' + settled + ' из ' + total + ' ПК';
  return (
    <>
      {total > 1 && (
        <div className="batch-overview">
          <div className="batch-track">
            <strong role="status">{summary}
              <span className="batch-a11y"> · {order.map((key) => groups[key].title + ' ' + counts[key]).join(', ')}</span>
            </strong>
            <div className="batch-meter" role="progressbar" aria-label="Общий прогресс"
              aria-valuenow={settled} aria-valuemax={total} aria-valuetext={summary}>
              {(['done', 'errors', 'skipped'] as const).map((group) =>
                counts[group] > 0 && (
                  <svg key={group} data-group={group} width={100 * counts[group] / total + '%'} height="100%"
                    aria-hidden="true"><rect width="100%" height="100%" fill="currentColor" /></svg>
                ),
              )}
            </div>
          </div>
          <div className="batch-tools">
            <div className="batch-counters" role="group" aria-label="Фильтр результатов">
              {filters.map((key) => {
                const { title, icon: Icon } = key === 'total' ? { title: 'Все', icon: ListFilter } : groups[key];
                return (
                  <button type="button" key={key} data-group={key} aria-pressed={filter === key}
                    aria-controls={listId} onClick={() => setFilter(key)}>
                    <Icon size={16} aria-hidden /> {title} <b>{counts[key]}</b>
                  </button>
                );
              })}
            </div>
            {names.length > 0 && names.every(Boolean) && (
              <div className="batch-copy">
                <CopyText className="secondary" text={names.join(', ')} caption="Скопировать имена"
                  label={'Скопировать имена видимых ПК · ' + names.length} />
              </div>
            )}
          </div>
        </div>
      )}
      <div id={listId} className="batch-outcomes" data-many={total >= 8} key={filter}
        tabIndex={0} role="region" aria-label="Результаты по станциям">
        {visible.length === 0 && filter !== 'total' && (
          <p role="status" className="batch-empty">{groups[filter].empty}</p>
        )}
        {visible.map((row) => {
          const group = batchGroup(row.state);
          const Icon = groups[group].icon;
          const label = row.label || (Object.hasOwn(jobStates, row.state) ? jobStates[row.state] : row.state);
          return (
            <article key={row.id} className="batch-result" data-state={row.state} data-group={group}
              data-station-id={row.id} data-job-id={row.jobId || undefined} data-command={row.command}>
              <p role={total === 1 ? 'status' : undefined}>
                <Icon size={17} aria-hidden />
                <span>{row.name || row.id} · {label}</span>
              </p>
              <div className="batch-description">{row.detail}</div>
              {row.actions && <div className="batch-actions">{row.actions}</div>}
            </article>
          );
        })}
      </div>
    </>
  );
}
