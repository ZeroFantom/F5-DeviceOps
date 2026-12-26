import { ChartModeSwitch, GroupedCharts, useDepth, Bar } from './ChartMode';
import { segments } from './chartGeometry';
import {
  Children,
  useContext,
  useId,
  useMemo,
  useEffect,
  useRef,
  useState,
  type ReactNode,
  type ReactElement,
  type PointerEvent,
} from 'react';
import * as Tabs from '@radix-ui/react-tabs';
import { ZoomIn, ZoomOut, RotateCcw, ChartNoAxesCombined } from 'lucide-react';

export function Sections({
  label,
  items,
  value,
  onChange,
}: {
  label: string;
  items: string[];
  value: string;
  onChange: (name: string) => void;
}) {
  return (
    <div className="segment-list" role="group" aria-label={label}>
      {items.map((name) => (
        <button type="button" key={name} aria-pressed={name === value} onClick={() => onChange(name)}>
          {name}
        </button>
      ))}
    </div>
  );
}
export function ChartDeck({ children }: { children: ReactElement<{ title: string }>[] }) {
  const charts = Children.toArray(children) as ReactElement<{ title: string }>[];
  return (
    <Tabs.Root className="chart-deck" defaultValue="0">
      <Tabs.List className="segment-list" aria-label="Графики">
        {charts.map((c, i) => (
          <Tabs.Trigger key={i} value={String(i)}>
            {c.props.title.split(' · ')[0]}
          </Tabs.Trigger>
        ))}
      </Tabs.List>
      {charts.map((c, i) => (
        <Tabs.Content key={i} value={String(i)}>
          {c}
        </Tabs.Content>
      ))}
    </Tabs.Root>
  );
}
interface Timed {
  at: string;
}
type Series<T> = { label: string; read: (p: T) => number | null | undefined };
const format = (v?: number | null) =>
  v == null ? '—' : v.toLocaleString('ru-RU', { maximumFractionDigits: 3 });
const date = (t: number) => new Date(t).toLocaleString('ru-RU');
const stamp = (t: number, span: number) =>
  new Date(t).toLocaleString(
    'ru-RU',
    span > 86400000
      ? { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' }
      : { hour: '2-digit', minute: '2-digit', second: '2-digit' },
  );
const colors = ['#9FE8F3', '#62DDB7', '#B7A7FF', '#7EA7EF'];
export function Trend<T extends Timed>({
  title,
  points,
  series,
  max,
  gapMs = 180000,
  daily = false,
  compact = false,
  actions,
}: {
  daily?: boolean;
  compact?: boolean;
  actions?: ReactNode;
  title: string;
  points: T[];
  series: Series<T>[];
  max?: number;
  gapMs?: number;
}) {
  const depth = useDepth(),
    grouped = useContext(GroupedCharts);
  const uid = useId();
  const plot = useRef<SVGSVGElement>(null);
  const [width, setWidth] = useState(760),
    [range, setRange] = useState<[number, number] | null>(null);
  const [cursor, setCursor] = useState<number>(),
    [anchor, setAnchor] = useState<number>();
  const all = useMemo(
    () =>
      points
        .map((p) => ({
          t: Date.parse(p.at),
          values: series.map((s) => {
            const v = s.read(p);
            return Number.isFinite(v) ? v : null;
          }),
        }))
        .filter((p) => Number.isFinite(p.t))
        .sort((a, b) => a.t - b.t),
    [points, series],
  );
  const first = all[0]?.t,
    last = all.at(-1)?.t ?? 0;
  const visible = useMemo(
    () =>
      range && range[0] <= last && range[1] >= first
        ? all.filter((p) => p.t >= range[0] && p.t <= range[1])
        : all,
    [all, range, first, last],
  );
  const rows = visible.length ? visible : all;
  const measured = useMemo(() => rows.filter((p) => p.values.some(Number.isFinite)), [rows]);
  const when = (t: number) =>
    daily ? new Date(t).toLocaleDateString('ru-RU', { timeZone: 'UTC' }) + ' UTC' : date(t);
  const ready = measured.length > 0;
  const start = rows[0]?.t,
    end = rows.at(-1)?.t ?? 0,
    span = end - start;
  const single = measured.length === 1;
  const left = width < 450 ? 52 : 66,
    right = Math.max(left + 1, width - (depth ? 23 : 14)),
    top = depth ? 23 : 14,
    bottom = compact ? 186 : width < 500 ? 205 : 252;
  const rawMax = rows.reduce((v, p) => Math.max(v, ...p.values.map((n) => n ?? 0)), max || 0) || 1;
  const unit = 10 ** Math.floor(Math.log10(rawMax));
  const ceiling = max && rawMax <= max ? max : (Math.ceil((rawMax / unit) * 4) * unit) / 4;
  const x = (t: number) => (span ? left + ((right - left) * (t - start)) / span : (left + right) / 2);
  const y = (n: number) => bottom - ((bottom - top) * n) / ceiling;
  const paths = useMemo(
    () => series.map((_, i) => segments(rows, i, gapMs, x, y, depth)),
    [rows, series, gapMs, width, ceiling, depth, compact],
  );
  useEffect(() => {
    if (!plot.current) return;
    const observer = new ResizeObserver(([entry]) => {
      if (entry.contentRect.width) setWidth(entry.contentRect.width);
    });
    observer.observe(plot.current);
    return () => observer.disconnect();
  }, [ready, single]);
  if (!ready)
    return (
      <section className={compact ? 'panel trend-panel compact-trend' : 'panel trend-panel'}>
        <div className="section-heading">
          <h3>{title}</h3>
          {actions}
        </div>
        <div className="chart-empty" role="status"><ChartNoAxesCombined aria-hidden size={34} /><strong>Нет измерений за период.</strong><small>График появится, когда поступят подтверждённые данные.</small></div>
        {range && <button onClick={() => setRange(null)}>Весь период</button>}
      </section>
    );
  if (single) {
    const point = measured[0];
    return (
      <section className={compact ? "panel trend-panel compact-trend single-trend" : "panel trend-panel single-trend"}>
        <div className="section-heading">
          <h3>{title}</h3>
          {actions}
          {!grouped && <ChartModeSwitch />}
        </div>
        <div className="chart-readout">
          <strong>{when(point.t)}</strong>
          <span>Один замер</span>
        </div>
        <div className="single-chart-content">
        {series.map((s, i) => (
          <div className="sample-bar" key={s.label}>
            <span>{s.label}</span>
            {point.values[i] != null ? <Bar color={colors[i]} ratio={point.values[i]! / ceiling} /> : <span className="sample-missing">Нет данных</span>}
            <b>{format(point.values[i])}</b>
          </div>
        ))}
        <small>Для динамики нужны несколько измерений.</small>
        </div>
        {range && (
          <button className="secondary" onClick={() => setRange(null)}>
            Весь период
          </button>
        )}
      </section>
    );
  }
  function nearest(t: number) {
    return rows.reduce((a, b) => (Math.abs(a.t - t) <= Math.abs(b.t - t) ? a : b));
  }
  const current = nearest(cursor ?? measured[measured.length - 1].t);

  const ticks = span
    ? Math.min(
        rows.length - 1,
        Math.max(1, Math.floor((right - left) / (daily ? 76 : span > 86400000 ? 126 : 92)) - 1),
      )
    : 0;
  const tickLabel = (t: number) =>
    daily
      ? new Date(t).toLocaleDateString('ru-RU', { day: '2-digit', month: '2-digit', timeZone: 'UTC' })
      : stamp(t, span);
  const index = rows.indexOf(current);
  const tipWidth = Math.min(196, Math.max(108, right - left));
  const tipX = Math.max(left, Math.min(right - tipWidth, x(current.t) + 10));
  const tooltip = cursor !== undefined && right - left >= 108;

  function time(e: PointerEvent<SVGSVGElement>) {
    const offset = e.clientX - e.currentTarget.getBoundingClientRect().left;
    return nearest(start + (span * (offset - left)) / (right - left)).t;
  }
  function zoom(factor: number) {
    const count = Math.max(2, Math.round(rows.length * factor));
    if (count >= all.length) {
      setRange(null);
      return;
    }
    const index = all.indexOf(cursor === undefined ? rows[Math.floor(rows.length / 2)] : current);
    const from = Math.min(all.length - count, Math.max(0, index - Math.floor(count / 2)));
    setRange([all[from].t, all[from + count - 1].t]);
  }
  const peaks = series.map((_, i) =>
    rows.reduce<typeof current | undefined>(
      (best, p) => ((p.values[i] ?? -Infinity) > (best?.values[i] ?? -Infinity) ? p : best),
      undefined,
    ),
  );
  return (
    <section className={compact ? 'panel trend-panel compact-trend' : 'panel trend-panel'}>
      <div className="section-heading">
        <h3>{title}</h3>
        {actions}
        <div className="zoom-actions">
          {!grouped && <ChartModeSwitch />}
          <button
            type="button"
            className="secondary"
            aria-label="Приблизить"
            disabled={rows.length <= 2}
            onClick={() => zoom(0.5)}
          >
            <ZoomIn size={18} />
          </button>
          <button
            type="button"
            className="secondary"
            aria-label="Отдалить"
            disabled={!range}
            onClick={() => zoom(2)}
          >
            <ZoomOut size={18} />
          </button>
          <button
            type="button"
            className="secondary"
            aria-label="Весь период"
            title="Весь период"
            disabled={!range}
            onClick={() => {
              setRange(null);
              setCursor(undefined);
            }}
          >
            <RotateCcw size={15} />
            <span>Весь период</span>
          </button>
        </div>
      </div>
      <div className="chart-readout">
        <strong><small>{cursor === undefined ? 'Последний замер' : 'Выбранный замер'}</small><time dateTime={new Date(current.t).toISOString()}>{when(current.t)}</time></strong>
        {series.map((s, i) => (
          <span key={i}>
            <i aria-hidden className={'series-dot series-' + i} />
            <span className="chart-series-name">{s.label}</span><b>{format(current.values[i])}</b>
          </span>
        ))}
      </div>
      <svg
        ref={plot}
        className="trend-chart"
        height={bottom + 34}
        tabIndex={0}
        role="slider"
        aria-label={title + ' · выделите интервал для увеличения'}
        aria-valuemin={0}
        aria-valuemax={rows.length - 1}
        aria-valuenow={index}
        data-mode={depth ? '3d' : '2d'}
        aria-valuetext={when(current.t) + ' ' + current.values.map(format).join(', ')}
        onKeyDown={(e) => {
          if (e.key === 'Home' || e.key === 'End') {
            e.preventDefault();
            setCursor(e.key === 'Home' ? start : end);
          }
          if (e.key === 'Escape') {
            setRange(null);
            setCursor(undefined);
          }
          if (e.key === 'ArrowRight' || e.key === 'ArrowLeft') {
            e.preventDefault();
            setCursor(
              rows[
                Math.max(
                  0,
                  Math.min(rows.length - 1, rows.indexOf(current) + (e.key === 'ArrowRight' ? 1 : -1)),
                )
              ].t,
            );
          }
        }}
        onPointerDown={(e) => {
          if (e.button !== 0) return;
          e.preventDefault();
          e.currentTarget.focus({ preventScroll: true });
          e.currentTarget.setPointerCapture(e.pointerId);
          setAnchor(time(e));
          setCursor(time(e));
        }}
        onPointerMove={(e) => setCursor(time(e))}
        onPointerCancel={() => setAnchor(undefined)}
        onLostPointerCapture={() => setAnchor(undefined)}
        onPointerUp={(e) => {
          const t = time(e);
          if (anchor !== undefined && Math.abs(x(t) - x(anchor)) > 6)
            setRange([Math.min(anchor, t), Math.max(anchor, t)]);
          setAnchor(undefined);
          setCursor(t);
        }}
      >
        <defs>
          {series.map((s, i) => (
            <linearGradient key={s.label} id={uid + '-area' + i} x1="0" x2="0" y1="0" y2="1">
              <stop stopColor={colors[i]} stopOpacity={depth ? 0.22 : 0.10} />
              <stop offset="1" stopColor={colors[i]} stopOpacity=".015" />
            </linearGradient>
          ))}
        </defs>
        {depth && (
          <path d={'M' + left + ' ' + bottom + 'l10 -8H' + (right + 10) + 'l-10 8Z'} fill="#353851" />
        )}
        {[0, 1, 2, 3, 4].map((i) => {
          const v = (ceiling * i) / 4,
            yy = y(v);
          return (
            <g key={i}>
              <path
                d={'M' + left + ' ' + yy + (depth ? 'l10 -8' : '') + 'h' + (right - left)}
                className="chart-grid"
                fill="none"
              />
              <text className="chart-text" x={left - 9} y={yy + 4} textAnchor="end">
                {new Intl.NumberFormat('ru-RU', {
                  maximumSignificantDigits: 3,
                  notation: ceiling > 9999 ? 'compact' : 'standard',
                }).format(v)}
              </text>
            </g>
          );
        })}
        {Array.from({ length: ticks + 1 }, (_, i) => {
          const t = start + (span * i) / (ticks || 1);
          return (
            <text
              key={i}
              x={x(t)}
              y={bottom + 22}
              textAnchor={!ticks ? 'middle' : !i ? 'start' : i === ticks ? 'end' : 'middle'}
              className="chart-text"
            >
              {tickLabel(t)}
            </text>
          );
        })}
        {paths.map((chunks, i) => (
          <g key={i} className="curve-layer">
            {chunks.map(({ line, face, points }, k) => {
              const first = points[0],
                last = points[points.length - 1];
              if (points.length === 1)
                return <circle key={k} cx={first.x} cy={first.y} r={3.5} fill={colors[i]} />;
              return (
                <g key={k}>
                  <path
                    d={line + ' L' + last.x + ',' + bottom + ' H' + first.x + ' Z'}
                    fill={'url(#' + uid + '-area' + i + ')'}
                  />
                  {depth && (
                    <>
                      <path d={face} className="ribbon" fill={colors[i]} opacity=".48" />
                      <path
                        d={line}
                        transform="translate(10 -8)"
                        stroke={colors[i]}
                        fill="none"
                        strokeOpacity=".7"
                      />
                      <path
                        d={'M' + last.x + ' ' + last.y + 'l10 -8V' + (bottom - 8) + 'l-10 8Z'}
                        fill={colors[i]}
                        opacity=".23"
                      />
                    </>
                  )}
                  <path d={line} className={'trend-line series-' + i} stroke={colors[i]} />
                  {rows.length < 32 &&
                    points.map((p, j) => <circle key={j} cx={p.x} cy={p.y} r="2.6" fill={colors[i]} />)}
                </g>
              );
            })}
          </g>
        ))}
        <line
          x1={x(current.t)}
          x2={x(current.t)}
          y1={top}
          y2={bottom}
          stroke="currentColor"
          opacity=".42"
          strokeDasharray="2 4"
        />
        {series.map(
          (s, i) =>
            current.values[i] != null && (
              <g key={s.label}>
                <circle cx={x(current.t)} cy={y(current.values[i]!)} r={9} fill={colors[i]} opacity=".18" />
                <circle
                  cx={x(current.t)}
                  cy={y(current.values[i]!)}
                  r={4.5}
                  fill={colors[i]}
                  stroke="#151626"
                  strokeWidth="1.5"
                />
              </g>
            ),
        )}
        {tooltip && (
          <g className="chart-point-tooltip" aria-hidden="true" pointerEvents="none">
            <rect x={tipX} y={top + 3} width={tipWidth} height={23 + series.length * 17} rx="6" />
            <text x={tipX + 9} y={top + 18} className="chart-tip-time">{tickLabel(current.t)}</text>
            {series.map((item, i) => <g key={item.label}>
              <circle cx={tipX + 12} cy={top + 30 + i * 17} r="3" fill={colors[i]}/>
              <text x={tipX + 20} y={top + 34 + i * 17} className="chart-tip-label">{item.label.length > (tipWidth < 150 ? 8 : 13) ? item.label.slice(0,tipWidth < 150 ? 7 : 12)+'…' : item.label}</text>
              <text x={tipX + tipWidth - 8} y={top + 34 + i * 17} textAnchor="end" className="chart-tip-value">{format(current.values[i])}</text>
            </g>)}
          </g>
        )}
        {anchor !== undefined && (
          <rect
            x={Math.min(x(current.t), x(anchor))}
            y={top}
            width={Math.abs(x(current.t) - x(anchor))}
            height={bottom - top}
            fill="#9FE8F3"
            opacity=".18"
          />
        )}
      </svg>
      <div className="chart-peaks">
        {peaks.map(
          (p, i) =>
            p && (
              <button key={i} type="button" className="secondary" onClick={() => setCursor(p.t)}>
                {series[i].label} · пик {format(p.values[i])} ·{' '}
                {compact
                  ? new Date(p.t).toLocaleDateString('ru-RU', {
                      day: '2-digit',
                      month: '2-digit',
                      timeZone: 'UTC',
                    })
                  : when(p.t)}
              </button>
            ),
        )}
      </div>
      {!compact && (
        <small>
          Выделите участок для увеличения · ← → по замерам · {when(start)} — {when(end)}
        </small>
      )}
    </section>
  );
}
