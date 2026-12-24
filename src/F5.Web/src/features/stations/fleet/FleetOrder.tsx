import { useWorkspace } from '../../../app/workspace/Workspace';
import { useLayoutEffect, useRef, useState, type DragEvent } from 'react';
import { GripVertical, RotateCcw } from 'lucide-react';

type Seat = { id: string; name: string };
// Only station IDs determine positions. Polling, page changes and filtering
// must never transfer selection or a running command to a different machine.
export function useFleetOrder(rows: Seat[], enabled: boolean) {
  const {
    data: { order },
    update,
  } = useWorkspace();
  const [source, pick] = useState(''),
    [target, hover] = useState(''),
    [announcement, say] = useState('');
  const dragging = useRef('');
  const grid = useRef<HTMLDivElement>(null);
  const before = useRef(new Map<string, DOMRect>());
  const ranks = new Map(order.map((id, i) => [id, i]));
  const [sort, setSort] = useState(order.length ? 'custom' : 'name');
  const sorted = sort === 'custom';
  function compare(a: Seat, b: Seat) {
    return sorted ? (ranks.get(a.id) ?? order.length) - (ranks.get(b.id) ?? order.length) : 0;
  }
  function clear() {
    dragging.current = '';
    pick('');
    hover('');
  }
  useLayoutEffect(() => {
    if (!enabled) clear();
  }, [enabled]);
  useLayoutEffect(() => {
    if (!source) return;
    function cancel(e: KeyboardEvent) {
      if (e.key === 'Escape') {
        clear();
        say('Перемещение отменено');
      }
    }
    document.addEventListener('keydown', cancel);
    return () => document.removeEventListener('keydown', cancel);
  }, [source]);
  function elements() {
    return Array.from(grid.current?.querySelectorAll<HTMLElement>('[data-seat-id]') || []);
  }
  useLayoutEffect(() => {
    if (!before.current.size) return;
    for (const el of elements()) {
      const prev = before.current.get(el.dataset.seatId!);
      if (!prev) continue;
      const box = el.getBoundingClientRect();
      const x = prev.x - box.x,
        y = prev.y - box.y;
      if (x || y)
        el.animate([{ transform: 'translate(' + x + 'px,' + y + 'px)' }, { transform: 'none' }], {
          duration: 225,
          easing: 'cubic-bezier(.2,.8,.2,1)',
        });
    }
    before.current.clear();
  }, [order]);
  function save(next: string[], message: string) {
    if (!matchMedia('(prefers-reduced-motion: reduce)').matches)
      for (const el of elements()) before.current.set(el.dataset.seatId!, el.getBoundingClientRect());
    update({ order: next });
    setSort(next.length ? 'custom' : 'name');
    clear();
    say(message);
  }
  function move(from: string, to: string, visible: Seat[]) {
    clear();
    if (!enabled || from === to || !from) return;
    const ids = visible.map((s) => s.id),
      a = ids.indexOf(from),
      b = ids.indexOf(to);
    if (a < 0 || b < 0) return;
    const orderIds = [...rows]
      .sort(
        (a, b) =>
          compare(a, b) ||
          a.name.localeCompare(b.name, 'ru', { numeric: true, sensitivity: 'base' }) ||
          a.id.localeCompare(b.id),
      )
      .map((s) => s.id);
    // Reorder only visible slots, including when a filter hides intermediate PCs.
    const slots = new Set(ids);
    ids.splice(a, 1);
    ids.splice(b, 0, from);
    let i = 0;
    save(
      orderIds.map((id) => (slots.has(id) ? ids[i++] : id)),
      visible[a].name + ' · место ' + (b + 1) + '.',
    );
  }
  const picked = rows.find((p) => p.id === source);
  function tile(p: Seat, visible: Seat[]) {
    if (!enabled) return {};
    const hint = 'Переместить ' + p.name;
    return {
      attrs: {
        'data-seat-id': p.id,
        'data-dragging': source === p.id,
        'data-drop': target === p.id && source !== p.id,
        onDragOver: (e: DragEvent) => {
          if (!dragging.current) return;
          e.preventDefault();
          e.dataTransfer.dropEffect = 'move';
          hover(p.id);
        },
        onDrop: (e: DragEvent) => {
          if (!dragging.current) return;
          e.preventDefault();
          move(dragging.current, p.id, visible);
        },
      },
      grip: (
        <button
          type="button"
          className="seat-grip secondary"
          draggable
          title={picked ? 'На место ' + p.name : 'Перетащите карточку или выберите два места'}
          aria-label={hint}
          aria-pressed={p.id === source}
          onClick={() => {
            if (source) move(source, p.id, visible);
            else {
              pick(p.id);
              say('Выбрано ' + p.name + '. Укажите место или нажмите Escape.');
            }
          }}
          onDragStart={(e) => {
            e.dataTransfer.effectAllowed = 'move';
            e.dataTransfer.setData('text/plain', p.name);
            e.dataTransfer.setDragImage(e.currentTarget.closest('article')!, 35, 22);
            dragging.current = p.id;
            pick(p.id);
          }}
          onDragEnd={clear}
        >
          <GripVertical size={17} aria-hidden />
        </button>
      ),
    };
  }
  return {
    grid,
    tile,
    sort,
    compare,
    change: (mode: string) => {
      clear();
      setSort(mode);
    },
    custom: !!order.length,
    status: enabled && (
      <div className="seat-arrange" role="status">
        {picked && !dragging.current ? (
          <>
            <span>{picked.name} · выберите место</span>
            <button type="button" className="secondary" onClick={clear}>
              Отмена
            </button>
          </>
        ) : (
          <>
            {sorted && (
              <button
                type="button"
                className="secondary"
                title="Сбросить расстановку станций"
                onClick={() => save([], 'Восстановлен порядок по имени')}
              >
                <RotateCcw size={14} />
                По имени
              </button>
            )}
            <span className="seat-announcement">{announcement}</span>
          </>
        )}
      </div>
    ),
  };
}
