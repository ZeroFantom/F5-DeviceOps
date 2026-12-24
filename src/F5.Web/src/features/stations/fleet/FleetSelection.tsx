import { useEffect, useRef, type PointerEvent, type ReactNode } from 'react';
import { Check } from 'lucide-react';

type PickProps = {
  selected: string[];
  change: (ids: string[]) => void;
  disabled: boolean;
  limit?: number;
  children: ReactNode;
};
type Stroke = {
  pointer: number;
  x: number;
  y: number;
  first: string;
  adding: boolean;
  changed: boolean;
  ids: Set<string>;
  timer: number;
};
const seat = (target: EventTarget | null) =>
  target instanceof Element ? target.closest<HTMLElement | SVGElement>('[data-pick-id]') : null;

export function SelectionMark({
  name,
  remove,
  disabled,
}: {
  name: string;
  remove: () => void;
  disabled: boolean;
}) {
  return (
    <button
      type="button"
      className="selection-mark"
      role="checkbox"
      aria-checked="true"
      aria-label={'Снять отметку ' + name}
      title={'Снять отметку ' + name}
      disabled={disabled}
      onClick={remove}
    >
      <Check size={15} strokeWidth={2.75} aria-hidden />
    </button>
  );
}

// Ordinary clicks inspect the station. A press or a stroke over two stations
// starts multiselect. The separate reorder handle and job controls never pick.
export function FleetSelection({ children, selected, change, disabled, limit = 100 }: PickProps) {
  const active = useRef<Stroke | null>(null),
    suppress = useRef(false);
  function stop() {
    if (active.current) window.clearTimeout(active.current.timer);
    active.current = null;
  }
  useEffect(() => {
    if (disabled) stop();
    window.addEventListener('blur', stop);
    return () => {
      window.removeEventListener('blur', stop);
      stop();
    };
  }, [disabled]);
  function start(e: PointerEvent<HTMLDivElement>) {
    if (e.button !== 0 || !e.isPrimary) return;
    stop();
    suppress.current = false;
    if ((e.target as Element).closest('[data-pick-mark]')) return;
    const target = (e.target as Element).closest<HTMLElement | SVGElement>('[data-pick-open]');
    const row = seat(target),
      first = row?.dataset.pickId;
    if (!target || !row || !first || disabled) return;
    const ids = new Set(selected);
    if (!ids.has(first) && row.dataset.pickable !== 'true') return;
    const stroke: Stroke = {
      pointer: e.pointerId,
      x: e.clientX,
      y: e.clientY,
      first,
      adding: !ids.has(first),
      ids,
      changed: false,
      timer: 0,
    };
    active.current = stroke;
    target.setPointerCapture(e.pointerId);
    stroke.timer = window.setTimeout(() => {
      if (active.current === stroke && row.isConnected) paint(stroke, [row]);
    }, 360);
  }
  function paint(stroke: Stroke, rows: (HTMLElement | SVGElement)[]) {
    window.clearTimeout(stroke.timer);
    suppress.current = stroke.changed = true;
    const { ids, adding } = stroke;
    const count = ids.size;
    for (const row of rows) {
      const id = row.dataset.pickId;
      if (!id) continue;
      if (!adding) ids.delete(id);
      else if (row.dataset.pickable === 'true' && ids.size < limit) ids.add(id);
    }
    if (ids.size !== count) change([...ids]);
  }
  function move(e: PointerEvent<HTMLDivElement>) {
    const stroke = active.current;
    if (!stroke || stroke.pointer !== e.pointerId || disabled) return;
    const dx = e.clientX - stroke.x,
      dy = e.clientY - stroke.y;
    if (!stroke.changed && Math.hypot(dx, dy) < 7) return;
    // Interpolate sparse mouse events so a quick sweep keeps the middle PCs.
    const steps = Math.max(1, Math.ceil(Math.hypot(dx, dy) / 10));
    const rows = new Set<HTMLElement | SVGElement>();
    for (let i = 0; i <= steps; i++) {
      const row = seat(document.elementFromPoint(stroke.x + (dx * i) / steps, stroke.y + (dy * i) / steps));
      if (row && e.currentTarget.contains(row)) rows.add(row);
    }
    stroke.x = e.clientX;
    stroke.y = e.clientY;
    if (!stroke.changed && ![...rows].some((row) => row.dataset.pickId !== stroke.first)) {
      suppress.current = true;
      return;
    }
    if (!stroke.changed) {
      const first = seat(e.target);
      if (first?.dataset.pickId === stroke.first) rows.add(first);
    }
    paint(stroke, [...rows]);
  }
  function toggle(target: EventTarget) {
    const row = seat(target),
      id = row?.dataset.pickId;
    if (disabled || !id) return;
    if (selected.includes(id)) change(selected.filter((x) => x !== id));
    else if (row.dataset.pickable === 'true' && selected.length < limit) change([...selected, id]);
  }
  return (
    <div
      className="fleet-body"
      data-multiple={!!selected.length}
      onPointerDownCapture={start}
      onPointerMove={(e) => {
        if (e.buttons & 1) move(e);
      }}
      onPointerUp={(e) => {
        if (active.current?.pointer === e.pointerId) {
          move(e);
          stop();
        }
      }}
      onLostPointerCapture={stop}
      onPointerCancel={stop}
      onClickCapture={(e) => {
        const target = (e.target as Element).closest('[data-pick-open]');
        if (!target) return;
        if (suppress.current && e.detail) {
          suppress.current = false;
          e.preventDefault();
          e.stopPropagation();
          return;
        }
        const id = seat(target)?.dataset.pickId;
        const add =
          selected.length > 0 && id && !selected.includes(id) && seat(target)?.dataset.pickable === 'true';
        if ((e.target as Element).closest('[data-pick-mark]') || add || e.ctrlKey || e.metaKey) {
          e.preventDefault();
          e.stopPropagation();
          toggle(target);
        }
      }}
      onKeyDownCapture={(e) => {
        if (
          e.key === 'Escape' &&
          selected.length &&
          !disabled &&
          !e.defaultPrevented &&
          !(e.target as Element).closest('dialog,.seat-grip')
        ) {
          stop();
          change([]);
          return;
        }
        if (e.key === ' ' && (e.target as Element).closest('[data-pick-open]')) {
          e.preventDefault();
          e.stopPropagation();
          if (!e.repeat) toggle(e.target);
        }
      }}
    >
      {children}
    </div>
  );
}
