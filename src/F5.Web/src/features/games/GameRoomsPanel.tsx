import { MinecraftVersionChoice, RoomTemplates, validVersion, type RoomTemplate } from './RoomSetup';
import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing } from '../../config/runtime';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { RoomChoice } from './RoomArtwork';
import { Sections } from '../../shared/charts/Timeline';
import { gameLabel } from './GameLabels';
import { useState } from 'react';
import { Lock, LockOpen, CircleHelp } from 'lucide-react';
import './room-catalog.css';
import { GtaMassLaunch, GtaMultiplayerSettings } from './GtaRoomAdmin';
import { writeAdmin } from '../../shared/api/api';
import { date } from '../../shared/stations/TelemetryUi';
import { Feedback, StationPicker } from '../../shared/ui/AdminUi';
type Game = 'cs2' | 'minecraft' | 'dota2';
type Cs = {
  mode: string;
  maps: string[];
  rounds: number;
  money: number;
  armor: number;
  bots: number;
  restart: boolean;
  rotate: boolean;
};
type Mc = { version?: string; world: string; mode: string; worldType: string; difficulty: string; cheats: boolean };
type Dota = { lobby: string; mode: string; fillBots: boolean; botDifficulty: string };
type Preset = { cs2?: Cs; minecraft?: Mc; dota?: Dota };
interface TeamAssignment {
  stationId: string;
  team: string;
}
interface SavedPreset {
  id: string;
  name: string;
  game: Game;
  preset: Preset;
  port: number;
  durationMinutes: number;
  updated: string;
}
interface Plan {
  id: string;
  hostId: string;
  game: Game;
  name: string;
  port: number;
  durationMinutes: number;
  targetIds: string[];
  expires: string;
  preset: Preset;
  autoStart?: boolean;
  teams?: TeamAssignment[];
}
interface Room {
  hostId: string;
  hostName: string;
  preset?: Preset;
  game: Game | 'gta6';
  name: string;
  locked?: boolean | null;
  openToClub?: boolean;
  roomInstance?: string | null;
  club?: string | null;
  expires: string;
  members?: { station: string; state: string }[];
  teams?: { stationId: string; station: string; team: string }[];
}
interface MatchResult {
  state: string;
  action: string;
  detail: string;
  map?: string;
  at?: string;
}
interface MatchControl {
  hostId: string;
  instance: string;
  busy: boolean;
  last?: MatchResult;
}
type GuestStation = Station & { minecraftVersions?: string[]; inventoryAt?: string; guest?: { id: string; nick: string } | null };
interface Control {
  quick?: RoomTemplate<Preset>[];
  matchControls?: MatchControl[];
  stations: GuestStation[];
  rooms: Room[];
  preparations: { plan: Plan; state: string; invited: number; launchState?: string }[];
}
const games: Record<Game, string> = { cs2: 'Counter-Strike 2', minecraft: 'Minecraft Java', dota2: 'Dota 2' };
type RoomAccess = 'all' | 'open' | 'private' | 'unknown';
const catalogGames = { ...games, gta6: 'GTA 6 · Vice Link' };
const accessLabels: Record<RoomAccess, string> = {
  all: 'Все', open: 'Открытые', private: 'Приватные', unknown: 'Неизвестно',
};
const accessLabel = { open: 'Открытая', private: 'Приватная', unknown: 'Доступ не подтверждён' };
// Mirror GuestLanGames.OpenAdmission. Vice Link keeps its protected transport even for a club-open room.
const roomAccess = (r: Room) => {
  if (r.game === 'gta6') {
    if (r.locked !== true) return 'unknown';
    const instance=r.roomInstance;
    return r.openToClub===true && typeof instance==='string' && /^[a-f0-9]{32}$/i.test(instance) && !/^0{32}$/.test(instance) ? 'open' : 'private';
  }
  return r.locked===true?'private':r.locked===false?'open':'unknown';
};
const memberLabel = (state: string) => state === 'reported' ? 'Подтвердил вход' : state === 'address-issued' ? 'Адрес получен' : 'Нет подтверждения';
const modes: Record<string, string> = {
  pending: 'Ожидает хост',
  published: 'Опубликована',
  closed: 'Закрыта',
  cancelled: 'Отменено',
  expired: 'Истекло',
};
const maps = [
  'de_mirage',
  'de_dust2',
  'de_inferno',
  'de_nuke',
  'de_ancient',
  'de_anubis',
  'de_overpass',
  'de_vertigo',
];
const csDefault: Cs = {
  mode: 'competitive',
  maps: ['de_mirage', 'de_dust2'],
  rounds: 24,
  money: 800,
  armor: 0,
  bots: 0,
  restart: true,
  rotate: true,
};
const mcDefault: Mc = {
  world: 'Мой мир',
  mode: 'survival',
  worldType: 'normal',
  difficulty: 'normal',
  cheats: false,
};
const dotaDefault: Dota = { lobby: 'Матч F5', mode: 'all_pick', fillBots: false, botDifficulty: 'medium' };
function Choice({
  label,
  value,
  options,
  change,
}: {
  label: string;
  value: string;
  options: string[];
  change: (v: string) => void;
}) {
  return (
    <label>
      {label}
      <select aria-label={label} value={value} onChange={(e) => change(e.target.value)}>
        {options.map((x) => (
          <option key={x} value={x}>
            {label === 'Сложность' && x === 'normal' ? 'Обычная' : gameLabel(x)}
          </option>
        ))}
      </select>
    </label>
  );
}
function Num({
  label,
  value,
  min,
  max,
  change,
}: {
  label: string;
  value: number;
  min: number;
  max: number;
  change: (v: number) => void;
}) {
  return (
    <label>
      {label}
      <input
        type="number"
        required
        min={min}
        max={max}
        value={value}
        onChange={(e) => change(Number(e.target.value))}
      />
    </label>
  );
}
function Flag({ label, value, change }: { label: string; value: boolean; change: (v: boolean) => void }) {
  return (
    <label className="check-label">
      <input type="checkbox" checked={value} onChange={(e) => change(e.target.checked)} />
      {label}
    </label>
  );
}
function MatchPanel({
  room,
  control,
  props,
  refresh,
  disabled,
}: {
  room: Room;
  control: MatchControl;
  props: PageProps;
  refresh: () => void;
  disabled: boolean;
}) {
  const [action, setAction] = useState('map'),
    [map, setMap] = useState('de_mirage'),
    [value, setValue] = useState(24),
    [password, setPassword] = useState(''),
    [result, setResult] = useState<MatchResult | null>(null),
    m = useMutation(props);
  const limits: Record<string, [number, number, number]> = {
    bots: [0, 10, 0],
    rounds: [2, 60, 24],
    money: [0, 16000, 800],
    armor: [0, 2, 0],
  };
  const labels: Record<string, string> = {
    map: 'Сменить карту',
    restart: 'Перезапустить матч',
    bots: 'Количество ботов',
    rounds: 'Количество раундов',
    money: 'Стартовые деньги',
    armor: 'Броня',
  };
  const states: Record<string, string> = {
    'map-verified': 'Карта подтверждена',
    sent: 'Ответ RCON получен',
    uncertain: 'Результат не подтверждён',
    'auth-failed': 'Ошибка пароля',
    unavailable: 'RCON недоступен',
    rejected: 'Отклонено',
  };
  const last = result || control.last;
  async function execute() {
    if (
      !password ||
      !(await askConfirm(labels[action] + ' на ' + room.hostName + '? Это может прервать текущий раунд.'))
    )
      return;
    const secret = password;
    setPassword('');
    setResult(null);
    await m.run(async () => {
      const r = await writeAdmin<MatchResult>('/game-rooms/match-action', props.session, {
        hostId: room.hostId,
        instance: control.instance,
        action,
        map: action === 'map' ? map : null,
        value: limits[action] ? value : null,
        password: secret,
        confirmed: true,
      });
      setResult(r);
      refresh();
    });
  }
  return (
    <details className="settings-card">
      <summary>Управление матчем CS2</summary>
      <p>
        Для серверов с уже настроенным RCON. Пароль используется только для этой операции; протокол RCON не
        шифрует трафик внутри LAN. Открытая игра не закрывается. При смене карты матч может перезапуститься.
      </p>
      <form
        className="settings-form"
        onSubmit={(e) => {
          e.preventDefault();
          void execute();
        }}
      >
        <label>
          Действие
          <select
            aria-label="Действие матча"
            value={action}
            onChange={(e) => {
              setAction(e.target.value);
              if (limits[e.target.value]) setValue(limits[e.target.value][2]);
            }}
          >
            {Object.entries(labels).map(([k, v]) => (
              <option key={k} value={k}>
                {v}
              </option>
            ))}
          </select>
        </label>
        {action === 'map' ? (
          <Choice label="Карта" value={map} options={maps} change={setMap} />
        ) : (
          limits[action] && (
            <Num
              label={labels[action]}
              value={value}
              min={limits[action][0]}
              max={limits[action][1]}
              change={setValue}
            />
          )
        )}
        <label>
          Пароль RCON
          <input
            type="password"
            autoComplete="off"
            required
            maxLength={128}
            value={password}
            onChange={(e) => setPassword(e.target.value)}
          />
        </label>
        <button disabled={disabled || control.busy || m.busy || !password}>Выполнить в матче</button>
      </form>
      <Feedback error={m.error} notice={m.notice} />
      {last && (
        <p role="status">
          {states[last.state] || last.state}: {last.detail}
          {last.map ? ' · ' + last.map : ''}
          {last.at ? ' · ' + date(last.at) : ''}
        </p>
      )}
      <p>
        Если RCON не доступен, выполните в консоли хоста:{' '}
        <code>
          {action === 'map'
            ? 'changelevel ' + map
            : action === 'restart'
              ? 'mp_restartgame 1'
              : (
                  {
                    bots: 'bot_quota',
                    rounds: 'mp_maxrounds',
                    money: 'mp_startmoney',
                    armor: 'mp_free_armor',
                  } as Record<string, string>
                )[action] +
                ' ' +
                value}
        </code>
      </p>
    </details>
  );
}
export function GameRoomsPanel(props: PageProps) {
  const control = useResource<Control>('/game-rooms/control', props, timing.poll.job),
    m = useMutation(props);
  const [game, setGame] = useState<Game>('cs2'),
    [host, setHost] = useState(''),
    [name, setName] = useState('Матч F5'),
    [duration, setDuration] = useState(60),
    [targets, setTargets] = useState<string[]>([]),
    [cs, setCs] = useState(csDefault),
    [mc, setMc] = useState(mcDefault),
    [dota, setDota] = useState(dotaDefault);
  const [autoStart, setAutoStart] = useState(false),
    [teamEnabled, setTeamEnabled] = useState(false),
    [assignments, setAssignments] = useState<Record<string, string>>({}),
    [presetName, setPresetName] = useState('');
  const library = useResource<SavedPreset[]>('/game-rooms/presets', props, timing.poll.operations);
  const currentPreset = (): Preset =>
    game === 'cs2' ? { cs2: cs } : game === 'minecraft' ? { minecraft: mc } : { dota };
  // Older agents expect a conventional port. Current hosts confirm the actual socket before publishing.
  const port = game === 'minecraft' ? 25565 : 27015;
  function applyTemplate(p: Preset) {
    if (p.cs2) setCs(p.cs2);
    if (p.minecraft) setMc({ ...p.minecraft, version: mc.version, world: mc.world });
    if (p.dota) setDota({ ...p.dota, lobby: dota.lobby });
  }
  function matchesTemplate(p: Preset) {
    if (p.minecraft) return p.minecraft.mode === mc.mode && p.minecraft.worldType === mc.worldType &&
      p.minecraft.difficulty === mc.difficulty && p.minecraft.cheats === mc.cheats;
    if (p.dota) return p.dota.mode === dota.mode && p.dota.fillBots === dota.fillBots && p.dota.botDifficulty === dota.botDifficulty;
    return !!p.cs2 && (Object.keys(cs) as (keyof Cs)[]).every((key) => JSON.stringify(cs[key]) === JSON.stringify(p.cs2?.[key]));
  }
  const validName = (value: string) => /^[\p{L}\p{Nd} _-]{1,48}$/u.test(value.trim());
  const validSettings = game === 'minecraft' ? validVersion(mc.version) && validName(mc.world) && mc.world === mc.world.trim() :
    game === 'dota2' ? validName(dota.lobby) && dota.lobby === dota.lobby.trim() : cs.maps.length > 0;
  function loadPreset(p: SavedPreset) {
    setStage('Основное');
    setGame(p.game);
    setDuration(p.durationMinutes);
    setTeamEnabled(false);
    setAssignments({});
    setAutoStart(false);
    if (p.preset.cs2) setCs(p.preset.cs2);
    if (p.preset.minecraft) setMc(p.preset.minecraft);
    if (p.preset.dota) setDota(p.preset.dota);
  }
  async function savePreset() {
    if (!presetName.trim() || !validSettings) return;
    await m.run(async () => {
      await writeAdmin('/game-rooms/presets', props.session, {
        name: presetName.trim(),
        game,
        preset: currentPreset(),
        port,
        durationMinutes: duration,
        confirmed: true,
      });
      setPresetName('');
      library.refresh();
      m.setNotice('Пресет сохранён на сервере.');
    });
  }
  async function deletePreset(p: SavedPreset) {
    if (!(await askConfirm('Удалить пресет «' + p.name + '»?'))) return;
    await m.run(async () => {
      await writeAdmin('/game-rooms/presets/delete', props.session, { id: p.id, confirmed: true });
      library.refresh();
    });
  }
  const teamLabel = (g: Room['game'], t: string) =>
    t === 'a' ? (g === 'cs2' ? 'T / Террористы' : 'Radiant') : g === 'cs2' ? 'CT / Спецназ' : 'Dire';
  const launchLabels: Record<string, string> = {
    manual: 'Ручное подтверждение',
    waiting: 'Ожидает свободный рабочий стол',
    claimed: 'Задание запуска получено',
    'steam-requested': 'Запрос запуска передан Steam',
    'launch-failed': 'Не удалось запустить автоматически',
    'verified-map': 'Сервер CS2 и карта подтверждены',
    'probe-timeout': 'Нет ответа игрового сервера · подтвердите вручную',
  };
  const [inviteHost, setInviteHost] = useState(''),
    [inviteIds, setInviteIds] = useState<string[]>([]);
  const data = control.data,
    stations = data?.stations.filter((s) => s.online && !!s.guest?.id) || [],
    rooms = data?.rooms || [],
    plans = data?.preparations || [],
    selected = stations.find((s) => s.id === host);
  const eligible = stations
      .filter((s) => s.id !== host && s.club === selected?.club)
      .map((s) => ({ ...s, name: s.guest ? s.guest.nick + ' · ' + s.name : s.name })),
    busy = m.busy || !!control.error || !data;
  const validTargets = targets.every((id) => eligible.some((s) => s.id === id));
  const invitees = stations.filter(
    (s) => s.id !== inviteHost && s.club === stations.find((x) => x.id === inviteHost)?.club,
  );
  const canInvite =
    !!inviteHost && inviteIds.length > 0 && inviteIds.every((id) => invitees.some((s) => s.id === id));
  const changeGame = (g: Game) => {
    setGame(g);
    if (g !== 'cs2') setAutoStart(false);
    setTeamEnabled(false);
    setAssignments({});
  };
  async function prepare() {
    if (busy || !selected || !validTargets || !validName(name) || !validSettings) return;
    if (
      !(await askConfirm(
        'Подготовить комнату на ' +
          selected.name +
          ' и пригласить ' +
          targets.length +
          ' ПК после подтверждения хоста?',
      ))
    )
      return;
    const preset = currentPreset();
    const teams =
      teamEnabled && game !== 'minecraft'
        ? [host, ...targets]
            .filter((id) => assignments[id] === 'a' || assignments[id] === 'b')
            .map((stationId) => ({ stationId, team: assignments[stationId] }))
        : [];
    await m.run(async () => {
      await writeAdmin('/game-rooms/prepare', props.session, {
        hostId: host,
        game,
        name: name.trim(),
        port,
        durationMinutes: duration,
        preset,
        targetIds: targets,
        confirmed: true,
        autoPort: true,
        autoStart: game === 'cs2' && autoStart,
        teams,
      });
      setTargets([]);
      setPart('Подготовка');
      control.refresh();
      m.setNotice('Задание отправлено. Ожидается готовность хоста.');
    });
  }
  async function action(hostId: string, action: string, planId?: string) {
    if (
      !(await askConfirm(
        action === 'close'
          ? 'Закрыть комнату в каталоге F5? Игра останется запущенной.'
          : 'Отменить подготовку?',
      ))
    )
      return;
    await m.run(async () => {
      await writeAdmin('/game-rooms/control-action', props.session, {
        hostId,
        action,
        planId,
        confirmed: true,
      });
      control.refresh();
    });
  }
  async function invite() {
    if (!canInvite || busy || !(await askConfirm('Отправить приглашения выбранным ПК ('+inviteIds.length+'): '+invitees.filter(s=>inviteIds.includes(s.id)).map(s=>s.name).join(', ')+'? Сервер проверит активные профили F5. Гости сами принимают приглашение.'))) return;
    await m.run(async () => {
      await writeAdmin('/game-rooms/invite', props.session, {
        hostId: inviteHost,
        targetIds: inviteIds,
        confirmed: true,
      });
      setInviteIds([]);
      control.refresh();
      m.setNotice('Приглашения отправлены.');
    });
  }
  const [part, setPart] = useState('Каталог комнат');
  const [catalogGame,setCatalogGame] = useState<'all' | Room['game']>('all');
  const [catalogAccess,setCatalogAccess] = useState<RoomAccess>('all');
  const gameRooms = rooms.filter(r => catalogGame === 'all' || r.game === catalogGame);
  const visibleRooms = gameRooms.filter(r => catalogAccess === 'all' || roomAccess(r) === catalogAccess);
  const roomClub = (r: Room) => r.club?.trim() || stations.find(s => s.id === r.hostId)?.club || '';
  const clubNames = [...new Set(rooms.map(roomClub))];
  const roomGroups = new Map<string, Room[]>();
  visibleRooms.forEach(r => {
    const key = roomClub(r);
    roomGroups.set(key,[...(roomGroups.get(key) || []),r]);
  });
  const [stage, setStage] = useState('Основное');
  return (
    <div className="settings-stack game-room-workspace">
      <div className="section-heading">
        <Sections
          label="Игровые комнаты"
          items={['Каталог комнат', 'Создать комнату', 'Подготовка', 'Запуск игр', 'Настройки мультиплеера']}
          value={part}
          onChange={setPart}
        />
      </div>
      <Feedback error={control.error || m.error} notice={m.notice} />
      {part === 'Запуск игр' && <GtaMassLaunch {...props} />}
      {part === 'Настройки мультиплеера' && <GtaMultiplayerSettings {...props} />}
      {part === 'Создать комнату' && (
        <form
          className="panel settings-form"
          onSubmit={(e) => {
            e.preventDefault();
            void prepare();
          }}
          onInvalid={(e) => {
            if ((e.target as HTMLElement).closest('.room-base')) setStage('Основное');
            else setStage('Параметры игры');
          }}
        >
          <div className="room-choices" role="group" aria-label="Игра для комнаты">
            {(Object.keys(games) as Game[]).map((g) => (
              <RoomChoice
                key={g}
                game={g}
                name={games[g]}
                active={game === g}
                mode={g === 'cs2' ? cs.mode : g === 'minecraft' ? mc.mode : dota.mode}
                select={() => {
                  if (g !== game) changeGame(g);
                }}
              />
            ))}
          </div>
          <RoomTemplates items={(data?.quick || []).filter((p) => p.game === game)} selected={matchesTemplate} apply={applyTemplate} />
          <Sections
            label="Настройка комнаты"
            items={['Основное', 'Параметры игры', 'Участники', 'Пресеты']}
            value={stage}
            onChange={setStage}
          />
          <div hidden={stage !== 'Пресеты'}>
            {' '}
            <section className="settings-card">
              <h3>Мои игровые пресеты</h3>
              <p>
                Настройки хранятся на сервере и доступны после перезапуска, без привязки к конкретному ПК.
              </p>
              {library.error && <p role="status">{library.error}</p>}
              <div className="toolbar">
                <input
                  aria-label="Название пресета"
                  maxLength={48}
                  value={presetName}
                  onChange={(e) => setPresetName(e.target.value)}
                  placeholder="Название пресета"
                />
                <button
                  type="button"
                  className="secondary"
                  disabled={busy || !!library.error || !presetName.trim() || !validSettings}
                  onClick={() => void savePreset()}
                >
                  Сохранить текущие настройки
                </button>
              </div>
              <div className="room-saved-presets">
                {(library.data || []).map((p) => (
                  <article key={p.id}>
                    <div>
                      <strong>{p.name}</strong>
                      <small>
                        {games[p.game]} · {p.durationMinutes} мин
                      </small>
                    </div>
                    <button
                      type="button"
                      className="secondary"
                      disabled={m.busy}
                      onClick={() => loadPreset(p)}
                    >
                      Применить
                    </button>
                    <button
                      type="button"
                      className="secondary"
                      aria-label={'Удалить пресет ' + p.name}
                      disabled={busy}
                      onClick={() => void deletePreset(p)}
                    >
                      Удалить
                    </button>
                  </article>
                ))}
              </div>
            </section>
          </div>
          <div className="room-base" hidden={stage !== 'Основное'}>
            {' '}
            <label>
              Хост
              <select
                aria-label="Хост комнаты"
                required
                value={host}
                onChange={(e) => {
                  setHost(e.target.value);
                  setTargets([]);
                  setAssignments({});
                }}
              >
                <option value="">Выберите компьютер</option>
                {stations.map((s) => (
                  <option
                    key={s.id}
                    value={s.id}
                    disabled={
                      rooms.some((r) => r.hostId === s.id) ||
                      plans.some((p) => p.plan.hostId === s.id && p.state === 'pending')
                    }
                  >
                    {s.guest ? s.guest.nick + ' · ' + s.name : s.name}
                  </option>
                ))}
              </select>
            </label>
            <div className="form-grid">
              <label>
                Название комнаты
                <input required aria-invalid={!validName(name)} maxLength={48} value={name} onChange={(e) => setName(e.target.value)} />
                {!validName(name) && <small role="alert">Введите название из букв, цифр, пробелов, дефисов или подчёркиваний.</small>}
              </label>
              <Choice
                label="Срок, минут"
                value={String(duration)}
                options={['15', '30', '60', '120']}
                change={(v) => setDuration(Number(v))}
              />
            </div>
          </div>
          <div hidden={stage !== 'Параметры игры'}>
            {' '}
            {game === 'cs2' ? (
              <section className="settings-card">
                <h3>Настройки CS2</h3>
                <div className="toolbar">
                  <button type="button" className="secondary" onClick={() => setCs(csDefault)}>
                    Обычный матч
                  </button>
                  <button
                    type="button"
                    className="secondary"
                    onClick={() =>
                      setCs({
                        ...csDefault,
                        mode: 'wingman',
                        maps: ['de_inferno'],
                        rounds: 16,
                        rotate: false,
                      })
                    }
                  >
                    2 × 2
                  </button>
                  <button
                    type="button"
                    className="secondary"
                    onClick={() => setCs({ ...csDefault, mode: 'casual', rounds: 16, armor: 2 })}
                  >
                    С друзьями
                  </button>
                </div>
                <Choice
                  label="Режим"
                  value={cs.mode}
                  options={['competitive', 'casual', 'deathmatch', 'wingman']}
                  change={(v) => setCs({ ...cs, mode: v })}
                />
                <div className="station-options">
                  {maps.map((map) => (
                    <Flag
                      key={map}
                      label={gameLabel(map)}
                      value={cs.maps.includes(map)}
                      change={(v) =>
                        setCs({ ...cs, maps: v ? [...cs.maps, map] : cs.maps.filter((x) => x !== map) })
                      }
                    />
                  ))}
                </div>
                <div className="form-grid">
                  <Num
                    label="Раунды"
                    value={cs.rounds}
                    min={2}
                    max={60}
                    change={(v) => setCs({ ...cs, rounds: v })}
                  />
                  <Num
                    label="Стартовые деньги"
                    value={cs.money}
                    min={0}
                    max={16000}
                    change={(v) => setCs({ ...cs, money: v })}
                  />
                  <Num
                    label="Броня (0–2)"
                    value={cs.armor}
                    min={0}
                    max={2}
                    change={(v) => setCs({ ...cs, armor: v })}
                  />
                  <Num
                    label="Боты"
                    value={cs.bots}
                    min={0}
                    max={10}
                    change={(v) => setCs({ ...cs, bots: v })}
                  />
                </div>
                <Flag
                  label="Перезапуск после настройки"
                  value={cs.restart}
                  change={(v) => setCs({ ...cs, restart: v })}
                />
                <Flag
                  label="Чередование карт вручную"
                  value={cs.rotate}
                  change={(v) => setCs({ ...cs, rotate: v })}
                />
              </section>
            ) : game === 'minecraft' ? (
              <section className="settings-card">
                <h3>Настройки Minecraft</h3>
                <MinecraftVersionChoice host={selected} version={mc.version}
                  peers={stations.filter((p) => targets.includes(p.id))} change={(version) => setMc({ ...mc, version })} />
                <label>
                  Мир
                  <input
                    required
                    maxLength={48}
                    value={mc.world}
                    onChange={(e) => setMc({ ...mc, world: e.target.value })}
                  />
                </label>
                <Choice
                  label="Режим"
                  value={mc.mode}
                  options={['survival', 'creative', 'adventure']}
                  change={(v) => setMc({ ...mc, mode: v })}
                />
                <Choice
                  label="Генерация"
                  value={mc.worldType}
                  options={['normal', 'flat', 'large_biomes', 'amplified']}
                  change={(v) => setMc({ ...mc, worldType: v })}
                />
                <Choice
                  label="Сложность"
                  value={mc.difficulty}
                  options={['peaceful', 'easy', 'normal', 'hard']}
                  change={(v) => setMc({ ...mc, difficulty: v })}
                />
                <Flag
                  label="Разрешить команды"
                  value={mc.cheats}
                  change={(v) => setMc({ ...mc, cheats: v })}
                />
                <p>Откройте мир для сети. Агент проверит версию и определит порт на хосте.</p>
              </section>
            ) : (
              <section className="settings-card">
                <h3>Настройки Dota 2</h3>
                <label>
                  Лобби
                  <input
                    required
                    maxLength={48}
                    value={dota.lobby}
                    onChange={(e) => setDota({ ...dota, lobby: e.target.value })}
                  />
                </label>
                <Choice
                  label="Режим"
                  value={dota.mode}
                  options={['all_pick', 'captains_mode', 'turbo', 'random_draft']}
                  change={(v) => setDota({ ...dota, mode: v })}
                />
                <Flag
                  label="Заполнить свободные места ботами"
                  value={dota.fillBots}
                  change={(v) => setDota({ ...dota, fillBots: v })}
                />
                <Choice
                  label="Сложность ботов"
                  value={dota.botDifficulty}
                  options={['passive', 'easy', 'medium', 'hard', 'unfair']}
                  change={(v) => setDota({ ...dota, botDifficulty: v })}
                />
              </section>
            )}
          </div>
          <div hidden={stage !== 'Основное'}>
            {' '}
            {game === 'cs2' && (
              <section className="settings-card">
                <h3>Запуск на хосте</h3>
                <Flag
                  label="Запустить CS2 автоматически на свободном рабочем столе"
                  value={autoStart}
                  change={setAutoStart}
                />
                <p>
                  Не перезапускает открытую игру. F5 проверяет ответ игрового сервера и выбранную карту; при
                  успехе публикует комнату и приглашает участников. Если проверка не удалась, хост
                  подтверждает готовность вручную. Стартовые настройки передаются Steam, фактические значения
                  раундов и ботов не подтверждаются запросом.
                </p>
              </section>
            )}
          </div>
          <div hidden={stage !== 'Участники'}>
            {' '}
            <h3>Участники</h3>
            <StationPicker
              stations={eligible}
              selected={targets}
              onChange={(ids) => {
                setTargets(ids);
                setAssignments((old) =>
                  Object.fromEntries(Object.entries(old).filter(([id]) => id === host || ids.includes(id))),
                );
              }}
              max={20}
              disabled={busy || !selected}
            />
            {game !== 'minecraft' && selected && (
              <section className="settings-card">
                <h3>Распределение по командам</h3>
                <Flag label="Назначить команды" value={teamEnabled} change={setTeamEnabled} />
                {teamEnabled && (
                  <>
                    <p>
                      Назначения отображаются гостям; выбор стороны в самой игре пока выполняется вручную.
                    </p>
                    <button
                      type="button"
                      className="secondary"
                      onClick={() =>
                        setAssignments(
                          Object.fromEntries(
                            [host, ...targets].map((id, i) => [id, i % 2 === 0 ? 'a' : 'b']),
                          ),
                        )
                      }
                    >
                      Разделить поровну
                    </button>
                    <div className="room-team-grid">
                      {(['a', 'b'] as const).map((t) => (
                        <div key={t} className="settings-card">
                          <strong>
                            {teamLabel(game, t)} ·{' '}
                            {[host, ...targets].filter((id) => assignments[id] === t).length}
                          </strong>
                          {[host, ...targets]
                            .filter((id) => assignments[id] === t)
                            .map((id) => (
                              <small key={id}>{stations.find((s) => s.id === id)?.name || id}</small>
                            ))}
                        </div>
                      ))}
                    </div>
                    {[host, ...targets].map((id) => (
                      <label key={id} className="room-team-row">
                        {stations.find((s) => s.id === id)?.name || id}
                        <select
                          aria-label={'Команда ' + (stations.find((s) => s.id === id)?.name || id)}
                          value={assignments[id] || ''}
                          onChange={(e) => setAssignments({ ...assignments, [id]: e.target.value })}
                        >
                          <option value="">Не назначена</option>
                          <option value="a">{teamLabel(game, 'a')}</option>
                          <option value="b">{teamLabel(game, 'b')}</option>
                        </select>
                      </label>
                    ))}
                  </>
                )}
              </section>
            )}
          </div>
          <div className="section-heading">
            <span>
              {selected?.name || 'Выберите хост'} · {name}{game === 'minecraft' && mc.version ? ' · ' + mc.version : ''} · порт автоматически · приглашений {targets.length}
            </span>{' '}
            <button disabled={busy || !validTargets || !selected || !validName(name) || !validSettings}>
              Отправить задание хосту
            </button>
          </div>
        </form>
      )}
      {part === 'Подготовка' && (
        <section className="panel">
          <h2>Подготовка комнат</h2>
          {plans.length === 0 ? (
            <p>Нет заданий.</p>
          ) : (
            plans.map((p) => (
              <article className="settings-card" key={p.plan.id}>
                <h3>
                  {p.plan.name} · {games[p.plan.game]}{p.plan.preset?.minecraft?.version && ' · ' + p.plan.preset.minecraft.version}
                </h3>
                <p>
                  {stations.find((s) => s.id === p.plan.hostId)?.name || p.plan.hostId} ·{' '}
                  {modes[p.state] || p.state}
                </p>
                <p>{launchLabels[p.launchState || 'manual'] || 'Нет отчёта о запуске'}</p>
                <p>
                  Приглашения: {p.invited} / {p.plan.targetIds.length} · подготовка до {date(p.plan.expires)}
                </p>
                {p.state === 'pending' && (
                  <button
                    className="secondary"
                    disabled={busy}
                    onClick={() => void action(p.plan.hostId, 'cancel', p.plan.id)}
                  >
                    Отменить подготовку
                  </button>
                )}
              </article>
            ))
          )}
        </section>
      )}
      {part === 'Каталог комнат' && (
        <section className="panel room-catalog" aria-label="Каталог игровых комнат">
          <div className="room-catalog-heading">
            <div><h2>Игровые комнаты</h2><small>Показано {visibleRooms.length} из {rooms.length} · адреса подключений не отображаются</small></div>
            <label>Игра
              <select aria-label="Игра в каталоге" value={catalogGame} onChange={(e) => setCatalogGame(e.target.value as typeof catalogGame)}>
                <option value="all">Все игры</option>
                {Object.entries(catalogGames).map(([id,title]) => <option key={id} value={id}>{title}</option>)}
              </select>
            </label>
          </div>
          <div className="room-access-filters" role="group" aria-label="Доступ к комнате">
            {(Object.keys(accessLabels) as RoomAccess[]).map(access => (
              <button type="button" className="secondary" key={access} aria-pressed={catalogAccess === access}
                onClick={() => setCatalogAccess(access)}>
                {accessLabels[access]} <span>{access === 'all' ? gameRooms.length : gameRooms.filter(r=>roomAccess(r)===access).length}</span>
              </button>
            ))}
          </div>
          {!data && !control.error ? <p role="status">Чтение каталога…</p> : control.error ? <p>Каталог не удалось обновить.</p> : rooms.length === 0 ? (
            <p>Нет опубликованных комнат.</p>
          ) : !visibleRooms.length ? <p>Нет комнат по выбранным фильтрам.</p> : (
            <div className="room-catalog-list">
            {[...roomGroups].map(([club,items]) => (
              <section key={club} className="room-catalog-group" aria-label={club || 'Клуб не указан'}>
                {clubNames.length > 1 && <h3><span>{club || 'Клуб не указан'}</span><small>{items.length}</small></h3>}
                {items.map((r) => {
                  const access=roomAccess(r), AccessIcon=access==='private'?Lock:access==='open'?LockOpen:CircleHelp;
                  const reports=r.members || [], reported=reports.filter(m=>m.state==='reported').length, issued=reports.filter(m=>m.state==='address-issued').length;
                  return (
              <article className="room-catalog-item" key={r.hostId} data-access={access} data-game={r.game}>
                <div className="room-catalog-row">
                  <div className="room-catalog-name"><strong>{r.name || 'Без названия'}</strong><small>{catalogGames[r.game] || r.game}{r.preset?.minecraft?.version && ' · ' + r.preset.minecraft.version}</small></div>
                  <span className="room-access-badge"><AccessIcon size={15} aria-hidden="true" />{accessLabel[access]}</span>
                  <div className="room-catalog-host"><strong>{r.hostName}</strong><small>До {date(r.expires)}</small></div>
                  <small className="room-reports" title="Отчёты F5 об адресах и подтверждении входа, не счётчик игроков в игре">
                    {reports.length ? <>Вход подтверждён: {reported}<br/>Адрес выдан: {issued}{reports.length>reported+issued && <><br/>Другие отчёты: {reports.length-reported-issued}</>}</> : 'Нет отчётов участников'}
                  </small>
                  <div className="room-catalog-actions">
                    <button className="secondary" disabled={busy}
                      onClick={() => {setInviteHost(inviteHost===r.hostId?'':r.hostId);setInviteIds([]);}}
                      aria-expanded={inviteHost===r.hostId}>Добавить участников</button>
                    <button className="secondary" disabled={busy} onClick={() => void action(r.hostId,'close')}>Закрыть в каталоге</button>
                  </div>
                </div>
                {r.game === 'cs2' &&
                  data?.matchControls
                    ?.filter((c) => c.hostId === r.hostId)
                    .map((c) => (
                      <MatchPanel
                        key={c.instance}
                        room={r}
                        control={c}
                        props={props}
                        refresh={control.refresh}
                        disabled={busy}
                      />
                    ))}
                {(reports.length > 0 || !!r.teams?.length) && <details className="room-member-details">
                  <summary>Отчёты участников и команды</summary>
                {r.teams && r.teams.length > 0 && (
                  <div className="room-team-grid">
                    {['a', 'b'].map((t) => (
                      <div className="settings-card" key={t}>
                        <strong>{teamLabel(r.game, t)}</strong>
                        {r
                          .teams!.filter((x) => x.team === t)
                          .map((x) => (
                            <small key={x.stationId}>{x.station}</small>
                          ))}
                      </div>
                    ))}
                  </div>
                )}
                {r.members?.map((v, i) => (
                  <p key={i}>
                    {v.station} · {memberLabel(v.state)}
                  </p>
                ))}
                </details>}
                {inviteHost === r.hostId && (
                  <>
                    <StationPicker
                      stations={stations.filter(
                        (s) => s.id !== r.hostId && s.club === stations.find((x) => x.id === r.hostId)?.club,
                      )}
                      selected={inviteIds}
                      onChange={setInviteIds}
                      max={20}
                      disabled={busy}
                    />
                    <button disabled={busy || !canInvite} onClick={() => void invite()}>
                      Отправить приглашения
                    </button>
                  </>
                )}
              </article>
                  );
                })}
              </section>
            ))}
            </div>
          )}
        </section>
      )}
    </div>
  );
}
