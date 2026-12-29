import { commandId } from '../../../config/commands.ts';
import { submitBatch } from '../commands/batch';
import { useCommandScope } from '../commands/useCommandScope';
import { GameOutcome, useGameLaunchStatus } from './GameLaunchStatus';
import { useResource, type PageProps } from '../../../shared/hooks/useResource';
import { type Station } from '../../../shared/stations/types';
import { useMutation } from '../../../shared/hooks/useMutation';
import { timing } from '../../../config/runtime';
import { askConfirm } from '../../../shared/ui/ActionDialog';
import { GtaClub } from '../../games/GtaClub';
import { useSoftwareScan, type ScanSource } from './SoftwareScan';
import {
  appReady,
  tlauncherActions,
  launcherStatus,
  appHelp,
  appCommands,
  localLaunchers,
  localLaunchHelp,
  localLaunchIssue,
  robloxLabel,
  robloxLaunchIssue,
  localLaunch,
  gtaLaunch,
  gtaModes,
  gtaPlus,
} from '../commands/DesktopApps';
import {
  Wrench,
  ClipboardCheck,
  Info,
  ChevronDown,
  Play,
  Globe,
  Download,
  BookOpen,
  History,
  FileCheck2,
  Gamepad2,
} from 'lucide-react';
import { WorkerStatus, workerReason } from '../StationReadiness';
import { DataTable } from '../../../shared/ui/DataTable';
import { Sections } from '../../../shared/charts/Timeline';
import { ActionLink } from '../../../shared/ui/PanelCard';
import { useState, type ReactNode } from 'react';
import { date } from '../../../shared/stations/TelemetryUi';
import { Feedback, Pagination } from '../../../shared/ui/AdminUi';
import { writeAdmin } from '../../../shared/api/api';
import { SelectField } from '../../../shared/ui/WorkspaceUi';
import { gameEvidenceLabel } from './GameInventoryLabels';
import './StationSoftware.css';
import '../../games/GtaLaunchModes.css';

interface Component {
  key: string;
  state: string;
  version?: string | null;
  activity?: string | null;
  evidence?: string | null;
  installDrive?: string | null;
  installPath?: string | null;
}
interface Assessment {
  key: string;
  state: string;
  label: string;
  available?: string | null;
  source?: string | null;
  sourceUrl?: string | null;
  stale: boolean;
}
interface Game {
  name: string;
  launcher: string;
  drive?: string | null;
  productId?: string | null;
  buildVersion?: string | null;
  evidence?: string | null;
}
const [vodka, gta] = localLaunchers;
const matchesLocal = (g: Game, entry: (typeof localLaunchers)[number]) =>
  g.name === entry.name && g.launcher === entry.launcher;
const warmup =
  'Агент проверит наличие и целостность файлов во время подготовки. Если кэш шейдеров не готов, прогрев займёт до 60 минут. При ошибке игра не запустится.';
const refusal: Record<string, string> = {
  'admin-required': 'Нужно войти в панель как администратор.',
  busy: 'На ПК уже выполняется задание.',
  offline: 'Агент не в сети.',
  'service-offline': 'Служба F5 не в сети.',
  'old-agent': 'Обновите агент Windows.',
  'old-service': 'Обновите службу Windows.',
  'not-ready': 'Проверьте доступность обычного сеанса Windows и версии агента и службы.',
  'not-found': 'ПК больше не зарегистрирован.',
};
function LocalLaunchControls({
  games,
  pc,
  fresh,
  busy,
  open,
  gameOnly = false,
  terminal,
  launching,
  ...props
}: PageProps & {
  games: Game[];
  pc: Station;
  fresh: boolean;
  busy: boolean;
  launching: boolean;
  open: (kind: string) => void;
  gameOnly?: boolean;
  terminal?: ScanSource['jobs'][number];
}) {
  const [client, game] = localLaunchers.map((entry) => games.filter((g) => matchesLocal(g, entry)));
  if (!gameOnly && !client.length && !game.length) return null;
  const issue = localLaunchIssue(pc);
  return (
    <section
      className="local-launchers"
      aria-label={gameOnly ? 'Локальная игра GTA 6' : 'Локальный запуск VODKA'}
    >
      {gameOnly ? (
        <header className="gta-cover">
          <span>F5 &nbsp; / &nbsp; VODKA</span>
          <h4>GTA 6</h4>
          <p>«Конец пути» · 65 %</p>
        </header>
      ) : (
        <h4>Локальный запуск</h4>
      )}
      <small>{gameOnly ? warmup : 'Нужен установленный клиент VODKA. ' + localLaunchHelp}</small>
      {(gameOnly ? [gta, vodka] : localLaunchers).map((entry) => {
        const isGame = entry.kind === gta.kind,
          matches = isGame ? game : client;
        const note = !fresh
          ? 'Обновите опись ПО'
          : !matches.length
            ? 'Нет в описи'
            : matches.length > 1
              ? 'Найдено несколько копий'
              : !['C:', 'D:'].includes(matches[0].drive || '')
                ? 'Не подтверждён диск установки'
                : isGame && client.length > 1
                  ? 'Найдено несколько копий VODKA'
                  : isGame && !client.some((c) => c.drive === matches[0].drive)
                    ? 'На диске игры не найден VODKA'
                    : '';
        const disabled = busy || !!note || !!issue;
        const evidence = note || 'Файлы обнаружены · ' + matches[0].drive;
        if (gameOnly && isGame)
          return (
            <div key={entry.kind}>
              <small>{evidence}</small>
              <section className="gta-launch-modes" aria-label="Режим запуска GTA 6">
                {gtaModes.map(({ value, label, help }) => (
                  <div key={value}>
                    <button
                      type="button"
                      className={value === gtaPlus ? 'secondary' : undefined}
                      disabled={disabled}
                      onClick={() => open(value)}
                    >
                      <Play size={15} aria-hidden="true" />
                      {label}
                    </button>
                    <small>{help}</small>
                  </div>
                ))}
              </section>
            </div>
          );
        return (
          <div key={entry.kind}>
            <strong>{gameOnly ? 'Настройки VODKA' : entry.label}</strong>
            <small>{evidence}</small>
            <button
              type="button"
              className="secondary"
              aria-label={'Открыть ' + entry.label}
              disabled={disabled}
              onClick={() => open(entry.kind)}
            >
              {gameOnly ? <Wrench size={15} aria-hidden="true" /> : <Play size={15} aria-hidden="true" />}
              {gameOnly ? 'Открыть VODKA' : 'Открыть'}
            </button>
          </div>
        );
      })}
      {issue && <small role="status">{issue}</small>}
      <GameOutcome job={terminal} title={terminal?.kind === gtaPlus ? 'GTA 6 · Расширенный запуск' : 'GTA 6'} />
      {gameOnly && <GtaClub key={pc.id} {...props} disabled={busy || launching} />}
    </section>
  );
}
interface GameDiagnostic {
  key: string;
  name: string;
  state: string;
  label: string;
  evidence: string[];
  next: string;
}
interface AntiCheat {
  key: string;
  state: string;
}
const maintenanceReasons: Record<string, string> = {
  service: 'Нет связи со службой F5',
  agent: 'Агент не в сети',
  unsupported: 'Обновите агент для проверки игр',
  busy: 'ПК выполняет другое задание',
  unknown: 'Ожидаем данные об активности ПК',
  idle: 'Агент не подтвердил доступ к рабочему столу. Проверьте блокировку Windows и версию агента',
  review: 'Ожидает подтверждения',
  game: 'На ПК запущена игра',
};
interface GameMaintenance {
  reason?: string | null;
  mode: string;
  windowUntil?: string | null;
  activity: string;
  ready: boolean;
  sessionState: string;
  reviewPending?: boolean;
}
interface RecoveryReview {
  outcome: string;
  note: string;
  actor: string;
  at: string;
}
interface RecoveryJob {
  id: string;
  kind: string;
  state: string;
  created: string;
  updated?: string | null;
  result?: string | null;
  gameMaintenanceWindowId?: string | null;
  gameDeliveredAt?: string | null;
  gameReview?: RecoveryReview | null;
}
const recoveryGames: Record<string, string> = {
  'game-update-pubg': 'PUBG: BATTLEGROUNDS · обновление',
  'game-update-phasmophobia': 'Phasmophobia · обновление',
  'game-recovery-pubg': 'PUBG: BATTLEGROUNDS',
  'game-recovery-phasmophobia': 'Phasmophobia',
  'game-recovery-warzone': 'Warzone',
  'game-recovery-fortnite': 'Fortnite',
  'game-recovery-roblox': 'Roblox',
};
const commandStates: Record<string, string> = {
  queued: 'В очереди',
  delivered: 'Передано агенту, ждём ответ',
  completed: 'Команда завершена',
  failed: 'Ошибка команды',
  declined: 'Команда отклонена',
  expired: 'Срок команды истёк',
};
const outcomeNames: Record<string, string> = {
  'verified-working': 'Игра запускается',
  'verified-failed': 'Проблема осталась',
  'stopped-unverified': 'Итог не подтверждён',
};
function needsReview(j: RecoveryJob) {
  return (
    !j.gameReview &&
    (!!j.gameDeliveredAt ||
      (!!j.gameMaintenanceWindowId && ['delivered', 'completed', 'failed', 'expired'].includes(j.state)))
  );
}
function RecoveryEvidence({
  job,
  busy,
  onReview,
}: {
  job: RecoveryJob;
  busy: boolean;
  onReview: (job: string, outcome: string, note: string) => void;
}) {
  const [note, setNote] = useState(''),
    [outcome, setOutcome] = useState(''),
    [confirmed, setConfirmed] = useState(false);
  const pending = needsReview(job),
    canReview = pending && ['completed', 'failed', 'declined', 'expired'].includes(job.state);
  return (
    <details className="repair-job" open={pending || undefined}>
      <summary>
        <strong>{recoveryGames[job.kind] || job.kind}</strong>
        <span>{commandStates[job.state] || job.state}</span>
        <time dateTime={job.created}>{date(job.created)}</time>
      </summary>
      <div className="repair-result">
        {job.result && <p>{job.result}</p>}
        <strong>
          {job.gameReview
            ? outcomeNames[job.gameReview.outcome] || 'Итог сохранён'
            : pending
              ? 'Фактический результат не подтверждён'
              : 'Запуск не подтверждён'}
        </strong>
        {job.state === 'delivered' && (
          <small>
            При потере связи дождитесь истечения срока и проверьте лаунчер. Повторной выдачи не будет.
          </small>
        )}
        {job.gameReview && (
          <p>
            {job.gameReview.note} · {date(job.gameReview.at)} · {job.gameReview.actor}
          </p>
        )}
        {canReview && (
          <div className="repair-review">
            <label>
              Результат проверки
              <select
                value={outcome}
                disabled={busy}
                onChange={(e) => {
                  setOutcome(e.target.value);
                  setConfirmed(false);
                }}
              >
                <option value="">Выберите итог</option>
                {Object.entries(outcomeNames).map(([key, label]) => (
                  <option key={key} value={key}>
                    {label}
                  </option>
                ))}
              </select>
            </label>
            <label>
              Примечание сотрудника
              <textarea
                rows={1}
                value={note}
                maxLength={500}
                disabled={busy}
                onChange={(e) => setNote(e.target.value)}
              />
            </label>
            <label className="check-label">
              <input
                type="checkbox"
                checked={confirmed}
                disabled={busy}
                onChange={(e) => setConfirmed(e.target.checked)}
              />
              Проверил игру и завершение операции. Для успешного итога проверил запуск.
            </label>
            <button
              type="button"
              disabled={busy || !confirmed || !outcome || !note.trim()}
              onClick={() => onReview(job.id, outcome, note.trim())}
            >
              Зафиксировать итог
            </button>
          </div>
        )}
      </div>
    </details>
  );
}
function RecoveryHistory({
  jobs,
  busy,
  onReview,
}: {
  jobs: RecoveryJob[];
  busy: boolean;
  onReview: (job: string, outcome: string, note: string) => void;
}) {
  const [page, setPage] = useState(0);
  const ordered = [...jobs].sort(
    (a, b) =>
      Number(needsReview(b)) - Number(needsReview(a)) || Date.parse(b.created) - Date.parse(a.created),
  );
  const size = 5,
    current = Math.min(page, Math.max(0, Math.ceil(jobs.length / size) - 1));
  return (
    <>
      {ordered.slice(current * size, (current + 1) * size).map((job) => (
        <RecoveryEvidence key={job.id} job={job} busy={busy} onReview={onReview} />
      ))}
      {jobs.length > size && (
        <Pagination
          total={jobs.length}
          page={current}
          size={size}
          onPage={setPage}
          label="Страницы истории восстановления"
        />
      )}
    </>
  );
}
interface RepairGuide {
  key: string;
  name: string;
  steps: string;
  sourceUrl: string;
}
interface SoftwareView {
  sample: {
    at: string;
    scanJobId?: string | null;
    components: Component[];
    launchers?: Component[] | null;
    additionalLaunchers?: Component[] | null;
    antiCheats?: AntiCheat[] | null;
    games: Game[];
    notes: string[];
  } | null;
  assessments: Assessment[];
  gameDiagnostics: GameDiagnostic[];
  repairGuides?: RepairGuide[];
  repairPreconditions?: string;
  repairCompletion?: string;
}

function RepairInstructions({ view, installed }: { view: SoftwareView; installed: Component[] }) {
  const [choice, choose] = useState('');
  const guides = view.repairGuides || [];
  const guide =
    guides.find((g) => g.key === choice) ??
    guides.find((g) => installed.some((x) => x.key === g.key && x.state === 'installed')) ??
    guides[0];
  if (!guide) return <small>Инструкции недоступны на этой версии сервера.</small>;
  return (
    <section className="repair-guide">
      <SelectField
        label="Инструкция для лаунчера"
        value={guide.key}
        onChange={choose}
        options={guides.map((g) => ({ value: g.key, label: g.name }))}
      />
      <div aria-live="polite">
        <h4>
          <BookOpen size={16} aria-hidden="true" />
          Проверка: {guide.name}
        </h4>
        <p>{guide.steps}</p>
      </div>
      <ActionLink href={guide.sourceUrl} target="_blank" rel="noopener noreferrer">
        Официальная инструкция
      </ActionLink>
      {(view.repairPreconditions || view.repairCompletion) && (
        <details>
          <summary>Перед проверкой и после неё</summary>
          {view.repairPreconditions && <p>{view.repairPreconditions}</p>}
          {view.repairCompletion && <p>{view.repairCompletion}</p>}
        </details>
      )}
    </section>
  );
}
const steamGames = [
  { key: 'pubg', name: 'PUBG: BATTLEGROUNDS', app: '578080' },
  { key: 'phasmophobia', name: 'Phasmophobia', app: '739630' },
];
const diagnosticStates: Record<string, string> = {
  manifest: 'Найдена',
  candidate: 'Уточнить',
  'not-detected': 'Не найдена',
  unknown: 'Нет данных',
};
function GameChecks({
  view,
  fresh,
  age,
  ready,
  run,
}: {
  view: SoftwareView;
  fresh: boolean;
  age: number;
  ready: boolean;
  run: (key: string, name: string, action: 'repair' | 'update') => void;
}) {
  const games = view.sample?.games || [];
  const details = new Map(view.gameDiagnostics.map((item) => [item.key, item]));
  // The catalog can be partial during migration. Only enable known actions on positive evidence.
  const rows = [
    ...steamGames,
    ...view.gameDiagnostics.filter((item) => !steamGames.some((g) => g.key === item.key)),
  ];
  return (
    <div className="repair-games">
      {rows.map((g) => {
        const info = details.get(g.key),
          state = fresh && info ? info.state : 'unknown';
        const steam = steamGames.find((x) => x.key === g.key);
        const sources =
          fresh && info
            ? Array.from(new Set(info.evidence.map((e) => e.split(' · ').slice(1).join(' · ') || e)))
            : [];
        const canCheck = state === 'manifest' && info?.evidence.some((e) => e.split(' · ')[1] === 'Steam');
        const hasVersion =
          steam &&
          games.filter((x) => x.launcher === 'Steam' && x.productId === steam.app && (!x.evidence || x.evidence === 'manifest') && !!x.buildVersion)
            .length === 1;
        const outdated = !fresh || age > 180000;
        return (
          <div key={g.key} className="repair-row">
            <details>
              <summary>
                <strong>{g.name}</strong>
                <small>
                  {sources.length === 1
                    ? sources[0]
                    : sources.length > 1
                      ? 'Источников · ' + sources.length
                      : '—'}
                </small>
                <span className="repair-state" data-state={state}>
                  {diagnosticStates[state] || 'Нет данных'}
                </span>
              </summary>
              <div className="repair-info">
                {fresh && info ? (
                  <>
                    <b>{info.label}</b>
                    {info.evidence.map((e, i) => (
                      <span key={i}>{e}</span>
                    ))}
                    <span>{info.next}</span>
                  </>
                ) : (
                  <span>Запросите свежий отчёт через «Проверить ПО».</span>
                )}
                {steam && (!canCheck || outdated || !hasVersion) && (
                  <span>
                    {!canCheck
                      ? 'Для проверки нужен отчёт об установке в Steam.'
                      : outdated
                        ? 'Для обновления нужен отчёт за последние 3 минуты.'
                        : 'Нужна одна подтверждённая версия игры в Steam.'}
                  </span>
                )}
              </div>
            </details>
            {steam ? (
              <div className="repair-actions">
                <button
                  type="button"
                  className="secondary"
                  aria-label={'Запросить проверку: ' + g.name}
                  disabled={!ready || !canCheck}
                  onClick={() => run(g.key, g.name, 'repair')}
                >
                  <FileCheck2 size={15} aria-hidden="true" />
                  Проверить
                </button>
                <button
                  type="button"
                  className="secondary"
                  aria-label={'Запросить обновление: ' + g.name}
                  disabled={!ready || outdated || !hasVersion}
                  onClick={() => run(g.key, g.name, 'update')}
                >
                  <Download size={15} aria-hidden="true" />
                  Обновить
                </button>
              </div>
            ) : (
              <small>Ручная проверка</small>
            )}
          </div>
        );
      })}
    </div>
  );
}
const names: Record<string, string> = {
  nvidia: 'NVIDIA Driver',
  'nvidia-app': 'NVIDIA App',
  ghub: 'Logitech G HUB',
  msi: 'MSI Center',
  warp: 'Cloudflare WARP',
  zapret: 'Zapret',
  fixnet: 'Fixnet',
  signalrgb: 'SignalRGB',
  'fury-ctrl': 'Kingston FURY CTRL',
  openrgb: 'OpenRGB',
  steam: 'Steam',
  epic: 'Epic Games Launcher',
  riot: 'Riot Client',
  battlenet: 'Battle.net',
  tlauncher: 'TLauncher',
  'ea-app': 'EA app',
  ubisoft: 'Ubisoft Connect',
  gog: 'GOG GALAXY',
};
export { names as softwareNames };
const antiCheatNames: Record<string, string> = {
  'vanguard-service': 'Riot Vanguard · служба',
  'vanguard-driver': 'Riot Vanguard · драйвер',
  'eac-legacy': 'Easy Anti-Cheat',
  'eac-eos': 'Easy Anti-Cheat EOS',
  'battleye-service': 'BattlEye · служба',
  'battleye-driver': 'BattlEye · драйвер',
  'ea-javelin-service': 'EA Javelin · служба',
};
const antiCheatStates: Record<string, string> = {
  registered: 'Запись регистрации обнаружена',
  'not-detected': 'Известная запись не обнаружена',
  unknown: 'Не удалось проверить регистрацию',
};
const states: Record<string, string> = {
  installed: 'Обнаружено',
  'not-detected': 'Не обнаружено',
  unknown: 'Не определено',
};
const sources: Record<string, string> = {
  baseline: 'Эталон клуба',
  catalog: 'Каталог поставщика',
  'device-catalog': 'Каталог для оборудования',
};
interface LauncherMaintenanceEntry {
  launcher: string;
  state: string;
  beforeVersion: string;
  afterVersion?: string | null;
  started: string;
  finished?: string | null;
  actor: string;
  finishedBy?: string | null;
  note?: string | null;
}
function ManualLauncherMaintenance({
  pc,
  launcher,
  ...props
}: PageProps & { pc: Station; launcher: string }) {
  const path =
      '/agents/' + encodeURIComponent(pc.id) + '/launcher-maintenance/' + encodeURIComponent(launcher),
    resource = useResource<{ entry: LauncherMaintenanceEntry | null }>(path, props, timing.poll.fleet),
    m = useMutation(props);
  const [note, setNote] = useState(''),
    entry = resource.data?.entry,
    active = entry?.state === 'active';
  const labels: Record<string, string> = {
    active: 'Ожидает обслуживания и новой проверки ПО',
    unchanged: 'Версия не изменилась',
    'version-increased': 'Наблюдаемая версия увеличилась',
    'version-decreased': 'Наблюдаемая версия уменьшилась',
    'changed-unclassified': 'Версия изменилась; направление не подтверждено',
    unverified: 'Завершено без подтверждения',
  };
  async function change(action: 'start' | 'finish' | 'cancel') {
    if (m.busy || resource.error || (resource.loading && !resource.data)) return;
    if (action === 'start' && !(await askConfirm('Записать исходную версию клиента без запуска установки?')))
      return;
    if (
      action === 'finish' &&
      !(await askConfirm(
        'Подтвердите, что обслуживание завершено, и после него выполнена новая проверка ПО. Изменение версии не подтверждает запуск клиента или сохранность игр.',
      ))
    )
      return;
    if (action === 'cancel' && !note.trim()) return;
    await m.run(async () => {
      await writeAdmin(path + '/' + action, props.session, { confirm: true, note: note.trim() || null });
      setNote('');
      resource.refresh();
      m.setNotice('Запись обслуживания сохранена.');
    });
  }
  return (
    <div className="settings-card">
      <h4>{names[launcher] || launcher} · ручная сверка</h4>
      <p>Сравните версии до и после ручного обновления.</p>

      <Feedback error={resource.error || m.error} notice={m.notice} />
      {entry && (
        <>
          <p>
            {labels[entry.state] || 'Неизвестный результат'} · {date(entry.started)} · {entry.actor}
          </p>
          <p>
            Версия до: {entry.beforeVersion} · после: {entry.afterVersion || 'не подтверждена'}
          </p>
          {entry.finished && (
            <p>
              {date(entry.finished)} · {entry.finishedBy}
              {entry.note ? ' · ' + entry.note : ''}
            </p>
          )}
        </>
      )}
      {active && (
        <>
          <p>После обслуживания нажмите «Проверить ПО» и дождитесь отчёта.</p>
          <label>
            Примечание
            <textarea maxLength={500} value={note} onChange={(e) => setNote(e.target.value)} />
          </label>
        </>
      )}
      <div className="toolbar">
        <button
          type="button"
          disabled={m.busy || !!resource.error || !resource.data || active || !pc.serviceOnline}
          onClick={() => void change('start')}
        >
          Зафиксировать исходную версию
        </button>
        <button
          type="button"
          disabled={m.busy || !active || !!resource.error}
          onClick={() => void change('finish')}
        >
          Сверить итоговую версию
        </button>
        <button
          type="button"
          className="secondary"
          disabled={m.busy || !active || !note.trim() || !!resource.error}
          onClick={() => void change('cancel')}
        >
          Завершить без подтверждения
        </button>
      </div>
      <p>
        Сохраняется только последняя сверка. ПК остаётся доступным для других задач. Проверьте запуск до
        возвращения гостей.
      </p>
    </div>
  );
}
export function StationSoftware({
  pc,
  gameStatus,
  fleetFresh,
  ...props
}: PageProps & { pc: Station & ScanSource; gameStatus?: ReactNode; fleetFresh: boolean }) {
  const path = '/agents/' + encodeURIComponent(pc.id) + '/software',
    resource = useResource<SoftwareView>(path, props, timing.poll.fleet),
    m = useMutation(props);
  const maintenance = useResource<GameMaintenance>(
    '/agents/' + encodeURIComponent(pc.id) + '/game-maintenance',
    props,
    timing.poll.fleet,
  );
  const readiness = maintenance.error ? null : maintenance.data;
  const recoveryJobs = useResource<RecoveryJob[]>(
    '/agents/' + encodeURIComponent(pc.id) + '/game-recovery-jobs',
    props,
    timing.poll.fleet,
  );
  const [section, setSection] = useState('Лаунчеры');
  const [tlauncherAction, setTlauncherAction] = useState('app-refresh-tlauncher');
  const [query, setQuery] = useState(''),
    [filter, setFilter] = useState('all'),
    [page, setPage] = useState(0),
    [manualLauncher, setManualLauncher] = useState('');
  const view = resource.error ? null : resource.data,
    sample = view?.sample,
    stamp = Date.parse(sample?.at || '');
  const scanStatus = useSoftwareScan(pc, sample, resource.refresh);
  const lastSeen = pc.serviceOnline ? Date.parse(pc.serviceLastSeen || '') : NaN;
  const age = (Number.isFinite(lastSeen) ? lastSeen : Date.now()) - stamp;
  const fresh = !!sample && age >= -60000 && age <= 3600000;
  const components = sample?.components || [],
    launchers = [...(sample?.launchers || []), ...(sample?.additionalLaunchers || [])],
    games = sample?.games || [];
  const assessments = new Map((view?.assessments || []).map((a) => [a.key, a]));
  const search = query.trim().toLocaleLowerCase('ru');
  const filtered = games.filter(
    (g) =>
      (filter === 'all' || g.launcher === filter) &&
      [
        g.name,
        g.launcher,
        g.drive || '',
        g.productId || '',
        g.buildVersion || '',
        gameEvidenceLabel(g.evidence),
        matchesLocal(g, gta) ? 'GTA 6 GTA6 GTA VI Grand Theft Auto 6' : '',
      ].some((x) => x.toLocaleLowerCase('ru').includes(search)),
  );
  const showGta =
    filtered.some((g) => matchesLocal(g, gta)) ||
    (!search && filter === 'all' && games.some((g) => matchesLocal(g, vodka)));
  // The official Player can be restored even if the machine inventory missed a per-user installation.
  const showRoblox = filter === 'all'
    ? 'roblox player роблокс'.includes(search)
    : filtered.some((game) => /^(Roblox|Roblox Player)$/i.test(game.name));
  const gtaStatus = useGameLaunchStatus(pc.jobs, gtaLaunch);
  const robloxStatus = useGameLaunchStatus(pc.jobs, (kind) => kind === commandId.AppOpenRoblox);
  const terminal = gtaStatus.terminal;
  const localBusy =
    m.busy ||
    gtaStatus.waiting ||
    robloxStatus.waiting ||
    !!gameStatus ||
    scanStatus.busy ||
    pc.jobs.some((j) => j.state === 'queued' || j.state === 'delivered');
  const robloxIssue = fleetFresh ? robloxLaunchIssue(pc) : 'Обновите сведения о ПК.';
  const robloxReview = useCommandScope(props.session,
    JSON.stringify([pc.id, pc.name, pc.club, section, showRoblox, robloxIssue, localBusy]));
  const localProps = {
    ...props,
    pc,
    games,
    terminal,
    fresh: fresh && fleetFresh,
    busy: localBusy,
    launching: fleetFresh && gtaStatus.active?.state === 'delivered',
    open: (kind: string) => void desktopApp(kind),
  };
  const size = 12,
    current = Math.min(page, Math.max(0, Math.ceil(filtered.length / size) - 1));
  function clientLocated(c: Component) {
    return fresh && c.state === 'installed' && ['C:', 'D:'].includes(c.installDrive || '');
  }
  function canUpdate(c: Component) {
    return (
      c.key !== 'tlauncher' &&
      !workerReason(pc) &&
      pc.launcherWorkflowReady === true &&
      age <= 180000 &&
      clientLocated(c) &&
      !!c.version
    );
  }
  async function updateLauncher(c: Component) {
    if (
      !canUpdate(c) ||
      m.busy ||
      !(await askConfirm(
        'Обслужить клиент ' +
          (names[c.key] || c.key) +
          ' на ' +
          pc.name +
          '? Порядок: CLI → FlaUI до трёх попыток → утверждённая переустановка. Вход в аккаунт лаунчера не выполняется.',
      ))
    )
      return;
    await m.run(async () => {
      const result = await submitBatch(props.session, {
        agentIds: [pc.id],
        kind: 'update-launcher-' + c.key,
        confirmInstallation: true,
      });
      const row = result.find((x) => x.id === pc.id);
      if (row?.status !== 'queued') {
        m.setError(
          'Обслуживание не поставлено в очередь: ' +
            (row?.status || 'нет подтверждения') +
            '. Проверьте допуск пилота, окно и готовность Worker.',
        );
        return;
      }
      m.setNotice(
        'Задание поставлено в очередь: ' +
          row.jobId +
          '. Смотрите этапы и фактический результат во вкладке заданий ПК.',
      );
      resource.refresh();
    });
  }
  async function scan() {
    if (
      !pc.serviceOnline ||
      scanStatus.busy ||
      m.busy ||
      !(await askConfirm(
        'Запросить инвентаризацию ПО на ' + pc.name + '? Проверка не устанавливает обновления.',
      ))
    )
      return;
    await m.run(async () => {
      const result = await submitBatch(props.session, {
        agentIds: [pc.id],
        kind: commandId.UpdateSoftwareScan,
        confirmInstallation: true,
      });
      const row = result.find((x) => x.id === pc.id);
      if (row?.status !== 'queued') {
        m.setError('Проверка не поставлена в очередь: ' + (row?.status || 'нет подтверждения'));
        return;
      }
      if (!row.jobId) throw Error('Сервер не вернул номер проверки.');
      scanStatus.request(row.jobId);
    });
  }
  async function recovery(game: string, name: string, action: 'repair' | 'update' = 'repair') {
    if (
      !readiness?.ready ||
      readiness.reviewPending ||
      m.busy ||
      !(await askConfirm(
        'Выполнить на ' +
          pc.name +
          ' для ' +
          name +
          ' действие «' +
          (action === 'update' ? 'целевое обновление игры' : 'проверка и ремонт') +
          '»? Действие выполняет техник на станции.',
      ))
    )
      return;
    await m.run(async () => {
      const job = await writeAdmin<{ id: string; state: string }>(
        '/agents/' + encodeURIComponent(pc.id) + '/game-recovery/' + encodeURIComponent(game),
        props.session,
        action === 'update' ? { confirm: true, action } : { confirm: true },
      );
      if (job.state !== 'queued') {
        m.setError('Задание не подтверждено сервером.');
        return;
      }
      m.setNotice(
        'Задание поставлено в очередь: ' + job.id + '. Проверьте журнал и фактический итог в лаунчере.',
      );
      maintenance.refresh();
      recoveryJobs.refresh();
    });
  }
  async function review(jobId: string, outcome: string, note: string) {
    await m.run(async () => {
      await writeAdmin<RecoveryJob>(
        '/agents/' +
          encodeURIComponent(pc.id) +
          '/game-recovery-jobs/' +
          encodeURIComponent(jobId) +
          '/review',
        props.session,
        { outcome, note, confirm: true },
      );
      m.setNotice('Итог сотрудника сохранён. Повторное обслуживание требует отдельного решения.');
      recoveryJobs.refresh();
      maintenance.refresh();
    });
  }
  async function desktopApp(kind: string) {
    const label = appCommands.find(([, key]) => key === kind)?.[0];
    if (localLaunch(kind) && (!fresh || !fleetFresh || localBusy)) return;
    const roblox = kind === commandId.AppOpenRoblox;
    if (roblox && (!showRoblox || localBusy || robloxIssue)) return;
    const help = appHelp(kind) + (gtaLaunch(kind) ? '\n' + warmup : '');
    if (
      !label ||
      m.busy ||
      !appReady(pc, kind) ||
      !pc.online ||
      !pc.serviceOnline ||
      !(await askConfirm(label + ' · ' + pc.name + '\n' + help))
    )
      return;
    if (roblox && !robloxReview.active) {
      m.setError('Состояние ПК изменилось. Проверьте запуск заново.');
      return;
    }
    await m.run(async () => {
      const [r] = await submitBatch(props.session, {
        agentIds: [pc.id],
        kind,
        confirmInstallation: roblox || kind.startsWith('app-refresh-'),
      });
      if (r?.id !== pc.id || r.status !== 'queued' || !r.jobId) {
        const reason = r?.id === pc.id && refusal[r.status];
        m.setError('Команда не принята. ' + (reason || 'Проверьте готовность станции и историю заданий.'));
        return;
      }
      if (gtaLaunch(kind)) gtaStatus.track(r.jobId);
      if (roblox) {
        robloxStatus.track(r.jobId);
        return;
      }
      m.setNotice(label + ' · команда поставлена в очередь. Результат появится в заданиях ПК.');
    });
  }
  function launcherControls(c: Component) {
    const enabled = appReady(pc, 'app-open-' + c.key) && pc.online && pc.serviceOnline && !m.busy;
    const located = clientLocated(c);
    const observationOnly = /^[A-Z]:$/.test(c.installDrive || '') && !['C:', 'D:'].includes(c.installDrive || '');
    const portable = c.key === 'tlauncher';
    const native = c.key === 'steam' || c.key === 'riot';
    const client = names[c.key] || c.key;
    const updateIssue = portable
      ? localLaunchIssue(pc)
      : observationOnly
      ? 'Этот диск доступен только для описи, запуск и обслуживание F5 не подтверждены.'
      : !pc.desktopAppsReady
      ? launcherStatus(pc)
      : !located
        ? 'Для обновления нужна свежая опись с единственным путём клиента.'
        : !native && !c.version
          ? 'Не удалось определить версию.'
          : '';
    return (
      <div className="client-tools">
        <button
          type="button"
          aria-label={'Открыть ' + client}
          disabled={!enabled || c.installDrive === 'ambiguous' || observationOnly}
          onClick={() => void desktopApp('app-open-' + c.key)}
        >
          <Play size={15} />
          Открыть
        </button>
        <button
          type="button"
          className="secondary"
          title={updateIssue || undefined}
          aria-label={portable ? 'Проверить TLauncher' : 'Обновить у издателя · ' + client}
          disabled={!enabled || !!updateIssue}
          onClick={() => void desktopApp(portable ? commandId.AppCheckTlauncher : 'app-refresh-' + c.key)}
        >
          {portable ? <ClipboardCheck size={15} /> : <Download size={15} />}
          {portable ? 'Проверить' : 'Обновить'}
        </button>
        <button
          type="button"
          className="secondary"
          aria-label={'Сайт издателя · ' + client}
          disabled={!enabled}
          onClick={() => void desktopApp('app-site-' + c.key)}
        >
          <Globe size={15} />
          Сайт
        </button>
        {portable ? (
          <div className="tlauncher-maintenance">
            <SelectField
              label="Действие с TLauncher"
              options={tlauncherActions}
              value={tlauncherAction}
              onChange={setTlauncherAction}
              disabled={m.busy}
            />
            <button type="button" className="secondary" title={updateIssue || undefined}
              disabled={!enabled || !!updateIssue} onClick={() => void desktopApp(tlauncherAction)}>
              <Wrench size={15} /> Выполнить
            </button>
            <small>{updateIssue || 'Только пускатель EXE. Версия Java-клиента проверяется в его окне.'}</small>
          </div>
        ) : (
          <button
            type="button"
            className="secondary"
            aria-label={'Обслужить клиент · ' + client}
            title={!canUpdate(c) ? 'Нужны версия клиента, подтверждённый путь и допуск к обслуживанию.' : undefined}
            disabled={m.busy || !canUpdate(c)}
            onClick={() => void updateLauncher(c)}
          >
            <Wrench size={15} />
            Профиль клуба
          </button>
        )}
      </div>
    );
  }
  function inventory(items: Component[], launcher = false) {
    const basic = launcher
      ? ['Лаунчер', 'Состояние', 'Версия', 'Диск', 'Действия']
      : ['Программа', 'Состояние', 'Версия', 'Обновление'];
    const columns = [
      ...basic,
      ...(launcher ? ['Путь клиента'] : []),
      'Обнаружение',
      'Активность',
      'Версия для сравнения',
    ];
    return (
      <div className="software-inventory" data-launchers={launcher}>
        <DataTable key={basic[0]} columns={columns} listColumns={basic.length}>
          {items.map((c) => {
            const a = assessments.get(c.key),
              client = names[c.key] || c.key;
            const label = fresh && !a?.stale ? a?.label : null;
            return (
              <tr key={c.key}>
                <td>
                  <h4>{client}</h4>
                  {launcher && !clientLocated(c) && (
                    <small className="client-note">
                      {c.installDrive === 'ambiguous' ? 'Несколько копий' : /^[A-Z]:$/.test(c.installDrive || '') && !['C:', 'D:'].includes(c.installDrive || '') ? 'Только опись · запуск и обслуживание не подтверждены' : 'Путь проверит агент'}
                    </small>
                  )}
                </td>
                <td>
                  <span className="install-state" data-installed={fresh && c.state === 'installed'}>
                    {fresh ? states[c.state] || 'Нет данных' : 'Отчёт устарел'}
                  </span>
                </td>
                <td>{c.version || '—'}</td>
                {launcher ? (
                  <td>
                    {c.installDrive === 'ambiguous'
                      ? 'Несколько копий'
                      : c.installDrive === 'unknown'
                        ? '—'
                        : c.installDrive || '—'}
                  </td>
                ) : (
                  <td>{label || '—'}</td>
                )}
                {launcher && <td>{launcherControls(c)}</td>}
                {launcher && (
                  <td>
                    <span className="client-path">{c.installPath || (/^[A-Z]:$/.test(c.installDrive || '') && !['C:', 'D:'].includes(c.installDrive || '') ? 'Путь не передаётся' : 'Путь не определён')}</span>
                  </td>
                )}
                <td>{c.evidence || '—'}</td>
                <td>{c.activity || '—'}</td>
                <td>
                  {a?.available
                    ? a.available + ' · ' + (sources[a.source || ''] || 'Источник неизвестен')
                    : (launcher && label) || '—'}
                </td>
              </tr>
            );
          })}
        </DataTable>
      </div>
    );
  }
  return (
    <div className="settings-stack">
      <div className="section-heading">
        <div>
          <h3>Программы и игры</h3>
          <small>
            {sample
              ? (fresh ? 'Сведения на ' : 'Последний отчёт · ') + date(sample.at)
              : 'Ожидаем отчёт службы'}
            {!pc.serviceOnline ? ' · Нет связи' : ''}
          </small>
        </div>
        <button
          type="button"
          className="secondary"
          disabled={!pc.serviceOnline || m.busy || scanStatus.busy}
          onClick={() => void scan()}
        >
          Проверить ПО
        </button>
      </div>
      <Feedback
        error={resource.error || m.error || (!m.notice ? scanStatus.error : undefined)}
        notice={
          terminal && appCommands.some(([label, kind]) => gtaLaunch(kind) && m.notice.startsWith(label))
            ? undefined
            : m.notice || (!m.error ? scanStatus.notice : undefined)
        }
      />
      {(!sample || section !== 'Лаунчеры') && gameStatus}
      {!view ? (
        <p role="status">{resource.loading ? 'Чтение отчёта…' : 'Отчёт недоступен.'}</p>
      ) : !sample ? (
        <p>После проверки службой здесь появится список программ.</p>
      ) : (
        <>
          <Sections
            label="Установленное ПО"
            value={section}
            onChange={setSection}
            items={['Лаунчеры', 'Программы', 'Игры', 'Античиты', 'Восстановление']}
          />
          {section === 'Программы' && inventory(components)}
          {section === 'Лаунчеры' && (
            <>
              {!pc.desktopAppsReady && (
                <div className="client-readiness" role="status" data-open={!!pc.launcherOpenReady}>
                  <Info size={16} />
                  {launcherStatus(pc)}
                </div>
              )}
              {launchers.length ? (
                inventory(launchers, true)
              ) : (
                <p>Служба ещё не передала список лаунчеров.</p>
              )}
              {gameStatus}
              <LocalLaunchControls {...localProps} />
              <details className="software-fold">
                <summary>
                  <ClipboardCheck size={17} />
                  Сверка версий
                  <ChevronDown size={16} />
                </summary>
                <div className="client-review">
                  <SelectField
                    label="Лаунчер"
                    value={manualLauncher}
                    onChange={setManualLauncher}
                    options={[
                      { value: '', label: 'Выберите лаунчер' },
                      ...launchers.map((x) => ({ value: x.key, label: names[x.key] || x.key })),
                    ]}
                  />
                  {manualLauncher ? (
                    <ManualLauncherMaintenance
                      key={pc.id + ':' + manualLauncher}
                      launcher={manualLauncher}
                      pc={pc}
                      {...props}
                    />
                  ) : (
                    <small>Выберите клиент, чтобы сравнить версии до и после ручного обновления.</small>
                  )}
                </div>
              </details>
            </>
          )}
          {section === 'Античиты' && (
            <>
              <h3>Античиты</h3>
              {sample.antiCheats?.length ? (
                <DataTable listOnly columns={['Компонент', 'Регистрация в Windows']}>
                  {sample.antiCheats.map((c) => (
                    <tr key={c.key}>
                      <td>
                        <h4>{antiCheatNames[c.key] || 'Неизвестный компонент'}</h4>
                      </td>
                      <td>{fresh ? antiCheatStates[c.state] || 'Нет данных' : 'Отчёт устарел'}</td>
                    </tr>
                  ))}
                </DataTable>
              ) : (
                <p>Служба ещё не передала отчёт об античитах.</p>
              )}
            </>
          )}
          {section === 'Восстановление' && (
            <div className="software-recovery">
              <header>
                <h3>
                  <Gamepad2 size={18} aria-hidden="true" />
                  Проверка игр
                </h3>
                <span
                  className="repair-state"
                  role="status"
                  data-state={readiness?.ready ? 'ready' : 'waiting'}
                >
                  {maintenance.error ||
                    (!readiness
                      ? 'Проверяем станцию…'
                      : readiness.ready
                        ? 'Можно запускать проверку'
                        : maintenanceReasons[
                            readiness.reason ||
                              (readiness.reviewPending
                                ? 'review'
                                : readiness.activity === 'unknown'
                                  ? 'unknown'
                                  : 'idle')
                          ] || 'Ожидаем готовность ПК')}
                </span>
              </header>
              {readiness?.reviewPending && (
                <small role="status">
                  Новые восстановления заблокированы до проверки результата предыдущего задания.
                </small>
              )}
              <GameChecks
                view={view}
                fresh={fresh}
                age={age}
                ready={!!readiness?.ready && !readiness.reviewPending && !m.busy}
                run={(key, name, action) => void recovery(key, name, action)}
              />
              <small>
                Закройте проверяемую игру и подтвердите проверку на ПК. Steam может заменить файлы. Обновление
                доступно на пилотных ПК.
              </small>
              <section className="repair-history">
                <header>
                  <h4>
                    <History size={16} aria-hidden="true" />
                    История восстановления
                  </h4>
                  <small>
                    {recoveryJobs.error
                      ? 'Ошибка загрузки'
                      : recoveryJobs.loading && !recoveryJobs.data
                        ? 'Загрузка…'
                        : recoveryJobs.data?.length || 'Заданий пока нет'}
                  </small>
                </header>
                {recoveryJobs.error ? (
                  <p role="status">{recoveryJobs.error}</p>
                ) : (
                  <RecoveryHistory
                    key={pc.id}
                    jobs={recoveryJobs.data || []}
                    busy={m.busy}
                    onReview={(id, outcome, note) => void review(id, outcome, note)}
                  />
                )}
              </section>
              <RepairInstructions view={view} installed={fresh ? launchers : []} />
            </div>
          )}
          {section === 'Игры' && (
            <>
              <h3>Каталог обнаруженных игр</h3>
              <p className="muted">Локальные признаки не доказывают целостность игры, наличие лицензии или готовность к запуску.</p>
              <div className="toolbar">
                <input
                  aria-label="Поиск игры"
                  placeholder="Название игры"
                  value={query}
                  onChange={(e) => {
                    setQuery(e.target.value);
                    setPage(0);
                  }}
                />
                <label>
                  Источник
                  <select
                    value={filter}
                    onChange={(e) => {
                      setFilter(e.target.value);
                      setPage(0);
                    }}
                  >
                    <option value="all">Все источники</option>
                    {[...new Set(games.map((g) => g.launcher))].sort().map((l) => (
                      <option key={l}>{l}</option>
                    ))}
                  </select>
                </label>
              </div>
              {showRoblox && (
                <section className="local-launchers" aria-label="Roblox Player">
                  <header className="game-launch-action">
                    <div>
                      <h4>Roblox Player</h4>
                      <small>Windows · Проверка клиента и запуск. Вход выполнит игрок.</small>
                    </div>
                    <button
                      type="button" className="secondary"
                      disabled={localBusy || !!robloxIssue}
                      onClick={() => void desktopApp(commandId.AppOpenRoblox)}
                    >
                      <Play size={15} aria-hidden />
                      {robloxLabel}
                    </button>
                  </header>
                  {robloxIssue && <small role="status">{robloxIssue}</small>}
                  {fleetFresh && (robloxStatus.waiting || robloxStatus.active) && (
                    <small role="status">{robloxStatus.active?.state === 'delivered'
                      ? 'Агент выполняет команду. Ждём подтверждения окна Roblox.'
                      : 'Запуск Roblox в очереди.'}</small>
                  )}
                  {fleetFresh && <GameOutcome job={robloxStatus.terminal} title="Roblox" />}
                </section>
              )}
              {showGta && <LocalLaunchControls {...localProps} gameOnly />}
                <DataTable
                  paged
                  pageKey={[current, query, filter].join('|')}
                  emptyLabel="Нет подходящих записей."
                  columns={['Игра', 'Источник обнаружения', 'Признаки', 'Диск', 'ID лаунчера', 'Локальная сборка']}
                >
                  {filtered.slice(current * size, (current + 1) * size).map((g, i) => (
                    <tr key={current * size + i}>
                      <td>{g.name}</td>
                      <td>{g.launcher}</td>
                      <td>{gameEvidenceLabel(g.evidence)}</td>
                      <td>{g.drive || '—'}</td>
                      <td>{g.productId || '—'}</td>
                      <td>{g.buildVersion || 'Не определена'}</td>
                    </tr>
                  ))}
                </DataTable>
              <Pagination
                total={filtered.length}
                page={current}
                size={size}
                onPage={setPage}
                label="Страницы каталога игр"
              />
            </>
          )}
          {(sample.notes.length > 0 || section === 'Лаунчеры') && (
            <details className="software-fold">
              <summary>
                <Info size={17} />
                {section === 'Лаунчеры' ? 'Обслуживание и опись' : 'Как работает опись'}
                <ChevronDown size={16} />
              </summary>
              <div className="inventory-guide">
                {section === 'Лаунчеры' && (
                  <>
                    <WorkerStatus pc={pc} />
                    <div>
                      <strong>Профиль клуба</strong>
                      <span>
                        Нужны допуск станции, одна копия клиента на C: или D:, известная версия и опись не
                        старше трёх минут.
                      </span>
                    </div>
                  </>
                )}
                {sample.notes.map((note, i) => {
                  const parts = note.match(/^([^:]{1,48}):\s+(.+)$/);
                  return (
                    <div key={i}>
                      <strong>{parts?.[1] || (/MSI Center/i.test(note) ? 'MSI Center' : 'Опись ПО')}</strong>
                      <span>{parts?.[2] || note}</span>
                    </div>
                  );
                })}
              </div>
            </details>
          )}
        </>
      )}
    </div>
  );
}
