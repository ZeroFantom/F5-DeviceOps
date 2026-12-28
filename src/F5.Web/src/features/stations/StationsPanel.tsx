import { commandId } from '../../config/commands.ts';
import { vendorVersions } from '../../config/vendors';
import { Progress, CancelJobButton, CurrentJob, gameLaunch } from './JobProgress';
import { useCommandAction, useCommandScope } from './commands/useCommandScope';
import { submitBatch } from './commands/batch';
import { prepareTargets } from './commands/targets';
import { BatchProgress } from './commands/BatchProgress';
import {
  browserBackup,
  directDevices,
  openDevice,
  scopedCommand,
  signalMode,
  submitScoped,
} from './commands/special';
import { keyboardIssue, useKeyboardConsent } from './commands/KeyboardConsent';
import { useResource, type PageProps, useFleet } from '../../shared/hooks/useResource';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing, limits } from '../../config/runtime';
import { panelVersion } from '../../config/compatibility';
import { ActionTabs, TaskDirectory } from '../../app/navigation/Navigation';
import { TargetScope } from '../../shared/stations/TargetScope';
import { useWorkspace } from '../../app/workspace/Workspace';
import { HallSurface, DutySurface, type SeatInfo } from './fleet/FleetSurfaces';
import { FleetPulse } from './fleet/FleetPulse';
import { FleetSelection, SelectionMark } from './fleet/FleetSelection';
import { useFleetOrder } from './fleet/FleetOrder';
import { askConfirm, askText } from '../../shared/ui/ActionDialog';
import { SimpleStats } from './SimpleMode';
import {
  MissingDevices,
  PeripheralOverview,
  missingLabel,
  missingLinks,
} from '../hardware/peripherals/PeripheralLinks';
import {
  linuxGuestAi,
  linuxIssue,
  linuxLighting,
  linuxMode,
  openRgbSetup,
} from '../../shared/stations/LinuxStation';
import { StationConsole } from '../network/SshConsole';
import {
  appReady,
  tlauncherActions,
  tlauncherMaintenance,
  closeApp,
  managedApp,
  managedAppIssue,
  launcherStatus,
  appHelp,
  mediaCommand,
  localLaunch,
  localLaunchIssue,
  appCheck,
  gtaLaunch,
  gtaModes,
  gtaPlus,
} from './commands/DesktopApps';
import { WorkerStatus, workerReason } from './StationReadiness';
import { DataTable, ViewSwitch } from '../../shared/ui/DataTable';
import './lighting/StationLighting.css';
import { StationModel } from '../../shared/stations/StationModel';
import {
  CircleAlert,
  ChevronRight,
  Layers,
  Terminal,
  Usb,
  Unplug,
  SlidersHorizontal,
  RefreshCw,
  MonitorCheck,
  MonitorOff,
  MonitorCog,
  MonitorPlay,
  PanelsTopLeft,
  Activity,
  Server,
} from 'lucide-react';
import { WebsitePanel } from '../policies/WebsitePanel';
import { HardwarePanel } from '../hardware/HardwarePanel';
import { TrafficPanel } from '../network/TrafficPanel';
import { DeviceCarePanel } from '../hardware/DeviceCarePanel';
import {
  FeatureSwitch,
  SelectField,
  choices,
  WorkspaceTabs,
  WorkspaceTabPanel,
} from '../../shared/ui/WorkspaceUi';
import { StationSoftware } from './software/StationSoftware';
import { FleetLookupTools } from './fleet/FleetLookupTools';
import { GameLaunchStatus } from '../games/GameLaunchStatus';
import { DesktopPanel } from '../desktop/DesktopPanel';
import { PolicyPanel } from '../policies/PolicyPanel';
import { StationNotices, type NoticeKind } from './commands/StationNotices';
import {
  NetworkBadges,
  NetworkFilters,
  networkDescription,
  langameVpnLabel,
  networkMatch,
  type NetworkFilter,
} from '../network/NetworkBadges';

import { PeripheralFindings } from '../hardware/peripherals/PeripheralFindings';
import { PowerPanel, restartIssue, restartModes, restartWarning } from './commands/PowerPanel';
import { ClubCompatibilityPanel } from '../deployment/ClubCompatibilityPanel';
import { StationOverview, StationFeatures, StationGuestMode, stationFromHash } from './StationWorkspace';
import { CommandPicker, CommandColorPicker, commandDescription } from './commands/CommandPicker';
import { useState, useRef, useEffect, useLayoutEffect } from 'react';
import { BrowserSection, BrowserNavigation } from '../policies/BrowserSection';

import { GroupsPanel } from './fleet/GroupsPanel';
import type { Groups } from '../../shared/stations/types';
import { ProcessesPanel } from './processes/ProcessesPanel';
import { DownloadRulesPanel } from '../policies/downloads/DownloadRulesPanel';
import { DownloadBadge, DownloadReview } from '../policies/downloads/DownloadAlerts';
import { writeAdmin, deleteAdmin } from '../../shared/api/api';
import { date, number, StationSelect, stationAvailable } from '../../shared/stations/TelemetryUi';
import { Feedback, RecipientPicker, Pagination } from '../../shared/ui/AdminUi';
import type { Job, Pc, BatchResult, CancelJob } from './types';
import { inProgress, currentJob, activeState, jobStatus, jobTitle, active } from './jobs';
import { recentFailure, seenAge } from './fleet/fleetSignals.ts';
import { LightMarkers } from './lighting/PeripheralLights';
import { readings, describeLight } from './lighting/readings';
import { StationLighting } from './lighting/StationLighting';
import {
  colorJob,
  rgbIssue,
  mouseHelp,
  ghubSetupHelp,
  msiHelp,
  keyboardHelp,
  afterGameIssue,
  useAfterGame,
  NvidiaAppTerms,
  appManual,
  appData,
  approveCommand,
  nvidiaBundleScope,
} from './commands/approval';
import { zapretChecks } from './commands/zapretChecks';
import {
  vpnToggle,
  keyboardColors,
  keyboardService,
  usbOptions,
  usbKinds,
  usbScope,
  usbWarning,
  commands,
  servicing,
  preparationNotice,
  networkFix,
  vendorUpdates,
  representative,
  groupTitles,
  commandCards,
  diagnosticShortcuts,
  repeatableDiagnostics,
  groupSearch,
  names,
  browsers,
  jobStates,
} from './commands/catalog';

const observedUpdater = (p: Pc, fresh: boolean) =>
  fresh && p.serviceOnline && !linuxMode(p) ? p.updater?.version : null;
const updaterMismatch = (p: Pc, fresh: boolean) => {
  const version = observedUpdater(p, fresh);
  return !!version && !!p.serviceVersion && version !== p.serviceVersion;
};
const versionMismatch = (p: Pc, fresh: boolean) =>
  !linuxMode(p) &&
  !!p.serviceVersion &&
  ((!!p.snapshot?.agentVersion && p.serviceVersion !== p.snapshot.agentVersion) || updaterMismatch(p, fresh));
const modeLabels: Record<string, string> = {
  forced: 'Инкогнито',
  normal: 'Обычный',
  disabled: 'Без инкогнито',
  inherit: 'Вернуть политику клуба',
  unknown: 'Нет данных',
};
const modeOptions = [
  { label: 'Не менять', value: 'skip' },
  ...['forced', 'normal', 'disabled', 'inherit'].map((value) => ({ value, label: modeLabels[value] })),
];
/** Перечисляет браузеры с индивидуальными настройками этой станции. */
function modeSummary(pc: Pc) {
  return browsers
    .slice(1)
    .flatMap(([key, label]) => {
      const mode = pc.browserModes?.find((x) => x.key === key)?.override;
      return mode ? [label + ' · ' + modeLabels[mode]] : [];
    })
    .join(', ');
}
/** Проверяет доступность службы и полноту последнего отчёта для выбранных браузеров. */
function browserReady(pc: Pc, scope: string) {
  const modes = pc.browserModes;
  return (
    !linuxMode(pc) &&
    pc.serviceOnline &&
    !active(pc) &&
    modes?.length === 4 &&
    browsers.slice(1).every(([key]) => modes.filter((b) => b.key === key).length === 1) &&
    modes
      .filter((b) => scope === 'all' || b.key === scope)
      .every((b) => ['normal', 'forced', 'disabled'].includes(b.state))
  );
}
const selectable = (p: Pc) => stationAvailable(p) && !active(p);
const connection = (p: Pc) =>
  linuxMode(p)
    ? p.online
      ? 'full'
      : 'offline'
    : p.online && p.serviceOnline
      ? 'full'
      : p.serviceOnline
        ? 'service'
        : p.online
          ? 'agent'
          : 'offline';
const statIcons = {
  all: PanelsTopLeft,
  full: MonitorCheck,
  'agent-offline': MonitorCog,
  'agent-only': MonitorPlay,
  offline: MonitorOff,
  busy: Activity,
  disconnected: Unplug,
};
const connectionLabels = {
  full: 'В сети',
  service: 'Только служба',
  agent: 'Только агент',
  offline: 'Нет связи',
} as const;
const orderNames = new Intl.Collator('ru', { numeric: true, sensitivity: 'base' });
const links = (pc: Pc, fresh: boolean) =>
  fresh && pc.serviceOnline && !linuxMode(pc) ? pc.peripheralLinks : null;
/** Исключает устройства, отключённые после сканирования, только при наличии свежего отчёта службы. */
function inventoryRows(pc: Pc | undefined, fresh: boolean) {
  const rows = pc?.snapshot?.devices ?? [];
  const report = pc && links(pc, fresh);
  // The service sees unplug events between Agent inventory scans. Unknown is not a disconnect.
  if (!report) return rows;
  const mouse = report.devices.find((d) => d.kind === 'mouse')?.connected;
  const keyboard = report.devices.find((d) => d.kind === 'keyboard')?.connected;
  return rows.filter((d) => {
    const kind = d.class?.toLowerCase();
    return !((kind === 'mouse' && mouse === false) || (kind === 'keyboard' && keyboard === false));
  });
}
const validScore = (p: Pc) =>
  typeof p.health?.score === 'number' && Number.isFinite(p.health.score)
    ? Math.max(0, Math.min(100, p.health.score))
    : null;
const serverRole = 'На этом ПК работает F5 Server';
/** Предупреждает, что эта станция также обслуживает панель клуба. */
function ServerBadge() {
  return (
    <span className="station-server-badge" title={serverRole}>
      <Server size={13} aria-hidden="true" />
      Сервер
    </span>
  );
}
/** A fixed slot keeps row/card geometry unchanged when the short failure marker expires. */
function FailureMarker({ job }: { job: Job | null }) {
  const description = job ? 'Недавняя ошибка задания · ' + jobTitle(job) + ' · подробности в истории команд' : undefined;
  return <span className="seat-alert-slot" aria-hidden="true" title={description}>
    {job && <span className="seat-failed" data-recent-failure="true"><CircleAlert size={13} aria-hidden="true" /><span>Сбой</span></span>}
  </span>;
}
function versionDescription(p: Pc, fresh: boolean) {
  if (!versionMismatch(p, fresh)) return '';
  const updater = observedUpdater(p, fresh);
  const mismatch = updaterMismatch(p, fresh) && p.snapshot?.agentVersion === p.serviceVersion
    ? 'Версия Updater отличается' : 'Разные версии';
  return [mismatch, 'Agent ' + (p.snapshot?.agentVersion || '—'), 'Service ' + (p.serviceVersion || '—'),
    updater && 'Updater ' + updater].filter(Boolean).join(' · ');
}
function StationVersions({ pc, fresh }: { pc: Pc; fresh: boolean }) {
  const linux = linuxMode(pc);
  const agent = pc.snapshot?.agentVersion;
  const service = pc.serviceVersion;
  const updater = observedUpdater(pc, fresh);
  const grouped = !linux && !!agent && agent === service;
  const warning = versionDescription(pc, fresh);
  return <div className="fleet-versions" data-mismatch={!!warning}>
    <div className="fleet-version-cells">
      <span title={grouped ? 'Agent и Service: ' + agent : 'Agent: ' + (agent || '—')}>
        {grouped ? 'Agent / Service' : 'Agent'} <b>{agent || '—'}</b>
      </span>
      {linux ? <span>Linux <b>{linux === 'headless' ? 'CLI' : 'GUI'}</b></span>
        : !grouped && <span title={'Service: ' + (service || '—')}>Service <b>{service || '—'}</b></span>}
      {updater && <span title={'Updater: ' + updater}>Updater <b>{updater}</b></span>}
    </div>
    <span className="fleet-version-alert" aria-hidden="true" title={warning || undefined}>
      {warning && <CircleAlert size={15} />}
    </span>
  </div>;
}
/** Показывает статус ПК и обрабатывает выбор, перенос и открытие его карточки. */
function StationTile({
  pc: p,
  opened,
  selected,
  disabled,
  fresh,
  recent,
  observedAt,
  onOpen,
  onSelect,
  cancel,
  simple,
  place,
}: {
  place: ReturnType<ReturnType<typeof useFleetOrder>['tile']>;
  pc: Pc;
  simple: boolean;
  cancel?: CancelJob;
  opened: boolean;
  selected: boolean;
  disabled: boolean;
  fresh: boolean;
  recent: Job | null;
  observedAt: number;
  onOpen: () => void;
  onSelect: () => void;
}) {
  const linux = linuxMode(p),
    state = connection(p),
    score = validScore(p),
    job = currentJob(p),
    network = fresh ? p.networkBadges : null;
  const lights = linux ? [] : readings(p, fresh).filter((light) => light.value);
  const failureText = recent ? 'Недавняя ошибка задания · ' + jobTitle(recent) : '';
  const title = [p.serverHost && serverRole,
    fresh ? connectionLabels[state] : 'Нет свежих данных',
    networkDescription(network), missingLabel(links(p, fresh)), ...lights.map(describeLight),
    'Agent ' + (p.snapshot?.agentVersion || '—'),
    !linux && 'Service ' + (p.serviceVersion || '—'),
    observedUpdater(p, fresh) && 'Updater ' + observedUpdater(p, fresh),
    versionDescription(p, fresh), failureText, 'Последняя связь с агентом · ' + date(p.lastSeen)
  ].filter(Boolean).join('\n');
  if (simple) {
    const summary = linux
      ? 'Linux'
      : p.snapshot?.agentVersion === p.serviceVersion && p.serviceVersion
        ? 'v' + p.serviceVersion
        : null;
    const note = [
      title,
      p.club,
      summary,
      p.snapshot?.machine !== p.name && p.snapshot?.machine,
      'Последняя связь с агентом · ' + date(p.lastSeen),
      modeSummary(p),
    ]
      .filter(Boolean)
      .join('\n');
    return (
      <article
        {...place.attrs}
        data-pick-id={p.id}
        data-pickable={fresh && selectable(p)}
        className="simple-seat"
        data-connection={fresh ? state : 'unknown'}
        data-selected={selected}
      >
        <button
          type="button"
          data-pick-open
          aria-keyshortcuts="Space"
          aria-pressed={selected}
          className="seat-open"
          disabled={disabled}
          onClick={onOpen}
          aria-label={p.name + ' · открыть компьютер'}
          aria-description={note}
          title={note}
        >
          <span className="seat-name">
            <StationModel />
            <span>
              <strong>{p.name}</strong>
              <small>
                <i />
                {fresh ? (state === 'full' ? 'В сети' : connectionLabels[state]) : 'Нет данных'}
                <FailureMarker job={recent} />
              </small>
            </span>
          </span>
          <span className="seat-signals">
            {p.serverHost && <ServerBadge />}
            <DownloadBadge id={p.id} />
            <MissingDevices report={links(p, fresh)} />
            <NetworkBadges data={network} />
            {modeSummary(p) && (
              <span className="policy-badge" title={modeSummary(p)}>
                Свой режим
              </span>
            )}
          </span>
          <span className="seat-health">
            {fresh && score != null ? (
              <>
                <progress max={100} value={score} aria-label={'Здоровье ' + p.name} />
                <b>{score}%</b>
              </>
            ) : (
              <small>{state === 'offline' ? 'Связь · ' + date(p.lastSeen) : ''}</small>
            )}
          </span>
          <span className="seat-version" data-warn={versionMismatch(p, fresh)}>
            {job && fresh ? (
              <b>
                {jobStatus(job)} · {jobTitle(job)}
              </b>
            ) : versionMismatch(p, fresh) ? (
              updaterMismatch(p, fresh) && p.snapshot?.agentVersion === p.serviceVersion ? 'Updater ≠ Service' : 'Разные версии'
            ) : linux ? (
              'Linux'
            ) : null}
            {!job && !versionMismatch(p, fresh) && <LightMarkers lights={lights} />}
            <ChevronRight size={14} aria-hidden />
          </span>
        </button>
        {selected && <SelectionMark name={p.name} disabled={disabled} remove={onSelect} />}
        {fresh && job && <CancelJobButton station={p} job={job} cancel={cancel} compact />}
        {place.grip}
      </article>
    );
  }
  return (
    <article
      {...place.attrs}
      data-pick-id={p.id}
      data-pickable={fresh && selectable(p)}
      className={'fleet-tile ' + (opened ? 'opened ' : '') + (selected ? 'chosen' : '')}
      data-connection={fresh ? state : 'unknown'}
    >
      <button
        type="button"
        data-pick-open
        aria-keyshortcuts="Space"
        aria-pressed={selected}
        className="fleet-tile-main"
        title={title}
        aria-description={title}
        disabled={disabled}
        onClick={onOpen}
        aria-label={p.name + ' · открыть компьютер'}
        aria-current={opened ? 'true' : undefined}
      >
        <div className="fleet-tile-heading">
          <div className="fleet-identity">
            <span className="fleet-monitor"><StationModel /></span>
            <div className="fleet-tile-name">
              <div className="station-title-line">
                <strong title={p.name}>{p.name}</strong>
                {p.serverHost && <ServerBadge />}
              </div>
              <DownloadBadge id={p.id} />
              {modeSummary(p) && <span className="policy-badge" title={modeSummary(p)}>Свой режим</span>}
              {p.snapshot?.machine !== p.name && (
                <small title={p.snapshot?.machine || p.club}>{p.snapshot?.machine || p.club}</small>
              )}
            </div>
          </div>
          <div className="fleet-connection">
            <div className="fleet-connection-line">
              <span className="fleet-state"><i aria-hidden="true" />{fresh
                ? linux && p.online ? 'Агент Linux в сети' : connectionLabels[state]
                : 'Нет свежих данных'}</span>
              <FailureMarker job={recent} />
            </div>
            <div className="station-flags">
              <NetworkBadges data={network} />
              <MissingDevices report={links(p, fresh)} />
            </div>
          </div>
        </div>
        <StationVersions pc={p} fresh={fresh} />
        <div className="fleet-health">
          {linux ? (
            <span>
              Устройства <b>{p.snapshot?.devices?.length ?? 0}</b>
            </span>
          ) : (
            <>
              <span>
                <span className="score-label">Здоровье</span> <b>{number(score, '%')}</b>
              </span>
              {score != null ? (
                <progress max={100} value={score} aria-label={'Оценка здоровья ' + p.name} />
              ) : (
                <small className="fleet-health-empty">Нет измерений</small>
              )}
            </>
          )}
        </div>
        <div className="fleet-tile-bottom">
          {job && fresh ? (
            <div className="station-job-summary" data-pending={job.cancelRequested}>
              <strong>{jobStatus(job)}</strong>
              <small title={jobTitle(job)}>{jobTitle(job)}</small>
              <Progress job={job} />
            </div>
          ) : (
            <small className="fleet-seen" title={'Последняя связь с агентом · ' + date(p.lastSeen)}
              aria-label={'Последняя связь с агентом · ' + date(p.lastSeen)}>
              <span className="timestamp-label">Последний Agent · </span>
              <strong>{seenAge(p.lastSeen, observedAt) ?? date(p.lastSeen)}</strong>
            </small>
          )}
          {!job && <LightMarkers lights={lights} />}
          <span aria-hidden="true">›</span>
        </div>
      </button>
      {selected && <SelectionMark name={p.name} disabled={disabled} remove={onSelect} />}
      {fresh && job && (
        <div className="fleet-tile-actions">
          <CancelJobButton station={p} job={job} cancel={cancel} compact />
        </div>
      )}
      {place.grip}
    </article>
  );
}
const fleetTabs = [
  ['fleet', 'Станции'],
  ['commands', 'Команды'],
  ['rollout', 'Политики'],
  ['groups', 'Группы и зоны'],
  ['policies', 'Браузеры'],
  ['pin', 'PIN-доступ'],
  ['desktop', 'Рабочий стол'],
] as const;
type FleetView = (typeof fleetTabs)[number][0] | 'detail' | 'devices' | 'club';
const stationTabs = [
  ['overview', 'Обзор и графики'],
  ['software', 'Программы и игры'],
  ['tools', 'Устройства'],
  ['processes', 'Система'],
  ['network', 'Сеть'],
  ['jobs', 'История команд'],
] as const;
const deviceTabs = [
  ['tools', 'Периферия'],
  ['equipment', 'Оборудование'],
  ['rgb', 'Подсветка'],
] as const;
const systemTabs = [
  ['processes', 'Процессы'],
  ['startup', 'Автозагрузка'],
  ['power', 'Питание'],
  ['desktop', 'Рабочий стол'],
  ['guest', 'Гостевой режим'],
  ['features', 'Гостевой AI'],
] as const;
type DetailTab =
  | (typeof stationTabs)[number][0]
  | (typeof deviceTabs)[number][0]
  | (typeof systemTabs)[number][0];
const simpleTabs = [
  ['fleet', 'Станции', PanelsTopLeft],
  ['commands', 'Команды', Terminal],
  ['rollout', 'Политики', Layers],
  ['devices', 'Устройства', Usb],
] as const;
/** Восстанавливает доступную вкладку парка по ссылке с учётом простого режима. */
function fleetLocation(simple: boolean): FleetView {
  const query = new URLSearchParams(location.hash.split('?')[1] || '');
  const view = location.hash.split('?')[0] === '#webrules' ? 'policies' : query.get('view');
  if (!simple && location.hash.split('?')[0] === '#club') return 'club';
  if (simple && view === 'groups') return 'groups';
  if (simple) return simpleTabs.find(([id]) => id === view)?.[0] || (query.has('pc') ? 'devices' : 'fleet');
  if (fleetTabs.some(([key]) => key === view)) return view as FleetView;
  return query.get('pc') ? 'detail' : 'fleet';
}
/** Сохраняет выбор станций при переходе из обзора к настройкам, действиям и результатам. */
export function StationsPanel(props: PageProps & { simple?: boolean }) {
  const simple = !!props.simple;
  /** Поддерживает старые ссылки на правила сайтов и новые подразделы политик. */
  function policyFromHash() {
    const [page, query] = location.hash.split('?');
    const sub = new URLSearchParams(query).get('policy');
    return page === '#webrules' || sub === 'sites'
      ? 'sites'
      : sub === 'check'
        ? 'check'
        : sub === 'downloads'
          ? 'downloads'
          : 'mode';
  }
  const [policy, setPolicy] = useState(policyFromHash);
  const {
    layout,
    data: { cards },
    update,
  } = useWorkspace();
  const changeView = (cards: boolean) => update({ cards });
  const overview = layout === 'overview';
  const Surface = layout === 'hall' ? HallSurface : DutySurface;
  const fleet = useFleet<Pc>(props, 3000),
    m = useMutation(props),
    groups = useResource<Groups>('/station-groups', props, timing.poll.fleet);
  const [selected, setSelected] = useState<string[]>([]),
    [detailId, setDetailId] = useState(stationFromHash),
    [view, setView] = useState<FleetView>(() => fleetLocation(simple)),
    [requestedTab, setDetailTab] = useState<
      | 'overview'
      | 'features'
      | 'guest'
      | 'software'
      | 'tools'
      | 'processes'
      | 'startup'
      | 'jobs'
      | 'network'
      | 'equipment'
      | 'power'
      | 'desktop'
      | 'rgb'
    >('overview'),
    [page, setPage] = useState(0),
    [size, setSize] = useState(12),
    [jobPage, setJobPage] = useState(0),
    [kind, setKind] = useState<string>(commandId.AgentFullscreen),
    [color, setColor] = useState('#ff7867'),
    [filter, setFilter] = useState('all'),
    [receipt, setReceipt] = useState<{
      form: string;
      command: string;
      receivedAt: string;
      rows: BatchResult[];
    } | null>(null),
    [pinOpen, setPinOpen] = useState(false),
    [groupId, setGroupId] = useState(''),
    [search, setSearch] = useState('');
  const pin = useRef<HTMLInputElement>(null),
    rows = fleet.data || [],
    ids = selected.filter((id) => rows.some((p) => p.id === id)),
    pc = rows.find((p) => p.id === detailId);
  const arrangement = useFleetOrder(rows, overview && cards && view === 'fleet' && !m.busy && !fleet.error);
  const { sort, change: setSort } = arrangement;
  // Metric sorting is an explicit snapshot. Polling still replaces telemetry, but not row identities/order.
  const [metricOrder, setMetricOrder] = useState<{ mode: string; ids: string[] } | null>(null);
  const metricSort = sort === 'health' || sort === 'connection';
  const metricRanks = metricSort && metricOrder?.mode === sort
    ? new Map(metricOrder.ids.map((id,i) => [id,i])) : null;
  function compareMetric(a: Pc,b: Pc,mode: string) {
    if (mode === 'health') {
      const av = validScore(a), bv = validScore(b);
      if (av !== bv) return av == null ? 1 : bv == null ? -1 : av - bv;
    } else if (mode === 'connection') {
      const ranks = { offline: 0, service: 1, agent: 2, full: 3 };
      const delta = ranks[connection(a)] - ranks[connection(b)];
      if (delta) return delta;
    }
    return orderNames.compare(a.name,b.name) || a.id.localeCompare(b.id);
  }
  function captureMetricOrder(mode: string) {
    setMetricOrder({mode, ids: [...rows].sort((a,b)=>compareMetric(a,b,mode)).map(p=>p.id)});
  }
  function changeSort(mode: string) {
    if (mode === 'connection' || mode === 'health') captureMetricOrder(mode);
    else setMetricOrder(null);
    setSort(mode);
  }
  // Newly discovered stations append, and temporarily absent IDs keep their original slot on return.
  // The snapshot is local to this explicit sort session, and is replaced on re-sort.
  useEffect(() => {
    if (!metricSort || metricOrder?.mode !== sort) return;
    const known = new Set(metricOrder.ids);
    const added = rows.filter(p => !known.has(p.id)).sort((a,b)=>orderNames.compare(a.name,b.name)||a.id.localeCompare(b.id));
    if (added.length) setMetricOrder(previous => previous?.mode === sort ? {mode:sort,ids:[...previous.ids,...added.map(p=>p.id).filter(id=>!previous.ids.includes(id))]} : previous);
  }, [rows, metricOrder, sort, metricSort]);
  const linux = linuxMode(pc);
  const linuxTabs = [
    ['tools', 'Устройства'],
    ...(pc && linuxGuestAi(pc) ? ([['features', 'Гостевой AI']] as const) : []),
    ...(pc && linuxLighting(pc) ? ([['rgb', 'Подсветка']] as const) : []),
    ['jobs', 'История команд'],
  ] as const;
  const detailTab = linux && !linuxTabs.some(([key]) => key === requestedTab) ? 'tools' : requestedTab;
  const [notice, setNotice] = useState<NoticeKind | null>(null);
  const [recipientPickerOpen,setRecipientPickerOpen]=useState(false);
  const [preparedFor, setPreparedFor] = useState<string | null>(null);
  useEffect(() => {
    if (view !== 'commands') {setNotice(null);setRecipientPickerOpen(false);setPreparedFor(null);}
  }, [view]);
  const processClose = kind === 'process-close';
  const usbReconnect = usbKinds.has(kind);
  const usbRisk =
    kind === commandId.UsbReconnectHeadset
      ? 'Звук и микрофон временно отключатся. Windows может изменить громкость и устройство по умолчанию. Проверьте их после подключения.'
      : 'Ввод с переподключаемого устройства может ненадолго прерваться.';
  const nvidiaApp = kind === commandId.UpdateNvidiaApp;
  const vpn = useResource<{ configured: boolean; targets: string[] }>(view === 'commands' && kind === vpnToggle ? '/langame-vpn' : null, props, timing.poll.fleet);
  const [vpnBefore, setVpnBefore] = useState<Record<string, string | null>>({});
  const targets = rows.filter((p) => ids.includes(p.id));
  const [brightness, setBrightness] = useState(75);
  const [devicesForColor, setDevicesForColor] = useState<Record<string, string>>({});
  const installKeyboard = kind === commandId.UpdateKeyboardInstall;
  const linuxOnly = targets.length > 0 && targets.every((p) => linuxMode(p));
  const zapretCheck = kind === commandId.FixApexNetwork || kind === commandId.FixApexNetworkRestart;
  const zapretNotice = zapretCheck ? zapretChecks(targets) : '';
  const catalog = linuxOnly
    ? commandCards.filter(([, key]) => targets.every((p) => !linuxIssue(p, key)))
    : commandCards.filter(([, key]) => key !== commandId.RgbPc);
  const [filtersOpen, setFiltersOpen] = useState(false);
  const filtersPanel = useRef<HTMLDivElement>(null);
  const [networkFilter, setNetworkFilter] = useState<NetworkFilter[]>([]);
  const disconnected = rows.filter((p) => missingLinks(links(p, !fleet.error)).length > 0);
  const visible = rows
    .filter(
      (p) =>
        networkMatch(fleet.error ? null : p.networkBadges, networkFilter) &&
        (filter === 'all' ||
          (filter === 'partial' && ['agent', 'service'].includes(connection(p))) ||
          (filter === 'disconnected' && disconnected.includes(p)) ||
          (filter === 'mismatch' && versionMismatch(p, !fleet.error)) ||
          (filter === 'selected' && ids.includes(p.id)) ||
          (filter === 'online' && stationAvailable(p)) ||
          (filter === 'full' && connection(p) === 'full') ||
          (filter === 'agent-only' && connection(p) === 'agent') ||
          (filter === 'offline' && connection(p) === 'offline') ||
          (filter === 'agent-offline' && connection(p) === 'service') ||
          (filter === 'busy' && active(p)) ||
          (filter === 'service-offline' && !p.serviceOnline && !linuxMode(p))) &&
        (!groupId ||
          (groupId === 'ungrouped'
            ? !groups.data?.groups.some((g) => g.agentIds.includes(p.id))
            : groups.data?.groups.some((g) => g.id === groupId && g.agentIds.includes(p.id)))) &&
        (!search || p.id === search),
    )
    .sort((a, b) => {
      if (metricRanks) {
        const delta = (metricRanks.get(a.id) ?? metricRanks.size) - (metricRanks.get(b.id) ?? metricRanks.size);
        if (delta) return delta;
      }
      return arrangement.compare(a, b) || orderNames.compare(a.name, b.name) || a.id.localeCompare(b.id);
    });
  const metricOrderChanged = metricSort && [...visible].sort((a,b)=>compareMetric(a,b,sort)).some((p,i)=>p.id!==visible[i].id);
  const current = Math.min(page, Math.max(0, Math.ceil(visible.length / size) - 1)),
    pageRows = overview ? visible.slice(current * size, (current + 1) * size) : visible;
  // When the final page genuinely disappears, remember the valid page rather than snapping back on a later arrival.
  useEffect(() => { if (!fleet.error && !fleet.loading && page !== current) setPage(current); }, [page,current,fleet.error,fleet.loading]);
  const [changes, setChanges] = useState<Record<string, string>>({});
  const browserChanges = browsers
    .slice(1)
    .flatMap(([key]) => (changes[key] && changes[key] !== 'skip' ? [{ key, state: changes[key] }] : []));
  const privacy = kind === commandId.BrowserOverrides;
  const group = representative(kind);
  const serviceCommand =
    usbReconnect ||
    kind.startsWith('app-') ||
    kind === commandId.PreparationRecheck ||
    /^(fix-|update-|restart-|browser-|network-stop-)/.test(kind);
  const desktopApp = kind.startsWith('app-') && kind !== commandId.AppStopMedia;
  const clubLauncher = kind.startsWith('update-launcher-');
  const needsWorker = vendorUpdates.has(kind) || clubLauncher;
  const launcherSelection = kind.replace(/^(update-launcher-|app-refresh-)/, '');
  const launcherOrigin = clubLauncher ? 'club' : 'vendor';
  /** Уточняет, какого профиля или пакета не хватает для выбранного способа подключения. */
  function networkIssue(p: Pc) {
    if (!networkFix.has(kind)) return null;
    function reason(name: 'Zapret' | 'WARP', code?: string | null) {
      switch (code) {
        case 'checking':
          return name + ' · идёт проверка на ПК';
        case 'mismatch':
          return name === 'WARP'
            ? 'WARP · версия клиента отличается от пакета клуба'
            : 'Zapret · путь или параметры службы отличаются от профиля клуба';
        case 'signature':
          return 'WARP · не подтверждена подпись или версия клиента Cloudflare';
        case 'package':
          return name + ' · проверьте установщик и описание пакета на сервере';
        case 'local':
          return name + ' · проверьте локальное утверждение и установленную версию на ПК';
        default:
          return name === 'WARP'
            ? 'Нет подтверждённого WARP или пакета клуба'
            : 'Нет профиля Zapret или пакета клуба';
      }
    }
    if (!p.apexNetworkReady) return reason('Zapret', p.networkIssues?.zapret);
    if (kind === commandId.FixApexWarp && !p.warpFallbackReady) return reason('WARP', p.networkIssues?.warp);
    return null;
  }
  // A successful POST can complete before the next fleet update. Keep each
  // accepted job reserved until that exact ID appears, even across other batches.
  const [awaiting, setAwaiting] = useState<Record<string, string>>({});
  /** Резервирует ПК до появления подтверждённого номера задания в новом списке станций. */
  function setResult(next: BatchResult[], command = kind) {
    const accepted = next.filter((r) => r.status === 'queued');
    if (accepted.some((r) => typeof r.jobId !== 'string' || !r.jobId)) {
      fleet.refresh();
      throw Error('Нет номера задания. Проверьте историю команд перед повтором.');
    }
    if (accepted.length)
      setAwaiting((previous) => ({
        ...previous,
        ...Object.fromEntries(accepted.map((r) => [r.id, r.jobId!])),
      }));
    if (action.scope.active) {
      setReceipt(next.length ? { form, command, receivedAt: new Date().toISOString(), rows: next } : null);
    }
  }
  useEffect(() => {
    if (!fleet.data || !Object.keys(awaiting).length) return;
    const seen = fleet.data.filter((pc) => awaiting[pc.id] && pc.jobs.some((j) => j.id === awaiting[pc.id]));
    if (seen.length)
      setAwaiting((previous) => {
        const next = { ...previous };
        for (const pc of seen) if (next[pc.id] === awaiting[pc.id]) delete next[pc.id];
        return next;
      });
  }, [fleet.data, awaiting]);
  /** Учитывает как активные задания, так и задания из ответа на последнюю отправку. */
  function commandState(p: Pc) {
    return (
      activeState(p) ??
      (awaiting[p.id] && !p.jobs.some((j) => j.id === awaiting[p.id]) ? 'queued' : undefined)
    );
  }
  const [restartMode, setRestartMode] = useState('ask');
  const fresh = !fleet.error && fleet.data != null;
  const [, wakeFailureClock] = useState(0);
  const observedAt = Date.now();
  const recentById = new Map<string, Job>();
  let nextFailureExpiry = Infinity;
  if (fresh && view === 'fleet') {
    for (const p of rows) {
      // A locally acknowledged enqueue also supersedes any previous failure
      // before the next fleet snapshot arrives.
      const failure = commandState(p) ? null : recentFailure(p.jobs, observedAt);
      if (failure) {
        recentById.set(p.id, failure.job);
        nextFailureExpiry = Math.min(nextFailureExpiry, failure.expiresAt);
      }
    }
  }
  useEffect(() => {
    if (!Number.isFinite(nextFailureExpiry)) return;
    const wake = () => wakeFailureClock(value => value + 1);
    const visible = () => { if (!document.hidden) wake(); };
    const timer = window.setTimeout(wake, Math.max(1, nextFailureExpiry - Date.now() + 1));
    document.addEventListener('visibilitychange', visible);
    return () => {
      window.clearTimeout(timer);
      document.removeEventListener('visibilitychange', visible);
    };
  }, [nextFailureExpiry]);
  const afterGame = useAfterGame(
    view === 'commands' && !notice && vendorUpdates.has(kind)
      ? targets.filter((pc) => !commandState(pc))
      : undefined,
    kind,
    props.session,
    m.busy || !fresh,
  );
  /** Объясняет первую причину недоступности выбранной команды на конкретном ПК. */
  function channelIssue(p: Pc, picking = false) {
    if (!kind) return stationAvailable(p) ? null : 'Нет связи';
    if (kind === vpnToggle) {
      if (!vpn.data?.configured || vpn.error) return 'Настройте переключатель в разделе «Администрирование → VPN LANGAME».';
      if (!vpn.data.targets?.some(name => name.toUpperCase() === p.name.toUpperCase()) || rows.filter(x => x.name.toUpperCase() === p.name.toUpperCase()).length !== 1)
        return 'ПК не входит в список переключателя VPN или его имя неоднозначно.';
      return null;
    }
    if (kind === commandId.RgbSetupGhub || kind === commandId.RgbSetupMsi) {
      if (!p.snapshot?.rgb?.setupAvailable) return 'Обновите Agent Windows и дождитесь отчёта о подсветке.';
      if (!p.policyRgbReady) return 'Проверьте разрешение на настройку подсветки.';
    }
    if (managedApp(kind)) return linuxIssue(p, kind) || managedAppIssue(p, kind);
    if (kind === commandId.FixBrowserPrivacyRollback && (!p.browserRollbackReady || !browserBackup(p)))
      return 'Нужна последняя успешная защита Chrome и Edge без дальнейших изменений.';
    if (kind === openDevice) {
      const devices = directDevices(p);
      if (!devices.length) return 'Нет устройств OpenRGB с поддержкой Direct.';
      if (!picking && !devices.some((d) => d.target === devicesForColor[p.id]))
        return 'Выберите устройство на этом ПК.';
    }
    if (
      signalMode.has(kind) &&
      !p.snapshot?.rgb?.processes?.some((x) => x.key === 'signalrgb' && x.state === 'observed')
    )
      return 'Нет подтверждения запуска SignalRGB.';

    const issue = rgbIssue(p, kind);
    if (issue) return issue;
    if (!stationAvailable(p)) return 'Нет связи';
    const unsupported = linuxIssue(p, kind);
    if (unsupported) return unsupported;
    if (serviceCommand && !p.serviceOnline) return 'Служба не в сети';
    if (nvidiaApp) {
      const release = panelVersion();
      if (!p.online) return 'Агент не в сети';
      if (!release || p.serviceVersion !== release || p.snapshot?.agentVersion !== release)
        return 'Обновите агент и службу Windows до версии панели' + (release ? ' ' + release : '');
    }
    if (installKeyboard && keyboardIssue(p)) return keyboardIssue(p);
    if (
      (usbReconnect || keyboardService.has(kind)) &&
      (!p.serviceVersion || p.serviceVersion !== panelVersion())
    )
      return 'Обновите службу Windows до версии ' + panelVersion();
    if ((!serviceCommand || desktopApp) && !p.online) return 'Агент не в сети';
    if (kind.startsWith(commandId.ChromeCheck)) {
      if (p.snapshot?.agentVersion !== panelVersion()) return 'Обновите агент Windows';
      if (!p.remoteCommands) return 'Агент не принимает удалённые команды';
    }
    if (kind.startsWith('restart-')) return restartIssue(p, kind === commandId.RestartFirmware, restartMode);
    if (kind.startsWith('app-') && !appReady(p, kind)) {
      if (localLaunch(kind) || appCheck(kind) || tlauncherMaintenance(kind)) return localLaunchIssue(p);
      if (kind === commandId.AppStopMedia && p.appsStatus !== 'paused') return 'Обновите службу Windows';
      if (kind.startsWith('app-refresh-') && p.launcherOpenReady && p.appsStatus === 'shell')
        return 'Доступен только запуск через Проводник. Проверьте, что агент запущен без повышения прав.';
      return launcherStatus(p);
    }
    if (
      (kind === commandId.FixFaceitAc || kind.startsWith('network-stop-')) &&
      p.serviceVersion !== panelVersion()
    )
      return 'Обновите службу Windows';
    if (
      (networkFix.has(kind) || kind === commandId.AppYoutube || kind === commandId.AppDiscord) &&
      !p.zapretAllowed
    )
      return 'Zapret доступен только в России. Проверьте страну внешнего IP в разделе «Трафик».';
    if (networkFix.has(kind)) return networkIssue(p);
    if (clubLauncher && !p.launcherWorkflowReady) return 'Нет доступа к профилю клуба';
    // Waiting applies only to stations compatible with this explicit update request.
    if (vendorUpdates.has(kind) && afterGame.checked) return afterGameIssue(p);
    if (vendorUpdates.has(kind) && p.automationStatus === 'occupied' && !afterGameIssue(p)) {
      return picking ? null : 'Станция занята. Выберите «Выполнить после игры».';
    }
    if (needsWorker) return workerReason(p);
    if (privacy && !p.browserModes?.some((b) => b.clubState)) return 'Обновите службу';
    if (privacy && !commandState(p) && browserChanges.some((c) => !browserReady(p, c.key)))
      return 'Проверьте политику браузера';
    if (
      kind.startsWith('rgb-') &&
      !linuxMode(p) &&
      !p.remoteCommands &&
      p.snapshot?.maintenanceAllowed !== true
    )
      return 'Обновите Agent для удалённого RGB';
    return null;
  }
  const availableTargets = targets.filter((p) => !channelIssue(p));
  const plan = prepareTargets(selected, rows, (p) =>
    commandState(p) ? 'ПК выполняет другое задание.' : channelIssue(p),
  );
  const idleTargets = plan.ready;
  const keyboardConsent = useKeyboardConsent(
    installKeyboard && view === 'commands' && !notice && fresh,
    idleTargets,
    props.session,
  );
  const busyTargets = targets.filter((p) => commandState(p));
  const blockedTargets = targets.filter((p) => !commandState(p) && channelIssue(p));
  const allReady = idleTargets.length === selected.length && selected.length > 0;
  // An expired selection must never silently turn a batch into a different job.
  const missing = selected.length - ids.length;
  const availableCommand = !!kind && names.has(kind) && catalog.some(([, key]) => key === group);
  const form = JSON.stringify([
    view, view === 'policies' && policy, notice, selected, preparedFor,
    targets.map((pc) => [pc.id, pc.name]).sort(([a], [b]) => a.localeCompare(b)),
    kind, restartMode, color, brightness, devicesForColor, browserChanges,
  ]);
  const action = useCommandAction(m, props.session, JSON.stringify([form, detailId, detailTab]));
  // Polling can change readiness while the dialog is open. Freeze eligibility separately
  // from the form so an accepted job becoming busy does not invalidate its own receipt.
  const reviewScope = useCommandScope(props.session, JSON.stringify([
    form, fresh, availableCommand, plan.ids, plan.names, plan.skipped, afterGame.checked,
    kind === openDevice && idleTargets.map((p) => directDevices(p).find((d) => d.target === devicesForColor[p.id])?.name),
    kind === commandId.FixBrowserPrivacyRollback && idleTargets.map(browserBackup),
    view === 'policies' && targets.map((p) => [p.id, commandState(p), browsers.map(([key]) => browserReady(p, key))]),
  ]));
  function submitReviewed(send: () => Promise<void>) {
    if (!reviewScope.active) {
      if (action.scope.active) m.setError('Состояние ПК изменилось. Проверьте выбор и подтвердите заново.');
      return;
    }
    return action.run(send);
  }
  const result = receipt?.form === form ? receipt.rows : [];
  const resultRows = result.map((r) => {
    const station = rows.find((p) => p.id === r.id),
      first = r.jobId ? station?.jobs.find((j) =>
        j.id === r.jobId && (
          j.kind === receipt?.command ||
          // The server can stage a G HUB update as the first job of a mouse request.
          (receipt?.command === commandId.RgbMouse && j.kind === commandId.UpdateGhub && !!j.mouseAfterGHub)
        ),
      ) : undefined;
    const follow = first?.state === 'completed' ? first.mouseAfterGHub : null;
    const job = follow
      ? station?.jobs.find((j) => j.id === follow.jobId && j.kind === commandId.RgbMouse)
      : first;
    const state = job?.state || (r.status === 'queued' && !awaiting[r.id] ? 'unknown' : r.status);
    return { r, station, job, state, first };
  });
  useEffect(() => {
    if (filtersPanel.current?.matches(':popover-open')) filtersPanel.current.hidePopover();
    setFiltersOpen(false);
  }, [simple, view]);
  useEffect(() => {
    setPage(0);
  }, [filter, networkFilter, groupId, search, size]);
  useEffect(() => {
    setJobPage(0);
  }, [detailId]);
  useEffect(() => {
    const update = () => {
      if (!['#stations', '#webrules', '#club'].includes(location.hash.split('?')[0])) return;
      setPolicy(policyFromHash());
      setDetailId(stationFromHash());
      setView(fleetLocation(simple));
      const requested = new URLSearchParams(location.hash.split('?')[1]).get('tab');
      const requestedKey = requested === 'ai' ? 'features' : requested;
      setDetailTab(
        [...stationTabs, ...deviceTabs, ...systemTabs].find(([id]) => id === requestedKey)?.[0] ?? 'overview',
      );
    };
    update();
    window.addEventListener('hashchange', update);
    return () => window.removeEventListener('hashchange', update);
  }, [simple]);
  /** Согласует выбранную станцию, раздел и ссылку для переходов вперёд и назад. */
  function openView(next: FleetView, id = detailId, sub = 'mode') {
    setPolicy(sub === 'sites' || sub === 'check' || sub === 'downloads' || sub === 'overview' ? sub : 'mode');
    if (next === 'detail' && !id) next = 'fleet';
    if (next === 'commands' && view === 'fleet' && linuxOnly && !catalog.some(([, key]) => key === group))
      chooseKind(commandId.Inventory);
    setView(next);
    setDetailId(id);
    const query = new URLSearchParams();
    if (id) query.set('pc', id);
    if (next !== 'detail' && (next !== 'fleet' || id)) query.set('view', next);
    if (next === 'policies' && sub !== 'mode') query.set('policy', sub);
    const hash = 'stations' + (query.size ? '?' + query.toString() : '');
    if (location.hash !== '#' + hash) location.hash = hash;
  }
  const openDetail = (id: string) => openView(id ? (simple ? 'devices' : 'detail') : 'fleet', id);
  const actionView = view === 'commands' || view === 'rollout' || view === 'desktop';
  const settingView = view === 'pin' || view === 'policies' || view === 'groups';
  const system = !linux && systemTabs.some(([key]) => key === detailTab),
    devices = !linux && deviceTabs.some(([key]) => key === detailTab);
  const primary = system ? 'processes' : devices ? 'tools' : detailTab;
  /** Сохраняет вкладку отдельного ПК, не добавляя запись в историю для каждого переключения. */
  function changeDetail(tab: DetailTab) {
    setDetailTab(tab);
    const query = new URLSearchParams(location.hash.split('?')[1]);
    if (tab === 'overview') query.delete('tab');
    else query.set('tab', tab === 'features' ? 'ai' : tab);
    history.replaceState(null, '', '#stations?' + query.toString());
  }
  const toggleStation = (id: string) =>
    setSelected((old) =>
      old.includes(id)
        ? old.filter((x) => x !== id)
        : fresh && rows.some((p) => p.id === id && selectable(p)) && old.length < limits.stationBatch
          ? [...old, id]
          : old,
    );
  const hiddenCount = targets.filter((p) => !visible.some((row) => row.id === p.id)).length;
  const counts = {
    full: rows.filter((p) => connection(p) === 'full').length,
    service: rows.filter((p) => connection(p) === 'service').length,
    agent: rows.filter((p) => connection(p) === 'agent').length,
    offline: rows.filter((p) => connection(p) === 'offline').length,
  };
  const inventory = inventoryRows(pc, fresh);
  const emptyInventory = !!pc?.snapshot?.devices?.length && !inventory.length;
  const appTarget =
    nvidiaApp && view === 'commands' && !notice && fresh && idleTargets.length ? plan.ids.join(',') : null;
  const [termsFor, setTermsFor] = useState<string | null>(null);
  const appScope = useRef(0);
  // Lose the choice when leaving the action, even if we return to the same PC.
  // Invalidate an open dialog if the station disappears or loses readiness.
  useLayoutEffect(() => {
    setTermsFor(null);
    return () => {
      appScope.current++;
    };
  }, [appTarget, props.session, afterGame.checked]);
  const hiddenFilters =
    Number(!!search) +
    Number(!!groupId) +
    Number(sort !== 'name' && sort !== 'custom') +
    networkFilter.length +
    Number(filter !== 'all');
  const clearFilters = () => {
    setFilter('all');
    setSearch('');
    setGroupId('');
    changeSort('name');
    setNetworkFilter([]);
  };
  const summaries = [
    { key: 'all', label: 'Все станции', value: rows.length },
    { key: 'full', label: 'В сети', value: counts.full },
    { key: 'agent-offline', label: 'Только Service', value: counts.service },
    { key: 'agent-only', label: 'Только Agent', value: counts.agent },
    { key: 'offline', label: 'Офлайн', value: counts.offline },
    { key: 'busy', label: 'Задания', value: rows.filter(active).length },
    ...(disconnected.length || filter === 'disconnected'
      ? [{ key: 'disconnected', label: 'Отключения', value: disconnected.length }]
      : []),
  ];
  useLayoutEffect(() => {
    if (kind && view === 'commands' && !notice && !availableCommand) chooseKind('');
  }, [kind, availableCommand, view, notice]);
  /** Сбрасывает режим перезапуска, чтобы он не переносился на следующее действие. */
  function chooseKind(next: string) {
    setPreparedFor(null);
    setKind(next);
    setDevicesForColor({});
    setRestartMode('ask');
  }
  /** Prefill the normal confirmation flow for this station only. This never dispatches a job. */
  function prepareDiagnostic(next: string) {
    if (!pc || linux || !fresh || m.busy || !repeatableDiagnostics.has(next)) return;
    chooseKind(next);
    setNotice(null);
    setReceipt(null);
    setSelected([pc.id]);
    setPreparedFor(pc.id);
    openView('commands');
  }
  /** Проверяет состав группы, запрашивает нужные подтверждения и отправляет команду один раз. */
  async function batch() {
    if (processClose || notice) return; // Live process control and guest notices never enter the job queue.
    const urgent = kind.startsWith('restart-') && restartMode === 'urgent';
    const silent = kind.startsWith('restart-') && restartMode === 'silent';
    const ids = plan.ids;
    if (
      !fresh ||
      m.busy ||
      !ids.length ||
      selected.length > limits.stationBatch ||
      !availableCommand ||
      (preparedFor && (ids.length !== 1 || ids[0] !== preparedFor)) ||
      (privacy && !browserChanges.length) ||
      (installKeyboard && !keyboardConsent.accepted)
    )
      return;
    if (kind === vpnToggle) {
      if (!(await askConfirm('Переключить VPN: ' + plan.names + '?\nКаждая станция изменит текущее состояние на противоположное. Связь может прерваться. Команда отправляется только один раз.' + plan.omitted))) return;
      await submitReviewed(async () => {
        setResult([]);
        setVpnBefore(Object.fromEntries(targets.filter(p => ids.includes(p.id)).map(p => [p.id, p.networkBadges?.publicIp || null])));
        const requestId = Array.from(crypto.getRandomValues(new Uint8Array(16)), x => x.toString(16).padStart(2, '0')).join('');
        const response = await writeAdmin<BatchResult[]>('/langame-vpn/toggle', props.session, { requestId, agentIds: ids, confirm: true });
        const expected = new Set(ids);
        if (!Array.isArray(response) || response.length !== ids.length || response.some(row => !row || !expected.delete(row.id) || typeof row.detail !== 'string'))
          throw new Error('Ответ неполный. Проверьте VPN перед повтором.');
        setResult([...response, ...plan.skipped]);
        fleet.refresh();
        if (!action.scope.active) return;
        if (!response.some(r => r.status === 'sent')) m.setError('Отправка не подтверждена. Проверьте состояние VPN перед повтором.');
      });
      return;
    }
    if (scopedCommand(kind)) {
      const detail =
        kind === commandId.PreparationRecheck
          ? 'Только чтение, без перезагрузки и изменения настроек.'
          : kind === commandId.RgbSignalBrightness
            ? 'Яркость · ' + brightness + '%'
            : kind === openDevice
              ? color.toUpperCase() +
                ' · ' +
                idleTargets
                  .map(
                    (p) =>
                      p.name + ' — ' + directDevices(p).find((d) => d.target === devicesForColor[p.id])?.name,
                  )
                  .join(', ')
              : commandDescription(kind);
      if (!(await askConfirm(names.get(kind) + ' · ' + plan.names + '?\n' + detail + plan.omitted))) return;
      await submitReviewed(async () => {
        setResult([]);
        const response = await submitScoped(
          props.session,
          idleTargets,
          kind,
          { brightness, color, devices: devicesForColor },
          props.onExpire,
        );
        setResult([...response, ...plan.skipped]);
        fleet.refresh();
        if (!action.scope.active) return;
        if (!response.some((r) => r.status === 'queued'))
          m.setError('Ни одна команда не поставлена в очередь. Причины указаны по каждому ПК.');
        else if (kind === commandId.PreparationRecheck) m.setNotice(preparationNotice);
      });
      return;
    }
    const special = installKeyboard
      ? ' Установщик Redragon для выбранной модели без цифровой подписи. F5 сверит SHA-256 архива и установщика. Разрешение только на эту установку.'
      : keyboardService.has(kind) || kind === commandId.UpdateRgbSdk || kind === commandId.FixBrowserPrivacy
        ? ' ' + commandDescription(kind)
        : usbReconnect
          ? ' ' + usbScope + ' ' + usbWarning + ' ' + usbRisk
          : kind === commandId.FixFaceitAc
            ? ' Закройте CS2 и FACEIT AC. Служба загрузит подписанный установщик FACEIT и повторит установку без автоматической перезагрузки.'
            : kind.startsWith('app-')
              ? ' ' + appHelp(kind)
              : privacy
                ? ' ' +
                  browserChanges
                    .map((c) => browsers.find(([key]) => key === c.key)?.[1] + ' · ' + modeLabels[c.state])
                    .join(', ') +
                  '. Режимы действуют до отмены.'
                : kind.startsWith('update-launcher-')
                  ? ' CLI, FlaUI до трёх попыток, затем утверждённая переустановка клиента. Только станции из разрешённого списка.'
                  : kind === commandId.DeviceTestLocal
                    ? ' На свободном ПК откроется только экран проверки устройств.'
                    : servicing.has(kind)
                      ? ' Все пользователи должны выйти из Windows; не возвращайте ПК в работу до завершения обслуживания.'
                      : kind === commandId.RestartFirmware
                        ? ' Настройки откроются на экране ПК. Для выхода из UEFI нужна клавиатура на месте.'
                        : kind.startsWith('network-stop-')
                          ? ' Соединение может прерваться. Настройки и установленные программы сохранятся.'
                          : zapretCheck
                            ? ' ' +
                              zapretNotice +
                              ' Воспроизведение видео не проверяется. Соединение может прерваться.'
                            : networkFix.has(kind)
                              ? ' Сначала проверим профиль станции и пакеты клуба, затем встроенный пакет. Соединение может прерваться. При первом входе в WARP подтвердите условия Cloudflare на ПК.'
                              : kind === commandId.FixNetworkStageZapret
                                ? ' Только подготовка и проверка пакета.'
                                : '';
    const reason =
      urgent || silent
        ? (
            await askText('Причина перезагрузки (до 200 символов). Не включайте личные данные гостя.', 200)
          )?.trim()
        : null;
    if ((urgent || silent) && (!reason || reason.length > 200)) return;
    if (!action.scope.active || (nvidiaApp && !appTarget)) return;
    const review = appScope.current,
      confirmNvidiaAppTerms = !!appTarget && termsFor === appTarget;
    const waitReview = afterGame.revision.current,
      keyboardReview = keyboardConsent.revision.current;
    const appMessage = !nvidiaApp
      ? ''
      : confirmNvidiaAppTerms
        ? '\n\nВы принимаете условия лицензии NVIDIA App ' +
          vendorVersions.nvidiaApp +
          ' и разрешаете передачу данных NVIDIA. ' +
          appData +
          ' Worker подтвердит согласие только для этой установки на ' +
          plan.names +
          '.'
        : '\n\n' + appManual;
    if (nvidiaApp) setTermsFor(null);
    if (installKeyboard) keyboardConsent.clear();
    const approval = await approveCommand(
      kind,
      'Команда: ' +
        names.get(kind) +
        (colorJob(kind) ? ' · ' + color.toUpperCase() : '') +
        '\nПК: ' +
        plan.names +
        plan.omitted +
        (kind.startsWith('restart-')
          ? '\n' + restartWarning(restartMode) + (reason ? '\nПричина · ' + reason : '')
          : needsWorker
            ? '\nFlaUI запустится автоматически. Установщик может изменить ПО на выбранных ПК.'
            : '\nСохраните изменения перед выполнением команды.') +
        afterGame.message +
        special +
        appMessage,
      idleTargets.some((p) => !linuxMode(p)),
    );
    if (afterGame.checked) afterGame.clear();
    if (!approval || !action.scope.active) return;
    if (
      (nvidiaApp && review !== appScope.current) ||
      (installKeyboard && keyboardReview !== keyboardConsent.revision.current) ||
      (afterGame.checked && waitReview !== afterGame.revision.current)
    ) {
      m.setError('Состояние ПК изменилось. Проверьте выбор и повторите подтверждение.');
      return;
    }
    await submitReviewed(async () => {
      setResult([]);
      const r = await submitBatch(
        props.session,
        afterGame.checked
          ? {
              agentIds: ids,
              kind,
              waitForDesktop: true,
              confirmInstallation: true,
              ...approval,
              ...(nvidiaApp ? { confirmNvidiaAppTerms } : {}),
            }
          : nvidiaApp
            ? { agentIds: ids, kind, confirmInstallation: true, confirmNvidiaAppTerms }
            : keyboardColors.has(kind)
              ? { agentIds: ids, kind, ...(colorJob(kind) ? { color } : {}) }
              : managedApp(kind)
                ? { agentIds: ids, kind, ...(closeApp(kind) || kind === commandId.AppLangameCs2 ? { confirmServicing: true } : {}) }
                : keyboardService.has(kind) || usbReconnect
                  ? {
                      agentIds: ids,
                      kind,
                      confirmServicing: true,
                      ...(installKeyboard ? { confirmInstallation: true, elfStations: keyboardConsent.elfStations } : {}),
                    }
                  : {
                      agentIds: ids,
                      kind,
                      ...approval,
                      browserChanges: privacy ? browserChanges : undefined,
                      color: colorJob(kind) ? color : null,
                      confirmRestart: kind.startsWith('restart-'),
                      confirmInstallation:
                        !!approval.confirmGHubBeforeMouse ||
                        kind === commandId.FixFaceitAc ||
                        kind.startsWith('app-refresh-') ||
                        kind.startsWith('update-') ||
                        kind === commandId.FixNetworkStageZapret,
                      confirmNetwork:
                        mediaCommand(kind) || networkFix.has(kind) || kind.startsWith('network-stop-'),
                      confirmServicing: servicing.has(kind),
                      urgentRestart: urgent,
                      silentRestart: silent,
                      restartReason: reason,
                    },
      );
      setResult([...r, ...plan.skipped]);
      fleet.refresh();
      if (!action.scope.active) return;
      if (!r.some((x) => x.status === 'queued'))
        m.setError('Ни одна команда не поставлена в очередь. Причины указаны по каждому ПК.');
    });
  }
  /** Применяет настройки только к перечисленным в подтверждении готовым ПК. */
  async function browserMode(key: string, force: boolean) {
    const recipients = prepareTargets(selected, rows, (p) =>
      commandState(p) || !browserReady(p, key) ? 'Проверьте доступность службы и политику браузера.' : null,
    );
    if (!fresh || !recipients.ids.length || m.busy) return;
    const command = 'browser-' + key + (force ? '-force' : '-normal');
    if (
      !(await askConfirm(
        names.get(command) +
          ' · ' +
          recipients.names +
          '? Браузеры не закрываются принудительно.' +
          recipients.omitted,
      ))
    )
      return;
    await submitReviewed(async () => {
      const r = await submitBatch(props.session, { agentIds: recipients.ids, kind: command, color: null });
      setResult([...r, ...recipients.skipped], command);
      fleet.refresh();
      if (!action.scope.active) return;
      m.setNotice(
        'В очереди: ' +
          r.filter((x) => x.status === 'queued').length +
          ' из ' +
          r.length +
          '. Состояние обновится после чтения политики службой.',
      );
    });
  }
  const cancel = fresh && !m.busy && !fleet.loading ? requestCancel : undefined;
  const running = pc && fresh ? currentJob(pc) : undefined;
  /** Сопоставляет подтверждение отмены с заданием и обновляет список даже при ошибке. */
  async function requestCancel(station: Pc, job: Job) {
    if (!cancel || !inProgress(job) || job.cancelRequested) return;
    const delivered = job.state === 'delivered';
    const prompt = 'Отменить «' + jobTitle(job) + '» на ' + station.name + '?';
    if (
      !(await askConfirm(
        prompt +
          ' ' +
          (delivered
            ? 'Команда уже передана. Станция может завершить её до отмены. Выполненные действия сохранятся.'
            : 'Если станция уже получила команду, она продолжит работу.'),
      ))
    )
      return;
    await action.run(async () => {
      try {
        const path =
          '/agents/' + encodeURIComponent(station.id) + '/jobs/' + encodeURIComponent(job.id) + '/cancel';
        const ack = await writeAdmin<Job>(path + (delivered ? '?active=true' : ''), props.session);
        if (!action.scope.active) return;
        if (!ack || ack.id !== job.id) throw Error('Нет подтверждения отмены. Проверьте историю команд.');
        if (ack.state === 'cancelled') m.setNotice(station.name + ' · отменено «' + jobTitle(job) + '».');
        else if (!delivered || ack.state !== 'delivered' || ack.cancelRequested !== true)
          throw Error('Отмена не подтверждена. Проверьте историю команд.');
        // Only the next station snapshot can release the PC or update the final result.
      } finally {
        fleet.refresh();
      }
    });
  }

  /** Готовит данные для схемы зала, помечая устаревшие статусы как неизвестные. */
  function describeSeat(p: Pc): SeatInfo {
    const job = currentJob(p),
      failure = recentById.get(p.id),
      state = connection(p);
    const group = !groups.error && groups.data?.groups.find((g) => g.club === p.club && g.agentIds.includes(p.id));
    return {
      id: p.id,
      name: p.name,
      server: p.serverHost,
      connection: fresh ? state : 'unknown',
      selected: ids.includes(p.id),
      selectable: fresh && selectable(p) && ids.length < limits.stationBatch,
      score: fresh ? validScore(p) : null,
      missing: missingLabel(links(p, fresh)),
      status: !fresh ? 'Нет данных' : state === 'full' ? 'На связи' : connectionLabels[state],
      group: group ? group.name : '',
      groupId: group ? group.id : null,
      job: fresh && job ? jobStatus(job) + ' · ' + jobTitle(job) : '',
      failed: failure ? 'Недавняя ошибка · ' + jobTitle(failure) : '',
      version: p.snapshot?.agentVersion || '—',
      lastSeen: date(p.lastSeen),
    };
  }
  const scope = (inList: boolean) => (
    <TargetScope
      page={inList && overview ? pageRows : undefined}
      stations={rows}
      groups={groups.error ? [] : groups.data?.groups || []}
      visible={inList ? visible : [...rows].sort((a, b) => orderNames.compare(a.name, b.name))}
      allowed={
        inList
          ? selectable
          : view === 'policies'
            ? (p) => browserReady(p, 'all') && !commandState(p)
            : notice
              ? (p) => p.online && !linuxIssue(p, notice)
              : (p) => !commandState(p) && !channelIssue(p, true)
      }
      disabled={!fresh || m.busy}
      change={setSelected}
      manage={() => openView('groups')}
    />
  );
  const commandRecipients = (
    <RecipientPicker
      warnOutsideFilter
      scope={notice || !processClose ? scope(false) : undefined}
      expanded={recipientPickerOpen}
      onExpandedChange={setRecipientPickerOpen}
      summaryDetail={ids.length ? ids.length + ' выбрано' : '0 ПК'}
      max={!notice && processClose ? 1 : limits.stationBatch}
      stations={rows}
      selected={ids}
      onChange={setSelected}
      disabled={!fresh || m.busy}
      available={(p) => (notice ? p.online && !linuxIssue(p, notice) : !channelIssue(p, true))}
      busyState={notice ? undefined : commandState}
      blockedReason={(p) =>
        notice ? linuxIssue(p, notice) || 'Агент не в сети' : 'Команда · ' + channelIssue(p)
      }
    />
  );
  const batchResults =
    result.length > 0 ? (
      <div className="settings-card batch-results">
        <h3>Результат отправки</h3>
        {receipt && <small>{names.get(receipt.command)} · Ответ получен {date(receipt.receivedAt)}</small>}
        {resultRows.some(row => row.state === 'sent' || row.state === 'uncertain')
          ? <small>Передано: {resultRows.filter(row => row.state === 'sent').length} из {resultRows.length} · VPN не подтверждён</small>
          : <BatchProgress states={resultRows.map((row) => row.state)} />}
        <div className="batch-outcomes">
          {resultRows.map(({ r, station, job, state, first }) => (
            <article key={r.id} className="batch-result" data-state={state}
              data-station-id={r.id} data-job-id={r.jobId || undefined} data-command={receipt?.command}>
              <p
                role="status"
                className={
                  state === 'completed'
                    ? 'online'
                    : ['queued', 'delivered', 'cancelled', 'skipped', 'sent'].includes(state)
                      ? ''
                      : 'feedback error'
                }
              >
                {station?.name || r.id} ·{' '}
                {!fresh && r.status === 'queued'
                  ? 'Нет свежих данных о выполнении'
                  : job
                    ? jobStatus(job)
                    : jobStates[state] || state}
              </p>
              {r.detail && <small>{r.detail}</small>}
              {kind === vpnToggle && ['sent', 'uncertain'].includes(r.status) && (
                <small className="vpn-by-ip-result">
                  {langameVpnLabel(fresh ? station?.networkBadges : null)}
                  {fresh && vpnBefore[r.id] && station?.networkBadges?.publicIp
                    ? vpnBefore[r.id] === station.networkBadges.publicIp
                      ? ' · Внешний IP пока не изменился'
                      : ' · Внешний IP изменился'
                    : ''}
                </small>
              )}
              {r.status === 'queued' && (
                <>
                  {fresh && first?.mouseAfterGHub && (
                    <small>
                      {first.state === 'completed'
                        ? 'G HUB · ' +
                          (first.result || 'Проверка завершена') +
                          (job
                            ? ' · Подсветка мыши ' + first.mouseAfterGHub.color
                            : ' · Не удалось подтвердить задание подсветки')
                        : inProgress(first)
                          ? 'Проверка G HUB перед подсветкой мыши'
                          : 'Подсветка мыши не запускалась'}
                    </small>
                  )}
                  {fresh && state === 'queued' && !job && <small>Ожидаем запись задания в истории</small>}
                  {fresh && job && (
                    <>
                      {gameLaunch(job) ? (
                        <GameLaunchStatus job={job} />
                      ) : (
                        <>
                          {inProgress(job) && job.progress && job.progress !== job.result && (
                            <p className="job-result">{job.progress}</p>
                          )}
                          <Progress job={job} />
                        </>
                      )}
                      {job.result && <p className="job-result">{job.result}</p>}
                      {station && <CancelJobButton station={station} job={job} cancel={cancel} />}
                    </>
                  )}
                  {station && (
                    <button
                      type="button"
                      className="secondary"
                      disabled={m.busy}
                      onClick={() => openDetail(station.id)}
                    >
                      Открыть ПК · {station.name}
                    </button>
                  )}
                </>
              )}
            </article>
          ))}
        </div>
      </div>
    ) : null;
  if (view === 'club') return <TaskDirectory id="club" />;
  const panelLabel =
    !simple && !actionView
      ? view === 'detail'
        ? 'Карточка станции'
        : fleetTabs.find(([key]) => key === view)?.[1]
      : '';
  return (
    <div className="settings-stack fleet-workspace" data-view={view}>
      {!simple && settingView && (
        <a className="task-back" href="#club">
          ← Настройки клуба
        </a>
      )}
      {(simple || actionView) && (
        <div className="fleet-workspace-toolbar">
          {simple ? (
            <WorkspaceTabs
              id="fleet"
              label="Рабочее пространство парка"
              tabs={view === 'groups' ? [...simpleTabs, ['groups', 'Группы и зоны', Layers]] : simpleTabs}
              value={view}
              onChange={(v) => openView(v)}
            />
          ) : (
            <ActionTabs
              view={view}
              change={(key) => {
                if (key === 'studio') location.hash = key;
                else openView(key as FleetView);
              }}
            />
          )}
        </div>
      )}
      <Feedback
        error={fleet.error || m.error}
        notice={
          m.notice === preparationNotice && (view !== 'commands' || kind !== commandId.PreparationRecheck)
            ? undefined
            : m.notice
        }
      />
      {fresh && missing > 0 && (
        <div className="fleet-warning" role="status">
          Из списка станций удалено ПК · {missing}
          <button className="secondary" disabled={m.busy} onClick={() => setSelected(ids)}>
            Снять их выбор
          </button>
        </div>
      )}
      <WorkspaceTabPanel id="fleet" value={view} label={panelLabel || undefined}>
        {view === 'fleet' && (
          <section className="panel fleet-list" aria-label="Компьютеры">
            <FleetLookupTools {...props} />
            {overview && !simple && <FleetPulse counts={counts} fresh={fresh} total={rows.length} />}
            {overview && !simple && (
              <div className="fleet-summary" role="group" aria-label="Быстрые фильтры парка">
                {summaries.map((s) => {
                  const Icon = statIcons[s.key as keyof typeof statIcons];
                  return (
                    <button
                      type="button"
                      className="fleet-summary-card"
                      key={s.key}
                      data-filter={s.key}
                      data-empty={!fresh || s.value === 0}
                      aria-label={
                        s.key === 'disconnected' ? 'Отключены устройства · ' + s.value + ' ПК' : undefined
                      }
                      title={s.key === 'disconnected' ? 'Отключены устройства' : undefined}
                      aria-pressed={filter === s.key}
                      onClick={() => setFilter(filter === s.key ? 'all' : s.key)}
                    >
                      <Icon aria-hidden="true" size={16} />
                      <span>{s.label}</span>
                      <strong>{fresh ? s.value : '—'}</strong>
                    </button>
                  );
                })}
              </div>
            )}
            {overview && simple && (
              <SimpleStats
                total={rows.length}
                full={counts.full}
                partial={counts.agent + counts.service}
                offline={counts.offline}
                missing={disconnected.length}
                filter={filter}
                change={setFilter}
                fresh={fresh}
              />
            )}
            <div className="fleet-controls">
              <div className="fleet-tools">
                <h2>
                  {visible.length}
                  {visible.length !== rows.length ? ' из ' + rows.length : ''} ПК
                </h2>
                <button
                  type="button"
                  className="secondary toggle-filters"
                  aria-expanded={filtersOpen}
                  aria-controls={simple ? 'simple-filters' : 'fleet-filters'}
                  title={groupId ? 'Группа: ' + (groups.data?.groups.find(g=>g.id===groupId)?.name || 'Без группы') : 'Фильтры станций'}
                  popoverTarget={simple ? 'simple-filters' : 'fleet-filters'}
                >
                  <SlidersHorizontal size={15} aria-hidden />
                  Фильтры{hiddenFilters > 0 ? ' · ' + hiddenFilters : ''}
                </button>
              </div>
              <div className="fleet-selected">
                {scope(true)}
                {ids.length > 0 ? (
                  <>
                  <span role="status">Выбрано · {ids.length}</span>
                  <button
                    type="button"
                    className="secondary"
                    disabled={m.busy || !fresh}
                    onClick={() => openView('rollout')}
                  >
                    Назначить политику
                  </button>
                  <button type="button" disabled={m.busy || !fresh} onClick={() => openView('commands')}>
                    К командам · {ids.length}
                  </button>
                  </>
                ) : (
                  <small className="pick-help">Зажмите ПК или проведите по нескольким</small>
                )}
              </div>
              {overview && (
                <div className="toolbar fleet-views">
                  {metricSort && (
                    <button type="button" className="secondary" disabled={!fresh || m.busy || !metricOrderChanged}
                      aria-label="Обновить порядок"
                      title={metricOrderChanged ? 'Обновить порядок по текущим значениям' : 'Порядок соответствует текущим значениям. Статусы обновляются автоматически.'}
                      onClick={() => {captureMetricOrder(sort); setPage(0);}}><RefreshCw size={15} aria-hidden="true" /></button>
                  )}
                  {arrangement.status}
                  <ViewSwitch cards={cards} change={changeView} label="Вид парка" />
                </div>
              )}
            </div>
            <div
              className={simple ? 'simple-filter-panel' : 'fleet-filter-fields'}
              id={simple ? 'simple-filters' : 'fleet-filters'}
              ref={filtersPanel}
              popover="auto"
              onToggle={event=>setFiltersOpen(event.currentTarget.matches(':popover-open'))}
            >
              <div className="fleet-filter-heading"><strong>Фильтры станций</strong><button type="button" className="secondary" onClick={()=>filtersPanel.current?.hidePopover()}>Готово</button></div>
            {groupId && (
              <button
                className="secondary active-group"
                type="button"
                title="Снять фильтр группы"
                onClick={() => setGroupId('')}
              >
                {groups.data?.groups.find((g) => g.id === groupId)?.name || 'Без группы'} ×
              </button>
            )}
              <div className="toolbar fleet-filters">
                <StationSelect
                  stations={rows}
                  label="Компьютер"
                  empty="Все ПК"
                  value={search}
                  disabled={!fresh}
                  onChange={setSearch}
                />
                <SelectField
                  label="Группа"
                  value={groupId}
                  onChange={(v) => {
                    setGroupId(v);
                    setSelected([]);
                  }}
                  options={[
                    ...choices([
                      ['', 'Все группы'],
                      ['ungrouped', 'Без группы'],
                    ]),
                    ...(groups.data?.groups || []).map((g) => ({ value: g.id, label: g.name })),
                  ]}
                />
                <SelectField
                  label="Состояние"
                  value={filter}
                  onChange={setFilter}
                  options={choices([
                    ['all', 'Все ПК'],
                    ['disconnected', 'Отключены устройства'],
                    ['mismatch', 'Разные версии'],
                    ['selected', 'Выбранные ПК'],
                    ['full', 'Полностью в сети'],
                    ['partial', 'Частично в сети'],
                    ['online', 'Хотя бы один в сети'],
                    ['offline', 'Полностью офлайн'],
                    ['agent-offline', 'Только служба'],
                    ['agent-only', 'Только агент'],
                    ['service-offline', 'Служба не в сети'],
                    ['busy', 'Заняты заданиями'],
                  ])}
                />
                {overview && (
                  <SelectField
                    label="Сортировка"
                    value={sort}
                    onChange={(value) => {
                      setPage(0);
                      changeSort(value);
                    }}
                    options={choices([
                      ...(arrangement.custom ? [['custom', 'Свой порядок'] as const] : []),
                      ['name', 'По имени'],
                      ['connection', 'Проблемы связи'],
                      ['health', 'Здоровье · низкое первым'],
                    ])}
                  />
                )}
              </div>
              <div className="simple-filter-actions">
                <NetworkFilters
                  reports={fresh ? rows.map((p) => p.networkBadges) : []}
                  value={networkFilter}
                  change={setNetworkFilter}
                />
                <button type="button" className="secondary" onClick={clearFilters}>
                  Сбросить фильтры
                </button>
              </div>
            </div>
            {hiddenCount > 0 && (
              <div className="fleet-warning" role="status">
                Вне фильтра выбрано {hiddenCount}. Они останутся в списке получателей.
                <button
                  className="secondary"
                  disabled={m.busy}
                  onClick={() => setSelected(ids.filter((id) => visible.some((p) => p.id === id)))}
                >
                  Оставить по фильтру
                </button>
              </div>
            )}
            {overview && !simple && !cards && visible.length > 0 && (
              <div className="fleet-columns" aria-hidden="true">
                <div className="fleet-column-labels">
                  <span>Станция</span>
                  <span>Связь и сигналы</span>
                  <span>Компоненты</span>
                  <span>Здоровье</span>
                  <span>Активность / задание</span>
                </div>
                <span className="fleet-actions-label">Действия</span>
              </div>
            )}
            <FleetSelection selected={selected} change={setSelected} disabled={m.busy}>
              {fleet.loading && !fleet.data ? (
                <p role="status">Загрузка…</p>
              ) : !visible.length ? (
                <div>
                  Нет компьютеров по текущему фильтру.{' '}
                  {simple && (
                    <button className="secondary" type="button" onClick={clearFilters}>
                      Сбросить
                    </button>
                  )}
                </div>
              ) : !overview ? (
                <Surface
                  {...props}
                  simple={simple}
                  seats={visible.map(describeSeat)}
                  groupLayout={!groups.error && !!groups.data?.groups.length}
                  disabled={m.busy}
                  open={openDetail}
                  toggle={toggleStation}
                />
              ) : (
                <div ref={arrangement.grid} className={'fleet-card-grid' + (cards ? '' : ' compact-fleet')} data-windowed={visible.length > size}>
                  {pageRows.map((p) => (
                    <StationTile
                      place={arrangement.tile(p, visible)}
                      simple={simple}
                      key={p.id}
                      pc={p}
                      opened={p.id === detailId}
                      selected={ids.includes(p.id)}
                      disabled={m.busy}
                      fresh={fresh}
                      recent={recentById.get(p.id) ?? null}
                      observedAt={observedAt}
                      onOpen={() => openDetail(p.id)}
                      onSelect={() => toggleStation(p.id)}
                      cancel={cancel}
                    />
                  ))}
                </div>
              )}
            </FleetSelection>
            {overview && visible.length > 0 && (
              <Pagination
                total={visible.length}
                page={current}
                size={size}
                onPage={setPage}
                onSize={setSize}
                label="Страницы парка ПК"
              />
            )}
          </section>
        )}
        {view === 'devices' && pc && !linux && <DownloadReview {...props} id={pc.id} />}
        {view === 'devices' && (
          <section className="panel simple-devices">
            <div className="section-heading">
              <h2>Устройства станции</h2>
            </div>
            {pc && running && <CurrentJob station={pc} job={running} cancel={cancel} />}
            <StationSelect
              stations={rows}
              value={pc?.id || ''}
              onChange={(id) => openView('devices', id)}
              disabled={!fresh}
            />
            {pc && (
              <>
                {pc.serverHost && <ServerBadge />}
                <NetworkBadges data={fresh ? pc.networkBadges : null} details />
                {!linux && <PeripheralOverview report={links(pc, fresh)} />}
                <p>
                  {pc.online
                    ? linux
                      ? 'Агент Linux в сети'
                      : 'Agent в сети'
                    : 'Последняя известная конфигурация'}{' '}
                  · {date(pc.lastSeen)}
                </p>
                {pc.snapshot?.inventoryError && <p role="alert">{pc.snapshot.inventoryError}</p>}
                {inventory.length ? (
                  <DataTable columns={['Класс', 'Устройство', 'Состояние']}>
                    {inventory.map((d, i) => (
                      <tr key={i}>
                        <td>{d.class}</td>
                        <td>{d.name}</td>
                        <td>{d.status || '—'}</td>
                      </tr>
                    ))}
                  </DataTable>
                ) : (
                  <p>
                    {emptyInventory
                      ? 'Подключённых устройств в этой описи нет.'
                      : 'Agent ещё не передал список устройств.'}
                  </p>
                )}
                <button
                  className="secondary"
                  disabled={!fresh || !pc.online || active(pc) || m.busy}
                  onClick={() => {
                    setSelected([pc.id]);
                    chooseKind(commandId.Inventory);
                    openView('commands');
                  }}
                >
                  Запросить инвентаризацию
                </button>
              </>
            )}
          </section>
        )}
        {view === 'devices' && !linux && <DeviceCarePanel {...props} stationId={pc?.id} />}
        {view === 'groups' && (
          <GroupsPanel
            {...props}
            stations={rows}
            selected={ids}
            state={groups}
            canSelect={(id) => fresh && rows.some((p) => p.id === id && selectable(p))}
            onShow={(id) => {
              clearFilters();
              setGroupId(id);
              setSelected([]);
              openView('fleet');
            }}
            onSelect={(next, command) => {
              setSelected(next);
              if (command === 'commands') {
                chooseKind(commandId.Inventory);
                setNotice(null);
              }
              openView(command);
            }}
          />
        )}
        {view === 'commands' && (
          <div className="settings-stack">
            <section className="panel settings-form operations-panel">
              {!simple && (
                <div className="section-heading">
                  <h2>Команды для выбранных ПК</h2>
                </div>
              )}

              <StationNotices
                value={notice}
                change={(next) => {
                  m.setError('');
                  m.setNotice('');
                  if (next && preparedFor) chooseKind('');
                  setNotice(next);
                }}
                session={props.session}
                targets={targets}
                fresh={fresh}
                missing={missing}
                action={action}
                recipients={commandRecipients}
              />
              {!notice && (
                <>
                  <div className="operations-workbench">
                    <CommandPicker
                      key={catalog.length}
                      showAll={simple || linuxOnly}
                      linuxOnly={linuxOnly}
                      entries={catalog}
                      search={groupSearch}
                      value={kind}
                      onChange={chooseKind}
                      disabled={m.busy}
                    />
                    <div className="operations-inspector">
                      <div className="command-selection" data-command={availableCommand ? kind : undefined}>
                        {!simple && <small>Выбранное действие</small>}
                        <strong>{availableCommand ? names.get(kind) : 'Выберите действие в каталоге'}</strong>
                        {availableCommand && !simple && <p>{commandDescription(kind)}</p>}
                      </div>
                      {kind === vpnToggle && targets.length > 0 && (
                        <section aria-label="VPN LANGAME по внешнему IP" className="batch-preflight">
                          <small>Оценка по последнему IP, не подтверждение VPN от API.</small>
                          {targets.map(p => <p key={p.id}>{p.name} · {langameVpnLabel(fresh ? p.networkBadges : null)}</p>)}
                        </section>
                      )}
                      {usbReconnect ? (
                        <>
                          <SelectField
                            label="Тип устройства"
                            value={kind}
                            options={usbOptions}
                            onChange={chooseKind}
                            disabled={m.busy}
                          />
                          <p className="command-help">
                            {usbScope} {usbRisk}
                          </p>
                          <small>
                            Пропускаются накопители, сетевые адаптеры и устройства с разными функциями на
                            одном интерфейсе.
                          </small>
                        </>
                      ) : (
                        groupTitles[group] && (
                          <SelectField
                            label={
                              managedApp(kind)
                                ? 'Приложение'
                                : keyboardColors.has(kind) ||
                                    signalMode.has(kind) ||
                                    keyboardService.has(kind) ||
                                    kind.startsWith('fix-browser-')
                                  ? 'Действие'
                                  : kind.startsWith('network-stop-')
                                    ? 'Что отключить'
                                    : networkFix.has(kind)
                                      ? 'Подключение'
                                      : vendorUpdates.has(kind)
                                        ? 'Компонент'
                                        : 'Лаунчер'
                            }
                            value={kind === gtaPlus ? gtaModes[0].value : tlauncherMaintenance(kind) ? 'app-refresh-tlauncher' : kind}
                            onChange={chooseKind}
                            disabled={m.busy}
                            options={commands
                              .filter(
                                ([, key]) =>
                                  key !== gtaPlus &&
                                  key !== 'update-launcher-tlauncher' &&
                                  (!tlauncherMaintenance(key) || key === 'app-refresh-tlauncher') &&
                                  representative(key) === group &&
                                  clubLauncher === key.startsWith('update-launcher-'),
                              )
                              .map(([label, value]) => ({
                                label:
                                  value === commandId.RgbKeyboardPersist
                                    ? 'Сохранить цвет'
                                    : value === commandId.UpdateNvidiaDriver
                                      ? 'Драйвер NVIDIA'
                                      : label.replace(
                                          /^(Закрыть · |Запустить · |Открыть · |Сайт издателя · |Обновить у издателя · |Обновить пускатель · |Обслужить |Обновление )/,
                                          '',
                                        ),
                                value,
                              }))}
                          />
                        )
                      )}
                      {keyboardConsent.control}
                      {kind === commandId.RgbSignalBrightness && (
                        <label>
                          Яркость · {brightness}%
                          <input
                            type="range"
                            min={0}
                            max={100}
                            disabled={m.busy}
                            value={brightness}
                            onChange={(e) => setBrightness(Number(e.target.value))}
                          />
                        </label>
                      )}
                      {kind === openDevice &&
                        targets.map((p) => (
                          <SelectField
                            key={p.id}
                            label={'Устройство · ' + p.name}
                            disabled={m.busy}
                            value={devicesForColor[p.id] || ''}
                            options={[
                              { value: '', label: 'Выберите устройство' },
                              ...directDevices(p).map((d) => ({
                                label: d.name + ' · ' + d.target!.slice(0, 8),
                                value: d.target!,
                              })),
                            ]}
                            onChange={(value) => setDevicesForColor((old) => ({ ...old, [p.id]: value }))}
                          />
                        ))}
                      {zapretCheck && targets.length > 0 && (
                        <p className="command-help" role="status">
                          {zapretNotice}
                        </p>
                      )}
                      {simple && localLaunch(kind) && <small>{appHelp(kind)}</small>}
                      {tlauncherMaintenance(kind) && (
                        <SelectField
                          label="Действие с TLauncher"
                          value={kind}
                          disabled={m.busy}
                          options={tlauncherActions}
                          onChange={chooseKind}
                        />
                      )}
                      {group === 'app-refresh-steam' && !tlauncherMaintenance(kind) && (
                        <SelectField
                          label="Источник обновления"
                          value={launcherOrigin}
                          disabled={m.busy}
                          options={[
                            { label: 'Издатель · автоматически', value: 'vendor' },
                            { label: 'Профиль клуба · пилот', value: 'club' },
                          ]}
                          onChange={(value) =>
                            chooseKind(
                              (value === 'club' ? 'update-launcher-' : 'app-refresh-') + launcherSelection,
                            )
                          }
                        />
                      )}
                      {kind === commandId.UpdateGhub && (
                        <small>
                          Для установленного G HUB агент откроет окно, проверит обновления и нажмёт
                          «Загрузить» и «Установить сейчас», если они доступны.
                        </small>
                      )}
                      {kind === commandId.UpdateNvidiaDriver && (
                        <small>
                          GeForce Game Ready WHQL · первичная установка или обновление без автоматической
                          перезагрузки. {nvidiaBundleScope} Перед отправкой подтвердите лицензию и передачу
                          данных NVIDIA.
                        </small>
                      )}
                      {vendorUpdates.has(kind) && afterGame.control}
                      {nvidiaApp && (
                        <NvidiaAppTerms
                          name={appTarget && !m.busy ? plan.names : undefined}
                          checked={!!appTarget && termsFor === appTarget}
                          change={(checked) => setTermsFor(checked ? appTarget : null)}
                        />
                      )}
                      {gtaLaunch(kind) && (
                        <>
                          <SelectField
                            label="Режим запуска GTA 6"
                            value={kind}
                            options={gtaModes}
                            onChange={chooseKind}
                            disabled={m.busy}
                          />
                          <small>
                            При первом запуске F5 подготовит шейдеры на этом ПК. Подготовка может занять до 60
                            минут. При ошибке игра не запустится.
                          </small>
                        </>
                      )}
                      {needsWorker && targets.length === 1 && <WorkerStatus pc={targets[0]} />}
                      {privacy && (
                        <div className="browser-exceptions">
                          <p>Выберите режимы для нужных браузеров. Остальные настройки останутся прежними.</p>
                          {browsers.slice(1).map(([key, label]) => {
                            const modes = targets.map((p) => p.browserModes?.find((b) => b.key === key));
                            const observed = [
                              ...new Set(modes.map((b) => modeLabels[b?.state || 'unknown'])),
                            ];
                            const individual = modes.filter((b) => b?.override).length;
                            return (
                              <div key={key}>
                                <SelectField
                                  label={label}
                                  value={changes[key] || 'skip'}
                                  options={modeOptions}
                                  disabled={m.busy}
                                  onChange={(value) => setChanges((prev) => ({ ...prev, [key]: value }))}
                                />
                                {!!targets.length && (
                                  <small>
                                    Сейчас · {observed.length === 1 ? observed[0] : 'Разные режимы'}
                                    {individual > 0 ? ' · исключения на ' + individual + ' ПК' : ''}
                                  </small>
                                )}
                              </div>
                            );
                          })}
                          <p>
                            «Обычный» разрешает приватные окна. «Без инкогнито» запрещает их. После изменения
                            перезапустите браузер.
                          </p>
                        </div>
                      )}
                      {kind === commandId.RgbSetupGhub && (
                        <p className="command-help">{ghubSetupHelp}</p>
                      )}
                      {colorJob(kind) && (
                        <p className="command-help">
                          {targets.some((p) => linuxMode(p))
                            ? openRgbSetup
                            : kind === commandId.RgbMouse
                              ? mouseHelp
                              : kind === commandId.RgbKeyboardPersist
                                ? keyboardHelp
                                : kind === commandId.RgbKeyboard
                                  ? 'Временный цвет не заменит сохранённый профиль.'
                                  : kind === openDevice
                                    ? 'Выберите устройство Direct на каждом ПК.'
                                    : msiHelp}
                          {!simple && ' Результат смотрите в истории команд.'}
                        </p>
                      )}
                      {colorJob(kind) && (
                        <CommandColorPicker value={color} onChange={setColor} disabled={m.busy} />
                      )}
                      {kind.startsWith('restart-') && (
                        <div className="restart-options">
                          <SelectField
                            label="После перезагрузки"
                            value={kind}
                            onChange={chooseKind}
                            options={choices([
                              [commandId.RestartPc, 'Загрузить Windows'],
                              [commandId.RestartFirmware, 'Открыть настройки UEFI'],
                            ])}
                          />
                          <SelectField
                            label="Уведомление гостя"
                            value={restartMode}
                            onChange={setRestartMode}
                            options={restartModes}
                          />
                        </div>
                      )}
                      <div className="command-targets">
                        <span className="eyebrow">ЦЕЛЕВЫЕ СТАНЦИИ</span>
                        {preparedFor ? (
                          <button type="button" className="secondary" disabled={m.busy} onClick={() => chooseKind('')}>
                            К общему выбору
                          </button>
                        ) : commandRecipients}
                        <p>
                          {targets.length
                            ? targets.map((p) => p.name).join(' · ')
                            : 'Выберите получателей'}
                        </p>
                      </div>
                      {!availableCommand ? null : processClose && selected.length !== 1 ? (
                        <p className="command-help" role="status">
                          В разделе «Выбор ПК» отметьте один компьютер.
                        </p>
                      ) : processClose && fresh && allReady && targets.length === 1 ? (
                        <ProcessesPanel
                          key={targets[0].id}
                          {...props}
                          pcId={targets[0].id}
                          pcName={targets[0].name}
                          online={targets[0].online}
                        />
                      ) : (
                        <section className="batch-preflight" aria-label="Предварительная проверка команды">
                          {!simple && <strong>Предварительная проверка</strong>}
                          <p className="command-channel" data-ready={fresh && allReady}>
                            {afterGame.checked
                              ? 'Можно поставить в очередь на 30 минут'
                              : simple && fresh && allReady
                                ? 'Все выбранные ПК готовы'
                                : (desktopApp
                                    ? 'Агент и служба'
                                    : serviceCommand
                                      ? 'Служба Windows'
                                      : linuxOnly
                                        ? 'Агент Linux'
                                        : 'Агент') +
                                  ' · ' +
                                  (fresh
                                    ? 'канал доступен на ' +
                                      availableTargets.length +
                                      ' из ' +
                                      targets.length +
                                      ' ПК'
                                    : 'нет свежего состояния')}
                          </p>
                          {targets.length > 0 && !(simple && allReady && fresh) && (
                            <DataTable listOnly columns={['ПК', 'Канал и разрешение', 'Задание']}>
                              {targets.map((p) => {
                                const job = commandState(p),
                                  current = currentJob(p);
                                return (
                                  <tr key={p.id}>
                                    <td>{p.name}</td>
                                    <td>{!fresh ? 'Неизвестно' : channelIssue(p) || 'Доступен по каналу'}</td>
                                    <td data-job={job}>
                                      {!fresh ? (
                                        '—'
                                      ) : current ? (
                                        <CurrentJob station={p} job={current} cancel={cancel} compact />
                                      ) : job ? (
                                        jobStates[job]
                                      ) : (
                                        'Нет активных заданий'
                                      )}
                                    </td>
                                  </tr>
                                );
                              })}
                            </DataTable>
                          )}
                          {fresh && busyTargets.length > 0 && (
                            <p className="command-wait" role="status">
                              {idleTargets.length
                                ? 'Занятые ПК будут пропущены.'
                                : 'Следующая команда станет доступна после завершения или отмены задания.'}
                            </p>
                          )}
                          {fresh && blockedTargets.length > 0 && (
                            <div className="fleet-warning" role="status">
                              Команда недоступна на {blockedTargets.length} ПК
                              {(idleTargets.length > 0 || busyTargets.length > 0) && (
                                <button
                                  type="button"
                                  className="secondary"
                                  disabled={m.busy}
                                  onClick={() =>
                                    setSelected(
                                      selected.filter((id) => !blockedTargets.some((p) => p.id === id)),
                                    )
                                  }
                                >
                                  Убрать недоступные
                                </button>
                              )}
                            </div>
                          )}
                        </section>
                      )}
                      {availableCommand && !processClose && (
                        <div className="toolbar dispatch-action">
                          <button
                            disabled={
                              m.busy ||
                              !fresh ||
                              !idleTargets.length ||
                              (privacy && !browserChanges.length) ||
                              (installKeyboard && !keyboardConsent.accepted) ||
                              selected.length > limits.stationBatch
                            }
                            onClick={() => void batch()}
                          >
                            Выполнить · {idleTargets.length || ids.length} ПК
                          </button>
                        </div>
                      )}
                    </div>
                  </div>

                  {!processClose && result.length > 0 && batchResults}
                </>
              )}
            </section>
          </div>
        )}
        {view === 'rollout' && (
          <PolicyPanel
            {...props}
            stations={rows}
            initial={ids}
            fresh={fresh}
            groups={groups.data?.groups || []}
            groupError={groups.error}
            refresh={fleet.refresh}
          />
        )}
        {view === 'policies' && (
          <div className="browser-settings">
            <BrowserNavigation policy={policy} openPolicy={(sub) => openView('policies', detailId, sub)} />
            <BrowserSection name="mode" policy={policy} summary="">
              <div className="mode-workspace">
                <div className="mode-targets">
                  <h3>Выбор ПК</h3>
                  <RecipientPicker
                    scope={scope(false)}
                    stations={rows}
                    selected={ids}
                    onChange={setSelected}
                    disabled={!fresh || m.busy}
                    available={(p) => browserReady(p, 'all')}
                    blockedReason={(p) => linuxIssue(p, commandId.BrowserOverrides)}
                    busyState={commandState}
                  />
                </div>
                <div className="browser-modes">
                  <h3>Режим инкогнито</h3>
                  <small>
                    {ids.length ? 'Выбрано ПК · ' + ids.length : 'Выберите ПК, чтобы изменить режим запуска.'}
                  </small>
                  <div className="browser-mode-grid">
                    {browsers.map(([key, label]) => {
                      const candidates = targets.filter((p) => !commandState(p) && browserReady(p, key));
                      const selectedModes = candidates.flatMap((p) =>
                        (p.browserModes || []).filter((b) => key === 'all' || b.key === key),
                      );
                      const states = selectedModes.map((b) => b.clubState || b.state);
                      const ready = fresh && candidates.length > 0;
                      const forced = states.length > 0 && states.every((s) => s === 'forced');
                      const state = !targets.length
                        ? 'Не выбраны ПК'
                        : !ready && targets.some((p) => commandState(p))
                          ? 'Есть задания'
                          : !ready
                            ? 'Проверьте выбор ПК'
                            : forced
                              ? 'Инкогнито'
                              : states.every((s) => s === 'normal')
                                ? 'Обычный режим'
                                : states.every((s) => s === 'disabled')
                                  ? 'Запрещено политикой'
                                  : 'Разные режимы';
                      return (
                        <div key={key} className="browser-mode">
                          <div>
                            <strong>{label}</strong>
                            {targets.length > 0 && (
                              <small>
                                {state}
                                {selectedModes.some((b) => b.override) ? ' · Есть исключения' : ''}
                              </small>
                            )}
                          </div>
                          <FeatureSwitch
                            label={(forced ? 'Выключить' : 'Включить') + ' · ' + label}
                            checked={forced}
                            disabled={!ready || m.busy}
                            onChange={(v) => void browserMode(key, v)}
                          />
                        </div>
                      );
                    })}
                  </div>
                  <small>
                    Выключено — обычный режим. Изменения вступят в силу после перезапуска браузера. Личные
                    исключения сохранятся.
                  </small>
                </div>
              </div>
              {batchResults}
            </BrowserSection>
            <WebsitePanel {...props} policy={policy} stations={rows} fleetError={fleet.error} />
            <BrowserSection name="downloads" policy={policy} summary="Оповещения для всех ПК клуба">
              <DownloadRulesPanel {...props} />
            </BrowserSection>
          </div>
        )}
        {view === 'pin' && (
          <section className="panel operations-policies">
            <div className="policy-access">
              <div>
                <strong>Единый PIN клуба</strong>
                <small>
                  Для ручных команд на ПК. Веб-панель, Telegram и автоматические задания работают без PIN.
                </small>
              </div>
              <button
                type="button"
                className="secondary"
                disabled={m.busy}
                aria-expanded={pinOpen}
                onClick={() => setPinOpen((x) => !x)}
              >
                {pinOpen ? 'Свернуть настройки PIN' : 'Настроить PIN'}
              </button>
            </div>{' '}
            {pinOpen && (
              <form
                className="settings-card settings-form"
                onSubmit={async (e) => {
                  e.preventDefault();
                  const value = pin.current?.value || '';
                  if (
                    !/^\d{6,10}$/.test(value) ||
                    !(await askConfirm(
                      'Установить единый PIN для всех текущих и будущих ПК? Все прежние локальные сеансы будут отозваны.',
                    ))
                  )
                    return;
                  if (pin.current) pin.current.value = '';
                  void m.run(async () => {
                    await writeAdmin('/club-admin-pin', props.session, { pin: value, confirm: true });
                    setPinOpen(false);
                    fleet.refresh();
                    m.setNotice('Единый PIN клуба обновлён. Старые сеансы отозваны.');
                  });
                }}
              >
                <h3>Единый PIN администратора</h3>
                <p>
                  Для всех игровых ПК клуба, включая новые подключения. Выбор станций не влияет на действие
                  настройки.
                </p>
                <label>
                  PIN (6–10 цифр)
                  <input
                    ref={pin}
                    type="password"
                    inputMode="numeric"
                    pattern="[0-9]{6,10}"
                    autoComplete="new-password"
                    required
                  />
                </label>
                <button disabled={m.busy}>Сохранить PIN</button>
              </form>
            )}
          </section>
        )}
        {view === 'desktop' && (
          <DesktopPanel
            {...props}
            stations={rows}
            selected={ids}
            fresh={fresh && !missing}
            disabled={m.busy}
            allowSourceSelection
          />
        )}
        {view === 'detail' && !pc && (
          <section className="panel">
            <h3>{fleet.loading ? 'Загрузка компьютера…' : 'Компьютер недоступен'}</h3>
            <p>Проверьте регистрацию или выберите другую станцию.</p>
            <button className="secondary" onClick={() => openDetail('')}>
              К станциям
            </button>
          </section>
        )}
        {view === 'detail' && pc && (
          <section className="station-workspace">
            <div className="station-heading" data-connection={fresh ? connection(pc) : 'unknown'}>
              <div className="station-identity">
                <StationModel />
                <div>
                  <div className="station-title-line">
                    <h2>{pc.name}</h2>
                    {pc.serverHost && <ServerBadge />}
                  </div>
                  <NetworkBadges data={fresh ? pc.networkBadges : null} details />
                  <MissingDevices report={links(pc, fresh)} />
                  {modeSummary(pc) && <div className="policy-badge">Исключения · {modeSummary(pc)}</div>}
                  <span>
                    {[
                      pc.club,
                      pc.snapshot?.machine === pc.name ? null : pc.snapshot?.machine,
                      pc.snapshot?.os,
                    ]
                      .filter(Boolean)
                      .join(' · ')}
                  </span>
                </div>
              </div>
              <div className="station-states">
                <span
                  className={fresh && pc.online ? 'online' : 'muted'}
                  title={'Последняя связь ' + date(pc.lastSeen)}
                >
                  ● Agent {pc.snapshot?.agentVersion}{!fresh && ' · последнее'}
                </span>
                {linux ? (
                  <span>{linux === 'headless' ? 'Терминал' : 'Графический режим'}</span>
                ) : (
                  <span
                    className={fresh && pc.serviceOnline ? 'online' : 'muted'}
                    title={'Последняя связь ' + date(pc.serviceLastSeen)}
                  >
                    ● Service {pc.serviceVersion}{!fresh && ' · последнее'}
                  </span>
                )}
                {observedUpdater(pc, fresh) && (
                  <span title={'Последняя связь со службой ' + date(pc.serviceLastSeen)}>
                    Updater {observedUpdater(pc, fresh)}
                  </span>
                )}
              </div>
              <div className="toolbar">
                <button
                  disabled={m.busy || !fresh || !selectable(pc)}
                  onClick={() => {
                    setSelected([pc.id]);
                    setNotice(null);
                    if (linux) chooseKind(commandId.Inventory);
                    openView('commands');
                  }}
                >
                  Выполнить команду на этом ПК
                </button>
                <button
                  className="secondary"
                  disabled={m.busy || !fresh || (!!linux && !linuxLighting(pc))}
                  onClick={() => {
                    setSelected([pc.id]);
                    openView('rollout');
                  }}
                >
                  Назначить политику
                </button>
                {linux !== 'headless' && (
                  <button
                    className="secondary"
                    disabled={m.busy || !fresh || !pc.online}
                    onClick={() => {
                      setSelected([pc.id]);
                      setNotice('toast');
                      openView('commands');
                    }}
                  >
                    Отправить уведомление
                  </button>
                )}
                <button className="secondary" onClick={() => openDetail('')}>
                  Закрыть
                </button>
              </div>
            </div>
            {running && detailTab !== 'jobs' && !(detailTab === 'software' && gameLaunch(running)) && (
              <CurrentJob station={pc} job={running} cancel={cancel} />
            )}
            {!linux && <DownloadReview {...props} id={pc.id} />}
            <WorkspaceTabs<DetailTab>
              id="station-details"
              label="Разделы компьютера"
              tabs={linux ? linuxTabs : stationTabs}
              value={primary}
              onChange={changeDetail}
            />
            <WorkspaceTabPanel id="station-details" value={primary}>
              {(system || devices) && (
                <WorkspaceTabs<DetailTab>
                  id="station-section"
                  label={system ? 'Система' : 'Устройства'}
                  tabs={system ? systemTabs : deviceTabs}
                  value={detailTab}
                  onChange={changeDetail}
                />
              )}
              <WorkspaceTabPanel
                id="station-section"
                value={detailTab}
                label={!system && !devices ? 'Данные компьютера' : undefined}
              >
                {detailTab === 'overview' && (
                  <>
                    {!linux && (
                      <div className="toolbar" role="group" aria-label="Быстрая диагностика">
                        {diagnosticShortcuts.map(([label, next]) => (
                          <button type="button" className="secondary" key={next}
                            title={names.get(next)} disabled={m.busy || !fresh}
                            onClick={() => prepareDiagnostic(next)}>
                            {label}
                          </button>
                        ))}
                      </div>
                    )}
                    <StationConsole
                      key={'ssh-' + pc.id}
                      {...props}
                      stationId={pc.id}
                      machine={pc.snapshot?.machine}
                      unavailable={!fresh ? 'Нет свежих данных' : !pc.serviceOnline ? 'Служба не в сети' : ''}
                    />
                    <StationOverview key={pc.id} {...props} pc={pc} fresh={fresh} />
                  </>
                )}
                {detailTab === 'power' && (
                  <>
                    <PowerPanel
                      key={'power-' + pc.id}
                      {...props}
                      pc={pc}
                      fresh={fresh}
                      refresh={fleet.refresh}
                    />
                    <ClubCompatibilityPanel key={'compat-' + pc.id} {...props} pcId={pc.id} />
                  </>
                )}
                {detailTab === 'guest' && !linux && <StationGuestMode key={pc.id} {...props} pc={pc} />}
                {detailTab === 'features' && <StationFeatures key={pc.id} {...props} pc={pc} />}
                {detailTab === 'software' && (
                  <StationSoftware
                    key={pc.id}
                    {...props}
                    pc={pc}
                    fleetFresh={fresh}
                    gameStatus={
                      running &&
                      gameLaunch(running) && <CurrentJob station={pc} job={running} cancel={cancel} />
                    }
                  />
                )}
                {detailTab === 'network' && <TrafficPanel key={pc.id} {...props} stationId={pc.id} />}
                {detailTab === 'equipment' && <HardwarePanel key={pc.id} {...props} stationId={pc.id} />}
                {detailTab === 'desktop' && (
                  <DesktopPanel
                    {...props}
                    stations={rows}
                    selected={[pc.id]}
                    fresh={fresh}
                    disabled={m.busy}
                  />
                )}
                {detailTab === 'rgb' && (
                  <StationLighting
                    fresh={fresh}
                    key={pc.id}
                    {...props}
                    pc={pc}
                    blocked={m.busy || !fresh || active(pc)}
                    refresh={fleet.refresh}
                  />
                )}
                {detailTab === 'tools' && (
                  <article className="settings-card inventory-card">
                    {!linux && <PeripheralOverview report={links(pc, fresh)} />}
                    <h3>Устройства · {inventory.length}</h3>
                    {linux && (
                      <p>
                        {linux === 'headless'
                          ? 'Агент Linux работает без окна. Инвентаризацию можно обновить удалённо.'
                          : 'Доступны инвентаризация, открытие окна агента и обычные уведомления.'}
                        {linuxLighting(pc) && ' Для смены цвета откройте «Подсветка».'}
                      </p>
                    )}
                    {pc.snapshot?.inventoryError && <p role="alert">{pc.snapshot.inventoryError}</p>}
                    {inventory.length ? (
                      <DataTable listOnly columns={['Устройство', 'Класс', 'Состояние']}>
                        {inventory.map((d, i) => (
                          <tr key={i}>
                            <td>{d.name}</td>
                            <td>{d.class}</td>
                            <td>{d.status}</td>
                          </tr>
                        ))}
                      </DataTable>
                    ) : (
                      <p>
                        {emptyInventory
                          ? 'Подключённых устройств в этой описи нет.'
                          : 'Нет данных об устройствах.'}
                      </p>
                    )}
                  </article>
                )}
                {detailTab === 'startup' && (
                  <ProcessesPanel
                    startup
                    key={'startup-' + pc.id}
                    {...props}
                    pcId={pc.id}
                    pcName={pc.name}
                    online={fresh && pc.online}
                  />
                )}
                {detailTab === 'processes' && (
                  <ProcessesPanel
                    key={pc.id}
                    {...props}
                    pcId={pc.id}
                    pcName={pc.name}
                    online={fresh && pc.online}
                  />
                )}
                {detailTab === 'jobs' && (
                  <>
                    <h3>Задания ПК</h3>
                    {!pc.jobs.length && <p>История команд пока пуста.</p>}
                    {[...pc.jobs]
                      .reverse()
                      .slice(
                        Math.min(jobPage, Math.max(0, Math.ceil(pc.jobs.length / 12) - 1)) * 12,
                        (Math.min(jobPage, Math.max(0, Math.ceil(pc.jobs.length / 12) - 1)) + 1) * 12,
                      )
                      .map((j) => (
                        <article key={j.id} className="diagnostic-row" data-job-id={j.id} data-command={j.kind} data-station-id={pc.id}>
                          <strong>
                            {jobTitle(j)} · {jobStatus(j)}
                          </strong>
                          {fresh && gameLaunch(j) ? (
                            <GameLaunchStatus job={j} />
                          ) : (
                            <>
                              <p>
                                {date(j.updated || j.created)}
                                {j.progress && ' · ' + j.progress}
                              </p>
                              <Progress job={j} />
                            </>
                          )}
                          {fresh && <CancelJobButton station={pc} job={j} cancel={cancel} />}
                          {!linux && j.state === 'completed' && repeatableDiagnostics.has(j.kind) && (
                            <button type="button" className="secondary" disabled={m.busy || !fresh}
                              onClick={() => prepareDiagnostic(j.kind)}>
                              Подготовить повтор
                            </button>
                          )}
                          {j.cancelledBy && (
                            <p>
                              {j.state === 'cancelled' ? 'Отменил' : 'Запросил отмену'} · {j.cancelledBy}
                            </p>
                          )}
                          {j.restartConsent && (
                            <p>
                              {j.restartConsent === 'silent'
                                ? 'Без уведомления гостя'
                                : j.restartConsent === 'urgent'
                                  ? 'Срочная перезагрузка'
                                  : 'Запрос согласия'}{' '}
                              · {j.origin || '—'} · {j.actor || '—'}
                            </p>
                          )}
                          {j.restartReason && <p>Причина: {j.restartReason}</p>}
                          {j.result && <p className="job-result">{j.result}</p>}
                          {j.kind === commandId.DeviceTestLocal ? (
                            <PeripheralFindings findings={j.findings} note={j.operatorNote} />
                          ) : (
                            j.findings?.map((f, i) => (
                              <p key={i}>
                                {f.key} · {f.state}
                              </p>
                            ))
                          )}
                        </article>
                      ))}
                    <Pagination
                      total={pc.jobs.length}
                      page={jobPage}
                      size={12}
                      onPage={setJobPage}
                      label="Страницы истории команд"
                    />
                    <button
                      className="secondary"
                      disabled={m.busy}
                      onClick={async () => {
                        if (await askConfirm('Удалить ' + pc.name + ', историю и отозвать токены?'))
                          void m.run(async () => {
                            await deleteAdmin('/agents/' + encodeURIComponent(pc.id), props.session);
                            openDetail('');
                            setSelected((old) => old.filter((x) => x !== pc.id));
                            fleet.refresh();
                          });
                      }}
                    >
                      Удалить регистрацию ПК
                    </button>
                  </>
                )}
              </WorkspaceTabPanel>
            </WorkspaceTabPanel>
          </section>
        )}
      </WorkspaceTabPanel>
    </div>
  );
}
