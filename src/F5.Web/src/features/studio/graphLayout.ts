import type { GraphNode, Position } from './GraphCard';

export const cardWidth = 220;
export const inputY = 53;
export const outletY = (index: number) => 101 + 24 * index;
export const cardHeight = (node: GraphNode) => node.kind === 'end' ? 106 : node.kind === 'action' ? 167 : 143;
export const gridPosition = (nodeId: string, index: number): Position => ({
  nodeId, x: 40 + (index % 3) * 262, y: 40 + Math.floor(index / 3) * 215,
});

const clearance = 9;
const margin = 20;
type Point = { x: number; y: number };
type Bounds = { id: string; left: number; right: number; top: number; bottom: number };

export function cardBounds(position: Position, node: GraphNode): Bounds {
  return {
    id: position.nodeId, left: position.x - clearance, right: position.x + cardWidth + clearance,
    top: position.y - clearance, bottom: position.y + cardHeight(node) + clearance,
  };
}

/** Fit the occupied part of the canvas, including the return lanes of leftward links. */
export function graphFit(positions: Position[], width: number) {
  const x = positions.map(p => p.x);
  const left = Math.min(...x);
  const span = Math.max(...x) - left + cardWidth + 2 * margin;
  const zoom = Math.max(20, Math.min(115, Math.floor(100 * width / span)));
  return { zoom, scrollLeft: left * zoom / 100 };
}

export const canvas = {
  width: 1600 + 2 * margin, height: 1100 + 2 * margin, origin: -margin,
};

function ordered(values: number[]) {
  return [...new Set(values)].sort((a, b) => a - b);
}

type Visit = { point: Point; cost: number; score: number; previous?: Visit };

/**
 * Orthogonal A* on the card boundaries. Each neighbouring segment is wholly inside
 * or outside a box because the grid includes all box edges. Penalise bends to
 * avoid stairs, and keep the first and last segment horizontal at both ports.
 */
export function connector(a: Position, b: Position, branch: number, boxes: Bounds[]): string | null {
  // Prefer separate tracks for success, failure and timeout, even with a shared destination.
  const offset = (2 - branch) * 4;
  if (offset > 0) {
    const lanes = boxes.map(box => ({
      id: box.id, left: box.left - offset, right: box.right + offset,
      top: box.top - offset, bottom: box.bottom + offset,
    }));
    const path = route(a, b, branch, lanes, clearance + offset);
    if (path) return path;
  }
  return route(a, b, branch, boxes, clearance);
}

function route(a: Position, b: Position, branch: number, boxes: Bounds[], gap: number): string | null {
  const from = { x: a.x + cardWidth, y: a.y + outletY(branch) - 5 };
  const to = { x: b.x, y: b.y + inputY };
  const start = { x: from.x + gap, y: from.y };
  const end = { x: to.x - gap, y: to.y };
  const clear = (p: Point, q: Point, port?: string) => !boxes.some(box => box.id !== port &&
    Math.min(p.x, q.x) < box.right && Math.max(p.x, q.x) > box.left &&
    Math.min(p.y, q.y) < box.bottom && Math.max(p.y, q.y) > box.top);
  // A manually overlapping card can cover a port. Never draw a false connection through it.
  if (!clear(from, start, a.nodeId) || !clear(end, to, b.nodeId)) return null;

  const xs = ordered(boxes.flatMap(box => [box.left, box.right]));
  const ys = ordered([start.y, end.y, ...boxes.flatMap(box => [box.top, box.bottom])]);
  const distance = (p: Point, q: Point) => Math.abs(p.x - q.x) + Math.abs(p.y - q.y);
  const queue: Visit[] = [{ point: start, cost: 0, score: distance(start, end) }];
  const best = new Map<number, number>();
  while (queue.length) {
    const current = queue.pop()!;
    const p = current.point;
    if (p.x === end.x && p.y === end.y) {
      const points: Point[] = [to];
      for (let visit: Visit | undefined = current; visit; visit = visit.previous) points.push(visit.point);
      points.push(from);
      return points.reverse().map((point, i) => (i ? 'L' : 'M') + point.x + ' ' + point.y).join(' ');
    }
    const x = xs.indexOf(p.x), y = ys.indexOf(p.y);
    const prev = current.previous?.point ?? from;
    for (const [i, j] of [[x - 1, y], [x + 1, y], [x, y - 1], [x, y + 1]]) {
      const point = { x: xs[i], y: ys[j] };
      if (point.x === undefined || point.y === undefined || !clear(p, point)) continue;
      const vertical = i === x;
      const key = 2 * (j * xs.length + i) + Number(vertical);
      const bend = vertical !== (prev.x === p.x);
      const cost = current.cost + distance(p, point) + (bend ? 20 : 0);
      if ((best.get(key) ?? Infinity) <= cost) continue;
      best.set(key, cost);
      const score = cost + distance(point, end);
      const insert = queue.findIndex(v => v.score < score);
      queue.splice(insert < 0 ? queue.length : insert, 0, { point, cost, score, previous: current });
    }
  }
  return null;
}
