export interface Candidate {source:string; model:string; brand:string|null; diagonal:number|null; nativeWidth:number|null; nativeHeight:number|null; maxHz:number|null; curvature:'flat'|'curved'|null}
export interface Lookup { source:string; checkedAt:string; candidates:Candidate[]; limited:boolean }
export interface Passport {
  model: string; code: string; diagonal: number | null; curvature: 'flat' | 'curved' | null;
  nativeWidth: number | null; nativeHeight: number | null; maxHz: number | null;
  sourceUrl: string | null; checkedAt: string; revision: number;
}
export interface Seat {
  id: string; name: string; club: string; online: boolean;
  modeAt: string | null; width: number | null; height: number | null; hertz: number | null;
  detailAt: string | null; model: string | null; code: string | null; widthCm: number | null; heightCm: number | null;
  approxClass: string | null; passport: Passport | null; ramBytes: number | null; gpus: string[] | null; lookups: Lookup[] | null;
}
export interface Preferences { diagonal: string; resolution: string; hertz: string; curvature: string; ram: string }
export const emptyPreferences: Preferences = { diagonal: '', resolution: '', hertz: '', curvature: '', ram: '' };
export const matchLabels = ['Подходит', 'Нужно проверить', 'Не подходит'];
export function seatMatch(seat: Seat, p: Preferences) {
  const reasons: string[] = [];
  let rank = 0;
  function check(wanted: string, value: boolean | null, label: string) {
    if (!wanted) return;
    if (value === null) { rank = Math.max(rank, 1); reasons.push(label + ': нет данных'); }
    else if (!value) { rank = 2; reasons.push(label + ': не совпадает'); }
  }
  const exact = seat.passport?.diagonal;
  const cls = exact == null ? seat.approxClass : exact >= 23 && exact <= 25.5 ? '24' : exact >= 26 && exact <= 28.5 ? '27' : exact >= 30 && exact <= 34 ? '32' : 'other';
  check(p.diagonal, cls == null ? null : cls === p.diagonal, 'Диагональ');
  check(p.resolution, seat.width == null || seat.height == null ? null : p.resolution === seat.width + '×' + seat.height, 'Разрешение');
  check(p.hertz, seat.hertz == null ? null : seat.hertz >= Number(p.hertz), 'Частота');
  check(p.curvature, !seat.passport?.curvature ? null : seat.passport.curvature === p.curvature, 'Форма');
  check(p.ram, seat.ramBytes == null ? null : seat.ramBytes >= Number(p.ram) * 1024 ** 3, 'ОЗУ');
  if (!seat.online && rank < 2) { rank = 1; reasons.push('ПК не в сети'); }
  return { rank, reasons };
}
