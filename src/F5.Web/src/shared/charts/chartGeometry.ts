export type Point = { x: number; y: number };
const xy = (x: number, y: number) => x.toFixed(2) + ',' + y.toFixed(2);

// Monotone cubic Hermite interpolation: flat tangents at extrema, bounded
// slopes everywhere else. A smoothed line never invents a peak between samples.
export function curve(points: Point[], dx = 0, dy = 0) {
  const slope = (a: Point, b: Point) => (b.x === a.x ? 0 : (b.y - a.y) / (b.x - a.x));
  const tangents = points.map((p, i) => {
    if (points.length < 2) return 0;
    if (!i) return slope(p, points[1]);
    if (i === points.length - 1) return slope(points[i - 1], p);
    const a = slope(points[i - 1], p),
      b = slope(p, points[i + 1]);
    return a * b > 0 ? (2 * a * b) / (a + b) : 0;
  });
  let d = 'M' + xy(points[0].x + dx, points[0].y + dy);
  for (let i = 1; i < points.length; i++) {
    const a = points[i - 1],
      b = points[i],
      h = (b.x - a.x) / 3;
    d +=
      ' C' +
      xy(a.x + dx + h, a.y + dy + h * tangents[i - 1]) +
      ' ' +
      xy(b.x + dx - h, b.y + dy - h * tangents[i]) +
      ' ' +
      xy(b.x + dx, b.y + dy);
  }
  return d;
}

export function segments(
  rows: { t: number; values: (number | null | undefined)[] }[],
  index: number,
  gap: number,
  x: (t: number) => number,
  y: (v: number) => number,
  depth: boolean,
) {
  const chunks: Point[][] = [];
  let previous: number | undefined;
  for (const row of rows) {
    const n = row.values[index];
    if (n == null || !Number.isFinite(n)) {
      previous = undefined;
      continue;
    }
    if (previous === undefined || row.t - previous > gap) chunks.push([]);
    chunks[chunks.length - 1].push({ x: x(row.t), y: y(n) });
    previous = row.t;
  }
  return chunks.map((points) => {
    const line = curve(points);
    return {
      points,
      line,
      face: depth ? line + ' L' + curve([...points].reverse(), 10, -8).slice(1) + ' Z' : '',
    };
  });
}
