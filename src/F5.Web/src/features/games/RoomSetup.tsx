import { Check } from 'lucide-react';
import { useId } from 'react';
import { date } from '../../shared/stations/TelemetryUi';

export type RoomTemplate<T> = {
  game: string;
  key: string;
  title: string;
  description: string;
  preset: T;
};

export function RoomTemplates<T>({ items, selected, apply }: {
  items: RoomTemplate<T>[];
  selected: (preset: T) => boolean;
  apply: (preset: T) => void;
}) {
  if (!items.length) return null;
  return (
    <div role="group" aria-label="Готовые настройки комнаты" className="room-templates">
      {items.map(({ key, title, description, preset }) => {
        const active = selected(preset);
        return (
          <button key={key} type="button" className="secondary" aria-pressed={active} onClick={() => apply(preset)}>
            <strong>{title}{active && <Check size={16} aria-hidden />}</strong>
            <small>{description}</small>
          </button>
        );
      })}
    </div>
  );
}

export function validVersion(id?: string) {
  return !id || (/^[a-z0-9](?:[a-z0-9._+-]{0,62}[a-z0-9])?$/i.test(id) && !id.includes('..'));
}

type VersionSource = { name: string; minecraftVersions?: string[]; inventoryAt?: string };
export function MinecraftVersionChoice({ host, peers, version, change }: {
  host?: VersionSource;
  peers: VersionSource[];
  version?: string;
  change: (version?: string) => void;
}) {
  const versions = host?.minecraftVersions ?? [];
  const common = (id: string) => peers.every((p) => p.minecraftVersions?.includes(id));
  const options = useId();
  const missing = version && host ? [host, ...peers].filter((p) => !p.minecraftVersions?.includes(version)) : [];
  return (
    <div className="room-version">
      <label>
        Версия Minecraft Java
        <input aria-label="Версия Minecraft Java" list={options} maxLength={64} autoComplete="off"
          value={version || ''} placeholder="Авто · по открытому миру" aria-invalid={!validVersion(version)}
          onChange={(e) => change(e.target.value || undefined)} />
        <datalist id={options}>
          {versions.map((id) => <option key={id} value={id} />)}
        </datalist>
      </label>
      {versions.length > 0 && (
        <div role="group" aria-label="Версии на хосте">
          <button type="button" className="secondary" aria-pressed={!version} onClick={() => change()}>Авто</button>
          {versions.slice().sort((a,b) => Number(common(b)) - Number(common(a))).map((id) => (
            <button key={id} type="button" className="secondary" aria-pressed={version === id} onClick={() => change(id)}>
              {id}{peers.length > 0 && common(id) && ' · у всех'}
            </button>
          ))}
        </div>
      )}
      <small>
        {!host ? 'Выберите хост, чтобы увидеть его версии.' :
          versions.length ? 'По инвентаризации ' + host.name + (host.inventoryAt ? ' · ' + date(host.inventoryAt) : '') :
          'Хост пока не сообщил список. Можно указать версию вручную или оставить «Авто».'}
        {' '}В TLauncher выберите ту же версию и моды.
      </small>
      {!validVersion(version) ? <small role="alert">Укажите идентификатор версии, например 1.21.4 или fabric-1.21.4.</small> :
        missing.length > 0 && <small role="status">Установка не подтверждена на {missing.map((p) => p.name).join(', ')}</small>}
    </div>
  );
}
