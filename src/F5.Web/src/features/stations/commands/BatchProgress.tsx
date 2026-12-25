import { batchProgress } from './targets';
import './batch.css';

/** Показывает долю станций с итоговым статусом. Отказы и пропуски считаются отдельно. */
export function BatchProgress({ states }: { states: readonly string[] }) {
  const { total, done, pending, skipped, errors } = batchProgress(states);
  if (total < 2) return null;
  const settled = total - pending;
  return (
    <div className="batch-overview">
      <strong role="status">
        Обработано {settled} из {total} ПК
      </strong>
      <progress aria-label="Общий прогресс" value={settled} max={total} />
      <div className="batch-counters">
        <span data-tone="success">
          Успешно <b>{done}</b>
        </span>
        {pending > 0 && (
          <span>
            В работе <b>{pending}</b>
          </span>
        )}
        {skipped > 0 && (
          <span>
            Пропущено <b>{skipped}</b>
          </span>
        )}
        {errors > 0 && (
          <span data-tone="failure">
            Ошибки и отказы <b>{errors}</b>
          </span>
        )}
      </div>
    </div>
  );
}
