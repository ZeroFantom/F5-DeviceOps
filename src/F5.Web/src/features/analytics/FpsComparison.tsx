import { Activity, ArrowLeftRight, ChartNoAxesCombined, MonitorDot, TrendingDown } from 'lucide-react';
import { useState } from 'react';
import { date, number } from '../../shared/stations/TelemetryUi';
import { FeatureSwitch, SelectField } from '../../shared/ui/WorkspaceUi';
import './FpsComparison.css';

interface PerformanceStation {
  id: string;
  name: string;
  samples: number;
  fps: number | null;
  low1Fps: number | null;
  low01Fps: number | null;
  meanFrameMs: number | null;
  meanP99Ms: number | null;
  recentSamples: number;
  baselineSamples: number;
  recentFps: number | null;
  baselineFps: number | null;
  recentLow1: number | null;
  baselineLow1: number | null;
  fpsChangePercent: number | null;
  low1ChangePercent: number | null;
  status: 'insufficient' | 'possible-drop' | 'no-drop-detected' | 'no-data';
}
export interface PerformanceComparison {
  from: string;
  recentFrom: string;
  to: string;
  minimumSamples: number;
  stations: PerformanceStation[];
  availableGames?: { name: string; stations: number }[];
}

type Measured = PerformanceStation & { fps: number };
interface Props {
  game: string;
  interval: number;
  data: PerformanceComparison | null;
  error: string;
  active: string;
  onSelect: (id: string, reveal?: boolean) => void;
  expand: () => void;
  onGame: (game: string) => void;
  games: string[];
}

const valid = (value: number | null): value is number => value != null && Number.isFinite(value) && value > 0;
const change = (v: number | null) => (v == null ? '' : ' (' + (v > 0 ? '+' : '') + number(v, '%') + ')');

function Outcome({ left, right, minimum }: { left: Measured; right: Measured; minimum: number }) {
  const lead = (a: number, b: number) => {
    const pct = (100 * Math.abs(a - b)) / Math.min(a, b);
    return pct < 5 ? null : (a > b ? left : right).name + ' +' + number(pct, '%');
  };
  const enough = Math.min(left.samples, right.samples) >= minimum;
  const average = lead(left.fps, right.fps);
  const lows = valid(left.low1Fps) && valid(right.low1Fps) ? lead(left.low1Fps, right.low1Fps) : null;
  return (
    <div className="fps-outcome" role="status">
      <Activity size={17} aria-hidden="true" />
      {enough ? (
        <>
          <strong>{average ? average + ' по среднему FPS' : 'Разница в среднем FPS меньше 5 %'}</strong>
          {valid(left.low1Fps) && valid(right.low1Fps) && (
            <span>{lows ? lows + ' при просадках' : 'При просадках разница меньше 5 %'}</span>
          )}
        </>
      ) : (
        <span>Для уверенного сравнения нужно по {minimum} замеров на каждом ПК.</span>
      )}
    </div>
  );
}

function Metric({
  label,
  a,
  b,
  lower = false,
}: {
  label: string;
  a: number | null;
  b: number | null;
  lower?: boolean;
}) {
  if (!valid(a) || !valid(b)) return null;
  const max = Math.max(a, b);
  const side = (value: number, peer: number) => (
    <div className="fps-side">
      <strong data-leads={lower ? value < peer : value > peer}>{number(value)}</strong>
      <svg aria-hidden="true" width="100%" height="6">
        <rect width={(100 * value) / max + '%'} height="6" rx="3" />
      </svg>
    </div>
  );
  return (
    <div className="fps-metric">
      {side(a, b)}
      <span title={lower ? 'Меньше — лучше' : 'Больше — лучше'}>
        {label} {lower ? '↓' : '↑'}
      </span>
      {side(b, a)}
    </div>
  );
}

function History({ pc }: { pc: Measured }) {
  return (
    <div className="fps-history">
      <strong>
        {pc.name} ·{' '}
        {pc.status === 'possible-drop'
          ? 'Возможная просадка'
          : pc.status === 'no-drop-detected'
            ? 'Просадка не выявлена'
            : 'Мало данных'}
      </strong>
      <span>
        Замеры{' '}
        <b>
          {pc.baselineSamples} → {pc.recentSamples}
        </b>
      </span>
      {valid(pc.baselineFps) && valid(pc.recentFps) && (
        <span>
          Средний FPS{' '}
          <b>
            {number(pc.baselineFps)} → {number(pc.recentFps)}
            {change(pc.fpsChangePercent)}
          </b>
        </span>
      )}
      {valid(pc.baselineLow1) && valid(pc.recentLow1) && (
        <span>
          При просадках{' '}
          <b>
            {number(pc.baselineLow1)} → {number(pc.recentLow1)}
            {change(pc.low1ChangePercent)}
          </b>
        </span>
      )}
    </div>
  );
}

function Station({ pc, active, onSelect }: { pc: Measured; active: string; onSelect: Props['onSelect'] }) {
  const selected = pc.id === active;
  return (
    <>
      <div className="fps-sample">
        <strong>{number(pc.fps)}</strong> средний FPS
      </div>
      <div className="fps-tools">
        <button
          type="button"
          className="fps-station"
          aria-pressed={selected}
          onClick={() => onSelect(selected ? '' : pc.id, !selected)}
        >
          <ChartNoAxesCombined size={15} aria-hidden="true" /> График {pc.name}
        </button>
        <span>Замеры · {number(pc.samples)}</span>
        {pc.status === 'possible-drop' && (
          <span className="fps-warning">
            <TrendingDown size={14} aria-hidden="true" /> Возможная просадка
          </span>
        )}
      </div>
    </>
  );
}

function Pair({
  rows,
  active,
  onSelect,
  minimum,
}: {
  rows: Measured[];
  active: string;
  onSelect: Props['onSelect'];
  minimum: number;
}) {
  // Store station IDs instead of ranks so a telemetry refresh cannot swap the two sides.
  const [[first, second], setPair] = useState(() => {
    const primary = rows.find((x) => x.id === active) ?? rows[0];
    return [primary.id, rows.find((x) => x !== primary)!.id];
  });
  const a = rows.find((x) => x.id === first) ?? rows.find((x) => x.id !== second)!;
  const b = rows.find((x) => x.id === second && x !== a) ?? rows.find((x) => x !== a)!;
  const swap = () => setPair([b.id, a.id]);
  const options = rows.map((x) => ({
    value: x.id,
    label: x.name,
    detail:
      number(x.fps, ' FPS') +
      ' · ' +
      number(x.samples) +
      ' зам.' +
      (x.status === 'possible-drop' ? ' · Просадка' : ''),
  }));
  function pick(id: string, side: 0 | 1) {
    const current = side === 0 ? a : b,
      other = side === 0 ? b : a;
    if (id === other.id) {
      swap();
      return;
    }
    setPair(side === 0 ? [id, b.id] : [a.id, id]);
    if (active === current.id) onSelect(id);
  }
  return (
    <>
      <div className="fps-duet">
        <div className="fps-contender">
          <SelectField label="Первый ПК" value={a.id} onChange={(v) => pick(v, 0)} options={options} />
          <Station pc={a} active={active} onSelect={onSelect} />
        </div>
        <button
          type="button"
          className="secondary fps-swap"
          aria-label="Поменять ПК местами"
          title="Поменять ПК местами"
          onClick={swap}
        >
          <ArrowLeftRight size={17} />
        </button>
        <div className="fps-contender">
          <SelectField label="Второй ПК" value={b.id} onChange={(v) => pick(v, 1)} options={options} />
          <Station pc={b} active={active} onSelect={onSelect} />
        </div>
      </div>
      <Outcome left={a} right={b} minimum={minimum} />
      <div className="fps-metrics">
        <Metric label="FPS при просадках · 1 %" a={a.low1Fps} b={b.low1Fps} />
        <Metric label="Редкие просадки · 0,1 %" a={a.low01Fps} b={b.low01Fps} />
        <Metric label="Время кадра · мс" a={a.meanFrameMs} b={b.meanFrameMs} lower />
        <Metric label="Медленные кадры · мс" a={a.meanP99Ms} b={b.meanP99Ms} lower />
      </div>
      <details className="fps-breakdown">
        <summary>Изменения за период</summary>
        <div>
          <History pc={a} />
          <History pc={b} />
        </div>
      </details>
    </>
  );
}

export function FpsComparison({
  game,
  interval,
  data,
  error,
  active,
  onSelect,
  expand,
  onGame,
  games,
}: Props) {
  const [onlyDrops, setOnlyDrops] = useState(false);
  const measured = (data?.stations ?? []).filter((x): x is Measured => x.samples > 0 && valid(x.fps));
  const drops = measured.filter((x) => x.status === 'possible-drop');
  const rows = onlyDrops ? drops : measured;
  const single = rows.length === 1 ? rows[0] : null;
  const alternate = data?.availableGames?.find(
    (x) => x.name !== game && x.stations > rows.length && games.includes(x.name),
  );
  const missing = active && data?.stations.find((x) => x.id === active && !x.samples);
  return (
    <section className="panel fps-compare">
      <div className="fps-summary">
        <h3>Сравнение ПК · {game}</h3>
        {data && measured.length > 0 && (
          <div className="fps-filter">
            <span>
              С замерами · {measured.length} из {data.stations.length}
            </span>
            <FeatureSwitch label="Только с просадками" checked={onlyDrops} onChange={setOnlyDrops} />
            Только с просадками ({drops.length})
          </div>
        )}
      </div>
      {error && <p role="alert">{error}</p>}
      {!data && !error && <span role="status">Загрузка…</span>}
      {missing && rows.length > 0 && <small>На {missing.name} за этот период нет замеров.</small>}
      {data &&
        (rows.length >= 2 ? (
          <Pair
            key={String(onlyDrops)}
            rows={rows}
            active={active}
            onSelect={onSelect}
            minimum={data.minimumSamples}
          />
        ) : (
          <>
            {single && (
              <div className="fps-contender fps-single">
                <Station pc={single} active={active} onSelect={onSelect} />
                {valid(single.low1Fps) && (
                  <span>
                    При просадках · <strong>{number(single.low1Fps, ' FPS')}</strong>
                  </span>
                )}
                <details>
                  <summary>Изменения за период</summary>
                  <History pc={single} />
                </details>
              </div>
            )}
            <div className="fps-empty">
              <MonitorDot size={22} aria-hidden="true" />
              <div>
                <strong>
                  {onlyDrops
                    ? single
                      ? 'Просадка только на одном ПК'
                      : 'Станций с просадками нет.'
                    : single
                      ? 'Для сравнения нужен второй ПК'
                      : 'За этот период замеров нет.'}
                </strong>
                {!onlyDrops && !alternate && (
                  <small>
                    {interval < 168
                      ? 'Попробуйте более длинный интервал или другую игру.'
                      : 'Выберите другую игру или проверьте PresentMon на станциях.'}
                  </small>
                )}
              </div>
              {!onlyDrops && alternate && (
                <button type="button" className="secondary" onClick={() => onGame(alternate.name)}>
                  {alternate.name} · {alternate.stations} ПК
                </button>
              )}
              {onlyDrops ? (
                <button type="button" className="secondary" onClick={() => setOnlyDrops(false)}>
                  Показать все ПК
                </button>
              ) : (
                interval < 168 && (
                  <button type="button" className="secondary" onClick={expand}>
                    За 7 дней
                  </button>
                )
              )}
            </div>
          </>
        ))}
      {data && rows.length > 0 && (
        <details className="chart-notes">
          <summary>Как определяются просадки</summary>
          Сравниваем последнюю четверть периода с предыдущими тремя. Начиная с {date(data.recentFrom)}{' '}
          отмечаем падение среднего FPS или FPS у 1 % самых медленных кадров на 25 % и более. Для каждой части
          нужно не менее {data.minimumSamples} замеров. На частоту кадров влияют карта и настройки игры.
        </details>
      )}
    </section>
  );
}
