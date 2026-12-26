import { Cloud, Flag, Network, Shield, Wind, X } from 'lucide-react';
import './network-badges.css';

export interface NetworkReport {
  publicIp?: string | null;
  countryCode?: string | null;
  country?: string | null;
  region?: string | null;
  vpn?: boolean | null;
  zapret?: boolean | null;
  warp?: boolean | null;
  fixnet?: boolean | null;
  langameVpnByIp?: boolean | null;
}
type Latest = NetworkReport | null | undefined;
const flags = {
  foreign: { label: 'Вне России', icon: Flag, hint: 'Внешний IP за пределами России' },
  vpn: { label: 'VPN', icon: Shield, hint: 'Подключён VPN-адаптер' },
  zapret: { label: 'Zapret', icon: Wind, hint: 'Процесс Zapret запущен' },
  warp: { label: 'WARP', icon: Cloud, hint: 'Подключён адаптер Cloudflare WARP' },
  fixnet: { label: 'Fixnet', icon: Network, hint: 'Процесс Fixnet запущен' },
};
export type NetworkFilter = keyof typeof flags;
const keys = Object.keys(flags) as NetworkFilter[];
const regions = new Intl.DisplayNames(['ru'], { type: 'region' });
function country(data: Latest) {
  const code = data?.countryCode?.toUpperCase();
  return code && /^[A-Z]{2}$/.test(code) ? code : null;
}
function location(data: Latest) {
  const code = country(data);
  if (!code) return '';
  const name = regions.of(code);
  return [name && name !== code ? name : data?.country || code, data?.region].filter(Boolean).join(' · ');
}
function marked(data: Latest, key: NetworkFilter) {
  if (key !== 'foreign') return data?.[key] === true;
  const code = country(data);
  return !!code && code !== 'RU';
}
export const networkMatch = (data: Latest, filters: NetworkFilter[]) =>
  filters.every((key) => marked(data, key));

export function langameVpnLabel(data: Latest) {
  if (data?.langameVpnByIp === true) return 'VPN LANGAME · вероятно включён (IP вне РФ: ' + (country(data) || '—') + ')';
  if (data?.langameVpnByIp === false) return 'VPN LANGAME · вероятно выключен (IP РФ)';
  return 'VPN LANGAME · неизвестно: ' + (data?.warp || data?.fixnet ? 'активен WARP/Fixnet' : 'нет свежих данных');
}

export function networkDescription(data: Latest) {
  if (!data) return;
  const info = [
    data.publicIp && 'Внешний IP · ' + data.publicIp,
    location(data),
    ...keys.slice(1).map((key) => marked(data, key) && flags[key].hint),
  ];
  return info.filter(Boolean).join('\n') || undefined;
}

export function NetworkBadges({
  data,
  compact = false,
  details = false,
}: {
  data: Latest;
  compact?: boolean;
  details?: boolean;
}) {
  if (!data) return null;
  const active = keys.filter((key) => (!compact || key === 'vpn' || key === 'foreign') && marked(data, key));
  const address = details ? [data.publicIp, location(data)].filter(Boolean).join(' · ') : '';
  if (!active.length && !address) return null;
  const summary = networkDescription(data);
  return (
    <span className="network-tags" role="group" title={summary} aria-label={summary}>
      {active.map((key) => {
        const { label, icon: Icon, hint } = flags[key];
        return (
          <span
            className="network-tag"
            data-network={key}
            key={key}
            title={key === 'foreign' ? summary : hint}
          >
            <Icon aria-hidden="true" size={12} />
            {key === 'foreign' ? country(data) : label}
          </span>
        );
      })}
      {address && <small>{address}</small>}
    </span>
  );
}

export function NetworkFilters({
  value,
  reports,
  change,
}: {
  value: NetworkFilter[];
  reports: Latest[];
  change: (next: NetworkFilter[]) => void;
}) {
  return (
    <div className="network-filters" role="group" aria-label="Сетевые фильтры">
      {keys.map((key) => {
        const { icon: Icon, label, hint } = flags[key],
          count = reports.filter((x) => marked(x, key)).length;
        const active = value.includes(key);
        return (
          <button
            type="button"
            className="secondary"
            data-network={key}
            key={key}
            aria-pressed={active}
            aria-label={label}
            title={hint + ' · ' + count + ' ПК'}
            disabled={!active && !count}
            onClick={() => change(active ? value.filter((x) => x !== key) : [...value, key])}
          >
            <Icon size={14} aria-hidden="true" />
            {label}
            <b>{count}</b>
          </button>
        );
      })}
      {!!value.length && (
        <button
          type="button"
          className="secondary"
          aria-label="Сбросить сетевые фильтры"
          title="Сбросить сетевые фильтры"
          onClick={() => change([])}
        >
          <X size={15} aria-hidden="true" />
        </button>
      )}
    </div>
  );
}
