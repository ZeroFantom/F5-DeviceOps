import { type useResource } from '../../../shared/hooks/useResource';
import { BadgeCheck, Usb } from 'lucide-react';
import { DataTable } from '../../../shared/ui/DataTable';
import { date } from '../../../shared/stations/TelemetryUi';
import type { Asset } from './PeripheralAssetsPanel';
interface Device {
  instance: string;
  kind: string;
  name: string;
  errorCode: number | null;
}
export interface Presence {
  at: string | null;
  state: string;
  devices: Device[];
  changes: { at: string; kind: string; device: Device }[];
}
export type Observation = ReturnType<typeof useResource<Presence>>;
export const ucalKeyboard = (device: Pick<Device, 'name' | 'kind'>) =>
  device.kind === 'keyboard' &&
  (device.name === 'Redragon Ucal Pro · K673RGB-PRO' ||
    device.name === 'Redragon Ucal Pro · K673RGB-PRO-MAX');
export function recentObservation(r: Observation) {
  const age = Date.now() - Date.parse(r.data?.at || '');
  return !r.loading && !r.error && r.data?.state === 'observed' && age >= -5000 && age <= 120000;
}
export function matchesPassport(stationId: string, d: Device, asset: Asset) {
  const kind = asset.kind === 'headset' ? 'audio-endpoint' : asset.kind;
  return (
    !!stationId &&
    asset.stationId === stationId &&
    kind === d.kind &&
    /^[a-f0-9]{64}$/.test(d.instance) &&
    asset.instance === d.instance
  );
}
const kinds: Record<string, string> = {
  monitor: 'Монитор',
  mouse: 'Мышь',
  keyboard: 'Клавиатура',
  'audio-endpoint': 'Аудиоустройство',
};
const changes: Record<string, string> = {
  'newly-observed': 'Обнаружено',
  'no-longer-observed': 'Больше не видно',
  'present-after-gap': 'Появилось после перерыва',
  'absent-after-gap': 'Отсутствует после перерыва',
  'metadata-changed': 'Изменились сведения',
};
const genericKeyboard = (name: string) =>
  /^(?:(?:usb |hid[- ]|gaming |standard |generic )*keyboard(?: device)?|(?:игровая |стандартная )?клавиатура(?: hid)?)$/i.test(
    name.split('·')[0].trim(),
  );
function DeviceName({
  device: d,
  assets,
  stationId,
}: {
  device: Device;
  assets: Asset[] | null;
  stationId: string;
}) {
  const matches = assets?.filter((a) => matchesPassport(stationId, d, a));
  const linked = matches?.length === 1 ? matches[0] : null;
  const kind = kinds[d.kind] || d.kind;
  if (ucalKeyboard(d))
    return (
      <>
        <strong>
          {kind} · {d.name}
        </strong>
        <small className="hw-model-confirmed">
          <BadgeCheck size={14} aria-hidden />
          Модель определена по коду HID
        </small>
        {linked && (
          <small>
            Паспорт · {linked.tag}
            {linked.model.trim() && linked.model !== d.name ? ' · ' + linked.model : ''}
          </small>
        )}
      </>
    );
  if (linked?.model.trim() && (d.kind !== 'keyboard' || !genericKeyboard(linked.model)))
    return (
      <>
        <strong>
          {kind} · {linked.model}
        </strong>
        <small className="hw-model-confirmed">
          <BadgeCheck size={14} aria-hidden />
          Модель по паспорту · {linked.tag}
        </small>
        <small>Windows · {d.name}</small>
      </>
    );
  // A shared USB ID is a hint in the current device list only. It must not identify a product for automation.
  if (
    d.kind === 'keyboard' &&
    d.errorCode === 0 &&
    genericKeyboard(d.name) &&
    /^[^·]+·\s*USB 258A:0049(?:\s*·\s*REV 0105)?$/i.test(d.name.trim())
  )
    return (
      <>
        <strong>{kind} · модель не определена</strong>
        <small>Windows · {d.name}</small>
        <small className="hw-model-hint">Возможная модель · Redragon Elf K649</small>
        <small>Этот USB-код встречается и у других моделей. Сверьте модель по наклейке на клавиатуре.</small>
        <small>
          <a href="https://redragon.ru/product/elf" target="_blank" rel="noopener noreferrer">
            ПО для Elf · K649-RGB 1.6.6
          </a>
        </small>
      </>
    );
  if (d.kind === 'keyboard' && genericKeyboard(d.name))
    return (
      <>
        <strong>{kind} · модель не определена</strong>
        <small>Windows · {d.name}</small>
        <small className="hw-model-hint">
          {!assets
            ? 'Нет актуальных данных паспорта.'
            : linked || matches!.length > 1
              ? 'Проверьте модель и привязку в паспортах периферии.'
              : 'Сверьте наклейку и привяжите этот экземпляр в паспорте ниже.'}
        </small>
      </>
    );
  if (d.kind === 'keyboard')
    return (
      <>
        <strong>
          {kind} · {d.name}
        </strong>
        <small>Название устройства из Windows</small>
      </>
    );
  return (
    <>
      {kind} · {d.name}
    </>
  );
}
export function PeripheralPresencePanel({
  observation: r,
  stationId,
  assets,
}: {
  observation: Observation;
  stationId: string;
  assets: Asset[] | null;
}) {
  const p = r.data;
  return (
    <section className="panel hw-panel hw-presence">
      <header className="hw-heading">
        <h3>
          <Usb size={18} aria-hidden />
          Наблюдения Windows
        </h3>
        {p?.at && (
          <small>
            {p.state === 'stale' ? 'Данные устарели · ' : ''}
            {date(p.at)}
          </small>
        )}
      </header>
      {r.error && <p role="alert">{r.error}</p>}
      {r.loading ? (
        <small>Загрузка…</small>
      ) : !p || p.state === 'unknown' ? (
        <small>Ожидаем отчёт службы</small>
      ) : (
        <>
          {!recentObservation(r) ? (
            <small>Ожидаем свежий список устройств</small>
          ) : p.devices.length ? (
            <DataTable listOnly columns={['Устройство', 'Экземпляр', 'Статус PnP']}>
              {p.devices.map((d) => (
                <tr key={d.instance}>
                  <td>
                    <DeviceName device={d} assets={assets} stationId={stationId} />
                  </td>
                  <td>
                    <code>{d.instance.slice(0, 12)}</code>
                  </td>
                  <td>
                    <span
                      className="monitor-status"
                      data-tone={d.errorCode == null ? undefined : d.errorCode === 0 ? 'ok' : 'urgent'}
                    >
                      {d.errorCode == null
                        ? 'Неизвестно'
                        : d.errorCode === 0
                          ? 'В норме'
                          : 'Ошибка ' + d.errorCode}
                    </span>
                  </td>
                </tr>
              ))}
            </DataTable>
          ) : (
            <small>На последнем снимке устройств нет</small>
          )}
          {p.changes.length > 0 && (
            <details className="hw-expand">
              <summary>История наблюдений · {p.changes.length}</summary>
              <DataTable listOnly columns={['Устройство', 'Изменение', 'Время']}>
                {p.changes
                  .slice()
                  .reverse()
                  .map((x, i) => (
                    <tr key={i}>
                      <td>
                        {x.device.name}
                        <small>{x.device.instance.slice(0, 12)}</small>
                      </td>
                      <td>{changes[x.kind] || x.kind}</td>
                      <td>{date(x.at)}</td>
                    </tr>
                  ))}
              </DataTable>
            </details>
          )}
        </>
      )}
    </section>
  );
}
