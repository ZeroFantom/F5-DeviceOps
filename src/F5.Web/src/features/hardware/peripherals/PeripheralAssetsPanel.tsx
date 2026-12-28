import { useResource, type PageProps } from '../../../shared/hooks/useResource';
import { type Station } from '../../../shared/stations/types';
import { askConfirm } from '../../../shared/ui/ActionDialog';
import { useState, useEffect, useRef } from 'react';
import { MovementJournal } from './MovementJournal';
import { AssetIcon, assetNames as labels, identityLabel, PassportEditor } from './PassportEditor';
import { Tags, Pencil, RefreshCw } from 'lucide-react';
import { DataTable } from '../../../shared/ui/DataTable';
import { writeAdmin, ApiError, messageOf } from '../../../shared/api/api';
import { date, number } from '../../../shared/stations/TelemetryUi';
import { matchesPassport, recentObservation, type Presence } from './PeripheralPresencePanel';
interface Reading {
  control: string;
  count: number | null;
  source: string | null;
  at: string;
  generation: number;
}
interface Maintenance {
  at: string;
  action: string;
  control: string | null;
  previousCount: number | null;
  count: number | null;
  source: string | null;
  note: string | null;
  generation: number | null;
}
export interface Asset {
  wear?: Reading[] | null;
  maintenance?: Maintenance[] | null;
  tag: string;
  kind: string;
  model: string;
  revision: number;
  stationId: string | null;
  updatedAt: string;
  nominalPerSwitch: number | null;
  nominalSource: string | null;
  instance?: string | null;
  linkedAt?: string | null;
  automatic?: boolean;
  identity?: 'serial' | 'local' | 'duplicate' | null;
  possibleAt?: string | null;
  possibleFromStation?: string | null;
  hints?: Asset['history'] | null;
  history: { at: string; fromStation: string | null; toStation: string | null; basis?: string | null }[];
}
const controls: Record<string, string> = {
  left: 'ЛКМ',
  right: 'ПКМ',
  middle: 'Колесо (нажатие)',
  side1: 'Боковая 1',
  side2: 'Боковая 2',
};
const actions: Record<string, string> = {
  reading: 'Показание счётчика',
  'switch-replaced': 'Замена свитча',
  inspection: 'Осмотр',
  cleaning: 'Чистка',
  repair: 'Ремонт',
};
export function PeripheralAssetsPanel(
  props: PageProps & {
    stationId: string;
    stations: Station[];
    list: ReturnType<typeof useResource<Asset[]>>;
    observation: ReturnType<typeof useResource<Presence>>;
  },
) {
  const [tag, setTag] = useState(''),
    [lookup, setLookup] = useState(''),
    [kind, setKind] = useState('mouse'),
    [model, setModel] = useState(''),
    [nominal, setNominal] = useState(''),
    [source, setSource] = useState(''),
    [busy, setBusy] = useState(false),
    [error, setError] = useState(''),
    [link, setLink] = useState(''),
    [operation, setOperation] = useState('reading'),
    [control, setControl] = useState('left'),
    [counter, setCounter] = useState(''),
    [counterSource, setCounterSource] = useState(''),
    [note, setNote] = useState('');
  const { list, observation } = props;
  const manual = useRef<HTMLDetailsElement>(null);
  const [editing, setEditing] = useState('');
  const [club, setClub] = useState(false);
  const [notice, setNotice] = useState('');
  const all = useResource<Asset[]>(club ? '/peripheral-assets?history=true' : null, props);
  const journal = club ? all : list;
  const current = list.data?.filter(a => a.stationId === props.stationId) ?? [];
  const selected = current.find(a => a.tag === editing);
  const found = useResource<Asset[]>(
      lookup ? '/peripheral-assets?tag=' + encodeURIComponent(lookup) : null,
      props,
    ),
    asset = found.data?.[0];
  const station = (id: string | null) =>
    id ? props.stations.find((s) => s.id === id)?.name || id : 'Не назначено';
  useEffect(() => {
    if (asset) {
      setKind(asset.kind);
      setModel(asset.model);
      setNominal(asset.nominalPerSwitch?.toString() || '');
      setSource(asset.nominalSource || '');
    } else if (found.data?.length === 0) {
      setKind('mouse');
      setModel('');
      setNominal('');
      setSource('');
    }
  }, [found.data, asset]);
  useEffect(() => setLink(''), [props.stationId, lookup, asset?.revision, kind]);
  useEffect(() => {
    setOperation(asset?.kind === 'headset' || asset?.kind === 'monitor' ? 'inspection' : 'reading');
    setControl(asset?.kind === 'keyboard' ? 'KeyW' : 'left');
    setCounter('');
    setCounterSource('');
    setNote('');
  }, [lookup, asset?.kind]);
  const individual = operation === 'reading' || operation === 'switch-replaced';
  async function maintain() {
    if (!asset || !ready || busy) return;
    const n = operation === 'reading' ? Number(counter) : null;
    if (
      (operation === 'reading' &&
        (!counter.trim() ||
          n === null ||
          !Number.isSafeInteger(n) ||
          n < 0 ||
          n > 1000000000000 ||
          !counterSource.trim())) ||
      (operation !== 'reading' && !note.trim())
    ) {
      setError('Заполните показание и источник либо описание обслуживания.');
      return;
    }
    if (
      !(await askConfirm(
        actions[operation] + ' · ' + asset.tag + '? Проверьте физическое устройство и показание.',
      ))
    )
      return;
    setBusy(true);
    setError('');
    try {
      await writeAdmin<Asset>('/peripheral-assets/maintenance', props.session, {
        tag: asset.tag,
        revision: asset.revision,
        action: operation,
        control: individual ? control : null,
        count: n,
        source: operation === 'reading' ? counterSource.trim() : null,
        note: note.trim() || null,
        confirmed: true,
      });
      setCounter('');
      setNote('');
      found.refresh();
      list.refresh();
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) props.onExpire();
      else setError(messageOf(e));
      found.refresh();
    } finally {
      setBusy(false);
    }
  }
  const fresh = recentObservation(observation);
  const unregistered = fresh && list.data && !list.loading && !list.error
    ? observation.data!.devices.filter(d => (d.usbHeadset || ['keyboard', 'mouse', 'monitor'].includes(d.kind)) &&
        !current.some(a => matchesPassport(props.stationId, d, a))) : null;
  const candidates = fresh
    ? observation.data!.devices.filter((d) => d.kind === (kind === 'headset' ? 'audio-endpoint' : kind))
    : [];
  const ready =
    !!lookup && found.data !== null && !found.loading && !found.error && lookup === tag.trim().toUpperCase();
  async function assign(detach = false) {
    if (!ready || busy || (!detach && !props.stationId) || (detach && !asset)) return;
    const n = kind === 'headset' || kind === 'monitor' || !nominal.trim() ? null : Number(nominal);
    if (!detach && link && link !== 'clear' && (!fresh || !candidates.some((x) => x.instance === link))) {
      setError('Нужно обновить наблюдения периферии.');
      return;
    }
    if (
      !model.trim() ||
      (n !== null && (!Number.isSafeInteger(n) || n < 1 || n > 1000000000 || !source.trim()))
    ) {
      setError('Проверьте модель, номинал одного свитча и источник.');
      return;
    }
    if (detach && !(await askConfirm('Снять назначение устройства ' + lookup + '?'))) return;
    setBusy(true);
    setError('');
    try {
      await writeAdmin<Asset>('/peripheral-assets/assign', props.session, {
        tag: lookup,
        kind,
        model: model.trim(),
        revision: asset?.revision || 0,
        stationId: detach ? null : props.stationId,
        nominalPerSwitch: n,
        nominalSource: n === null ? null : source.trim(),
        confirmed: true,
        ...(!detach && link && link !== 'clear' ? { instance: link, observedAt: observation.data!.at } : {}),
        clearLink: link === 'clear',
      });
      found.refresh();
      list.refresh();
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) props.onExpire();
      else setError(messageOf(e));
      found.refresh();
    } finally {
      setBusy(false);
    }
  }
  return (
    <section className="panel hw-panel hw-passports">
      <header className="hw-heading">
        <h3>
          <Tags size={18} aria-hidden />
          Паспорта периферии
        </h3>
        <button type="button" className="secondary asset-action" disabled={list.loading || journal.loading}
          aria-label="Обновить паспорта и журнал" title="Обновить" onClick={() => { list.refresh(); if (club) all.refresh(); }}>
          <RefreshCw size={16} aria-hidden />
        </button>
      </header>
      {list.error && <p role="alert">{list.error}</p>}
      {list.loading && !list.data && <p role="status">Получаем паспорта устройств…</p>}
      {notice && <p role="status">{notice}</p>}
      {unregistered && unregistered.length > 0 && (
        <section aria-label="Незарегистрированные устройства">
          <h4>Без регистрации · {unregistered.length}</h4>
          {unregistered.map(d => (
            <p key={d.instance}>{labels[d.usbHeadset ? 'headset' : d.kind]} · {d.name} · <code>{d.instance.slice(0, 12)}</code></p>
          ))}
        </section>
      )}
      {current.length > 0 && (
        <DataTable listOnly columns={['Устройство', 'Паспорт', 'Состояние', 'Название']}>
          {current.map(x => {
            const active = fresh && observation.data?.devices.some(d => matchesPassport(props.stationId, d, x));
            const canName = active && !list.error && !list.loading;
            const unidentified = x.automatic && x.kind === 'keyboard' && /generic|gaming keyboard|HID|проверить|стандартн/i.test(x.model);
            return (
              <tr key={x.tag}>
                <td>
                  <button type="button" className="asset-device asset-open" disabled={busy}
                    aria-label={'Открыть паспорт · ' + x.model + ' · ' + x.tag} title={'Открыть паспорт · ' + x.tag}
                    onClick={() => {
                      setTag(x.tag);
                      setLookup(x.tag);
                      if (manual.current) {
                        manual.current.open = true;
                        manual.current.querySelector('summary')?.focus();
                        manual.current.scrollIntoView({ block: 'nearest' });
                      }
                    }}>
                    <AssetIcon kind={x.kind} />{x.model}
                  </button>
                </td>
                <td>
                  <details className="asset-reason">
                    <summary>{x.tag}</summary>
                    <small>{identityLabel(x.identity)} · {date(x.updatedAt)}</small>
                    {x.instance && <small>Windows · {x.instance.slice(0, 12)}</small>}
                    {x.nominalPerSwitch != null && <small>Ресурс свитча {number(x.nominalPerSwitch)} · с показаниями {x.wear?.filter(w => w.count !== null).length || 0}</small>}
                  </details>
                </td>
                <td>{!x.instance ? 'Не привязан' : !fresh ? 'Нет данных' : active ? 'На месте' : 'Не обнаружено'}</td>
                <td>
                  {canName && (
                    <button type="button" className="secondary asset-action" disabled={busy}
                      title="Название в клубе" aria-label={'Название в клубе · ' + x.tag}
                      onClick={() => { setEditing(x.tag); setNotice(''); }}>
                      <Pencil size={15} aria-hidden />
                      {unidentified && 'Указать название'}
                    </button>
                  )}
                </td>
              </tr>
            );
          })}
        </DataTable>
      )}
      {selected && !list.loading && !list.error && (
        <PassportEditor key={selected.tag + '-' + selected.revision} {...props} asset={selected}
          done={saved => {
            setEditing('');
            if (saved) {
              setNotice('Название сохранено · ' + saved.tag);
              list.refresh();
              if (lookup) found.refresh();
              if (club) all.refresh();
            }
          }}
        />
      )}
      {club && journal.error && <p role="alert">{journal.error}</p>}
      {journal.loading && !journal.data && <p role="status">Загружаем журнал…</p>}
      <MovementJournal stationId={club ? '' : props.stationId} station={station}
        unavailable={!!journal.error || !journal.data} assets={journal.data ?? []}
        scope={
          <select aria-label="Показать перемещения" value={club ? 'all' : 'pc'} onChange={e => setClub(e.target.value === 'all')}>
            <option value="pc">Этот ПК · {station(props.stationId)}</option>
            <option value="all">Весь клуб</option>
          </select>
        } />
      <details className="hw-expand asset-manual" ref={manual}>
        <summary>Паспорт по ID и обслуживание</summary>
      <div className="toolbar">
        <label>
          Инвентарный ID <input value={tag} maxLength={48} onChange={(e) => setTag(e.target.value)} />
        </label>
        <button
          className="secondary"
          disabled={busy || !/^[A-Z0-9][A-Z0-9_-]{0,47}$/.test(tag.trim().toUpperCase())}
          onClick={() => {
            const k = tag.trim().toUpperCase();
            if (k === lookup) found.refresh();
            else setLookup(k);
          }}
        >
          Найти / зарегистрировать
        </button>
      </div>
      {found.error && <p role="alert">{found.error}</p>}
      {error && <p role="alert">{error}</p>}
      {ready && (
        <>
          <p>{asset ? 'Текущее назначение: ' + station(asset.stationId) : 'Новый физический паспорт'}</p>
          <div className="toolbar">
            <label>
              Тип{' '}
              <select value={kind} disabled={!!asset || busy} onChange={(e) => setKind(e.target.value)}>
                {Object.entries(labels).map(([k, v]) => (
                  <option key={k} value={k}>
                    {v}
                  </option>
                ))}
              </select>
            </label>
            <label>
              Модель{' '}
              <input
                value={model}
                disabled={!!asset || busy}
                maxLength={120}
                onChange={(e) => setModel(e.target.value)}
              />
            </label>
          </div>
          {kind !== 'headset' && kind !== 'monitor' && (
            <div className="toolbar">
              <label>
                Номинал одного свитча (необязательно){' '}
                <input
                  type="number"
                  min={1}
                  max={1000000000}
                  value={nominal}
                  onChange={(e) => setNominal(e.target.value)}
                />
              </label>
              <label>
                Источник номинала{' '}
                <input value={source} maxLength={160} onChange={(e) => setSource(e.target.value)} />
              </label>
            </div>
          )}
          <label>
            Сопоставление с экземпляром Windows (необязательно)
            <select value={link} disabled={busy} onChange={(e) => setLink(e.target.value)}>
              <option value="">Не менять связь / сброс при переносе</option>
              {asset?.instance && <option value="clear">Удалить связь</option>}
              {candidates.map((d) => (
                <option key={d.instance} value={d.instance}>
                  {d.name} · {d.instance.slice(0, 12)}
                </option>
              ))}
            </select>
          </label>
          <p>
            Сверьте наклейку с устройством. Для гарнитуры выберите одну запись Windows, например «Динамики»
            или «Микрофон». При переносе на другой ПК связь с записью сбрасывается.
          </p>
          <p>Номинал не гарантирует срок службы. Ручные показания не являются непрерывной телеметрией.</p>
          <div className="toolbar">
            <button disabled={busy || !props.stationId} onClick={() => void assign()}>
              Назначить выбранному ПК
            </button>
            {asset?.stationId && (
              <button className="secondary" disabled={busy} onClick={() => void assign(true)}>
                Снять назначение
              </button>
            )}
          </div>
          {asset && (
            <>
              <h4>Ресурс и обслуживание</h4>
              <p>
                Вносите только абсолютные показания документированного счётчика конкретного свитча. Нельзя
                использовать общий счётчик устройства как показание каждого свитча. Источник и значение
                подтверждает оператор, F5 не проверяет их аппаратно.
              </p>
              {asset.wear?.map((w) => (
                <div className="diagnostic-row" key={w.control}>
                  <strong>
                    {controls[w.control] || w.control} · поколение {w.generation + 1}
                  </strong>
                  <p>
                    {w.count === null
                      ? 'Показание неизвестно'
                      : number(w.count) + ' нажатий · ' + w.source + ' · ' + date(w.at)}
                    {w.count !== null && asset.nominalPerSwitch != null
                      ? ' · ' +
                        ((100 * w.count) / asset.nominalPerSwitch).toFixed(1) +
                        '% от указанного номинала'
                      : ''}
                  </p>
                </div>
              ))}
              <div className="toolbar">
                <label>
                  Операция{' '}
                  <select value={operation} disabled={busy} onChange={(e) => setOperation(e.target.value)}>
                    {Object.entries(actions)
                      .filter(
                        ([k]) => (asset.kind !== 'headset' && asset.kind !== 'monitor') || !['reading', 'switch-replaced'].includes(k),
                      )
                      .map(([k, v]) => (
                        <option key={k} value={k}>
                          {v}
                        </option>
                      ))}
                  </select>
                </label>
                {individual && asset.kind === 'mouse' && (
                  <label>
                    Свитч{' '}
                    <select value={control} onChange={(e) => setControl(e.target.value)}>
                      {Object.entries(controls).map(([k, v]) => (
                        <option key={k} value={k}>
                          {v}
                        </option>
                      ))}
                    </select>
                  </label>
                )}
                {individual && asset.kind === 'keyboard' && (
                  <label>
                    Свитч (KeyW, Space, Switch001 и т. п.){' '}
                    <input maxLength={24} value={control} onChange={(e) => setControl(e.target.value)} />
                  </label>
                )}
                {operation === 'reading' && (
                  <>
                    <label>
                      Абсолютное число нажатий{' '}
                      <input
                        type="number"
                        min={0}
                        max={1000000000000}
                        value={counter}
                        onChange={(e) => setCounter(e.target.value)}
                      />
                    </label>
                    <label>
                      Источник / ID счётчика{' '}
                      <input
                        maxLength={160}
                        value={counterSource}
                        onChange={(e) => setCounterSource(e.target.value)}
                      />
                    </label>
                  </>
                )}
                <label>
                  Описание обслуживания (без данных гостей){' '}
                  <input maxLength={240} value={note} onChange={(e) => setNote(e.target.value)} />
                </label>
                <button disabled={busy} onClick={() => void maintain()}>
                  Подтвердить запись
                </button>
              </div>
              <details>
                <summary>История обслуживания ({asset.maintenance?.length || 0})</summary>
                {asset.maintenance
                  ?.slice()
                  .reverse()
                  .map((m, i) => (
                    <p key={i}>
                      {date(m.at)} · {actions[m.action] || m.action} ·{' '}
                      {m.control ? controls[m.control] || m.control : ''}{' '}
                      {m.previousCount != null ? ' · ранее ' + number(m.previousCount) : ''}
                      {m.count != null ? ' · показание ' + number(m.count) : ''} {m.note || ''}
                    </p>
                  ))}
              </details>
            </>
          )}
          {asset && (
            <details>
              <summary>История перемещений ({asset.history.length})</summary>
              {asset.history
                .slice()
                .reverse()
                .map((h, i) => (
                  <p key={i}>
                    {date(h.at)} · {station(h.fromStation)} → {station(h.toStation)}
                  </p>
                ))}
            </details>
          )}
        </>
      )}
      </details>
    </section>
  );
}
