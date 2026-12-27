import type { Pc } from '../types';

// Compare readings against the server's receipt of this Agent heartbeat.
export function liveLighting(pc: Pc) {
  const age = Date.parse(pc.lastSeen || '') - Date.parse(pc.snapshot?.rgb?.at || '');
  return pc.online && age >= -60000 && age <= 90000;
}

const labels = { mouse: 'Мышь', keyboard: 'Клавиатура' };
type Unit = keyof typeof labels;
interface Value {
  color: string | null;
  detail: string;
  historical?: boolean;
}
export interface LightRow {
  unit: Unit;
  label: string;
  value?: Value;
  reason?: string;
}
const timestamp = new Intl.DateTimeFormat('ru-RU', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });

/** Never substitute the next boot target, the picker preview or a stale report for live state. */
export function readings(pc: Pc, fresh: boolean): LightRow[] {
  const watch = pc.snapshot?.rgb;
  const live = fresh && liveLighting(pc);
  return (['mouse', 'keyboard'] as const).map((unit) => {
    const row = { unit, label: labels[unit] };
    if (!fresh) return { ...row, reason: 'Нет свежих данных' };
    if (pc.serviceOnline && pc.peripheralLinks?.devices?.some((d) => d.kind === unit && d.connected === false))
      return { ...row, reason: 'Нет подключения' };
    if (!pc.online) return { ...row, reason: 'Агент не в сети' };
    if (!live) return { ...row, reason: watch ? 'Отчёт устарел' : 'Нет отчёта' };
    const reading = watch?.[unit];
    const missing = { ...row, reason: 'Цвет неизвестен' };
    if (!reading) return missing;
    const color = reading.color;
    if (color === null && reading.source === 'openrgb')
      return { ...row, value: { color: null, detail: 'OpenRGB · Direct' } };
    if (typeof color !== 'string' || !/^#[0-9a-f]{6}$/i.test(color)) return missing;
    const shade = color.toUpperCase();
    if (reading.source === 'openrgb') return { ...row, value: { color: shade, detail: 'OpenRGB · Direct' } };
    if (unit === 'keyboard' && reading.source === 'ucal')
      return { ...row, value: { color: shade, detail: 'F5 передаёт по USB' } };
    if (unit !== 'mouse' || reading.source !== 'ghub') return missing;
    const when = Date.parse(reading.acceptedAt);
    if (!Number.isFinite(when) || ![1, 2, 3].includes(reading.zones)) return missing;
    return {
      ...row,
      value: {
        color: shade,
        historical: true,
        detail: 'Принял G HUB · ' + reading.zones + '/3 зон · ' + timestamp.format(when),
      },
    };
  });
}
export function describeLight(row: LightRow) {
  return row.label + ' · ' + (row.value ? (row.value.color ?? 'Разные цвета') + ' · ' + row.value.detail : row.reason);
}
