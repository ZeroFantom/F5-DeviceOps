import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import type { PointerEvent } from 'react';
import type { Grid } from './DesktopEditor';

// A null zoom follows viewport changes. Manual zoom is an absolute scale of the source PC.
export function useDesktopZoom(grid: Grid, selected: number) {
  const viewport = useRef<HTMLDivElement>(null),
    board = useRef<HTMLDivElement>(null);
  const [fit, setFit] = useState(1),
    [manual, setManual] = useState<number | null>(null);
  const pan = useRef<{ id: number; x: number; y: number; left: number; top: number } | null>(null);
  const anchor = useRef<{ x: number; y: number; dx: number; dy: number } | null>(null);
  const min = Math.min(0.25, fit),
    max = Math.max(2, fit),
    scale = manual === null ? fit : Math.max(min, Math.min(max, manual));
  useLayoutEffect(() => {
    const el = viewport.current!;
    function measure() {
      // Measure the border box, unaffected by scrollbars left over from a larger zoom.
      if (el.offsetWidth && el.offsetHeight)
        setFit(Math.min((el.offsetWidth - 3) / grid.width, (el.offsetHeight - 3) / grid.height, 2));
    }
    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(el);
    return () => observer.disconnect();
  }, [grid.width, grid.height]);

  function zoom(next: number | null, pointer?: { clientX: number; clientY: number }) {
    const area = viewport.current!,
      rect = board.current!.getBoundingClientRect(),
      box = area.getBoundingClientRect();
    const bounded = next === null ? null : Math.min(max, Math.max(min, next));
    const focus = board.current!.querySelector('[aria-pressed=true]')?.getBoundingClientRect();
    const cx = focus && focus.x + focus.width / 2,
      cy = focus && focus.y + focus.height / 2;
    const visible =
      cx != null && cy != null && cx > box.left && cx < box.right && cy > box.top && cy < box.bottom;
    const px = pointer?.clientX ?? (visible ? cx : box.left + area.clientWidth / 2);
    const py = pointer?.clientY ?? (visible ? cy : box.top + area.clientHeight / 2);
    if (bounded !== null && bounded !== scale) {
      anchor.current = {
        x: (px - rect.x) / rect.width,
        y: (py - rect.y) / rect.height,
        dx: px - box.x,
        dy: py - box.y,
      };
    } else anchor.current = null;
    setManual(bounded);
  }
  useLayoutEffect(() => {
    const el = viewport.current!,
      a = anchor.current;
    if (manual === null) {
      el.scrollTo(0, 0);
      return;
    }
    if (!a) return;
    const box = el.getBoundingClientRect(),
      r = board.current!.getBoundingClientRect();
    el.scrollBy(r.left + a.x * r.width - box.left - a.dx, r.top + a.y * r.height - box.top - a.dy);
    anchor.current = null;
  }, [scale, manual]);
  useEffect(() => {
    const el = viewport.current!;
    const wheel = (e: WheelEvent) => {
      if (!e.ctrlKey && !e.metaKey) return;
      e.preventDefault();
      zoom(scale * Math.exp(-Math.max(-200, Math.min(200, e.deltaY)) * 0.002), e);
    };
    el.addEventListener('wheel', wheel, { passive: false });
    return () => el.removeEventListener('wheel', wheel);
  });
  function reveal(n: number) {
    const el = viewport.current,
      icon = board.current?.children[n];
    if (!el || !icon) return;
    const box = el.getBoundingClientRect(),
      r = icon.getBoundingClientRect();
    const left = box.x + el.clientLeft,
      top = box.y + el.clientTop;
    const dx = Math.min(0, r.left - left) || Math.max(0, r.right - left - el.clientWidth);
    const dy = Math.min(0, r.top - top) || Math.max(0, r.bottom - top - el.clientHeight);
    if (dx || dy) el.scrollBy(dx, dy);
  }
  useLayoutEffect(() => {
    reveal(selected);
  }, [selected]);
  const mousePan = {
    onPointerDown(e: PointerEvent<HTMLDivElement>) {
      if (e.pointerType === 'touch' || e.button !== 0 || (e.target as Element).closest('button')) return;
      const el = e.currentTarget;
      if (
        e.clientX - el.getBoundingClientRect().left > el.clientWidth ||
        e.clientY - el.getBoundingClientRect().top > el.clientHeight
      )
        return;
      pan.current = { id: e.pointerId, x: e.clientX, y: e.clientY, left: el.scrollLeft, top: el.scrollTop };
      el.setPointerCapture(e.pointerId);
    },
    onPointerMove(e: PointerEvent<HTMLDivElement>) {
      const p = pan.current;
      if (p && p.id === e.pointerId)
        e.currentTarget.scrollTo(p.left + p.x - e.clientX, p.top + p.y - e.clientY);
    },
    onLostPointerCapture() {
      pan.current = null;
    },
  };
  return { viewport, board, zoom, scale, min, max, fit, mousePan, reveal, fitted: manual === null };
}
