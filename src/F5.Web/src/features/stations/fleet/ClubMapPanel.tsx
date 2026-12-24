import { useResource, type PageProps } from '../../../shared/hooks/useResource';
import { timing } from '../../../config/runtime';
import { askConfirm } from '../../../shared/ui/ActionDialog';
import { NavAction } from '../../../shared/ui/WorkspaceUi';
import { useState } from 'react';
import { Metrics, number, date } from '../../../shared/stations/TelemetryUi';
import { writeAdmin, ApiError, messageOf } from '../../../shared/api/api';
interface Seat {
  stationId: string;
  x: number;
  y: number;
}
interface Zone {
  name: string;
  x: number;
  y: number;
  width: number;
  height: number;
}
export interface Layout {
  revision: number;
  seats: Seat[];
  zones: Zone[];
}
interface LiveStation {
  id: string;
  name: string;
  agentOnline: boolean;
  serviceOnline: boolean;
  healthScore: number | null;
  healthCoverage: number;
  equipment: string;
  measuredAt: string | null;
  cpuTemperature: number | null;
  gpuTemperature: number | null;
  cpuLoad: number | null;
  gpuLoad: number | null;
  fps: number | null;
  game: string | null;
  fpsAt: string | null;
}
interface Live {
  evaluatedAt: string;
  stations: LiveStation[];
}
const W = 24,
  H = 18,
  C = 74;
const layers: Record<string, string> = {
  connection: 'Связь',
  health: 'Техническое состояние',
  equipment: 'Комплектация',
  temperature: 'Температуры',
  load: 'Нагрузка',
  fps: 'Последний FPS',
};
const equipment: Record<string, string> = {
  match: 'Совпадает',
  changed: 'Отличается',
  unknown: 'Неизвестно',
  'not-configured': 'Нет эталона',
  partial: 'Частично',
};
function describe(s: LiveStation | undefined, layer: string): { color: string; label: string } {
  if (!s) return { color: 'unknown', label: 'Нет данных' };
  if (layer === 'connection')
    return {
      color:
        s.agentOnline && s.serviceOnline ? 'good' : s.agentOnline || s.serviceOnline ? 'warn' : 'unknown',
      label:
        s.agentOnline && s.serviceOnline
          ? 'Обе роли'
          : s.agentOnline
            ? 'Agent'
            : s.serviceOnline
              ? 'Service'
              : 'Офлайн',
    };
  if (layer === 'health')
    return {
      color:
        s.healthScore == null ? 'unknown' : s.healthScore < 60 ? 'bad' : s.healthScore < 85 ? 'warn' : 'good',
      label: number(s.healthScore, '%'),
    };
  if (layer === 'equipment')
    return {
      color: s.equipment === 'changed' ? 'warn' : s.equipment === 'match' ? 'good' : 'unknown',
      label: equipment[s.equipment] || '—',
    };
  if (layer === 'fps')
    return { color: 'unknown', label: s.fps == null ? 'Нет замера' : number(s.fps, ' FPS') };
  const a = layer === 'temperature' ? s.cpuTemperature : s.cpuLoad,
    b = layer === 'temperature' ? s.gpuTemperature : s.gpuLoad;
  const v = Math.max(a ?? -1, b ?? -1);
  return {
    color:
      v < 0 ? 'unknown' : layer === 'temperature' ? (v >= 95 ? 'bad' : v >= 85 ? 'warn' : 'good') : 'unknown',
    label: number(a) + ' / ' + number(b) + (layer === 'temperature' ? ' °C' : '%'),
  };
}
export function ClubMapPanel(props: PageProps) {
  const layout = useResource<Layout>('/club-map', props, timing.poll.background),
    live = useResource<Live>('/club-map/live', props, timing.poll.fleet);
  const [draft, setDraft] = useState<Layout | null>(null),
    [layer, setLayer] = useState('connection'),
    [fullMap, setFullMap] = useState(false),
    [zoom, setZoom] = useState('fit'),
    [selected, setSelected] = useState(''),
    [x, setX] = useState(0),
    [y, setY] = useState(0),
    [zone, setZone] = useState<Zone>({ name: '', x: 0, y: 0, width: 4, height: 3 }),
    [busy, setBusy] = useState(false),
    [error, setError] = useState(''),
    [notice, setNotice] = useState('');
  const current = draft || layout.data,
    stations = live.data?.stations || [],
    byId = new Map(stations.map((s) => [s.id, s])),
    seats = current?.seats || [],
    zones = current?.zones || [],
    selectedStation = byId.get(selected),
    unplaced = stations.filter((s) => !seats.some((p) => p.stationId === s.id));
  const changed = !!draft && !!layout.data && draft.revision !== layout.data.revision;
  const fresh = !!live.data && !live.error;
  const canEdit = !!layout.data && !layout.error && fresh;
  // Editing always shows all coordinates; viewing can fit the occupied area and zones.
  const cols =
    draft || fullMap || (!seats.length && !zones.length)
      ? W
      : Math.min(W, Math.max(8, ...seats.map((p) => p.x + 2), ...zones.map((z) => z.x + z.width + 1)));
  const rows =
    draft || fullMap || (!seats.length && !zones.length)
      ? H
      : Math.min(H, Math.max(6, ...seats.map((p) => p.y + 2), ...zones.map((z) => z.y + z.height + 1)));
  const selectedSeat = seats.find((s) => s.stationId === selected);
  const selectedZone =
    selectedSeat &&
    zones.find(
      (z) =>
        selectedSeat.x >= z.x &&
        selectedSeat.x < z.x + z.width &&
        selectedSeat.y >= z.y &&
        selectedSeat.y < z.y + z.height,
    );
  const liveView = (s: LiveStation | undefined) =>
    fresh ? describe(s, layer) : { color: 'unknown', label: 'Нет свежих данных' };
  function place(px: number, py: number) {
    if (!draft || busy || changed || !canEdit) return;
    if (!selected || !byId.has(selected)) {
      setError('Сначала выберите зарегистрированный ПК.');
      return;
    }
    if (
      !Number.isInteger(px) ||
      !Number.isInteger(py) ||
      px < 0 ||
      px >= W ||
      py < 0 ||
      py >= H ||
      seats.some((p) => p.stationId !== selected && p.x === px && p.y === py)
    ) {
      setError('Ячейка занята или вне карты.');
      return;
    }
    setDraft({
      ...draft,
      seats: [...seats.filter((p) => p.stationId !== selected), { stationId: selected, x: px, y: py }],
    });
    setX(px);
    setY(py);
    setError('');
  }
  function addZone() {
    if (!draft || busy || changed || !canEdit) return;
    const z = { ...zone, name: zone.name.trim() };
    if (
      !z.name ||
      z.name.length > 60 ||
      zones.length >= 32 ||
      ![z.x, z.y, z.width, z.height].every(Number.isInteger) ||
      z.x < 0 ||
      z.y < 0 ||
      z.width < 1 ||
      z.height < 1 ||
      z.x + z.width > W ||
      z.y + z.height > H ||
      zones.some(
        (a) =>
          a.name.toLowerCase() === z.name.toLowerCase() ||
          (z.x < a.x + a.width && a.x < z.x + z.width && z.y < a.y + a.height && a.y < z.y + z.height),
      )
    ) {
      setError('Зона вне границ, пересекается или название повторяется.');
      return;
    }
    setDraft({ ...draft, zones: [...zones, z] });
    setZone({ ...zone, name: '' });
    setError('');
  }
  async function save() {
    if (
      !draft ||
      busy ||
      changed ||
      !canEdit ||
      !(await askConfirm('Сохранить физическую планировку клуба?'))
    )
      return;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      await writeAdmin<Layout>('/club-map', props.session, { ...draft, confirm: true });
      setDraft(null);
      layout.refresh();
      setNotice('Планировка сохранена.');
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) props.onExpire();
      else setError(messageOf(e));
    } finally {
      setBusy(false);
    }
  }
  function choose(id: string) {
    setSelected(id);
    const p = seats.find((s) => s.stationId === id);
    if (p) {
      setX(p.x);
      setY(p.y);
    }
  }
  const keyboard = (e: React.KeyboardEvent, action: () => void) => {
    if (e.key === 'Enter' || e.key === ' ') {
      e.preventDefault();
      action();
    }
  };
  return (
    <div className="settings-stack">
      <section className="panel">
        <div className="section-heading">
          <div>
            <h2>Физическая карта клуба</h2>
            <p>
              Позиции задаются вручную; оборудование и показатели определяются автоматически. Это не карта
              занятости гостей.
            </p>
          </div>
          <div className="toolbar">
            <button
              className="secondary"
              onClick={() => {
                layout.refresh();
                live.refresh();
              }}
            >
              Обновить
            </button>
            {!draft ? (
              <button
                disabled={!canEdit}
                onClick={() => {
                  if (layout.data) {
                    setDraft(structuredClone(layout.data));
                    setError('');
                    setNotice('');
                  }
                }}
              >
                Редактировать
              </button>
            ) : (
              <>
                <button disabled={busy || changed || !canEdit} onClick={() => void save()}>
                  Сохранить
                </button>
                <button
                  className="secondary"
                  disabled={busy}
                  onClick={() => {
                    setDraft(null);
                    setError('');
                  }}
                >
                  Отмена
                </button>
              </>
            )}
          </div>
        </div>
        {error && <p role="alert">{error}</p>}
        {notice && <p role="status">{notice}</p>}
        {layout.error && <p role="alert">{layout.error}</p>}
        {live.error && <p role="alert">{live.error}</p>}
        {changed && (
          <p role="alert">Планировка изменена другим администратором. Отмените черновик и обновите карту.</p>
        )}
        {!fresh && (
          <p className="feedback" role="status">
            {live.loading && !live.data
              ? 'Получаем состояние станций…'
              : 'Нет свежих данных о станциях. Сохранённая планировка остаётся доступной для просмотра.'}
          </p>
        )}
        <Metrics
          items={[
            { label: 'Зарегистрировано', value: fresh ? number(stations.length) : '—' },
            { label: 'Размещено', value: number(seats.length) },
            { label: 'Без позиции', value: fresh ? number(unplaced.length) : '—' },
            {
              label: 'Agent и Service',
              value: fresh ? number(stations.filter((s) => s.agentOnline && s.serviceOnline).length) : '—',
            },
          ]}
        />
        <div className="toolbar club-map-tools">
          <label>
            Слой
            <select aria-label="Слой" value={layer} onChange={(e) => setLayer(e.target.value)}>
              {Object.entries(layers).map(([k, v]) => (
                <option key={k} value={k}>
                  {v}
                </option>
              ))}
            </select>
          </label>
          <label>
            Масштаб
            <select aria-label="Масштаб" value={zoom} onChange={(e) => setZoom(e.target.value)}>
              <option value="fit">По ширине</option>
              <option value="large">Увеличенный</option>
              <option value="detail">Детальный</option>
            </select>
          </label>
          <button
            type="button"
            className="secondary"
            disabled={!!draft}
            aria-pressed={fullMap || !!draft}
            onClick={() => setFullMap((v) => !v)}
          >
            Вся сетка 24 × 18
          </button>
          <span>Последний ответ: {date(live.data?.evaluatedAt)}</span>
        </div>
        <p>
          {layer === 'fps'
            ? 'Последний замер за 5 минут, не текущая игра.'
            : layer === 'temperature' || layer === 'load'
              ? 'В ячейке CPU / GPU. Температурные пороги ориентировочные.'
              : layer === 'health'
                ? 'Индекс не является гарантией исправности.'
                : 'Серый — офлайн или неизвестно; зелёный — совпадение / на связи; оранжевый — внимание.'}
        </p>
        <div className="club-map-legend" aria-label="Легенда карты">
          {(layer === 'connection'
            ? [
                ['good', 'Оба компонента'],
                ['warn', 'Один компонент'],
                ['unknown', 'Офлайн / неизвестно'],
              ]
            : layer === 'health' || layer === 'temperature'
              ? [
                  ['good', 'Норма по шкале'],
                  ['warn', 'Внимание'],
                  ['bad', 'Высокий риск по шкале'],
                  ['unknown', 'Нет данных'],
                ]
              : layer === 'equipment'
                ? [
                    ['good', 'Совпадает'],
                    ['warn', 'Отличается'],
                    ['unknown', 'Не подтверждено'],
                  ]
                : [['unknown', 'Значение замера / нет данных']]
          ).map(([tone, label]) => (
            <span key={tone}>
              <i className={'map-legend-' + tone} />
              {label}
            </span>
          ))}
        </div>
        <div className="club-map-scroll">
          <svg
            className={'club-map-canvas map-zoom-' + zoom}
            viewBox={`0 0 ${cols * C} ${rows * C}`}
            role="group"
            aria-label="Планировка клуба"
          >
            {zones.map((z) => (
              <g key={z.name}>
                <rect
                  className="club-map-zone"
                  x={z.x * C + 2}
                  y={z.y * C + 2}
                  width={z.width * C - 4}
                  height={z.height * C - 4}
                  rx="8"
                />
                <text className="club-map-text" x={z.x * C + 8} y={z.y * C + 15}>
                  {z.name.slice(0, 32)}
                </text>
              </g>
            ))}
            {Array.from({ length: cols * rows }, (_, i) => {
              const px = i % cols,
                py = Math.floor(i / cols);
              return (
                <g
                  key={i}
                  className={draft ? 'club-map-interactive' : undefined}
                  onClick={draft ? () => place(px, py) : undefined}
                >
                  <rect className="club-map-cell" x={px * C} y={py * C} width={C} height={C} />
                </g>
              );
            })}
            {seats.map((p) => {
              const s = byId.get(p.stationId),
                view = liveView(s);
              return (
                <g
                  key={p.stationId}
                  role="button"
                  tabIndex={0}
                  aria-label={(s?.name || p.stationId) + ' ' + view.label}
                  aria-pressed={selected === p.stationId}
                  className={'club-map-interactive' + (selected === p.stationId ? ' map-selected' : '')}
                  onClick={() => choose(p.stationId)}
                  onKeyDown={(e) => keyboard(e, () => choose(p.stationId))}
                >
                  <title>
                    {s?.name || p.stationId} · {view.label}
                  </title>
                  <rect
                    className={'club-map-seat club-map-' + view.color}
                    x={p.x * C + 6}
                    y={p.y * C + 19}
                    width={C - 12}
                    height={C - 25}
                    rx="7"
                  />
                  <text className="club-map-text" textAnchor="middle" x={p.x * C + C / 2} y={p.y * C + 36}>
                    {(s?.name || 'ПК').slice(0, 9)}
                  </text>
                  <text className="club-map-text" textAnchor="middle" x={p.x * C + C / 2} y={p.y * C + 54}>
                    {view.label.slice(0, 13)}
                  </text>
                </g>
              );
            })}
          </svg>
        </div>
      </section>
      {draft && (
        <section className="panel">
          <h3>Редактор рабочих мест</h3>
          <div className="club-map-edit-fields">
            <label>
              ПК
              <select value={selected} onChange={(e) => choose(e.target.value)}>
                <option value="">Выберите ПК</option>
                {stations.map((s) => (
                  <option
                    key={s.id}
                    value={s.id}
                    disabled={!!live.error || (!s.agentOnline && !s.serviceOnline)}
                  >
                    {s.name}
                  </option>
                ))}
              </select>
            </label>
            <label>
              Столбец (0–23)
              <input
                type="number"
                min={0}
                max={23}
                value={x}
                onChange={(e) => setX(Number(e.target.value))}
              />
            </label>
            <label>
              Ряд (0–17)
              <input
                type="number"
                min={0}
                max={17}
                value={y}
                onChange={(e) => setY(Number(e.target.value))}
              />
            </label>
            <button disabled={busy || !selected} onClick={() => place(x, y)}>
              Разместить / переместить
            </button>
            <button
              className="secondary"
              disabled={busy || !selected}
              onClick={() => setDraft({ ...draft, seats: seats.filter((s) => s.stationId !== selected) })}
            >
              Убрать с карты
            </button>
          </div>
          <p>Или выберите ПК и нажмите на свободную ячейку. Регистрация сохраняется.</p>
          <h3>Зоны</h3>
          <div className="club-map-edit-fields">
            <label>
              Название
              <input
                maxLength={60}
                value={zone.name}
                onChange={(e) => setZone({ ...zone, name: e.target.value })}
              />
            </label>
            {(['x', 'y', 'width', 'height'] as const).map((k) => (
              <label key={k}>
                {{ x: 'Столбец', y: 'Ряд', width: 'Ширина', height: 'Высота' }[k]}
                <input
                  type="number"
                  min={k === 'x' || k === 'y' ? 0 : 1}
                  max={k === 'x' ? 23 : k === 'y' ? 17 : k === 'width' ? 24 : 18}
                  value={zone[k]}
                  onChange={(e) => setZone({ ...zone, [k]: Number(e.target.value) })}
                />
              </label>
            ))}
            <button disabled={busy} onClick={addZone}>
              Добавить зону
            </button>
          </div>
          {zones.map((z) => (
            <p key={z.name}>
              {z.name} · {z.x},{z.y} · {z.width}×{z.height}{' '}
              <button
                className="secondary"
                disabled={busy}
                onClick={() => setDraft({ ...draft, zones: zones.filter((a) => a.name !== z.name) })}
              >
                Удалить
              </button>
            </p>
          ))}
        </section>
      )}
      <section className="panel">
        <h3>Рабочее место</h3>
        {selectedStation ? (
          <>
            <h4>{selectedStation.name}</h4>
            <p>
              {selectedZone ? 'Зона: ' + selectedZone.name + ' · ' : ''}
              {selectedSeat ? 'Позиция ' + selectedSeat.x + ', ' + selectedSeat.y : 'Не размещён на карте'}
            </p>
            {fresh ? (
              <>
                <p>
                  Agent: {selectedStation.agentOnline ? 'онлайн' : 'офлайн'} · Service:{' '}
                  {selectedStation.serviceOnline ? 'онлайн' : 'офлайн'}
                </p>
                <p>
                  Индекс: {number(selectedStation.healthScore, '%')} · покрытие{' '}
                  {number(selectedStation.healthCoverage, '%')} ·{' '}
                  {equipment[selectedStation.equipment] || '—'}
                </p>
                <p>
                  CPU: {number(selectedStation.cpuTemperature, ' °C')} /{' '}
                  {number(selectedStation.cpuLoad, '%')} · GPU:{' '}
                  {number(selectedStation.gpuTemperature, ' °C')} / {number(selectedStation.gpuLoad, '%')} ·{' '}
                  {date(selectedStation.measuredAt)}
                </p>
                <p>
                  FPS: {number(selectedStation.fps)} · {selectedStation.game || '—'} ·{' '}
                  {date(selectedStation.fpsAt)}
                </p>
              </>
            ) : (
              <p>Текущее состояние не подтверждено.</p>
            )}
            <div className="toolbar">
              <NavAction to={'#stations?pc=' + encodeURIComponent(selectedStation.id)} primary>
                Открыть карточку ПК
              </NavAction>
              <NavAction to={'#hardware?pc=' + encodeURIComponent(selectedStation.id)}>
                Паспорт и мониторинг ПК
              </NavAction>
            </div>
          </>
        ) : (
          <p>Выберите рабочее место на карте.</p>
        )}
        <h3>ПК без позиции</h3>
        {unplaced.map((s) => (
          <button className="secondary" key={s.id} onClick={() => choose(s.id)}>
            {s.name}
          </button>
        ))}
        {fresh && unplaced.length === 0 && <p>Все доступные записи размещены.</p>}
        {!fresh && <p>Список зарегистрированных ПК не подтверждён.</p>}
      </section>
    </div>
  );
}
