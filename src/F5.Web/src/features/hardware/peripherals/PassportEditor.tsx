import { useState } from 'react';
import { ApiError, messageOf, writeAdmin } from '../../../shared/api/api';
import type { PageProps } from '../../../shared/hooks/useResource';
import { date } from '../../../shared/stations/TelemetryUi';
import { DataTable } from '../../../shared/ui/DataTable';
import type { Asset } from './PeripheralAssetsPanel';
import { matchesPassport, recentObservation, type Observation } from './PeripheralPresencePanel';

export const assetNames: Record<string, string> = {
  mouse: 'Мышь', keyboard: 'Клавиатура', monitor: 'Монитор', headset: 'Гарнитура',
};

export const identityLabel = (identity: Asset['identity']) => {
  if (identity === 'serial') return 'Уникальный серийный номер · перенос автоматически';
  if (identity === 'duplicate') return 'Идентификатор совпал на нескольких ПК';
  if (identity === 'local') return 'Различим только на этом ПК';
  return 'Ручной учёт';
};

export function MovementJournal({ stationId, station, assets }: {
  stationId: string;
  station: (id: string | null) => string;
  assets: Asset[];
}) {
  const [kind, setKind] = useState('');
  const [event, setEvent] = useState('');
  const [query, setQuery] = useState('');
  const moves = assets.flatMap(asset => {
    const history = asset.history.map(h => ({
      ...h, asset, event: !h.fromStation ? 'Регистрация' : !h.toStation ? 'Снятие' : 'Перенос',
    }));
    for (const hint of asset.hints ?? []) {
      history.push({ ...hint, asset, event: hint.basis === 'seen' ? 'Замечено на ПК' : 'Возможный перенос' });
    }
    if (!asset.hints?.length && asset.possibleFromStation && asset.possibleAt && asset.stationId) {
      history.push({ asset, at: asset.possibleAt, fromStation: asset.possibleFromStation,
        toStation: asset.stationId, event: 'Возможный перенос' });
    }
    return history;
  }).filter(m => (!stationId || m.fromStation === stationId || m.toStation === stationId) &&
      (!kind || m.asset.kind === kind) && (!event || event === m.event) &&
      [m.asset.tag, m.asset.model, station(m.fromStation), station(m.toStation)]
        .some(value => value.toLowerCase().includes(query.trim().toLowerCase())))
    .sort((a, b) => Date.parse(b.at) - Date.parse(a.at));
  return (
    <section aria-label="Журнал перемещений">
      <h4>Регистрации и перемещения · {moves.length}</h4>
      <div className="toolbar">
        <label>Устройство
          <select value={kind} onChange={e => setKind(e.target.value)}>
            <option value="">Все устройства</option>
            {Object.entries(assetNames).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
          </select>
        </label>
        <label>Событие
          <select value={event} onChange={e => setEvent(e.target.value)}>
            <option value="">Все события</option>
            {['Перенос', 'Возможный перенос', 'Замечено на ПК', 'Регистрация', 'Снятие'].map(v => <option key={v}>{v}</option>)}
          </select>
        </label>
        <label>Поиск в журнале
          <input value={query} onChange={e => setQuery(e.target.value)} placeholder="ПК, название или ID" />
        </label>
      </div>
      <DataTable listOnly columns={['Дата и время', 'Устройство', 'Откуда', 'Куда', 'Событие']}
        pageKey={[kind, event, query, stationId].join('|')} emptyLabel="Нет событий по выбранным условиям">
        {moves.map(({ asset, event, at, fromStation, toStation, basis }, i) => (
          <tr key={asset.tag + at + i}>
            <td>{date(at)}</td>
            <td>{assetNames[asset.kind]} · {asset.model}<small>{asset.tag}</small></td>
            <td>{fromStation ? station(fromStation) : '—'}</td>
            <td>{toStation ? station(toStation) : '—'}</td>
            <td>
              <strong className={event === 'Возможный перенос' || basis === 'seen' ? 'partial-connection' : undefined}>{event}</strong>
              <small>{event === 'Возможный перенос' ? 'Совпадение по модели. Перенос не подтверждён.'
                : basis === 'seen' ? 'Совпал номер. Отключение на прежнем ПК не подтверждено.'
                : basis === 'serial' ? 'По серийному номеру'
                  : basis === 'manual' ? 'Вручную' : 'По данным паспорта'}</small>
            </td>
          </tr>
        ))}
      </DataTable>
    </section>
  );
}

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
