import { useResource, type PageProps } from '../../../shared/hooks/useResource';
import { type Station } from '../../../shared/stations/types';
import { askConfirm } from '../../../shared/ui/ActionDialog';
import { useState, useEffect } from 'react';
import { Tags } from 'lucide-react';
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
  history: { at: string; fromStation: string | null; toStation: string | null }[];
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
const labels: Record<string, string> = { mouse: 'Мышь', keyboard: 'Клавиатура', headset: 'Гарнитура' };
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
    setOperation(asset?.kind === 'headset' ? 'inspection' : 'reading');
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
  const candidates = fresh
    ? observation.data!.devices.filter((d) => d.kind === (kind === 'headset' ? 'audio-endpoint' : kind))
    : [];
  const ready =
    !!lookup && found.data !== null && !found.loading && !found.error && lookup === tag.trim().toUpperCase();
  async function assign(detach = false) {
    if (!ready || busy || (!detach && !props.stationId) || (detach && !asset)) return;
    const n = kind === 'headset' || !nominal.trim() ? null : Number(nominal);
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
    if (
      !(await askConfirm(
        (detach ? 'Снять назначение' : asset ? 'Переназначить / обновить' : 'Зарегистрировать') +
          ' физическое устройство ' +
          lookup +
          '? Проверьте наклейку на корпусе.',
      ))
    )
      return;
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
    <section className="panel hw-panel">
      <header className="hw-heading">
        <h3>
          <Tags size={18} aria-hidden />
          Паспорта периферии
        </h3>
        <small>Назначаются вручную по наклейке F5</small>
      </header>
      {list.error && <p role="alert">{list.error}</p>}
      {!!list.data?.length && (
        <DataTable listOnly columns={['Устройство', 'Связь с Windows', 'Паспорт']}>
          {list.data.map((x) => (
            <tr key={x.tag}>
              <td>
                <strong>
                  {x.tag} · {labels[x.kind]} · {x.model}
                </strong>
                <small>{date(x.updatedAt)}</small>
                {x.nominalPerSwitch != null && (
                  <small>
                    Ресурс свитча {number(x.nominalPerSwitch)} · с показаниями{' '}
                    {x.wear?.filter((w) => w.count !== null).length || 0}
                  </small>
                )}
              </td>
              <td>
                {x.instance ? (
                  <>
                    {fresh
                      ? observation.data?.devices.some((d) => matchesPassport(props.stationId, d, x))
                        ? 'Экземпляр найден'
                        : 'Привязка не подтверждена'
                      : 'Нет данных'}
                    <small>{x.instance.slice(0, 12)}</small>
                  </>
                ) : (
                  '—'
                )}
              </td>
              <td>
                <button
                  className="secondary"
                  disabled={busy}
                  onClick={() => {
                    setTag(x.tag);
                    setLookup(x.tag);
                  }}
                >
                  Открыть паспорт
                </button>
              </td>
            </tr>
          ))}
        </DataTable>
      )}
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
          {kind !== 'headset' && (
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
                        ([k]) => asset.kind !== 'headset' || !['reading', 'switch-replaced'].includes(k),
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
    </section>
  );
}
