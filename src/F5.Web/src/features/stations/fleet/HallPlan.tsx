import { type Station } from '../../../shared/stations/types';
import { useState } from 'react';
import { ArrowLeftRight, Box, Check, LayoutGrid, RotateCcw } from 'lucide-react';
import './hall.css';

type Seat = Station & { jobs: { state: string; kind: string; created: string }[] };
type Props = {
  stations: Seat[];
  all: Seat[];
  fresh: boolean;
  disabled: boolean;
  selected: string[];
  open: (id: string) => void;
  select: (id: string) => void;
};
const status = { done: 'Выполнено', running: 'В работе', error: 'Проверить', none: 'Нет данных' };
type Status = keyof typeof status;
function outcome(pc: Seat): Status {
  const last = pc.jobs
    .filter((j) => /^(update-(ghub|nvidia-|launcher-|steam)|app-refresh-)/.test(j.kind))
    .sort((a, b) => Date.parse(b.created) - Date.parse(a.created))[0];
  if (!last) return 'none';
  return last.state === 'completed'
    ? 'done'
    : last.state === 'queued' || last.state === 'delivered'
      ? 'running'
      : 'error';
}
function link(pc: Seat) {
  if (!pc.online && !pc.serviceOnline) return 'off';
  if (!pc.online || !pc.serviceOnline) return 'limited';
  return pc.jobs.some((j) => ['delivered', 'queued'].includes(j.state)) ? 'busy' : 'online';
}
const labels = { off: 'Нет связи', limited: 'Частично', busy: 'Задание', online: 'В сети' };
function Computer() {
  return (
    <span className="hall-model" aria-hidden="true">
      <span className="hall-rig">
        <i className="desk" />
        <i className="stand" />
        <i className="monitor">
          <i />
        </i>
        <i className="tower">
          <i />
          <i />
        </i>
        <i className="keyboard" />
        <i className="pointer" />
      </span>
    </span>
  );
}
type Layout = { columns: number; order: string[] };
function layout(key: string): Layout {
  try {
    const x = JSON.parse(localStorage.getItem(key) || 'null');
    if (
      x &&
      Number.isInteger(x.columns) &&
      x.columns >= 2 &&
      x.columns <= 10 &&
      Array.isArray(x.order) &&
      x.order.every((v: unknown) => typeof v === 'string')
    )
      return x;
  } catch {
    /* Storage is optional. */
  }
  return { columns: window.matchMedia('(max-width: 500px)').matches ? 2 : 5, order: [] };
}
export function HallPlan({ stations, all, selected, open, select, disabled, fresh }: Props) {
  const key = 'f5.hall.v1.' + (all[0]?.club || '');
  const [plan, setPlan] = useState(() => layout(key)),
    [flat, setFlat] = useState(false),
    [edit, setEdit] = useState(false),
    [first, pick] = useState(''),
    [only, focus] = useState<Status | null>(null);
  function persist(next: Layout) {
    setPlan(next);
    try {
      localStorage.setItem(key, JSON.stringify(next));
    } catch {
      /* Ephemeral layout. */
    }
  }
  const rank = new Map(plan.order.map((id, i) => [id, i]));
  const order = [...all]
    .sort(
      (a, b) =>
        (rank.get(a.id) ?? Infinity) - (rank.get(b.id) ?? Infinity) ||
        a.name.localeCompare(b.name, 'ru', { numeric: true }),
    )
    .map((x) => x.id);
  const position = new Map(order.map((id, i) => [id, i]));
  const seats = [...stations].sort((a, b) => position.get(a.id)! - position.get(b.id)!);
  const result = new Map(seats.map((p) => [p.id, outcome(p)]));
  const categories = (Object.keys(status) as Status[]).map((id) => ({
    id,
    label: status[id],
    count: seats.filter((p) => result.get(p.id) === id).length,
  }));
  const previous = seats.find((s) => s.id === first);
  function activate(id: string) {
    if (!edit) {
      open(id);
      return;
    }
    if (!previous) {
      pick(id);
      return;
    }
    persist({ ...plan, order: order.map((x) => (x === id ? first : x === first ? id : x)) });
    pick('');
  }
  return (
    <div className="hall" data-flat={flat}>
      <div className="hall-head">
        <div className="toolbar">
          <button className="secondary" type="button" aria-pressed={!flat} onClick={() => setFlat(!flat)}>
            {flat ? <LayoutGrid size={16} /> : <Box size={16} />} {flat ? '2D' : '3D'}
          </button>
          <label>
            Мест в ряду
            <select
              value={plan.columns}
              onChange={(e) => persist({ ...plan, columns: Number(e.target.value) })}
            >
              {Array.from({ length: 9 }, (_, i) => (
                <option key={i}>{i + 2}</option>
              ))}
            </select>
          </label>
          <button
            className="secondary"
            type="button"
            aria-pressed={edit}
            onClick={() => {
              setEdit(!edit);
              pick('');
            }}
          >
            <ArrowLeftRight size={16} />
            {edit ? 'Готово' : 'Расставить ПК'}
          </button>
          {edit && (
            <button
              type="button"
              className="secondary"
              onClick={() => {
                persist({ columns: 5, order: [] });
                pick('');
              }}
            >
              <RotateCcw size={15} />
              По номерам
            </button>
          )}
        </div>
        <div className="hall-key">
          {Object.entries(labels).map(([v, name]) => (
            <span key={v} data-link={v}>
              {name}
            </span>
          ))}
        </div>
      </div>
      {edit && (
        <p role="status">
          {previous
            ? 'Поменять ' + previous.name + ' с другим ПК. Выберите второе место.'
            : 'Нажмите на два места, чтобы поменять их местами. Расстановка сохраняется в этом браузере.'}
        </p>
      )}
      <div className="hall-body">
        <div className="hall-scroll" tabIndex={0} role="region" aria-label="Схема размещения ПК">
          <div
            className="hall-grid"
            style={{
              gridTemplateColumns: 'repeat(' + Math.min(seats.length, plan.columns) + ', minmax(114px,1fr))',
            }}
          >
            {seats.map((pc) => {
              const state = link(pc),
                chosen = selected.includes(pc.id),
                muted = only && result.get(pc.id) !== only;
              return (
                <div
                  className="hall-seat"
                  key={pc.id}
                  data-link={fresh ? state : 'off'}
                  data-dim={!!muted}
                  data-chosen={edit ? pc.id === first : chosen}
                >
                  <button
                    type="button"
                    className="hall-desk"
                    onClick={() => activate(pc.id)}
                    aria-label={(edit ? 'Место ' : 'Карточка ') + pc.name}
                    title={pc.name + ' · ' + (fresh ? labels[state] : 'Нет свежих данных')}
                  >
                    <Computer />
                    <b>{pc.name}</b>
                    <small>{fresh ? labels[state] : 'Нет данных'}</small>
                  </button>
                  {!edit && (
                    <button
                      type="button"
                      className="hall-pick"
                      aria-pressed={chosen}
                      aria-label={'Выбрать ' + pc.name}
                      disabled={
                        disabled ||
                        !fresh ||
                        (!chosen &&
                          (state === 'off' ||
                            pc.jobs.some((j) => ['queued', 'delivered'].includes(j.state)) ||
                            selected.length >= 100))
                      }
                      onClick={() => select(pc.id)}
                    >
                      {chosen && <Check size={13} />}
                    </button>
                  )}
                </div>
              );
            })}
          </div>
        </div>
        <aside className="hall-report">
          <h3>Установка ПО</h3>
          <span>Последнее задание каждого ПК на схеме</span>
          {fresh ? (
            <>
              <div className="hall-bars" aria-hidden="true">
                {categories.map((s) => (
                  <i key={s.id} data-outcome={s.id} style={{ flex: s.count }} />
                ))}
              </div>
              {categories.map((s) => (
                <button
                  type="button"
                  key={s.id}
                  data-outcome={s.id}
                  aria-pressed={only === s.id}
                  disabled={!s.count && only !== s.id}
                  onClick={() => focus(only === s.id ? null : s.id)}
                >
                  <i />
                  {s.label}
                  <b>{s.count}</b>
                </button>
              ))}
              <small>
                {only
                  ? 'Повторное нажатие снимет подсветку.'
                  : 'Выберите результат, чтобы подсветить ПК на схеме.'}
              </small>
            </>
          ) : (
            <p>Данные устарели</p>
          )}
        </aside>
      </div>
    </div>
  );
}
