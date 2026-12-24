import { useState } from 'react';
import { ArrowLeftRight, ChevronLeft, ChevronRight } from 'lucide-react';
import type { Report } from '../analytics/AnalyticsPanel';
import { gameLabel } from './GameLabels';
import { hours } from '../analytics/AnalyticsOverview';

const metrics = [
  ['activeSeconds', 'Активное время'],
  ['runningSeconds', 'Время работы'],
  ['observedStarts', 'Запуски'],
] as const;
type Metric = (typeof metrics)[number][0];
type Node = { id: string; label: string; total: number };
const rank = (a: Node, b: Node) =>
  b.total - a.total || a.label.localeCompare(b.label, 'ru', { numeric: true });
export function GameLinks({ rows }: { rows: Report['gameStations'] }) {
  const [metric, measure] = useState<Metric>('activeSeconds'),
    [reverse, flip] = useState(false);
  const [id, choose] = useState(''),
    [page, move] = useState(0);
  const sources = new Map<string, Node & { links: Map<string, Node> }>();
  for (const row of rows) {
    const n = row[metric];
    if (!Number.isFinite(n) || n <= 0) continue;
    const from = reverse ? row.id : row.game,
      to = reverse ? row.game : row.id;
    const entry = sources.get(from) ?? {
      id: from,
      label: reverse ? row.name : gameLabel(row.game),
      total: 0,
      links: new Map<string, Node>(),
    };
    entry.total += n;
    const target = entry.links.get(to) ?? {
      id: to,
      label: reverse ? gameLabel(row.game) : row.name,
      total: 0,
    };
    target.total += n;
    entry.links.set(to, target);
    sources.set(from, entry);
  }
  const choices = [...sources.values()].sort(rank);
  const root = sources.get(id) ?? choices[0];
  const all = root ? [...root.links.values()].sort(rank) : [];
  const at = Math.max(0, Math.min(page, Math.ceil(all.length / 7) - 1));
  const selected = all.slice(at * 7, at * 7 + 7);
  const display = (n: number) => (metric === 'observedStarts' ? String(n) : hours(n));
  function select(next: string) {
    choose(next);
    move(0);
  }
  return (
    <section className="panel game-links">
      <div className="section-heading">
        <h2>{reverse ? 'Игры на станции' : 'Станции по игре'}</h2>
        <div className="segment-list">
          {metrics.map(([key, label]) => (
            <button
              type="button"
              key={key}
              aria-pressed={metric === key}
              onClick={() => {
                measure(key);
                move(0);
              }}
            >
              {label}
            </button>
          ))}
        </div>
        <button
          type="button"
          className="secondary"
          onClick={() => {
            flip(!reverse);
            select('');
          }}
        >
          <ArrowLeftRight size={16} /> {reverse ? 'По играм' : 'По ПК'}
        </button>
      </div>
      {!root ? (
        <p>Нет наблюдений по этому показателю за выбранный период.</p>
      ) : (
        <>
          <div className="graph-workbench">
            <div className="graph-sources" role="group" aria-label={reverse ? 'Компьютеры' : 'Игры'}>
              {choices.map((x) => (
                <button type="button" key={x.id} aria-pressed={root.id === x.id} onClick={() => select(x.id)}>
                  <span>{x.label}</span>
                  <small>{display(x.total)}</small>
                </button>
              ))}
            </div>
            <div className="graph-root">
              <strong>{root.label}</strong>
              <b>{display(root.total)}</b>
              <small>
                {reverse ? 'Игр' : 'ПК'} · {all.length}
              </small>
            </div>
            <svg aria-hidden="true" viewBox="0 0 300 350" preserveAspectRatio="none">
              {selected.map((x, i) => {
                const y = ((i + 0.5) * 350) / selected.length;
                return (
                  <path
                    key={x.id}
                    d={'M0 175 C130 175,165 ' + y + ',300 ' + y}
                    fill="none"
                    strokeWidth={2 + (17 * x.total) / all[0].total}
                    stroke={i % 2 ? '#7ce4d3' : '#bb9fff'}
                    opacity={0.35 + (0.55 * x.total) / all[0].total}
                  />
                );
              })}
            </svg>
            <div className="graph-targets">
              {selected.map((x) => (
                <button
                  className="secondary"
                  type="button"
                  key={x.id}
                  title={reverse ? 'Показать станции с этой игрой' : 'Показать игры на этом ПК'}
                  onClick={() => {
                    flip(!reverse);
                    select(x.id);
                  }}
                >
                  <b>{x.label}</b>
                  <span>{display(x.total)}</span>
                  <small>
                    {((100 * x.total) / root.total).toLocaleString('ru-RU', { maximumFractionDigits: 1 })} %
                  </small>
                </button>
              ))}
            </div>
          </div>
          <div className="section-heading">
            <small>
              Толщина линии показывает величину показателя. Проценты отражают долю от суммы для «{root.label}
              ».
            </small>
            {all.length > 7 && (
              <div className="toolbar">
                <button
                  className="secondary"
                  disabled={!at}
                  aria-label="Предыдущие связи"
                  onClick={() => move(at - 1)}
                >
                  <ChevronLeft size={16} />
                </button>
                <span>
                  {at * 7 + 1}–{at * 7 + selected.length} из {all.length}
                </span>
                <button
                  className="secondary"
                  disabled={(at + 1) * 7 >= all.length}
                  aria-label="Следующие связи"
                  onClick={() => move(at + 1)}
                >
                  <ChevronRight size={16} />
                </button>
              </div>
            )}
          </div>
        </>
      )}
    </section>
  );
}
