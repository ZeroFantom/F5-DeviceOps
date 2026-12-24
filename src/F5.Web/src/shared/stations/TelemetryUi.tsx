import { Bar } from '../charts/ChartMode';
import { linuxLabel, linuxMode } from './LinuxStation';
import { Pagination } from '../ui/Pagination';
import { SelectField } from '../ui/WorkspaceUi';
import { useState } from 'react';
import type { Station } from './types';
const stationOrder = new Intl.Collator('ru', { numeric: true, sensitivity: 'base' });
export function stationAvailable(s: Station) {
  return s.online || (s.serviceOnline && !linuxMode(s));
}
export function StationSelect<T extends Station>({
  stations,
  value,
  onChange,
  all = false,
  disabled = false,
  history = false,
  label = 'Рабочая станция',
  empty,
  available = stationAvailable,
}: {
  stations: readonly T[];
  value: string;
  onChange: (id: string) => void;
  all?: boolean;
  disabled?: boolean;
  history?: boolean;
  label?: string;
  empty?: string;
  available?: (pc: T) => boolean;
}) {
  const options = [...stations]
    .sort((a, b) => stationOrder.compare(a.name, b.name))
    .map((s) => ({
      value: s.id,
      label: s.name,
      disabled: !history && !available(s),
      detail: !stationAvailable(s)
        ? 'Нет связи'
        : !available(s)
          ? 'Недоступно для этого действия'
          : (linuxLabel(s) ??
            (s.online && s.serviceOnline
              ? 'Agent и Service на связи'
              : s.online
                ? 'Только Agent'
                : 'Только Service')),
    }));
  if (value && !options.some((o) => o.value === value))
    options.unshift({ value, label: 'ПК недоступен', detail: 'Выберите другую станцию', disabled: true });
  return (
    <SelectField
      label={label}
      value={value}
      onChange={onChange}
      disabled={disabled}
      options={[{ value: '', label: empty ?? (all ? 'Весь клуб' : 'Выберите ПК') }, ...options]}
    />
  );
}
export const number = (n: number | null | undefined, suffix = '') =>
  n == null || !Number.isFinite(n) ? '—' : n.toLocaleString('ru-RU', { maximumFractionDigits: 1 }) + suffix;
export const date = (v: string | null | undefined) =>
  v && Number.isFinite(Date.parse(v)) ? new Date(v).toLocaleString('ru-RU') : '—';
export function bytes(n: number | null | undefined) {
  if (n == null || !Number.isFinite(n)) return '—';
  const units = ['Б', 'КиБ', 'МиБ', 'ГиБ', 'ТиБ'];
  let i = 0;
  while (n >= 1024 && i < units.length - 1) {
    n /= 1024;
    i++;
  }
  return number(n, ' ' + units[i]);
}
export function Metrics({ items }: { items: { label: string; value: string; detail?: string }[] }) {
  return (
    <div className="metrics">
      {items.map((x) => (
        <article key={x.label}>
          <span>{x.label}</span>
          <strong>{x.value}</strong>
          {x.detail && <small>{x.detail}</small>}
        </article>
      ))}
    </div>
  );
}
export function Rank({
  title,
  items,
  format = number,
}: {
  title: string;
  items: { name: string; value: number }[];
  format?: (n: number) => string;
}) {
  const [page, setPage] = useState(0),
    [size, setSize] = useState(6);
  const rows = items.filter((x) => Number.isFinite(x.value) && x.value > 0).sort((a, b) => b.value - a.value),
    max = rows[0]?.value || 1;
  const current = Math.min(page, Math.max(0, Math.ceil(rows.length / size) - 1));
  return (
    <section className="panel rank-panel">
      <h3>{title}</h3>
      {rows.length ? (
        rows.slice(current * size, (current + 1) * size).map((x, i) => (
          <div className="rank-row" key={x.name + i}>
            <div>
              <span>{x.name}</span>
              <strong>{format(x.value)}</strong>
            </div>
            <Bar ratio={x.value / max} />
          </div>
        ))
      ) : (
        <p>Нет измерений.</p>
      )}
      {rows.length > 0 && (
        <Pagination
          total={rows.length}
          page={current}
          size={size}
          sizes={[6, 12, 24, 48]}
          onPage={setPage}
          onSize={(n) => {
            setSize(n);
            setPage(0);
          }}
          label={'Страницы · ' + title}
        />
      )}
    </section>
  );
}
export { Trend } from '../charts/Timeline';
