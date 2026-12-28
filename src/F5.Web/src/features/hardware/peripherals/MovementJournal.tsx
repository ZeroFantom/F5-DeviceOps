import { useState, type ReactNode } from 'react';
import { ArrowRight, SlidersHorizontal } from 'lucide-react';
import { date } from '../../../shared/stations/TelemetryUi';
import { DataTable } from '../../../shared/ui/DataTable';
import { AssetIcon, assetNames } from './PassportEditor';
import type { Asset } from './PeripheralAssetsPanel';
import './MovementJournal.css';

function evidence(event: string, basis?: string | null) {
  if (event === 'Возможный перенос') return 'Совпали модель и время. Перенос не подтверждён.';
  if (basis === 'seen') return 'Совпал номер. Отключение на прежнем ПК не подтверждено.';
  if (basis === 'serial') return 'По серийному номеру';
  if (basis === 'manual') return 'Вручную';
  return 'По данным паспорта';
}

export function MovementJournal({ stationId, station, assets, scope, unavailable }: {
  stationId: string;
  scope: ReactNode;
  unavailable: boolean;
  station: (id: string | null) => string;
  assets: Asset[];
}) {
  const [kind, setKind] = useState('');
  const [event, setEvent] = useState('moves');
  const [filters, setFilters] = useState(false);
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
      (!kind || m.asset.kind === kind) && (!event || (event === 'moves' ? m.fromStation && m.toStation : event === m.event)) &&
      [m.asset.tag, m.asset.model, station(m.fromStation), station(m.toStation)]
        .some(value => value.toLowerCase().includes(query.trim().toLowerCase())))
    .sort((a, b) => Date.parse(b.at) - Date.parse(a.at));
  const narrowed = !!(kind || query || event !== 'moves');
  return (
    <section className="asset-journal" aria-label="Журнал перемещений">
      <header className="asset-tools">
        <h4>{event === 'moves' ? 'Перемещения' : 'Журнал'} {!unavailable && <span>{moves.length}</span>}</h4>
        {scope}
        <button type="button" className="secondary" aria-expanded={filters}
          onClick={() => setFilters(!filters)} aria-label="Фильтры журнала">
          <SlidersHorizontal size={15} aria-hidden />{narrowed ? 'Фильтры включены' : 'Фильтры'}
        </button>
      </header>
      {filters && <div className="asset-tools asset-filters">
        <input aria-label="Поиск в журнале" type="search" value={query} onChange={e => setQuery(e.target.value)}
          placeholder="ПК, название или ID" />
        <select aria-label="Устройство" value={kind} onChange={e => setKind(e.target.value)}>
          <option value="">Все устройства</option>
          {Object.entries(assetNames).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
        </select>
        <select aria-label="Событие" value={event} onChange={e => setEvent(e.target.value)}>
          <option value="moves">Смена ПК</option>
          <option value="">Все события</option>
          {['Перенос', 'Возможный перенос', 'Замечено на ПК', 'Регистрация', 'Снятие'].map(v => <option key={v}>{v}</option>)}
        </select>
        {narrowed && <button className="secondary" type="button" onClick={() => {
          setKind(''); setEvent('moves'); setQuery('');
        }}>Сбросить</button>}
      </div>}
      {unavailable ? null : !moves.length ? <small>{narrowed ? 'Нет событий по выбранным условиям' : 'Перемещений пока нет'}</small> :
        <DataTable listOnly columns={['Устройство', 'Откуда → куда', 'Дата и время', 'Событие']}
          pageKey={[kind, event, query, stationId].join('|')}>
          {moves.map(({ asset, event, at, fromStation, toStation, basis }, i) => (
            <tr key={[asset.tag, at, event, fromStation, toStation, i].join(':')}>
              <td><span className="asset-device"><AssetIcon kind={asset.kind} />{asset.model}</span></td>
              <td>
                <span className="asset-route">
                  {fromStation && <span>{station(fromStation)}</span>}
                  {fromStation && toStation && <ArrowRight size={16} aria-hidden />}
                  {toStation && <span>{station(toStation)}</span>}
                </span>
              </td>
              <td><time dateTime={at} title={date(at)}>{date(at).replace(/:\d{2}$/, '')}</time></td>
              <td>
                <details className="asset-reason">
                  <summary className={event === 'Возможный перенос' || basis === 'seen' ? 'partial-connection' : undefined}>
                    {event}
                  </summary>
                  <small>{evidence(event, basis)} · {asset.tag}</small>
                </details>
              </td>
            </tr>
          ))}
        </DataTable>}
    </section>
  );
}
