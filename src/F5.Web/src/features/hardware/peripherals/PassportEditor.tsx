import { useState } from 'react';
import { ApiError, messageOf, writeAdmin } from '../../../shared/api/api';
import type { PageProps } from '../../../shared/hooks/useResource';
import { Headphones, Keyboard, Monitor, Mouse, Usb } from 'lucide-react';
import type { Asset } from './PeripheralAssetsPanel';
import { matchesPassport, recentObservation, type Observation } from './PeripheralPresencePanel';

export const assetNames: Record<string, string> = {
  mouse: 'Мышь', keyboard: 'Клавиатура', monitor: 'Монитор', headset: 'Гарнитура',
};

const icons: Record<string, typeof Mouse> = { mouse: Mouse, keyboard: Keyboard, monitor: Monitor, headset: Headphones };

export function AssetIcon({ kind }: { kind: string }) {
  const Icon = icons[kind] ?? Usb;
  return <Icon size={17} role="img" aria-label={assetNames[kind] ?? 'Устройство'} />;
}

export const identityLabel = (identity: Asset['identity']) => {
  if (identity === 'serial') return 'По серийному номеру';
  if (identity === 'duplicate') return 'Общий номер';
  if (identity === 'local') return 'Только на этом ПК';
  return 'Ручной учёт';
};

/** Bind edits to the exact passport revision and Windows observation. Names cannot unlock hardware commands. */
export function PassportEditor({ asset, stationId, observation, done, ...props }: PageProps & {
  asset: Asset;
  stationId: string;
  observation: Observation;
  done: (saved?: Asset) => void;
}) {
  const initial = asset.automatic ? '' : asset.model;
  const [name, setName] = useState(initial);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const linked = () => recentObservation(observation) &&
    observation.data?.devices.filter(d => matchesPassport(stationId, d, asset)).length === 1;
  async function submit() {
    if (busy || name.trim() === initial || !linked()) return;
    setBusy(true);
    setError('');
    try {
      const saved = await writeAdmin<Asset>('/peripheral-assets/assign', props.session, {
        tag: asset.tag, kind: asset.kind, revision: asset.revision,
        stationId, instance: asset.instance, observedAt: observation.data!.at, confirmed: true, editLabel: true,
        model: name.trim(), nominalPerSwitch: asset.nominalPerSwitch, nominalSource: asset.nominalSource,
      });
      done(saved);
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) props.onExpire();
      else setError(e instanceof ApiError && e.status === 409
        ? 'Паспорт изменился. Обновите список устройств и повторите ввод.'
        : messageOf(e));
    } finally { setBusy(false); }
  }
  return (
    <form aria-label={'Название ' + asset.tag} onSubmit={e => { e.preventDefault(); void submit(); }}>
      <div className="toolbar">
        <label>Название в клубе · {asset.tag}
          <input value={name} onChange={e => setName(e.target.value)} maxLength={120} disabled={busy || !linked()}
            placeholder="Как в Windows" />
        </label>
        <button disabled={busy || !linked() || name.trim() === initial}>Сохранить</button>
        <button type="button" className="secondary" disabled={busy} onClick={() => done()}>Закрыть</button>
      </div>
      <small>Пустое поле вернёт автоопределение. Название не меняет модель Windows и доступ к ПО.</small>
      {error && <p role="alert">{error}</p>}
    </form>
  );
}
