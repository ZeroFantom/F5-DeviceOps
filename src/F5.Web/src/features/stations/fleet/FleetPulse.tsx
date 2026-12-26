import { Activity } from 'lucide-react';

type Counts = { full: number; service: number; agent: number; offline: number };
const parts = [
  ['full', 'Полная связь'],
  ['service', 'Только Service'],
  ['agent', 'Только Agent'],
  ['offline', 'Нет связи'],
] as const;

/** Current connection distribution; this is a snapshot, not inferred occupancy or history. */
export function FleetPulse({ counts, fresh, total }: { counts: Counts; fresh: boolean; total: number }) {
  const valid = fresh && total > 0 && parts.every(([key]) => Number.isSafeInteger(counts[key]) && counts[key] >= 0)
    && parts.reduce((sum, [key]) => sum + counts[key], 0) === total;
  let start = 0;
  return (
    <section className="fleet-pulse" aria-label="Срез связи парка" data-fresh={valid}>
      <div className="fleet-pulse-heading">
        <span className="fleet-pulse-symbol"><Activity size={21} aria-hidden="true" /></span>
        <div><h3>Сигнал парка</h3><p>{!fresh ? 'Нет свежего отчёта' : total === 0 ? 'Станции не зарегистрированы' : valid ? 'Текущий срез связи, не занятость' : 'Недостаточно данных'}</p></div>
        <strong>{valid ? counts.full : '—'} <small>/ {fresh ? total : '—'} ПК</small></strong>
      </div>
      <div className="fleet-pulse-graph">
        <svg viewBox="0 0 1000 18" preserveAspectRatio="none" role="img"
          aria-label={valid ? parts.map(([key,label]) => label + ': ' + counts[key]).join('; ') : 'Нет данных для распределения'}>
          <rect width="1000" height="18" rx="4" className="fleet-pulse-track" />
          {valid && parts.map(([key,label]) => {
            const width = counts[key] / total * 1000;
            const x = start; start += width;
            return width > 0 && <rect key={key} x={x} y="0" width={width} height="18" data-segment={key}><title>{label}: {counts[key]}</title></rect>;
          })}
        </svg>
        <div className="fleet-pulse-key">{parts.map(([key,label]) =>
          <span key={key} data-segment={key}><i aria-hidden="true"/>{label} <b>{valid ? counts[key] : '—'}</b></span>)}</div>
      </div>
    </section>
  );
}
