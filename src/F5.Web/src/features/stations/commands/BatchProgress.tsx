import { batchProgress } from './targets';
import './batch.css';

/** Progress represents settled stations, including refusals. Success has its own counter. */
export function BatchProgress({ states }: { states: readonly string[] }) {
  const { total, done, pending, skipped, errors } = batchProgress(states);
  if (total < 2) return null;
  return <div className="batch-overview">
    <strong role="status">Обработано {total-pending} из {total} ПК</strong>
    <progress aria-label="Общий прогресс" value={total-pending} max={total}/>
    <small>Успешно · {done}　В работе · {pending}{skipped ? '　Пропущено · ' + skipped : ''}{errors ? '　Ошибок и отказов · ' + errors : ''}</small>
  </div>;
}
