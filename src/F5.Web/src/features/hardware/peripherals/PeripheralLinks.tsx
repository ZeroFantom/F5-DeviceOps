import { Headphones, Keyboard, Monitor, Mouse, Unplug } from 'lucide-react';
import { date } from '../../../shared/stations/TelemetryUi';
import './PeripheralLinks.css';

const names = { mouse: 'Мышь', keyboard: 'Клавиатура', monitor: 'Монитор', headset: 'Наушники' };
const icons = { mouse: Mouse, keyboard: Keyboard, monitor: Monitor, headset: Headphones };
type Kind = keyof typeof names;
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
export function MissingDevices({ report }: { report?: PeripheralLinks | null }) {
  const missing = missingLinks(report);
  if (!missing.length) return null;
  return (
    <span className="missing-links" title={missingLabel(report)}>
      <Unplug size={14} aria-hidden />
      <span>{missing.map((x) => names[x.kind]).join(' · ')}</span>
    </span>
  );
}
export function PeripheralOverview({ report }: { report?: PeripheralLinks | null }) {
  const headset = report?.devices.find((x) => x.kind === 'headset');
  return (
    <section className="peripheral-links" aria-label="Подключение устройств">
      <header>
        <h3>Подключение устройств</h3>
        <small>{report ? 'Проверено ' + date(report.at) : 'Нет свежего отчёта службы'}</small>
      </header>
      <div className="link-grid">
        {(Object.keys(names) as Kind[]).map((kind) => {
          const link = report?.devices.find((x) => x.kind === kind);
          const state =
            link?.connected === true ? 'online' : link?.connected === false ? 'missing' : 'unknown';
          const Icon = icons[kind];
          return (
            <div key={kind} className="link-status" data-state={state}>
              <Icon size={19} aria-hidden />
              <div>
                <strong>{names[kind]}</strong>
                <small>
                  {state === 'missing' ? 'Нет подключения' : state === 'online' ? 'Подключено' : 'Неизвестно'}
                </small>
                {state === 'missing' && link && <small>с {date(link.since)}</small>}
              </div>
            </div>
          );
        })}
      </div>
      {headset?.connected === true && (
        <small>
          Windows может показывать одну USB-гарнитуру двумя строками. Если «Динамики» и «Микрофон» активны на
          одном поддерживаемом USB-интерфейсе, F5 распознаёт гарнитуру. Слышимость проверяется отдельно.
        </small>
      )}
      {headset && headset.connected == null && (
        <small>
          Службе не удалось определить подключение наушников. По одной записи «Динамики» нельзя отличить
          гарнитуру от колонок.
        </small>
      )}
    </section>
  );
}
