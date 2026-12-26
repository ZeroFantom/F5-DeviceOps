import { useMemo, useState } from 'react';
import {
  ArrowDown,
  ArrowDownToLine,
  ArrowUpFromLine,
  Gamepad2,
  AppWindow,
  ChevronRight,
  Monitor,
  Activity,
} from 'lucide-react';
import { Trend, number, bytes } from '../../shared/stations/TelemetryUi';
import { SelectField } from '../../shared/ui/WorkspaceUi';
import { Sections } from '../../shared/charts/Timeline';
import { Bar, useDepth } from '../../shared/charts/ChartMode';
import { Pagination } from '../../shared/ui/Pagination';
import { StationModel } from '../../shared/stations/StationModel';
import type { Report } from './AnalyticsPanel';

export function hours(seconds: number) {
  if (seconds > 0 && seconds < 60) return number(seconds, ' с');
  if (seconds > 0 && seconds < 3600) return number(seconds / 60, ' мин');
  return number(seconds / 3600, ' ч');
}
function sum<T>(rows: T[], read: (x: T) => number) {
  return rows.reduce((v, p) => v + read(p), 0);
}
const colors = ['#b69aff', '#56debf'];
function Share({ games, apps }: { games: number; apps: number }) {
  const depth = useDepth(),
    total = games + apps;
  const parts = [games, apps].map((n, i) => ({
    n,
    label: i ? 'Приложения' : 'Игры',
    color: colors[i],
    pct: total ? (100 * n) / total : 0,
  }));
  const ring = (
    <g transform="rotate(-90 125 100)">
      {parts.map(({ pct, color }, i) => {
        const gap = Math.min(1.1, pct * 0.1, (100 - pct) * 0.1);
        return (
          pct > 0 && (
            <circle
              key={i}
              cx="125"
              cy="100"
              r="77"
              pathLength="100"
              stroke={color}
              fill="none"
              strokeWidth="26"
              strokeDasharray={pct - gap + ' 100'}
              strokeDashoffset={-(i ? parts[0].pct : 0) - gap / 2}
            />
          )
        );
      })}
    </g>
  );
  return (
    <section className="panel activity-share">
      <h3>Доля активности</h3>
      <div className="share-body">
        <svg viewBox="0 0 250 200" role="img" aria-label={'Активное время · ' + hours(total)}>
          {depth ? (
            <g transform="translate(0 15) scale(1 .75)">
              {Array.from({ length: 18 }, (_, i) => (
                <g key={i} className="ring-side" transform={'translate(0 ' + (18 - i) + ')'}>
                  {ring}
                </g>
              ))}
              {ring}
            </g>
          ) : (
            ring
          )}
          <text textAnchor="middle" x="125" y="98" className="ring-number">
            {total > 0 ? hours(total) : '—'}
          </text>
          <text textAnchor="middle" x="125" y="118" className="ring-note">
            {total > 0 ? 'активное время' : 'нет активности в отчёте'}
          </text>
        </svg>
        <div className="ring-key">
          {parts.map((p) => (
            <div key={p.label}>
              <span>
                <i />
                {p.label}
              </span>
              <b>{hours(p.n)}</b>
              <strong>{number(p.pct, '%')}</strong>
            </div>
          ))}
        </div>
      </div>
    </section>
  );
}
type Day = { at: string; games: number | null; apps: number | null };
function Dynamics({ data }: { data: Report }) {
  const [measure, setMeasure] = useState('Активность');
  const field =
    measure === 'Запуски' ? 'observedStarts' : measure === 'Работа' ? 'runningSeconds' : 'activeSeconds';
  const days = useMemo(() => {
    const byDay = new Map<string, Day>();
    for (const item of data.daily || []) {
      const row: Day = byDay.get(item.at) ?? { at: item.at, games: null, apps: null };
      const k = item.game ? 'games' : 'apps';
      row[k] = (row[k] ?? 0) + item[field] / (field === 'observedStarts' ? 1 : 3600);
      byDay.set(item.at, row);
    }
    return [...byDay.values()];
  }, [data, field]);
  return (
    <Trend
      key={field}
      compact
      title={field === 'observedStarts' ? 'Запуски по дням' : 'Динамика по дням, ч'}
      actions={
        <Sections
          label="Динамика по дням"
          items={['Активность', 'Работа', 'Запуски']}
          value={measure}
          onChange={setMeasure}
        />
      }
      points={days}
      daily
      gapMs={90000000}
      series={[
        { label: 'Игры', read: (p) => p.games },
        { label: 'Приложения', read: (p) => p.apps },
      ]}
    />
  );
}
type Item = { name: string; id?: string; values: (number | null)[] };
type Field = [string, (v: number) => string];
const starts: Field = ['Запуски', number],
  active: Field = ['Активное время', hours],
  running: Field = ['Время работы', hours];
const peak: Field = ['Пиковая скорость', (v) => number(v, ' Мбит/с')];
function Leaders({ data, inspect }: { data: Report; inspect: (name: string) => void }) {
  const [group, setGroup] = useState(
      data.games.length ? 'Игры' : data.applications.length ? 'Приложения' : 'Станции',
    ),
    [sort, setSort] = useState(0),
    [game, setGame] = useState(''),
    [page, setPage] = useState(0);
  const [size, setSize] = useState(6);
  const games = [...new Set(data.gameStations.map((p) => p.game))].sort();
  const chosen = games.includes(game) ? game : games[0] || '';
  const byPc = group === 'Станции',
    distribution = group === 'Игра по ПК',
    isGame = group === 'Игры';
  const Icon = byPc || distribution ? Monitor : isGame ? Gamepad2 : AppWindow;
  const fields: Field[] = byPc
    ? [['Трафик', bytes], peak, ['Игры', hours], ['Приложения', hours], ['Приём', bytes], ['Отдача', bytes]]
    : distribution
      ? [active, running, starts]
      : [active, running, starts, ['Охват ПК', number]];
  const items: Item[] = [];
  if (byPc) {
    const stations = new Map<string, Item>();
    function pc(p: { id: string; name: string }) {
      let row = stations.get(p.id);
      if (!row) {
        row = { name: p.name, id: p.id, values: [null, null, null, null, null, null] };
        stations.set(p.id, row);
      }
      return row.values;
    }
    for (const row of data.traffic) {
      const v = pc(row);
      v[0] = row.downloadBytes + row.uploadBytes;
      v[1] = Math.max(row.peakDownloadMbps, row.peakUploadMbps);
      v[4] = row.downloadBytes;
      v[5] = row.uploadBytes;
    }
    for (const row of data.activity) {
      const v = pc(row);
      v[2] = row.gameSeconds;
      v[3] = Math.max(0, row.activeSeconds - row.gameSeconds);
    }
    items.push(...stations.values());
  } else if (distribution) {
    for (const row of data.gameStations)
      if (row.game === chosen)
        items.push({
          name: row.name,
          id: row.id,
          values: [row.activeSeconds, row.runningSeconds, row.observedStarts],
        });
  } else {
    for (const row of isGame ? data.games : data.applications)
      items.push({
        name: row.name,
        values: [row.activeSeconds, row.runningSeconds, row.observedStarts, row.stations],
      });
  }
  const order = sort < fields.length ? sort : 0;
  items.sort(
    (a, b) =>
      (b.values[order] ?? -1) - (a.values[order] ?? -1) ||
      a.name.localeCompare(b.name, 'ru', { numeric: true }),
  );
  const max = items[0]?.values[order] || 1;
  const columns = [order, ...fields.map((_, i) => i).filter((i) => i !== order)];
  const subject = byPc || distribution ? 'Станция' : isGame ? 'Игра' : 'Приложение';
  const last = Math.max(0, Math.ceil(items.length / size) - 1),
    current = Math.min(page, last);
  return (
    <section className="panel leaders">
      <div className="section-heading">
        <h3>
          <Icon size={18} />
          Рейтинг
        </h3>
        <Sections
          label="Категории рейтинга"
          items={['Игры', 'Приложения', 'Станции', 'Игра по ПК']}
          value={group}
          onChange={(next) => {
            setGroup(next);
            setSort(0);
            setPage(0);
          }}
        />
        {distribution && (
          <SelectField
            label="Игра"
            value={chosen}
            onChange={(v) => {
              setGame(v);
              setPage(0);
            }}
            disabled={!games.length}
            options={games.map((x) => ({ value: x, label: x }))}
          />
        )}
        <SelectField
          label="Сортировка"
          value={String(order)}
          onChange={(v) => {
            setSort(Number(v));
            setPage(0);
          }}
          options={fields.map(([label], i) => ({ label, value: String(i) }))}
        />
      </div>
      {!items.length ? (
        <p>Нет наблюдений за период.</p>
      ) : (
        <div className="leader-window" data-windowed={items.length > size}>
        <table className="leader-grid as-list" data-fields={fields.length} aria-label={'Рейтинг · ' + group}>
          <thead>
            <tr>
              <th scope="col">
                <span className="leader-place">№</span>
                {subject}
              </th>
              {columns.map((j) => (
                <th
                  key={j}
                  scope="col"
                  aria-sort={j === order ? 'descending' : undefined}
                  className={j === order ? 'leader-main' : fields[j] === peak ? 'leader-peak' : undefined}
                >
                  {fields[j][0]}
                  {j === order && <ArrowDown aria-hidden="true" size={14} />}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {items.slice(current * size, (current + 1) * size).map((r, i) => {
              const place = current * size + i + 1;
              return (
                <tr className="leader" key={r.id || r.name}>
                  <td>
                    <div className="leader-name">
                      <small className="leader-place" data-top={place <= 3}>
                        {place}
                      </small>
                      {r.id ? (
                        <a className="leader-link" href={'#stations?pc=' + encodeURIComponent(r.id)}>
                          <StationModel />
                          <b>{r.name}</b>
                          <ChevronRight aria-hidden="true" size={15} />
                        </a>
                      ) : isGame && data.daily?.some((p) => p.game && p.name === r.name) ? (
                        <button className="leader-link" type="button" onClick={() => inspect(r.name)}>
                          <Icon size={19} aria-hidden="true" />
                          <b>{r.name}</b>
                          <ChevronRight aria-hidden="true" size={15} />
                        </button>
                      ) : (
                        <>
                          <Icon size={19} aria-hidden="true" />
                          <b>{r.name}</b>
                        </>
                      )}
                    </div>
                  </td>
                  {columns.map((j) => {
                    const [label, format] = fields[j],
                      value = r.values[j];
                    return (
                      <td key={j} className={j === order ? 'leader-main' : undefined}>
                        <span className="leader-label" aria-hidden="true">
                          {label}
                        </span>
                        <b>{value == null ? '—' : format(value)}</b>
                        {j === order && (
                          <Bar ratio={(value ?? 0) / max} color={colors[Number(group === 'Приложения')]} />
                        )}
                      </td>
                    );
                  })}
                </tr>
              );
            })}
          </tbody>
        </table>
        </div>
      )}
      {items.length > 0 && (
        <Pagination
          label="Страницы рейтинга"
          total={items.length}
          size={size}
          page={current}
          onPage={setPage}
          onSize={(v) => {
            setSize(v);
            setPage(0);
          }}
          sizes={[6, 12, 24, 48]}
        />
      )}
    </section>
  );
}
export function AnalyticsOverview({ data, inspect }: { data: Report; inspect: (name: string) => void }) {
  const games = sum(data.activity, (x) => x.gameSeconds),
    apps = sum(data.activity, (x) => Math.max(0, x.activeSeconds - x.gameSeconds));
  const stats = [
    {
      label: 'Получено',
      value: data.traffic.length ? bytes(sum(data.traffic, (x) => x.downloadBytes)) : '—',
      icon: ArrowDownToLine,
    },
    {
      label: 'Отправлено',
      value: data.traffic.length ? bytes(sum(data.traffic, (x) => x.uploadBytes)) : '—',
      icon: ArrowUpFromLine,
    },
    { label: 'Игры', value: data.activity.length ? hours(games) : '—', icon: Gamepad2 },
    { label: 'Приложения', value: data.activity.length ? hours(apps) : '—', icon: AppWindow },
  ];
  const history = !!data.daily?.length;
  return (
    <>
      <div className="overview-stats">
        {stats.map(({ label, value, icon: Icon }) => (
          <article key={label}>
            <Icon size={20} />
            <span>{label}</span>
            <strong>{value}</strong>
          </article>
        ))}
      </div>
      {history || games + apps > 0 ? (
        <div className={'overview-plots' + (history && games + apps ? ' paired' : '')}>
          {history && <Dynamics data={data} />}
          {games + apps > 0 && <Share games={games} apps={apps} />}
        </div>
      ) : (
        !data.traffic.length && (
          <div className="panel no-usage">
            <Activity />
            Пока нет замеров за выбранный период. Попробуйте увеличить период или выбрать весь клуб.
          </div>
        )
      )}
      {data.games.length +
        data.applications.length +
        data.traffic.length +
        data.activity.length +
        data.gameStations.length >
        0 && <Leaders data={data} inspect={inspect} />}
    </>
  );
}
