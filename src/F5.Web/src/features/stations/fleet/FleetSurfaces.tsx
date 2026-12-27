import { useResource, type PageProps } from '../../../shared/hooks/useResource';
import { SelectionMark } from './FleetSelection';
import { WorkstationArt } from '../WorkstationArt';
import { useState } from 'react';
import {
  ArrowUpRight,
  CheckCircle2,
  CircleAlert,
  Cpu,
  Headphones,
  MapPin,
  Monitor,
  RadioTower,
  Server,
  WifiOff,
} from 'lucide-react';
import { ClubMapPanel, type Layout } from './ClubMapPanel';

export type SeatInfo = {
  id: string;
  name: string;
  connection: 'full' | 'offline' | 'agent' | 'service' | 'unknown';
  selected: boolean;
  selectable: boolean;
  server?: boolean;
  group: string;
  groupId: string | null;
  missing: string;
  status: string;
  lastSeen: string;
  score: number | null;
  version: string;
  job: string;
  failed: string;
};
type SurfaceProps = PageProps & {
  seats: SeatInfo[];
  groupLayout: boolean;
  simple: boolean;
  disabled: boolean;
  toggle: (id: string) => void;
  open: (id: string) => void;
};
function signal(s: SeatInfo) {
  if (s.connection === 'unknown') return 'unknown';
  if (s.connection === 'offline') return 'down';
  if (s.connection !== 'full') return 'partial';
  if (s.missing || s.failed) return 'attention';
  return 'good';
}
function Inspector({ seat: s, zone, view }: { seat: SeatInfo; zone?: string; view: SurfaceProps }) {
  return (
    <section className="seat-inspector" aria-label="Сведения о станции" data-signal={signal(s)}>
      <div className="inspector-name">
        <span>
          <Monitor size={23} />
        </span>
        <div>
          <h3>{s.name}</h3>
          <small>{s.status}</small>
        </div>
      </div>
      {s.server && (
        <strong>
          <Server size={15} /> Сервер клуба
        </strong>
      )}
      {zone && (
        <span>
          <MapPin size={14} /> {zone}
        </span>
      )}
      {s.group && <span>{s.group}</span>}
      {(s.failed || s.missing || s.job) && (
        <div className="seat-cause">
          {[s.missing, s.failed, s.job].filter(Boolean).map((reason) => (
            <div key={reason}>{reason}</div>
          ))}
        </div>
      )}
      {!view.simple && (
        <dl>
          <dt>Последняя связь</dt>
          <dd>{s.lastSeen}</dd>
          <dt>Версия агента</dt>
          <dd>{s.version}</dd>
          <dt>Здоровье</dt>
          <dd>{s.score == null ? '—' : s.score + ' %'}</dd>
        </dl>
      )}
      <div className="inspector-actions">
        <button type="button" disabled={view.disabled} onClick={() => view.open(s.id)}>
          {view.simple ? 'Устройства' : 'Открыть ПК'}
          <ArrowUpRight size={15} />
        </button>
      </div>
    </section>
  );
}
const cellW = 100,
  cellH = 99;
export function HallSurface(view: SurfaceProps) {
  const { seats, simple } = view;
  const plan = useResource<Layout>('/club-map', view, 30000);
  const [focus, setFocus] = useState(''),
    [editing, edit] = useState(false),
    [physical, setPhysical] = useState(false);
  const map = plan.error ? undefined : plan.data;
  const positions = new Map(map?.seats.map((x) => [x.stationId, x]));
  const zones = map?.zones ?? [];
  const active = seats.find((s) => s.id === focus) ?? seats.find((s) => s.selected) ?? seats[0];
  const point = positions.get(active.id);
  const zone =
    point &&
    zones.find(
      (z) => point.x >= z.x && point.y >= z.y && point.x < z.x + z.width && point.y < z.y + z.height,
    );
  const mapped = seats.filter((s) => positions.has(s.id));
  const extra = seats.filter((s) => !positions.has(s.id));
  const width = Math.max(1, ...(map?.seats || []).map((x) => x.x + 1), ...zones.map((z) => z.x + z.width));
  const height = Math.max(1, ...(map?.seats || []).map((x) => x.y + 1), ...zones.map((z) => z.y + z.height));
  const columns = Math.min(8, extra.length);
  const partitions = new Map<string | null, { id: string | null; name: string; seats: SeatInfo[] }>();
  for (const seat of seats) {
    const id = seat.groupId;
    if (!partitions.has(id)) partitions.set(id, { id, name: id === null ? 'Без группы' : seat.group, seats: [] });
    partitions.get(id)!.seats.push(seat);
  }
  const grouped = [...partitions.values()].sort((a,b) => a.id === null ? 1 : b.id === null ? -1 : a.name.localeCompare(b.name, 'ru', { numeric: true }) || a.id.localeCompare(b.id));
  const byGroup = view.groupLayout && (!physical || !mapped.length);
  function place(seat: SeatInfo, x: number, y: number) {
    const symbol = signal(seat);
    const title = seat.name + ' · ' + [seat.status, seat.missing, seat.failed].filter(Boolean).join(' · ');
    function choose() {
      setFocus(seat.id);
    }
    return (
      <g
        key={seat.id}
        className="hall-place"
        data-pick-open
        data-pick-id={seat.id}
        data-pickable={seat.selectable}
        aria-keyshortcuts="Space"
        data-signal={symbol}
        data-connection={seat.connection}
        data-issue={seat.failed ? "failure" : seat.missing ? "peripheral" : undefined}
        data-focused={active.id === seat.id}
        role="button"
        aria-label={title}
        aria-pressed={seat.selected}
        tabIndex={0}
        transform={'translate(' + x + ' ' + y + ')'}
        onClick={choose}
        onFocus={() => setFocus(seat.id)}
        onKeyDown={(e) => {
          if (e.key === 'Enter') {
            e.preventDefault();
            if (!e.repeat) choose();
          }
        }}
      >
        <title>{title}</title>
        <rect className="seat-base" x="-46" y="-35" width="92" height="88" rx="14" />
        <use className="hall-desk" href="#desk-illustration" />
        <g className="hall-connection-mark" transform="translate(-34 -23)"><rect width="11" height="5" rx="2" fill="currentColor"/></g>
        {(seat.selected || seat.failed || seat.missing || symbol === 'attention' || symbol === 'down' || symbol === 'partial' || symbol === 'unknown') && (
          <g className="hall-issue-mark" data-pick-mark={seat.selected ? true : undefined} transform="translate(33 -23)">
            <circle r={seat.selected ? 12 : 9} fill="#102030" stroke="currentColor" />
            <path
              d={
                seat.selected
                  ? 'M-4 0l3 3L4 -3'
                  : seat.failed || seat.missing || symbol === 'attention' || symbol === 'partial' || symbol === 'unknown'
                    ? 'M0 -4v4m0 3v.2'
                    : 'M-3 -3L3 3M3 -3L-3 3'
              }
              stroke="currentColor"
              strokeWidth="2"
              strokeLinecap="round"
              fill="none"
            />
          </g>
        )}
        <text textAnchor="middle" y="44">
          {seat.name.length > 10 ? seat.name.slice(0, 8) + '…' : seat.name}
        </text>
      </g>
    );
  }
  return (
    <div className="hall-view">
      <WorkstationArt />
      <div className="hall-stage">
        <div className="hall-map-meta">
          <div><small>ПЛАН ЗАЛА</small><h3>Контур рабочих мест</h3></div>
          <div className="hall-map-count"><b>{seats.length}</b><span>видимых ПК</span></div>
          <div className="hall-map-count"><b>{seats.every(s => s.connection === 'unknown') ? '—' : seats.filter(s => s.connection === 'full').length}</b><span>полная связь</span></div>
        </div>
        <div className="hall-legend">
          <strong>
            {byGroup
              ? 'Условная схема по группам'
              : mapped.length
              ? 'Расположение ПК'
              : plan.loading && !map
                ? 'Загрузка плана…'
                : plan.error
                  ? 'План недоступен · схема'
                  : 'Условная схема'}
          </strong>
          <span data-signal="good">На связи</span>
          <span data-signal="partial">Частично</span>
          <span data-signal="attention">Есть предупреждение</span>
          <span data-signal="unknown">Нет данных</span>
          <span data-signal="down">Офлайн</span>
        </div>
        {view.groupLayout && !!mapped.length && (
          <div className="hall-layout-choice" role="group" aria-label="Расположение рабочих мест">
            <button type="button" className="secondary" aria-pressed={byGroup} onClick={() => setPhysical(false)}>По группам</button>
            <button type="button" className="secondary" aria-pressed={!byGroup} onClick={() => setPhysical(true)}>Физический план</button>
          </div>
        )}
        <div className="hall-scroll" data-grouped={byGroup}>
          {byGroup && grouped.map((bucket) => (
            <section key={bucket.id ?? 'ungrouped'} className="hall-group" role="group" aria-label={`${bucket.name} · ${bucket.seats.length} ПК`}>
              <h4><span>{bucket.name}</span><small>{bucket.seats.length} ПК</small></h4>
              <div className="hall-group-seats">
                {bucket.seats.map(s => (
                  <svg key={s.id} viewBox="0 0 100 99" width={100} height={99}>
                    {place(s, 50, 39)}
                  </svg>
                ))}
              </div>
            </section>
          ))}
          {!byGroup && !!mapped.length && (
            <svg
              role="group"
              aria-label="Места в клубе"
              className={width > 10 ? 'large-plan' : ''}
              viewBox={'0 0 ' + (width * cellW + 24) + ' ' + (height * cellH + 36)}
              width={width * cellW + 24}
              height={height * cellH + 36}
            >
              {zones.map((z, i) => (
                <g
                  key={i}
                  className="hall-zone"
                  transform={'translate(' + (z.x * cellW + 12) + ' ' + (z.y * cellH + 27) + ')'}
                >
                  <rect width={z.width * cellW} height={z.height * cellH} rx="13" />
                  <text x="12" y="4">
                    {z.name.slice(0, Math.max(7, z.width * 11))}
                  </text>
                  <title>{z.name}</title>
                </g>
              ))}
              {mapped.map((s) => {
                const p = positions.get(s.id)!;
                return place(s, 62 + p.x * cellW, 72 + p.y * cellH);
              })}
            </svg>
          )}
          {!byGroup && !!extra.length && (
            <>
              {!!mapped.length && <h4>Без места на плане · {extra.length}</h4>}
              <svg
                role="group"
                aria-label="Условное расположение"
                className="hall-unmapped"
                viewBox={
                  '0 0 ' +
                  (columns * cellW + (columns > 4 ? 54 : 24)) +
                  ' ' +
                  (Math.ceil(extra.length / columns) * cellH + 16)
                }
                width={columns * cellW + (columns > 4 ? 54 : 24)}
                height={Math.ceil(extra.length / columns) * cellH + 16}
              >
                {extra.map((s, i) =>
                  place(
                    s,
                    62 + (i % columns) * cellW + (i % columns >= 4 ? 30 : 0),
                    43 + Math.floor(i / columns) * cellH,
                  ),
                )}
              </svg>
            </>
          )}
        </div>
      </div>
      <div className="hall-details">
        <div key={active.id} className="hall-focus" data-signal={signal(active)}><small>ВЫБРАННАЯ СТАНЦИЯ</small>
          <svg viewBox="-56 -36 112 72" aria-hidden="true">
            <use href="#desk-illustration" />
          </svg>
        </div>
        <Inspector seat={active} zone={zone?.name} view={view} />
        {!simple && (
          <button
            type="button"
            className="secondary"
            aria-expanded={editing}
            onClick={() => {
              if (editing) plan.refresh();
              edit(!editing);
            }}
          >
            {editing ? 'Закрыть редактор' : 'Общая карта клуба'}
          </button>
        )}
      </div>
      {!simple && editing && (
        <div className="hall-editor">
          <ClubMapPanel {...view} />
        </div>
      )}
    </div>
  );
}

const priorities = [
  { title: 'Недавняя ошибка задания', icon: CircleAlert },
  { title: 'Устройства', icon: Headphones },
  { title: 'Офлайн', icon: WifiOff },
  { title: 'Частичная связь', icon: RadioTower },
  { title: 'Выполняется', icon: Cpu },
  { title: 'На связи', icon: CheckCircle2 },
  { title: 'Нет данных', icon: CircleAlert },
];
function priority(s: SeatInfo) {
  return s.connection === 'unknown'
    ? 6
    : s.failed
      ? 0
      : s.missing
        ? 1
        : s.connection === 'offline'
          ? 2
          : s.connection !== 'full'
            ? 3
            : s.job
              ? 4
              : 5;
}
export function DutySurface(view: SurfaceProps) {
  const [id, inspect] = useState('');
  const buckets = priorities.map(() => [] as SeatInfo[]);
  for (const seat of view.seats) buckets[priority(seat)].push(seat);
  const current = view.seats.find((s) => s.id === id) ?? buckets.find((b) => b.length)![0];
  const attention = buckets.slice(0, 4).reduce((sum, b) => sum + b.length, 0);
  const total = view.seats.length;
  let offset = 0;
  return (
    <div className="duty-view">
      <div className="watch-summary">
        <div className="watch-meter">
          <svg viewBox="0 0 124 124" width="118" height="118" aria-hidden="true">
            <circle cx="62" cy="62" r="53" fill="none" stroke="#313444" strokeWidth="9" />
            {buckets.map((b, i) => {
              const part = (b.length / total) * 100,
                start = offset;
              offset += part;
              return (
                !!part && (
                  <circle
                    key={i}
                    cx="62"
                    cy="62"
                    r="53"
                    pathLength="100"
                    fill="none"
                    data-priority={i}
                    stroke="currentColor"
                    strokeWidth="9"
                    strokeDasharray={Math.max(0.15, part - 0.7) + ' 100'}
                    strokeDashoffset={-start}
                    transform="rotate(-90 62 62)"
                  />
                )
              );
            })}
            <text x="62" y="62" textAnchor="middle">
              {attention}
            </text>
            <text x="62" y="81" textAnchor="middle" className="meter-caption">
              из {total} ПК
            </text>
          </svg>
          <div>
            <strong>Проверить</strong>
            {buckets.map(
              (b, i) =>
                !!b.length &&
                i < 4 && (
                  <span key={i} data-priority={i}>
                    {priorities[i].title} · {b.length}
                  </span>
                ),
            )}
            {!!buckets[6].length && <small>Нет данных · {buckets[6].length}</small>}
            {!attention && !buckets[6].length && <small>Нет предупреждений</small>}
          </div>
        </div>
        <Inspector seat={current} view={view} />
        {current.failed && !view.simple && (
          <a className="watch-history" href={'#stations?pc=' + encodeURIComponent(current.id) + '&tab=jobs'}>
            История заданий <ArrowUpRight size={15} />
          </a>
        )}
      </div>
      <section className="watch-stream" aria-label="По приоритету"><div className="watch-stream-heading"><small>ДЕЖУРНЫЙ КОНТУР</small><h3>Текущие приоритеты</h3><span>{total} ПК · {attention} требуют проверки{buckets[6].length ? ' · нет данных ' + buckets[6].length : ''}</span></div>
        {buckets.map((bucket, i) => {
          const Icon = priorities[i].icon;
          return (
            !!bucket.length && (
              <div key={i} data-priority={i} className="watch-group">
                <h3>
                  <Icon size={16} /> {priorities[i].title} <small>{bucket.length}</small>
                </h3>
                {bucket.map((s) => (
                  <div
                    key={s.id}
                    className="watch-line"
                    data-pick-id={s.id}
                    data-pickable={s.selectable}
                    data-selected={s.selected}
                    data-active={current.id === s.id}
                  >
                    <button
                      type="button"
                      className="watch-read"
                      data-pick-open
                      aria-keyshortcuts="Space"
                      onClick={() => inspect(s.id)}
                      aria-pressed={s.selected}
                      aria-current={current.id === s.id}
                    >
                      <b>{s.name}</b>
                      <span>{s.failed || s.missing || s.job || s.status}</span>
                      {!view.simple && <small>{s.lastSeen}</small>}
                    </button>
                    <span className="watch-mark">
                      {s.selected && (
                        <SelectionMark
                          name={s.name}
                          disabled={view.disabled}
                          remove={() => view.toggle(s.id)}
                        />
                      )}
                    </span>
                    <button
                      type="button"
                      className="secondary"
                      disabled={view.disabled}
                      aria-label={s.name + ' · открыть компьютер'}
                      onClick={() => view.open(s.id)}
                    >
                      <ArrowUpRight size={16} />
                    </button>
                  </div>
                ))}
              </div>
            )
          );
        })}
      </section>
    </div>
  );
}
