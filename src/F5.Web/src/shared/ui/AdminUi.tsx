import { Pagination } from './Pagination';
import '../stations/station-jobs.css';
export { Pagination };
import { stationAvailable } from '../stations/TelemetryUi';
import { linuxLabel } from '../stations/LinuxStation';
import { useId, useRef, useState, type PointerEvent, type ReactNode } from 'react';
import { CircleCheck, CircleAlert } from 'lucide-react';
import * as Checkbox from '@radix-ui/react-checkbox';
import type { Station } from '../stations/types';
import { limits } from '../../config/runtime';
import './recipient-picker.css';
export function Feedback({ error, notice }: { error?: string; notice?: string }) {
  return (
    <>
      {error && (
        <p role="alert" className="feedback error">
          <CircleAlert size={18} aria-hidden="true" />
          <span>{error}</span>
        </p>
      )}
      {notice && (
        <p role="status" className="feedback success">
          <CircleCheck size={18} aria-hidden="true" />
          <span>{notice}</span>
        </p>
      )}
    </>
  );
}
export function BlockReason({ reason }: { reason?: string | null }) {
  return reason ? (
    <p className="action-block-reason" role="status">
      {reason}
    </p>
  ) : null;
}
type StationPickerProps<T extends Station> = {
  stations: T[];
  selected: string[];
  onChange: (ids: string[]) => void;
  disabled?: boolean;
  max?: number;
  available?: (pc: T) => boolean;
  busyState?: (pc: T) => 'queued' | 'delivered' | undefined;
  blockedReason?: (pc: T) => string | null;
  warnOutsideFilter?: boolean;
};

/** Local selection controls; scope choices only change the recipients, never run an action. */
export function RecipientPicker<T extends Station>({scope,summary='Выбор ПК',summaryDetail,expanded,onExpandedChange,...props}:
    StationPickerProps<T> & {scope?: ReactNode; summary?: string; summaryDetail?: string; expanded?: boolean; onExpandedChange?: (open:boolean)=>void}) {
  return (
    <div className="recipient-picker" data-has-scope={!!scope}>
      <details className="compact-station-picker" open={expanded} onToggle={(e)=>onExpandedChange?.(e.currentTarget.open)}>
        <summary><span>{summary}</span><small>{summaryDetail ?? (props.selected.length ? props.selected.length + ' выбрано' : 'Выберите станции')}</small></summary>
        <StationPicker {...props} />
      </details>
      {scope && <div className="recipient-scope-action">{scope}</div>}
    </div>
  );
}

export function StationPicker<T extends Station>({
  stations,
  selected,
  onChange,
  disabled = false,
  max = limits.stationBatch,
  available = stationAvailable,
  busyState,
  blockedReason,
  warnOutsideFilter = false,
}: StationPickerProps<T>) {
  const prefix = useId(),
    [page, setPage] = useState(0),
    size = limits.stationPage;
  const [query, setQuery] = useState('');
  const rows = stations
    .filter((s) => s.name.toLowerCase().includes(query.trim().toLowerCase()))
    .sort((a, b) => a.name.localeCompare(b.name, 'ru', { numeric: true }));
  const current = Math.min(page, Math.max(0, Math.ceil(rows.length / size) - 1)),
    visible = rows.slice(current * size, (current + 1) * size);
  const jobs = new Map(stations.map((s) => [s.id, busyState?.(s)]));
  const allowed = new Set(stations.filter((s) => !jobs.get(s.id) && available(s)).map((s) => s.id));
  const picked = new Set(selected);
  const hidden = warnOutsideFilter && query.trim()
    ? stations.filter((s) => picked.has(s.id) && !rows.includes(s))
    : [];
  const waiting = selected.filter((id) => jobs.get(id)).length;
  const remaining = selected.filter((id) => allowed.has(id) || jobs.get(id));
  const full = selected.length >= max;
  function add(id: string) {
    if (disabled || full || !allowed.has(id) || picked.has(id)) return;
    onChange([...selected, id]);
    setPage(Math.floor(rows.findIndex((s) => s.id === id) / size));
  }
  // One direction per gesture, even when crossing a checked card or backtracking.
  const sweep = useRef<{ pointer: number; add: boolean; ids: Set<string>; x: number; y: number } | null>(
    null,
  );
  function paint(e: PointerEvent<HTMLDivElement>) {
    const stroke = sweep.current;
    if (!stroke || stroke.pointer !== e.pointerId || disabled) return;
    const dx = e.clientX - stroke.x,
      dy = e.clientY - stroke.y;
    // Sparse mouse events can jump over several cards in one frame.
    const steps = Math.max(1, Math.ceil(Math.hypot(dx, dy) / 12));
    let changed = false;
    for (let i = 1; i <= steps; i++) {
      const el = document
        .elementFromPoint(stroke.x + (dx * i) / steps, stroke.y + (dy * i) / steps)
        ?.closest<HTMLElement>('[data-station-id]');
      const id = el?.dataset.stationId;
      if (!el || !id || !e.currentTarget.contains(el)) continue;
      if (stroke.add) {
        if (allowed.has(id) && !stroke.ids.has(id) && stroke.ids.size < max) {
          stroke.ids.add(id);
          changed = true;
        }
      } else if (stroke.ids.delete(id)) changed = true;
    }
    stroke.x = e.clientX;
    stroke.y = e.clientY;
    if (changed) onChange([...stroke.ids]);
  }
  function startSweep(e: PointerEvent<HTMLDivElement>) {
    if (e.pointerType !== 'mouse' || e.button !== 0 || !e.isPrimary || disabled) return;
    const card = (e.target as Element).closest<HTMLElement>('[data-station-id]');
    const id = card?.dataset.stationId;
    if (!card || !id || (!picked.has(id) && (full || !allowed.has(id)))) return;
    e.preventDefault();
    card.querySelector('button')?.focus({ preventScroll: true });
    // Capturing on the grid keeps mouseup outside it safe and prevents a second
    // native label click. Touch, keyboard and assistive clicks stay with Radix.
    e.currentTarget.setPointerCapture(e.pointerId);
    sweep.current = {
      pointer: e.pointerId,
      add: !picked.has(id),
      ids: new Set(selected),
      x: e.clientX,
      y: e.clientY,
    };
    paint(e);
  }
  return (
    <div className="station-picker">
      <div className="toolbar">
        {(stations.length > size || query) && (
          <input
            type="search"
            aria-label="Фильтр по имени ПК"
            placeholder="Найти в списке ПК…"
            disabled={disabled}
            value={query}
            onChange={(e) => {
              setQuery(e.target.value);
              setPage(0);
            }}
          />
        )}
        <small>
          Выбрано {selected.length} / {max} · {waiting ? 'с заданием ' + waiting : 'доступно ' + allowed.size}
        </small>
      </div>
      {hidden.length > 0 && (
        <div className="fleet-warning" role="status">
          Выбраны вне фильтра · {hidden.map((s) => s.name).join(', ')}
          <button type="button" className="secondary" disabled={disabled}
            onClick={() => onChange(selected.filter((id) => !hidden.some((s) => s.id === id)))}>
            Снять выбор вне фильтра
          </button>
        </div>
      )}
      {remaining.length !== selected.length && (
        <div className="fleet-warning" role="status">
          Недоступно среди выбранных · {selected.length - remaining.length}
          <button type="button" className="secondary" disabled={disabled} onClick={() => onChange(remaining)}>
            Оставить доступные
          </button>
        </div>
      )}
      <BlockReason
        reason={
          !rows.length
            ? query
              ? 'По фильтру нет ПК.'
              : 'Нет доступных ПК.'
            : full
              ? 'Достигнут лимит выбора. Снимите отметку с одного ПК, чтобы выбрать другой.'
              : null
        }
      />
      <div
        className="station-options"
        onPointerDown={startSweep}
        onPointerMove={(e) => {
          if (e.buttons & 1) paint(e);
        }}
        onPointerUp={(e) => {
          if (sweep.current?.pointer === e.pointerId) {
            paint(e);
            sweep.current = null;
          }
        }}
        onLostPointerCapture={() => {
          sweep.current = null;
        }}
        onPointerCancel={() => {
          sweep.current = null;
        }}
      >
        {visible.map((s) => {
          const checked = picked.has(s.id),
            ok = allowed.has(s.id),
            job = jobs.get(s.id);
          const status = job === 'queued' ? 'В очереди' : job === 'delivered' ? 'Выполняется' : null;
          const detail = !stationAvailable(s)
            ? status
              ? 'Нет связи · ' + status
              : 'Нет связи'
            : status
              ? status
              : !ok
                ? blockedReason?.(s) || 'Недоступно'
                : (linuxLabel(s) ??
                  (s.online && s.serviceOnline ? 'В сети' : s.online ? 'Только Agent' : 'Только Service'));
          return (
            <div
              className="check-label station-option"
              data-station-id={s.id}
              data-available={ok || !!job}
              data-job={job}
              data-selected={checked}
              key={s.id}
            >
              <Checkbox.Root
                id={prefix + s.id}
                className="f5-checkbox"
                checked={checked}
                disabled={disabled || (!checked && (full || !ok))}
                onCheckedChange={(v) =>
                  v === true ? add(s.id) : onChange(selected.filter((id) => id !== s.id))
                }
              >
                <Checkbox.Indicator>
                  <svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true">
                    <path
                      d="m3 8 3 3 7-7"
                      fill="none"
                      stroke="currentColor"
                      strokeWidth="2"
                      strokeLinecap="round"
                      strokeLinejoin="round"
                    />
                  </svg>
                </Checkbox.Indicator>
              </Checkbox.Root>
              <label htmlFor={prefix + s.id}>
                {s.name} <small>{detail}</small>
              </label>
            </div>
          );
        })}
      </div>
      {rows.length > size && (
        <Pagination
          total={rows.length}
          page={current}
          size={size}
          onPage={setPage}
          label="Страницы выбора ПК"
        />
      )}
    </div>
  );
}
