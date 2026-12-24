import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { timing } from '../../config/runtime';
import { ArrowUpRight, Activity, Info } from 'lucide-react';
import { useState } from 'react';
type Metric = 'cpuLoad' | 'ramLoad' | 'gpuLoad' | 'cpuTemperature' | 'gpuTemperature';
type Point = { at: string } & Record<Metric, number | null>;
type Station = { id: string; name: string; history: Point[] };
type Sample = { at: string; stations: Station[] };
const rules: [Metric, string, number, string][] = [
  [
    'cpuTemperature',
    'CPU',
    90,
    'Сверьте температуру с пределом процессора. Проверьте охлаждение и обороты вентиляторов.',
  ],
  [
    'gpuTemperature',
    'GPU',
    85,
    'Проверьте вентиляцию корпуса и температуру видеокарты под той же нагрузкой.',
  ],
  ['ramLoad', 'RAM', 90, 'Проверьте потребление памяти игрой и фоновыми приложениями.'],
  ['cpuLoad', 'CPU', 90, 'Если есть задержки, сравните FPS и загрузку процессов с соседним ПК.'],
  [
    'gpuLoad',
    'GPU',
    95,
    'В игре такая нагрузка обычна. При просадках FPS проверьте настройки графики и температуру.',
  ],
];
const unit = (key: Metric) => (key.endsWith('Load') ? '%' : ' °C');
const valid = (v: unknown): v is number => typeof v === 'number' && Number.isFinite(v);
function inspect(row: Station, now: number) {
  const history = row.history,
    last = history.at(-1),
    first = history.at(-3);
  if (
    !last ||
    !Number.isFinite(Date.parse(last.at)) ||
    Date.parse(last.at) > now ||
    now - Date.parse(last.at) > 120000
  )
    return null;
  const recent = history.slice(-3);
  const continuous =
    first &&
    recent.slice(1).every((p, i) => {
      const gap = Date.parse(p.at) - Date.parse(recent[i].at);
      return gap >= 45000 && gap <= 105000;
    });
  const issue = continuous
    ? rules.find(([key, , threshold]) => recent.every((p) => valid(p[key]) && p[key]! >= threshold))
    : undefined;
  if (!rules.some(([key]) => valid(last[key]))) return null;
  return { ...row, last, issue };
}
function Spark({ history, metric }: { history: Point[]; metric: Metric }) {
  const last = Date.parse(history.at(-1)!.at);
  const x = (p: Point) => 100 - (last - Date.parse(p.at)) / 7200,
    y = (p: Point) => 31 - Math.min(100, Math.max(0, p[metric]!)) * 0.29;
  return (
    <svg className="load-spark" viewBox="0 0 104 34" aria-hidden="true">
      {history.map((p, i) => {
        if (!valid(p[metric])) return null;
        const prev = history[i - 1];
        return (
          <g key={p.at}>
            {prev && valid(prev[metric]) && Date.parse(p.at) - Date.parse(prev.at) <= 105000 && (
              <line x1={x(prev)} x2={x(p)} y1={y(prev)} y2={y(p)} />
            )}
            <circle cx={x(p)} cy={y(p)} r={i === history.length - 1 ? 2.3 : 1.6} />
          </g>
        );
      })}
    </svg>
  );
}
export function LiveLoad(props: PageProps) {
  const result = useResource<Sample>('/hardware/load', props, timing.poll.fleet);
  const [expand, more] = useState(false),
    [metric, select] = useState<Metric | null>(null);
  if (result.error || !result.data || !Number.isFinite(Date.parse(result.data.at)))
    return <p role="status">{result.error ? 'Свежая нагрузка недоступна.' : 'Обновляем показатели…'}</p>;
  const { stations, at } = result.data;
  const active = stations.flatMap((s) => inspect(s, Date.parse(at)) ?? []);
  const issues = active
    .filter((s) => s.issue)
    .sort(
      (a, b) =>
        rules.indexOf(a.issue!) - rules.indexOf(b.issue!) || b.last[b.issue![0]]! - a.last[a.issue![0]]!,
    );
  const sorted = metric
    ? active.filter((s) => valid(s.last[metric])).sort((a, b) => b.last[metric]! - a.last[metric]!)
    : issues;
  return (
    <section className="live-load panel">
      <header>
        <h2>
          <Activity size={18} /> Нагрузка клуба
        </h2>
        <span>
          Свежие замеры · {active.length} из {stations.length} ПК
        </span>
        <time dateTime={at}>{new Date(at).toLocaleTimeString('ru-RU')}</time>
      </header>
      <div className="load-summary">
        <button
          type="button"
          aria-pressed={!metric}
          onClick={() => {
            select(null);
            more(false);
          }}
        >
          <span>Проверить</span>
          <b>{issues.length} ПК</b>
        </button>
        {rules.slice(2).map(([key, label]) => {
          const values = active.map((s) => s.last[key]).filter(valid);
          const mean = values.length ? Math.round(values.reduce((a, b) => a + b) / values.length) : null;
          return (
            <button
              key={key}
              type="button"
              aria-pressed={metric === key}
              disabled={!values.length}
              onClick={() => {
                select(key);
                more(false);
              }}
            >
              <span>{label} · среднее</span>
              <b>{mean == null ? '—' : mean + '%'}</b>
              <progress max="100" value={mean ?? 0} aria-label={label} />
              <small>{values.length} ПК</small>
            </button>
          );
        })}
      </div>
      {sorted.slice(0, expand ? sorted.length : 3).map((pc) => {
        const key = metric || pc.issue![0],
          label = rules.find(([m]) => m === key)![1];
        return (
          <a
            className="load-row"
            key={pc.id}
            href={
              '#stations?pc=' +
              encodeURIComponent(pc.id) +
              '&tab=' +
              (key === 'cpuLoad' || key === 'ramLoad' ? 'processes' : 'equipment')
            }
          >
            <strong>{pc.name}</strong>
            <Spark metric={key} history={pc.history} />
            <b>
              {label} · {Math.round(pc.last[key]!)}
              {unit(key)}
            </b>
            <span>
              {!metric && pc.issue ? (
                <>
                  <em>3 замера подряд</em> {pc.issue[3]}
                </>
              ) : (
                <>
                  CPU {pc.last.cpuTemperature ?? '—'} °C · GPU {pc.last.gpuTemperature ?? '—'} °C
                </>
              )}
            </span>
            <ArrowUpRight size={16} />
          </a>
        );
      })}
      {sorted.length > 3 && (
        <button className="secondary" onClick={() => more(!expand)}>
          {expand ? 'Свернуть' : 'Показать все · ' + sorted.length}
        </button>
      )}
      {!sorted.length && (
        <p>
          {active.length
            ? 'По свежим замерам длительной высокой нагрузки нет.'
            : 'Ждём измерения от станций.'}
        </p>
      )}
      <details>
        <summary>
          <Info size={14} /> Как считаем
        </summary>
        Берём свежие значения за две минуты. В рекомендации попадают три последовательных замера с интервалом
        до 105 секунд. Пороги для проверки — CPU и RAM от 90%, GPU от 95%, температура CPU от 90 °C, GPU от 85
        °C. Показываем одну приоритетную причину на ПК, начиная с температуры. Это ориентиры для проверки. При
        обычной игре загрузка может быть высокой.
      </details>
    </section>
  );
}
