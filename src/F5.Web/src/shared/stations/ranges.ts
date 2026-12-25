import { limits } from '../../config/runtime.ts';

/** Resolve station numbers by name, never by row or IP. A prefix disambiguates PC01 from VIP01. */
export function matchNumbers<T extends { id: string; name: string }>(
  text: string,
  visible: readonly T[],
): { items: T[]; error?: string } {
  const wanted = new Map<string, { prefix: string; n: number }>();
  for (const part of text.split(/[,;]/)) {
    const match = part.trim().match(/^([^\d,;]*?)(\d{1,6})(?:\s*[-–—]\s*([^\d,;]*?)(\d{1,6}))?$/);
    if (!match)
      return { items: [], error: 'Введите номера через запятую, например 1-5, 7, 12 или PC01–PC20.' };
    const prefix = match[1].toUpperCase();
    if (match[3] && match[3].toUpperCase() !== prefix)
      return { items: [], error: 'В одном диапазоне укажите одинаковые префиксы ПК.' };
    const first = Number(match[2]),
      last = Number(match[4] ?? match[2]);
    if (first > last) return { items: [], error: 'Укажите диапазон от меньшего номера к большему.' };
    for (let n = first; n <= last; n++) {
      wanted.set(prefix + n, { prefix, n });
      if (wanted.size > limits.stationBatch)
        return { items: [], error: 'Укажите не больше ' + limits.stationBatch + ' номеров за раз.' };
    }
  }
  const names = visible.map((pc) => ({
    pc,
    match: pc.name
      .trim()
      .toUpperCase()
      .match(/^(.*?)(\d+)$/),
  }));
  const items = new Map<string, T>();
  const missing: string[] = [];
  for (const [label, { prefix, n }] of wanted) {
    const matches = names.filter(
      ({ match }) => match && (!prefix || prefix === match[1]) && Number(match[2]) === n,
    );
    if (matches.length > 1)
      return { items: [], error: 'Номер ' + label + ' совпал у нескольких ПК. Уточните группу в фильтрах.' };
    if (!matches.length) missing.push(label);
    else items.set(matches[0].pc.id, matches[0].pc);
  }
  if (missing.length) return { items: [], error: 'Нет в отфильтрованном списке · ' + missing.join(', ') };
  return { items: [...items.values()] };
}
