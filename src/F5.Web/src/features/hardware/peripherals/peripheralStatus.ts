export const names = { mouse: 'Мышь', keyboard: 'Клавиатура', monitor: 'Монитор', headset: 'Наушники' };
export type Kind = keyof typeof names;
interface Link {
  kind: Kind;
  connected: boolean | null;
  since: string;
}
export interface PeripheralLinks {
  at: string;
  devices: Link[];
}

export const missingLinks = (report?: PeripheralLinks | null) =>
  report?.devices?.filter((x) => x.connected === false && Object.hasOwn(names, x.kind)) ?? [];
export const missingLabel = (report?: PeripheralLinks | null) => {
  const labels = missingLinks(report).map((x) => names[x.kind].toLowerCase());
  return labels.length ? 'Нет подключения · ' + labels.join(', ') : '';
};
