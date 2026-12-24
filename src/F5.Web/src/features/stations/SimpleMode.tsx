import { Activity, LayoutGrid, MonitorCheck, MonitorOff, Unplug } from 'lucide-react';

interface StatsProps {
  total: number;
  full: number;
  partial: number;
  offline: number;
  missing: number;
  fresh: boolean;
  filter: string;
  change: (filter: string) => void;
}
export function SimpleStats({ total, full, partial, offline, missing, fresh, filter, change }: StatsProps) {
  const values = [full, partial, offline];
  const metrics = [
    ['all', 'Все ПК', total, LayoutGrid, 'Все станции'],
    ['full', 'В сети', full, MonitorCheck, 'Все компоненты на связи'],
    ['partial', 'Частично', partial, Activity, 'Доступен только Agent или только Service'],
    ['offline', 'Офлайн', offline, MonitorOff, 'Нет связи со станцией'],
    ['disconnected', 'Отключены устройства', missing, Unplug, 'ПК с отключёнными устройствами'],
  ] as const;
  return (
    <div className="simple-stats" role="group" aria-label="Состояние парка">
      {metrics.map(([key, label, count, Icon, tip]) => (
        <button
          type="button"
          className="secondary"
          key={key}
          title={tip}
          data-metric={key}
          data-empty={!count}
          disabled={!fresh}
          aria-pressed={key === filter}
          onClick={() => change(key === filter ? 'all' : key)}
        >
          {key === 'all' && fresh && total > 0 ? (
            <svg width="29" height="29" viewBox="0 0 34 34" className="fleet-ring" aria-hidden>
              <g transform="rotate(-90 17 17)">
                {values.map((amount, i) => {
                  const pct = (100 * amount) / total,
                    offset = (100 * values.slice(0, i).reduce((a, b) => a + b, 0)) / total;
                  return (
                    amount > 0 && (
                      <circle
                        key={i}
                        pathLength="100"
                        cx="17"
                        cy="17"
                        r="13"
                        fill="none"
                        strokeWidth="5"
                        stroke={['#62d9aa', '#f1b067', '#e48488'][i]}
                        strokeDasharray={
                          Math.max(0.15, pct - (pct === 100 ? 0 : Math.min(1.7, pct * 0.15))) + ' 100'
                        }
                        strokeDashoffset={-offset}
                      />
                    )
                  );
                })}
              </g>
            </svg>
          ) : (
            <Icon aria-hidden size={19} />
          )}
          <span>{label}</span>
          <strong>{fresh ? count : '—'}</strong>
        </button>
      ))}
    </div>
  );
}
