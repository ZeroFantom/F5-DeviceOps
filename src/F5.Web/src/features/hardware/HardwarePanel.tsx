import { useResource, type PageProps, useFleet } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { timing } from '../../config/runtime';
import { LiveLoad } from '../analytics/LiveLoad';
import { SeatPreferencesPanel } from './SeatPreferencesPanel';
import { askConfirm } from '../../shared/ui/ActionDialog';
import {
  MaintenanceState,
  SshConsole,
  sshConflict,
  sshEvidenceIssue,
  sshRefresh,
  type SshEvidence,
} from '../network/SshConsole';
import {
  EventTime,
  EventType,
  EventProcess,
  JobAttribution,
  type RestartDetail,
} from '../diagnostics/RestartDetails';
import { DataTable } from '../../shared/ui/DataTable';
import {
  ArrowLeft,
  ChevronRight,
  Cpu,
  Gpu as GpuIcon,
  MemoryStick,
  HardDrive,
  CircuitBoard,
  Monitor,
  Mouse,
  GitCompareArrows,
  ScanLine,
  KeyRound,
  Network,
} from 'lucide-react';
import { Pagination } from '../../shared/ui/Pagination';
import { StationModel } from '../../shared/stations/StationModel';
import './monitor.css';
import './station-preparation.css';
import { ActionLink } from '../../shared/ui/PanelCard';
import { ChartDeck, Sections } from '../../shared/charts/Timeline';
import { DeviceCarePanel } from './DeviceCarePanel';
import { SelectField } from '../../shared/ui/WorkspaceUi';
import { stationFromHash } from '../stations/StationWorkspace';
import { useEffect, useState } from 'react';
import { writeAdmin, ApiError, messageOf } from '../../shared/api/api';
import { PeripheralAssetsPanel, type Asset } from './peripherals/PeripheralAssetsPanel';
import {
  PeripheralPresencePanel,
  type Presence,
  type Observation,
} from './peripherals/PeripheralPresencePanel';
import { KeyboardTasks, type KeyboardStation } from '../stations/lighting/KeyboardTasks';
import { PeripheralOverview, type PeripheralLinks } from './peripherals/PeripheralLinks';
import { linuxMode } from '../../shared/stations/LinuxStation';
import { AudioStatusPanel } from './AudioStatusPanel';
import { Diagnostics, Components, Storage, Peripherals } from './HardwareDetails';

import { Metrics, Trend, number, bytes, date } from '../../shared/stations/TelemetryUi';
interface Gpu {
  name: string;
  driver: string;
  temperature: number | null;
  load: number | null;
  usedMiB: number | null;
  totalMiB: number | null;
}
interface Disk {
  name: string;
  health: string;
  temperature: number | null;
  wear: number | null;
  powerOnHours?: number | null;
}
interface Parts {
  processors?: { model: string; cores: number | null; threads: number | null }[] | null;
  memory?:
    | {
        slot: string | null;
        manufacturer: string | null;
        partNumber: string | null;
        capacity: number | null;
        configuredSpeed: number | null;
      }[]
    | null;
  storage?: { model: string; bus: string | null; media: string | null; capacity: number | null }[] | null;
  network?: { model: string }[] | null;
}
interface Preparation {
  schema: number;
  stationId: string;
  at: string;
  sshPolicy: string;
  sshSetupIssue?: string | null;
  sshService: string;
  board: string | null;
  bios: string | null;
  firmwareProfile: string;
  wakeOnLan: string;
  windowsWakeAction?: string | null;
  windowsWakeAdapters?:
    | { name: string; description: string; magicPacket: string; wakePattern: string }[]
    | null;
}
export interface Sample {
  preparation?: Preparation | null;
  preparationRecheck?: Preparation | null;
  preparationSupported?: boolean | null;
  preparationAutomatic?: boolean | null;
  manageability?: {
    meiDetected: boolean | null;
    lmsState: 'unknown' | 'not-detected' | 'running' | 'stopped' | 'other';
  } | null;
  wiredAdapters?: { name: string; mac: string }[] | null;
  configuration?: {
    powerScheme: string | null;
    powerSchemeName: string | null;
    displayDrivers: { model: string; version: string }[] | null;
  } | null;
  uptimeSeconds?: number | null;
  parts?: Parts | null;
  detailedAt?: string | null;
  freshDetail?: boolean | null;
  cpu: string | null;
  cpuLoad: number | null;
  cpuTemperature: number | null;
  ramTotal: number | null;
  ramFree: number | null;
  board: string | null;
  bios: string | null;
  windows: string | null;
  gpus: Gpu[];
  disks: Disk[];
  volumes: { name: string; total: number; free: number }[];
  warnings: string[];
  software?: { name: string; version: string | null }[];
  processes?: { name: string; count: number }[];
  monitors?: { model: string; code: string }[];
  eventHealth?: {
    at: string;
    groups: {
      key: string;
      count24h: number | null;
      count7d: number | null;
      latest: string | null;
      capped: boolean;
    }[];
    restartEvents?: unknown[] | null;
    restartEventsCapped?: boolean | null;
  };
}
interface Point {
  at: string;
  cpuLoad: number | null;
  cpuTemperature: number | null;
  ramLoad: number | null;
  gpuLoad: number | null;
  gpuTemperature: number | null;
  healthScore: number | null;
  healthCoverage: number | null;
  healthRevision: number | null;
}
interface Model {
  class: string;
  name: string;
}
interface EquipmentUsage {
  firstAt: string;
  lastAt: string;
  observedSeconds: number;
  cpuMeasuredSeconds: number;
  cpuHighSeconds: number;
  gpuMeasuredSeconds: number;
  gpuHighSeconds: number;
  cpuPeakTemperature: number | null;
  gpuPeakTemperature: number | null;
  lastUptimeSeconds: number | null;
  observations: number;
}
interface MaintenanceDay {
  at: string;
  cpuTemperature: number | null;
  cpuSamples: number;
  gpuTemperature: number | null;
  gpuSamples: number;
}
interface MaintenanceReport {
  evaluatedAt: string;
  days: MaintenanceDay[];
  signals: { code: string; severity: string; evidence: string; action: string; at: string }[];
}
export interface Hardware {
  restartHistory?: RestartDetail[];
  maintenance?: MaintenanceReport | null;
  usage?: EquipmentUsage | null;
  latest: { at: string; sample: Sample } | null;
  history: Point[];
  health?: {
    score: number | null;
    coverage: number;
    state: string;
    factors: { key: string; label: string; score: number | null; coverage: number; detail: string }[];
  };
  inventory?: {
    at: string | null;
    online: boolean;
    error: string | null;
    devices: { class: string; name: string; status?: string }[];
    displays: { name: string; width: number; height: number; hertz: number | null; primary: boolean }[];
  };
  peripheralBaseline?: { state: string; expected: Model[]; missing: Model[]; added: Model[] };
  componentBaseline?: {
    state: string;
    categories: { key: string; state: string; expected: string[]; current: string[] }[];
  };
  equipmentHistory?: { at: string; scope: string; kind: string; details: string[] }[];
}
const msiManuals: Record<string, string> = {
  'msi-b450-tomahawk': 'https://download-2.msi.com/archive/mnu_exe/mb/E7C02v1.4.pdf#page=45',
  'msi-b450m-bazooka-v2': 'https://download.msi.com/manual/mb/B450MBAZOOKAV2.pdf#page=44',
  'msi-mpg-x570-gaming-pro-carbon-wifi': 'https://download.msi.com/archive/mnu_exe/mb/E7B93v1.4.pdf#page=54',
  'msi-mag-x570-tomahawk-wifi': 'https://download-2.msi.com/archive/mnu_exe/mb/E7C84v1.1.pdf#page=53',
  'msi-mag-b550-tomahawk': 'https://www.msi.com/Motherboard/MAG-B550-TOMAHAWK/support',
  'msi-mag-b650-tomahawk-wifi': 'https://download.msi.com/archive/mnu_exe/mb/AMDAM5BIOS.pdf#page=15',
  'msi-mag-b760-tomahawk-wifi': 'https://download.msi.com/archive/mnu_exe/mb/Intel700BIOS.pdf#page=23',
  'msi-mag-b760-tomahawk-wifi-ddr4': 'https://download.msi.com/archive/mnu_exe/mb/Intel700BIOS.pdf#page=23',
  'msi-mag-x670e-tomahawk-wifi': 'https://download.msi.com/archive/mnu_exe/mb/AMDAM5BIOS.pdf#page=15',
  'msi-mag-x870-tomahawk-wifi':
    'https://download.msi.com/archive/mnu_exe/mb/AMDAM5800BIOS_English.pdf#page=32',
  'msi-pro-z790-p-wifi': 'https://download-2.msi.com/archive/mnu_exe/mb/Intel700BIOS.pdf#page=25',
  'msi-z790-gaming-plus-wifi': 'https://download-2.msi.com/archive/mnu_exe/mb/Intel700BIOS.pdf#page=25',
  'msi-pro-z690-a-ddr4': 'https://download-2.msi.com/archive/mnu_exe/mb/Intel600BIOS.pdf#page=23',
  'msi-pro-z690-a-wifi-ddr4': 'https://download-2.msi.com/archive/mnu_exe/mb/Intel600BIOS.pdf#page=23',
  'msi-pro-z690-p-ddr4': 'https://download-2.msi.com/archive/mnu_exe/mb/Intel600BIOS.pdf#page=23',
  'msi-pro-z690-p-wifi': 'https://download-2.msi.com/archive/mnu_exe/mb/Intel600BIOS.pdf#page=23',
};
const clubIntelBoards: Record<string, string> = {
  'msi-pro-z790-p-wifi': 'https://www.msi.com/Motherboard/PRO-Z790-P-WIFI/support',
  'msi-z790-gaming-plus-wifi': 'https://www.msi.com/Motherboard/Z790-GAMING-PLUS-WIFI/support',
  'msi-pro-z690-a-ddr4': 'https://www.msi.com/Motherboard/PRO-Z690-A-DDR4/support',
  'msi-pro-z690-a-wifi-ddr4': 'https://www.msi.com/Motherboard/PRO-Z690-A-WIFI-DDR4/support',
  'msi-pro-z690-p-ddr4': 'https://www.msi.com/Motherboard/PRO-Z690-P-DDR4/support',
  'msi-pro-z690-p-wifi': 'https://www.msi.com/Motherboard/PRO-Z690-P-WIFI/support',
};
function BoardGuide({ report: r }: { report: Preparation }) {
  const dell = r.firmwareProfile === 'dell-optiplex-wol';
  if (dell || r.wakeOnLan === 'manual-required')
    return (
      <details>
        <summary>Подробнее · {dell ? 'Dell OptiPlex' : 'Lenovo ThinkCentre'}</summary>
        {r.wakeOnLan === 'manual-required' && (
          <p>
            В окно обслуживания проверьте{' '}
            {dell
              ? 'Power / Power Management → Wake on LAN → LAN Only, если доступно. Не включайте PXE Boot.'
              : 'Power → Automatic Power On → Wake on LAN → Enabled.'}
          </p>
        )}
        {dell && (
          <div className="prep-links">
            Источник данных — Dell Command | Monitor.
            <ActionLink
              href="https://www.dell.com/support/kbdoc/en-us/000175490/dell-command-powershell-provider-wakeon-lan-wlan"
              target="_blank"
              rel="noopener noreferrer"
            >
              Документация Dell
            </ActionLink>
          </div>
        )}
      </details>
    );
  const manual = Object.hasOwn(msiManuals, r.firmwareProfile) ? msiManuals[r.firmwareProfile] : null;
  if (r.wakeOnLan !== 'manual-review' || !manual) return null;
  const clubIntel = Object.hasOwn(clubIntelBoards, r.firmwareProfile)
    ? clubIntelBoards[r.firmwareProfile]
    : null;
  return (
    <details>
      <summary>Подробнее · настройка Wake-on-LAN на MSI</summary>
      <p>Проверяйте настройки в окно обслуживания. Пропускайте отсутствующие пункты.</p>
      <ol>
        {clubIntel && <li>Откройте BIOS клавишей Delete, затем Advanced Mode (F7).</li>}
        <li>В Advanced или Settings → Advanced откройте Power Management Setup → ErP Ready → Disabled.</li>
        <li>
          В Wake Up Event Setup выберите Wake Up Event By → BIOS, если требуется для доступа к параметрам.
        </li>
        <li>Для Ethernet проверьте Resume By PCI-E / PCI / Networking Device → Enabled.</li>
        {clubIntel && (
          <li>
            Для встроенного Intel LAN проверьте Resume By Intel Onboard LAN → Enabled. Оставьте Wi-Fi, USB и
            RTC без изменений.
          </li>
        )}
        <li>Сохраните только нужные изменения. Проверьте пробуждение на свободном ПК.</li>
      </ol>
      <div className="prep-links">
        <ActionLink href={manual} target="_blank" rel="noopener noreferrer">
          Руководство MSI
        </ActionLink>
        {clubIntel && (
          <ActionLink href={clubIntel} target="_blank" rel="noopener noreferrer">
            Поддержка модели
          </ActionLink>
        )}
        <ActionLink
          href="https://ru.msi.com/support/technical_details/MB_Wake_On_LAN"
          target="_blank"
          rel="noopener noreferrer"
        >
          Wake-on-LAN в Windows
        </ActionLink>
      </div>
    </details>
  );
}

const serviceLabels: Record<string, string> = {
  running: 'Работает',
  stopped: 'Остановлена',
  'not-detected': 'Не обнаружена',
  other: 'Другое состояние',
};
const policyLabels: Record<string, string> = { configured: 'Применена', 'not-requested': 'Не запрашивалась' };
const setupIssues: Record<string, string> = {
  account: 'Не подтверждён локальный администратор',
  conflict: 'Конфликт настроек SSH или порта 22',
  capability: 'Установка компонента Windows не подтверждена',
  unlisted: 'Компонент OpenSSH Server не найден в каталоге Windows',
  restart: 'Windows запросила перезагрузку',
  download: 'Ошибка загрузки OpenSSH',
  verification: 'Не удалось проверить пакет OpenSSH',
  rollback: 'Возвращена предыдущая версия OpenSSH',
  'rollback-failed': 'Проверьте службу после отката',
  msi: 'Сбой Windows Installer',
  service: 'Состояние службы не подтверждено',
  config: 'Сбой настройки OpenSSH или ключей',
  firewall: 'Правила брандмауэра не подтверждены',
  timeout: 'Истекло время установки',
  setup: 'Ошибка установки',
};
const wakeLabels: Record<string, string> = {
  enabled: 'Включён',
  'manual-required': 'Отключён',
  'manual-review': 'Проверить вручную',
};
const nicLabels: Record<string, string> = {
  enabled: 'Включён',
  disabled: 'Отключён',
  unsupported: 'Не поддерживается',
};
const actionLabels: Record<string, string> = {
  'already-enabled': 'Уже включён',
  'configured-pending': 'Включён без перезапуска, требуется проверка',
  skipped: 'Настройка пропущена',
  uncertain: 'Результат не подтверждён',
};
function magicSummary(r: Preparation) {
  const rows = r.windowsWakeAdapters;
  if (!rows) return 'Нет данных';
  if (!rows.length) return 'Ethernet не найден';
  const first = rows[0].magicPacket;
  if (rows.every((n) => n.magicPacket === first)) return nicLabels[first] || 'Нет данных';
  return 'Включён на ' + rows.filter((n) => n.magicPacket === 'enabled').length + ' из ' + rows.length;
}
interface LegacyTransition {
  state: 'waiting' | 'eligible' | 'preflight' | 'running' | 'failed' | 'review' | 'quarantined' | 'completed' | 'not-required' | 'disabled';
  target: string;
  failures: number;
  updatedAt: string | null;
  detail: string;
  automatic: boolean;
  canReset?: boolean;
}
const transitionPath = (id: string) => '/agents/' + encodeURIComponent(id) + '/legacy-transition';

export function useLegacyTransition(id: string | null, props: PageProps) {
  return useResource<LegacyTransition>(id ? transitionPath(id) : null, props, timing.poll.operations);
}

export function LegacyTransitionStatus({ id, ...props }: PageProps & { id: string; readOnly?: boolean }) {
  const status = useLegacyTransition(id, props);
  return <LegacyTransitionReport {...props} id={id} status={status} />;
}

export function LegacyTransitionReport({ id, readOnly, status, ...props }: PageProps & {
  id: string;
  readOnly?: boolean;
  status: ReturnType<typeof useLegacyTransition>;
}) {
  const path = transitionPath(id);
  const [resetting, setResetting] = useState(false);
  const [error, setError] = useState('');
  const transition = status.data;
  if (!transition) return <div className="prep-access-bar legacy-transition-status" role="status">
    <div><strong>Совместимый переход</strong><small>{status.loading?'Получаем состояние перехода…':'Состояние перехода недоступно.'}</small>
    {status.error&&<p role="alert">{status.error}</p>}</div>
  </div>;
  const labels: Record<LegacyTransition['state'],string> = {
    waiting:'Ожидание безопасного окна', eligible:'Ожидается предварительная проверка', preflight:'Проверка условий', running:'Переход выполняется',
    failed:'Неудачная попытка перехода', review:'Нужно проверить результат', quarantined:'Требуется ручной переход через ZIP',
    completed:'Переход подтверждён', 'not-required':'Отдельный совместимый переход не требуется', disabled:'Автоматический совместимый переход отключён'
  };
  async function reset() {
    if(resetting || !(await askConfirm('Разрешить повторное рассмотрение перехода после проверки станции? Обновление не запускается немедленно.'))) return;
    setResetting(true); setError('');
    try { await writeAdmin(path,props.session,{confirm:true}); status.refresh(); }
    catch(e){setError(messageOf(e));}
    finally{setResetting(false);}
  }
  return <div className="prep-access-bar legacy-transition-status" role="status">
    <div><strong>{labels[transition.state] || 'Неизвестное состояние перехода'}</strong><small>Целевая версия {transition.target} · подтверждённых неудач {transition.failures}/3</small>
    {status.error && <p role="alert">Не удалось обновить состояние: {status.error}. Показан последний отчёт.</p>}
    {transition.detail && <p>{transition.detail}</p>}
    {transition.updatedAt && <small>Запись в журнале · {date(transition.updatedAt)}</small>}
    {error && <p role="alert">{error}</p>}</div>
    {['review','quarantined'].includes(transition.state) && <div className="prep-links">
      <a href="#deployment">Ручной подписанный ZIP</a>
      {!readOnly && !status.error && transition.canReset === true && <button className="secondary" disabled={resetting} onClick={()=>void reset()}>После проверки разрешить повтор</button>}
    </div>}
  </div>;
}

function PreparationOverview({
  sample,
  id,
  canRecheck,
  onRecheck,
  notice,
  ...props
}: PageProps & {
  sample?: Sample;
  id: string;
  canRecheck: boolean;
  onRecheck: () => void;
  notice: string;
}) {
  const reports = [sample?.preparationRecheck, sample?.preparation]
    .filter((r): r is Preparation => r?.stationId === id)
    .sort((a, b) => Date.parse(b.at) - Date.parse(a.at));
  const latest = reports[0];
  const missing = latest?.sshService === 'not-detected';
  const stopped = latest?.sshService === 'stopped';
  const original = sample?.preparation?.stationId === id ? sample.preparation : null;
  const policyFailed = original?.sshPolicy === 'failed';
  const policyText = policyFailed
    ? setupIssues[original.sshSetupIssue || ''] || 'Ошибка применения · причина неизвестна'
    : policyLabels[original?.sshPolicy || ''] || 'Нет данных';
  return (
    <section className="panel preparation-overview">
      <header>
        <div>
          <h3>Подготовка станции</h3>
          {latest && <small>Последняя проверка · {date(latest.at)}</small>}
        </div>
        {sample?.preparationAutomatic && <small>Автоматическое обновление · каждые 5–7 мин при доступной службе</small>}
      </header>
      <LegacyTransitionStatus {...props} id={id} />
      <details>
        <summary>Дополнительно · ручная перепроверка</summary>
        <button className="secondary" disabled={!canRecheck} onClick={onRecheck}>
          <ScanLine size={17} aria-hidden="true" />
          Перепроверить конфигурацию
        </button>
      </details>
      {notice && <p role="status">{notice}</p>}
      {!canRecheck && !notice && (
        <small>Для проверки нужна служба F5 с поддержкой опроса и свежей телеметрией.</small>
      )}
      {!latest ? (
        <p>Нет отчёта подготовки. Можно запросить проверку без переустановки.</p>
      ) : (
        <>
          <dl className="prep-summary">
            <div>
              <dt>
                <Cpu size={16} />
                Материнская плата
              </dt>
              <dd>
                {latest.board?.replace(/^Micro-Star International Co\., Ltd\.\s*/i, 'MSI ') || 'Нет данных'}
              </dd>
            </div>
            <div>
              <dt>Версия BIOS</dt>
              <dd>{latest.bios || 'Нет данных'}</dd>
            </div>
            <div>
              <dt>
                <Network size={16} />
                Wake-on-LAN · BIOS
              </dt>
              <dd
                data-tone={
                  latest.wakeOnLan === 'enabled' ? 'ok' : latest.wakeOnLan === 'manual-required' ? 'warn' : ''
                }
              >
                {wakeLabels[latest.wakeOnLan] || 'Нет данных'}
              </dd>
            </div>
            <div>
              <dt>Magic Packet · Windows</dt>
              <dd
                data-tone={
                  latest.windowsWakeAdapters?.length &&
                  latest.windowsWakeAdapters.every((n) => n.magicPacket === 'enabled')
                    ? 'ok'
                    : latest.windowsWakeAdapters?.some((n) => n.magicPacket === 'disabled')
                      ? 'warn'
                      : ''
                }
              >
                {magicSummary(latest)}
              </dd>
            </div>
            <div>
              <dt>
                <KeyRound size={16} />
                Служба SSH · sshd
              </dt>
              <dd data-tone={missing || stopped ? 'warn' : latest.sshService === 'running' ? 'ok' : ''}>
                {serviceLabels[latest.sshService] || 'Нет данных'}
              </dd>
            </div>
            <div>
              <dt>Политика SSH при установке</dt>
              <dd data-tone={policyFailed ? 'warn' : ''}>{policyText}</dd>
            </div>
          </dl>
          {(missing || stopped || (policyFailed && latest === original)) && (
            <p className="prep-warning">
              {missing
                ? original?.sshSetupIssue === 'unlisted' || original?.sshSetupIssue === 'capability'
                  ? 'Проверьте доступ Windows к источнику компонентов. В разделе «Развёртывание» можно выбрать пакет Microsoft с GitHub. После этого повторите настройку OpenSSH на станции.'
                  : original?.sshSetupIssue === 'firewall'
                    ? 'Повторите настройку OpenSSH в обслуживании обновлённой станции. F5 больше не обращается к правилам брандмауэра.'
                    : original?.sshSetupIssue === 'conflict'
                      ? 'При установке F5 обнаружил следы OpenSSH. Проверьте папку C:\\ProgramData\\ssh, файлы sshd.exe и занятость порта 22. Не удаляйте ключи. Для повторной установки откройте «Обслуживание станции → Игровой ПК → Повторить настройку OpenSSH» в обновлённом Agent.'
                      : 'Проверьте установку OpenSSH Server в Windows. Состояние ключей проверяется отдельно.'
                : stopped
                  ? 'Проверьте запуск службы OpenSSH Server в Windows.'
                  : 'Проверьте применение политики OpenSSH при установке и результат входа.'}
            </p>
          )}
        </>
      )}
      <SshCandidatePanel key={id} {...props} stationId={id} />
      {latest && (
        <>
          <details>
            <summary>Подробнее · Ethernet и пробуждение</summary>
            {latest.windowsWakeAdapters?.length ? (
              <>
                {latest.windowsWakeAdapters.map((n) => (
                  <div key={n.name} className="prep-adapter">
                    <strong>
                      {n.name}
                      <small>{n.description}</small>
                    </strong>
                    <span>Magic Packet · {nicLabels[n.magicPacket] || 'Нет данных'}</span>
                    <span>Wake Pattern · {nicLabels[n.wakePattern] || 'Нет данных'}</span>
                  </div>
                ))}
                {latest.windowsWakeAdapters.some((n) => n.magicPacket === 'disabled') && (
                  <p>В окно обслуживания проверьте Wake on Magic Packet в свойствах драйвера Ethernet.</p>
                )}
              </>
            ) : (
              <p>
                {latest.windowsWakeAdapters
                  ? 'Проводные адаптеры 802.3 не найдены.'
                  : 'Драйвер не передал данные.'}
              </p>
            )}
            <p>
              Проверяются физические Ethernet-адаптеры. Для Magic Packet можно оставить Wake Pattern
              выключенным. Пробуждение из выключенного состояния проверяется отдельно.
            </p>
          </details>
          <BoardGuide report={latest} />
          <details>
            <summary>История проверок · {reports.length}</summary>
            {reports.map((r) => (
              <div key={r === sample?.preparation ? 'initial' : 'recheck'} className="prep-report">
                <strong>
                  {r === sample?.preparation ? 'При установке' : 'Перепроверка'} · {date(r.at)}
                </strong>
                <span>
                  {r.board || 'Плата не определена'} · BIOS {r.bios || '—'}
                </span>
                <span>
                  Служба SSH · {serviceLabels[r.sshService] || 'Нет данных'} · WoL в BIOS ·{' '}
                  {wakeLabels[r.wakeOnLan] || 'Нет данных'} · Magic Packet · {magicSummary(r)}
                </span>
                {r.windowsWakeAction && (
                  <small>
                    Настройка Magic Packet при установке · {actionLabels[r.windowsWakeAction] || 'Нет данных'}
                  </small>
                )}
                {r !== latest &&
                  r.windowsWakeAdapters?.map((n) => (
                    <small key={n.name}>
                      {n.name} · {n.description} · Magic Packet · {nicLabels[n.magicPacket] || 'Нет данных'} ·
                      Wake Pattern · {nicLabels[n.wakePattern] || 'Нет данных'}
                    </small>
                  ))}
                {r !== latest && r.firmwareProfile !== latest.firmwareProfile && <BoardGuide report={r} />}
              </div>
            ))}
            {!original && <small>Нет исходного отчёта установки.</small>}
            <small>Повторная проверка читает настройки без изменения BIOS и драйвера.</small>
          </details>
        </>
      )}
    </section>
  );
}
const maximum = (values: (number | null)[]) => {
  const n = values.filter((x): x is number => x != null && Number.isFinite(x));
  return n.length ? Math.max(...n) : null;
};
interface CatalogStation {
  id: string;
  name: string;
  quantity: number;
  fresh: boolean;
  at: string | null;
}
interface CatalogRow {
  category: string;
  model: string;
  manufacturer: string | null;
  capacityBytes: number | null;
  unit: string;
  freshCount: number;
  lastKnownCount: number;
  stations: number;
  distribution: CatalogStation[];
}
interface CatalogPage {
  at: string;
  stationCount: number;
  freshHardwareStations: number;
  freshPeripheralStations: number;
  totalModels: number;
  pageIndex: number;
  pageSize: number;
  rows: CatalogRow[];
}
const categoryLabels: Record<string, string> = {
  cpu: 'Процессоры',
  gpu: 'Видеокарты',
  ram: 'Оперативная память',
  board: 'Материнские платы',
  disk: 'Накопители',
  monitor: 'Мониторы',
  network: 'Сетевые адаптеры',
  peripheral: 'Периферия',
};
interface MaintenanceIssue {
  code: string;
  category: string;
  severity: string;
  evidence: string;
  action: string;
  observedAt: string | null;
}
interface MaintenanceRow {
  id: string;
  name: string;
  status: string;
  agentOnline: boolean;
  serviceOnline: boolean;
  measuredAt: string | null;
  score: number | null;
  coverage: number;
  errors: number;
  warnings: number;
  infos: number;
  issues: MaintenanceIssue[];
}
interface MaintenancePage {
  evaluatedAt: string;
  stations: number;
  urgent: number;
  attention: number;
  insufficient: number;
  noSignals: number;
  total: number;
  pageIndex: number;
  pageSize: number;
  rows: MaintenanceRow[];
}
const maintenanceLabels: Record<string, string> = {
  urgent: 'Срочная проверка',
  attention: 'Требует внимания',
  insufficient: 'Недостаточно данных',
  'no-signals': 'В норме',
};
interface ConfigField {
  key: string;
  label: string;
  state: string;
  current: string | null;
  reference: string | null;
  knownPeers: number;
  support: number;
  eligiblePeers: number;
}
interface ConfigRow {
  id: string;
  name: string;
  status: string;
  measuredAt: string | null;
  cohortPeers: number;
  fields: ConfigField[];
}
interface ConfigPage {
  evaluatedAt: string;
  stations: number;
  different: number;
  matches: number;
  insufficient: number;
  total: number;
  pageIndex: number;
  pageSize: number;
  rows: ConfigRow[];
}
const configLabels: Record<string, string> = {
  different: 'Есть отличия',
  match: 'Совпадение по всем параметрам',
  insufficient: 'Недостаточно данных',
};
const fieldLabels: Record<string, string> = {
  different: 'Отличается',
  match: 'Совпадает',
  unknown: 'Не определено',
  'no-consensus': 'Нет большинства',
};
function Configuration({ id, ...props }: PageProps & { id: string }) {
  const result = useResource<ConfigPage>(
    '/hardware/configuration?stationId=' + encodeURIComponent(id),
    props,
    timing.poll.background,
  );
  const row = result.data?.rows.find((r) => r.id === id);
  return (
    <section className="panel monitor-stack">
      <div className="section-heading">
        <h3>Сравнение с однотипными ПК</h3>
        {row && (
          <small>
            {configLabels[row.status]} · других ПК {row.cohortPeers}
          </small>
        )}
      </div>
      {result.error && <p role="alert">{result.error}</p>}
      {row ? (
        <>
          <DataTable listOnly columns={['Параметр', 'На этом ПК', 'У большинства', 'Результат']}>
            {row.fields.map((f) => (
              <tr key={f.key}>
                <td>{f.label}</td>
                <td>{f.current || '—'}</td>
                <td>
                  {f.reference || '—'}
                  {f.reference && (
                    <small>
                      {f.support} из {f.knownPeers} ПК
                    </small>
                  )}
                </td>
                <td>{fieldLabels[f.state] || '—'}</td>
              </tr>
            ))}
          </DataTable>
          <small>Для сравнения нужны данные минимум трёх других ПК с похожей комплектацией.</small>
        </>
      ) : (
        !result.error && <p>{result.loading ? 'Загрузка…' : 'Нет данных по станции.'}</p>
      )}
    </section>
  );
}
function SshCandidatePanel(props: PageProps & { stationId: string }) {
  const path = '/agents/' + encodeURIComponent(props.stationId) + '/ssh-candidate';
  const result = useResource<
      SshEvidence & {
        state: string;
        ip: string | null;
        machine: string | null;
        fingerprint: string | null;
        at: string | null;
        probeState: string | null;
        lastProbe: string | null;
        autoPending?: boolean;
        probeOrigin?: string | null;
        autoRefreshEnabled?: boolean;
        nextAutoProbeAt?: string | null;
        lastEvidenceAt?: string | null;
        recoveryAttempt?: string | null;
        recoveryOutcome?: string | null;
      }
    >(path, props, timing.poll.fleet),
    r = result.data;
  const [busy, setBusy] = useState(false),
    [error, setError] = useState('');
  const [diagnostic, setDiagnostic] = useState<{
    checkedAt: string;
    interactiveLogons?: string;
    service: string;
    agentFiles: string;
    serviceFiles: string;
    agentSha256?: string | null;
    serviceSha256?: string | null;
    updaterSha256?: string | null;
    agentReferenceVersion?: string | null;
    serviceReferenceVersion?: string | null;
    updaterReferenceVersion?: string | null;
    updaterObservedVersion?: string | null;
    agentIntegrity?: string;
    serviceIntegrity?: string;
    updaterIntegrity?: string;
    fingerprint: string;
    ip: string | null;
  } | null>(null);
  const fresh = (at: string | null | undefined) =>
    !!at &&
    Number.isFinite(Date.parse(at)) &&
    Date.now() - Date.parse(at) <= 600000 &&
    Date.parse(at) <= Date.now() + 120000;
  const refresh = r && sshRefresh(r, Date.now());
  const canCheck =
    r?.state === 'candidate' &&
    r.probeState !== 'unconfirmed' &&
    fresh(r.at) &&
    refresh !== 'station' &&
    (!r.lastProbe || Date.now() - Date.parse(r.lastProbe) >= 30000);
  const canRecover =
    r?.state === 'conflict' &&
    !r.conflict?.blocked &&
    !r.evidenceIssue &&
    !!r.conflictObservation &&
    fresh(r.conflictObservation.at) &&
    (!r.lastEvidenceAt || Date.parse(r.lastEvidenceAt) <= Date.parse(r.conflictObservation.at));
  const canDiagnose =
    r?.state === 'candidate' &&
    r.probeState === 'verified' &&
    !refresh &&
    !!r.fingerprint &&
    fresh(r.at) &&
    fresh(r.lastProbe);
  async function diagnose() {
    if (
      busy ||
      !canDiagnose ||
      !r?.fingerprint ||
      !(await askConfirm(
        'Выполнить SSH-диагностику выбранной станции? Только чтение, без восстановления и изменений.',
      ))
    )
      return;
    setBusy(true);
    setError('');
    setDiagnostic(null);
    try {
      const response = await writeAdmin(path + '/diagnose', props.session, {
        confirm: true,
        fingerprint: r.fingerprint,
      });
      setDiagnostic({
        ...(response as {
          checkedAt: string;
          interactiveLogons?: string;
          service: string;
          agentFiles: string;
          serviceFiles: string;
          agentSha256?: string | null;
          serviceSha256?: string | null;
          updaterSha256?: string | null;
        }),
        fingerprint: r.fingerprint,
        ip: r.ip,
      });
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) props.onExpire();
      else setError(messageOf(e));
    } finally {
      setBusy(false);
      result.refresh();
    }
  }
  async function check() {
    if (
      busy ||
      !canCheck ||
      !(await askConfirm(
        'Проверить SSH-вход на выбранный ПК? Только чтение имени, GUID и прав, без установки или изменения SSH.',
      ))
    )
      return;
    setBusy(true);
    setError('');
    try {
      await writeAdmin(path + '/check', props.session, { confirm: true });
      result.refresh();
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) props.onExpire();
      else setError(messageOf(e));
    } finally {
      setBusy(false);
    }
  }
  async function recover() {
    const observed = r?.conflictObservation;
    if (busy || !canRecover || !observed || !r?.fingerprint) return;
    const question =
      r.conflict?.reason === 'ip'
        ? 'Проверить адрес ' + observed.ip + ' для ' + observed.machine + ' с сохранённым ключом?'
        : 'Отпечаток ' + observed.fingerprint + ' сверен на ' + observed.machine + ' (' + observed.ip + ')?';
    if (
      !(await askConfirm(
        question + ' Привязка изменится только после проверки имени, GUID и прав администратора.',
      ))
    )
      return;
    setBusy(true);
    setError('');
    try {
      await writeAdmin(path + '/recover', props.session, {
        confirm: true,
        previousFingerprint: r.fingerprint,
        newFingerprint: observed.fingerprint,
        observedAt: observed.at,
      });
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) props.onExpire();
      else setError(messageOf(e));
    } finally {
      result.refresh();
      setBusy(false);
    }
  }
  const status = (v: string | null) =>
    (
      ({
        checking: 'Проверяется',
        verified: 'Вход, GUID и права администратора подтверждены',
        'read-only': 'Вход без прав администратора',
        'windows-server': 'Это Windows Server, не игровая станция',
        'trust-review': 'Требуется проверка существующего доверия',
        unsupported: 'SSH-клиент или ключ недоступен',
        denied: 'Вход или идентичность не подтверждены',
        invalidated: 'Результат отклонён: изменились условия проверки',
        unconfirmed: 'Свежий отчёт не подтверждает SSH; требуется перепроверка станции',
      }) as Record<string, string>
    )[v || ''] || 'Не проверено';
  const delayed = r?.probeState === 'checking' && r.lastProbe && Date.now() - Date.parse(r.lastProbe) > 60000;
  return (
    <div className="prep-access">
      {!result.error && r?.maintenance && (
        <MaintenanceState evidence={r} />
      )}
      <div className="prep-access-bar">
        <div>
          <strong>Вход по SSH</strong>
          {result.error ? (
            <p role="alert">{result.error}</p>
          ) : !r ? (
            <small>Получаем данные…</small>
          ) : r.state === 'not-observed' ? (
            <small>Нет подтверждённой привязки ключа станции.</small>
          ) : (
            <small>
              {r.state === 'conflict'
                ? sshConflict(r)
                : r.probeState === 'unconfirmed'
                  ? sshEvidenceIssue(r)
                  : delayed
                    ? 'Ответ не получен. Автоповтор отключён.'
                    : refresh === 'station'
                      ? 'Ожидается свежий отчёт станции'
                      : refresh === 'login'
                        ? r.autoRefreshEnabled ? 'Ожидается проверка входа; при необходимости доступна ручная' : 'Нужно повторить проверку входа'
                        : status(r.probeState)}
              {r.state !== 'conflict' && r.lastProbe ? ' · ' + date(r.lastProbe) : ''}
            </small>
          )}
        </div>
        {r && !result.error && r.state !== 'not-observed' && (
          <details>
            <summary>Дополнительно · ручная проверка SSH</summary>
            <div className="prep-links">
            <button className="secondary" disabled={busy || !canCheck} onClick={() => void check()}>
              {busy ? 'Проверка…' : 'Проверить SSH-подключение'}
            </button>
            <button className="secondary" disabled={busy || !canDiagnose} onClick={() => void diagnose()}>
              SSH-диагностика компонентов
            </button>
            </div>
          </details>
        )}
      </div>
      {r && !result.error && r.state !== 'not-observed' && (
        <>
          {r.state !== 'conflict' && r.probeState !== 'unconfirmed' && (
            <SshConsole {...props} data={r} unavailable={busy ? 'Выполняется проверка' : ''} />
          )}
          {r.autoPending && <small>Ожидается автоматическая проверка входа.</small>}
          {r.probeState === 'unconfirmed' && (
            <p role="status">Ключ сохранён. Для входа и восстановления нужен новый подтверждённый отчёт.</p>
          )}
          <details open={r.state === 'conflict'}>
            <summary>Подробнее · привязка ключа SSH</summary>
            <p>
              Сохранено · {r.machine} · {r.ip} · {date(r.at)}
            </p>
            <code className="ssh-pin">{r.fingerprint}</code>
            {r.conflictObservation && (
              <div>
                <p>
                  Сейчас · {r.conflictObservation.machine} · {r.conflictObservation.ip} ·{' '}
                  {date(r.conflictObservation.at)}
                </p>
                {r.fingerprint !== r.conflictObservation.fingerprint && (
                  <code className="ssh-pin">{r.conflictObservation.fingerprint}</code>
                )}
                {canRecover && (
                  <button className="secondary" disabled={busy} onClick={() => void recover()}>
                    {r.conflict?.reason === 'ip'
                      ? 'Проверить новый адрес'
                      : 'Подтвердить и проверить замену привязки'}
                  </button>
                )}
                {r.recoveryOutcome && (
                  <p>
                    Проверка замены · {status(r.recoveryOutcome)}
                    {r.recoveryAttempt ? ' · ' + date(r.recoveryAttempt) : ''}
                  </p>
                )}
              </div>
            )}
            {r.state === 'conflict' && !canRecover && (
              <p>
                {r.conflict?.reason?.startsWith('duplicate-')
                  ? 'Устраните совпадение и перепроверьте конфигурацию обеих станций.'
                  : 'Нажмите «Перепроверить конфигурацию» для получения свежего отчёта.'}
              </p>
            )}
            <p>
              Последняя проверка · {status(r.probeState)}
              {r.probeOrigin === 'initial'
                ? ' · при установке'
                : r.probeOrigin === 'refresh'
                  ? ' · автоматически'
                  : r.probeOrigin === 'manual'
                  ? ' · вручную'
                  : ''}
            </p>
            <p>
              Для диагностики нужен свежий подтверждённый вход. Привязка не используется для развёртывания.
              Файл known_hosts остаётся без изменений.
            </p>
          </details>
          {diagnostic &&
            canDiagnose &&
            r.fingerprint === diagnostic.fingerprint &&
            r.ip === diagnostic.ip && (
              <div>
                <p>Снимок диагностики · {date(diagnostic.checkedAt)}</p>
                <p>
                  Интерактивные входы Windows:{' '}
                  {(
                    {
                      present: 'Обнаружены',
                      'not-observed': 'Не обнаружены',
                      unknown: 'Не удалось определить',
                    } as Record<string, string>
                  )[diagnostic.interactiveLogons || 'unknown'] || 'Не удалось определить'}
                  . Отсутствие наблюдений не доказывает простой ПК и не разрешает восстановление.
                </p>
                <p>
                  Служба F5:{' '}
                  {(
                    {
                      running: 'Работает',
                      stopped: 'Остановлена',
                      missing: 'Не найдена',
                      other: 'Переходное или другое состояние',
                    } as Record<string, string>
                  )[diagnostic.service] || 'Не определено'}
                </p>
                <p>
                  Каталог Agent:{' '}
                  {(
                    { present: 'Найден', missing: 'Не найден', unsafe: 'Небезопасный путь' } as Record<
                      string,
                      string
                    >
                  )[diagnostic.agentFiles] || 'Не определено'}
                </p>
                <p>
                  Каталог Service:{' '}
                  {(
                    { present: 'Найден', missing: 'Не найден', unsafe: 'Небезопасный путь' } as Record<
                      string,
                      string
                    >
                  )[diagnostic.serviceFiles] || 'Не определено'}
                </p>
                <details>
                  <summary>SHA-256 исполняемых файлов</summary>
                  {(
                    [
                      ['Agent', diagnostic.agentSha256],
                      ['Service', diagnostic.serviceSha256],
                      ['Updater', diagnostic.updaterSha256],
                    ] as const
                  ).map(([name, value]) => (
                    <p key={name}>
                      {name}:{' '}
                      <code>
                        {value === 'missing'
                          ? 'Файл отсутствует'
                          : value === 'unsafe'
                            ? 'Небезопасный путь или размер'
                            : value === 'unavailable'
                              ? 'Не удалось прочитать'
                              : value || 'Нет данных'}
                      </code>
                    </p>
                  ))}
                  <p>Сверка с подписанным выпуском (только EXE):</p>
                  {(
                    [
                      ['Agent', diagnostic.agentIntegrity, diagnostic.agentReferenceVersion],
                      ['Service', diagnostic.serviceIntegrity, diagnostic.serviceReferenceVersion],
                      ['Updater', diagnostic.updaterIntegrity, diagnostic.updaterReferenceVersion],
                    ] as const
                  ).map(([name, value, version]) => (
                    <p key={name}>
                      {name}
                      {version ? ' · ' + version : ''}:{' '}
                      {(
                        {
                          match: 'Хеш совпадает',
                          mismatch: 'Хеш отличается',
                          unknown: 'Нет подтверждённого эталона',
                          missing: 'Файл отсутствует',
                          unsafe: 'Небезопасный путь',
                          unavailable: 'Не удалось прочитать',
                        } as Record<string, string>
                      )[value || 'unknown'] || 'Не определено'}
                    </p>
                  ))}
                  <p>
                    Версии Agent и Service берутся из актуальной телеметрии; совпадение EXE не подтверждает
                    целостность остальных файлов. Версия Updater читается из метаданных DLL; отдельный
                    подписанный эталон EXE обязателен. Наблюдаемая версия:{' '}
                    {diagnostic.updaterObservedVersion || 'не определена'}.
                  </p>
                </details>
                <p>
                  Наличие каталога не подтверждает целостность файлов. Это исторический снимок, не разрешение
                  на восстановление.
                </p>
              </div>
            )}
        </>
      )}
      {error && <p role="alert">{error}</p>}
    </div>
  );
}
// Both panels must read the same station, passport revisions and Windows observation.
function PeripheralRecords({
  observation,
  list,
  ...props
}: PageProps & {
  stationId: string;
  stations: Station[];
  observation: Observation;
  list: ReturnType<typeof useResource<Asset[]>>;
}) {
  return (
    <>
      <PeripheralPresencePanel
        stationId={props.stationId}
        observation={observation}
        assets={list.error || list.loading ? null : list.data}
      />
      <PeripheralAssetsPanel {...props} list={list} observation={observation} />
    </>
  );
}
type InitialHardware = 'Комплектующие' | 'Диски' | 'Подготовка';
function StationHardware({
  stationId: id,
  initial,
  ...props
}: PageProps & { stationId: string; initial?: InitialHardware }) {
  const [section, setSection] = useState<string>(initial || 'Показатели');
  const monitoring = [
    'Показатели',
    'Диагностика',
    'Комплектующие',
    'Диски',
    'Периферия',
    'Подготовка',
    'События',
  ];
  const fleet = useFleet<KeyboardStation & { peripheralLinks?: PeripheralLinks | null }>(props),
    [busy, setBusy] = useState(false),
    [error, setError] = useState('');
  const stations = fleet.data || [];
  const station = stations.find((x) => x.id === id);
  const observation = useResource<Presence>(
    section === 'Периферия' && id ? '/agents/' + encodeURIComponent(id) + '/peripheral-presence' : null,
    props,
    timing.poll.background,
  );
  const passports = useResource<Asset[]>(
    section === 'Периферия' && id ? '/peripheral-assets?stationId=' + encodeURIComponent(id) + '&history=true' : null,
    props,
    timing.poll.background,
  );
  const detail = useResource<Hardware>(
      id ? '/agents/' + encodeURIComponent(id) + '/hardware' : null,
      props,
      timing.poll.fleet,
    ),
    d = detail.data,
    s = d?.latest?.sample,
    h = d?.health;
  const [preparationNotice, setPreparationNotice] = useState('');
  useEffect(() => {
    setPreparationNotice('');
  }, [id]);
  const canRecheck =
    !busy &&
    !fleet.error &&
    !detail.error &&
    stations.some((x) => x.id === id && x.serviceOnline) &&
    s?.preparationSupported &&
    d?.latest &&
    Date.now() - Date.parse(d.latest.at) <= 180000;
  async function recheckPreparation() {
    if (
      !canRecheck ||
      !(await askConfirm('Перепроверить SSH и BIOS выбранной станции? Только чтение, без перезагрузки.'))
    )
      return;
    setBusy(true);
    setError('');
    setPreparationNotice('');
    try {
      const r = await writeAdmin<{ status: string; jobId: string | null }[]>(
        '/agents/' + encodeURIComponent(id) + '/hardware/preparation-recheck',
        props.session,
        { confirm: true },
      );
      setPreparationNotice(
        r[0]?.status === 'queued'
          ? 'Проверка поставлена в очередь.'
          : 'Проверку не удалось запустить · ' + (r[0]?.status || 'нет ответа'),
      );
      detail.refresh();
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) props.onExpire();
      else setError(messageOf(e));
    } finally {
      setBusy(false);
    }
  }
  const ram = s && s.ramTotal && s.ramFree != null ? (100 * (s.ramTotal - s.ramFree)) / s.ramTotal : null;
  return (
    <div className="monitor-stack">
      <Sections label="Оборудование ПК" items={monitoring} value={section} onChange={setSection} />
      {fleet.error && <p role="alert">{fleet.error}</p>}
      {detail.error && <p role="alert">{detail.error}</p>}
      {error && <p role="alert">{error}</p>}
      {section === 'Периферия' && station && !linuxMode(station) && (
        <div className="panel hw-panel">
          <PeripheralOverview
            report={!fleet.error && station.serviceOnline ? station.peripheralLinks : null}
          />
        </div>
      )}
      {section === 'Периферия' && station && (
        <KeyboardTasks
          key={id}
          {...props}
          station={station}
          observation={observation}
          assets={passports.error || passports.loading ? null : passports.data}
          stale={!!fleet.error}
          refresh={fleet.refresh}
        />
      )}
      {section === 'Периферия' && station && (
        <PeripheralRecords key={'records-' + id} {...props} stationId={id} stations={stations}
          observation={observation} list={passports} />
      )}
      {detail.loading && !d ? (
        <p role="status">Загрузка мониторинга…</p>
      ) : (
        d &&
        (section !== 'Подготовка' || !d.latest || Date.now() - Date.parse(d.latest.at) > 180000) && (
          <small>
            {d.latest
              ? (Date.now() - Date.parse(d.latest.at) > 180000
                  ? 'Устаревшие данные · '
                  : 'Последнее измерение · ') + date(d.latest.at)
              : 'Нет телеметрии службы.'}
          </small>
        )
      )}
      {d && (
        <>
          {section === 'Показатели' && (
            <Metrics
              items={[
                {
                  label: 'Состояние',
                  value: number(h?.score, '%'),
                  detail: 'Полнота ' + number(h?.coverage, '%'),
                },
                { label: 'CPU', value: number(s?.cpuLoad, '%'), detail: number(s?.cpuTemperature, ' °C') },
                { label: 'RAM', value: number(ram, '%'), detail: bytes(s?.ramTotal) },
                {
                  label: 'GPU',
                  value: number(maximum(s?.gpus.map((g) => g.load) || []), '%'),
                  detail: number(maximum(s?.gpus.map((g) => g.temperature) || []), ' °C'),
                },
              ]}
            />
          )}
          {section === 'Показатели' && (
            <>
              {' '}
              <ChartDeck key={id}>
                <Trend
                  title="Загрузка CPU / RAM / GPU"
                  points={d.history}
                  max={100}
                  series={[
                    { label: 'CPU', read: (p) => p.cpuLoad },
                    { label: 'RAM', read: (p) => p.ramLoad },
                    { label: 'GPU', read: (p) => p.gpuLoad },
                  ]}
                />
                <Trend
                  title="Температуры, °C"
                  points={d.history}
                  series={[
                    { label: 'CPU', read: (p) => p.cpuTemperature },
                    { label: 'GPU', read: (p) => p.gpuTemperature },
                  ]}
                />
                <Trend
                  title="Состояние и полнота диагностики"
                  points={d.history.filter((p) => p.healthRevision === 2)}
                  max={100}
                  series={[
                    { label: 'Состояние', read: (p) => p.healthScore },
                    { label: 'Полнота', read: (p) => p.healthCoverage },
                  ]}
                />
              </ChartDeck>
            </>
          )}
          {section === 'Диагностика' && <Diagnostics hardware={d} />}
          {section === 'Комплектующие' && s && <Components sample={s} />}
          {section === 'Диски' && s && <Storage sample={s} />}
          {section === 'Подготовка' && (
            <PreparationOverview
              key={id}
              {...props}
              id={id}
              sample={s}
              canRecheck={!!canRecheck}
              onRecheck={() => void recheckPreparation()}
              notice={preparationNotice}
            />
          )}
          {section === 'Периферия' && (
            <>
              {' '}
              <AudioStatusPanel {...props} stationId={id} observation={observation} online={!!station?.serviceOnline && !fleet.error} />
              <Peripherals hardware={d} />

            </>
          )}
          {section === 'События' && (
            <>
              {' '}
              <section className="panel incident-results">
                <div className="section-heading">
                  <h3>Перезагрузки и завершение Windows</h3>
                  <a className="incident-pc" href={'#incidents?pc=' + encodeURIComponent(id)}>
                    Все инциденты ПК
                  </a>
                </div>
                <p>
                  {s?.eventHealth?.restartEvents == null
                    ? 'Отчёт Windows отсутствует.'
                    : 'Отчёт Windows от ' +
                      date(s.eventHealth.at) +
                      (s.eventHealth.restartEventsCapped ? ' · достигнут лимит выборки' : '')}
                </p>
                <p>
                  События за 7 дней. Время запуска относится к записи, несколько записей могут описывать одну
                  перезагрузку.
                </p>
                {!d.restartHistory?.length ? (
                  <p>Нет сохранённых событий.</p>
                ) : (
                  <DataTable listOnly columns={['Время записи', 'Событие', 'Процесс', 'Задание F5']}>
                    {d.restartHistory.map((x) => (
                      <tr key={x.evidence.provider + ':' + x.evidence.recordId + ':' + x.evidence.at}>
                        <td>
                          <EventTime event={x.evidence} />
                        </td>
                        <td>
                          <EventType event={x.evidence} />
                        </td>
                        <td>
                          <EventProcess event={x.evidence} />
                        </td>
                        <td>
                          <JobAttribution detail={x} />
                        </td>
                      </tr>
                    ))}
                  </DataTable>
                )}
              </section>
              <section className="panel">
                <h3>События Windows и оборудования</h3>
                {s?.eventHealth?.groups.map((x) => (
                  <p key={x.key}>
                    {x.key} · 24 ч: {number(x.count24h)} · 7 дн.: {number(x.count7d)}
                    {x.capped ? ' · лимит выборки' : ''} · {date(x.latest)}
                  </p>
                ))}
                {d.equipmentHistory?.map((x, i) => (
                  <p key={i}>
                    {date(x.at)} · {x.scope} · {x.kind} · {x.details.join(', ')}
                  </p>
                ))}
              </section>
            </>
          )}
        </>
      )}
    </div>
  );
}

function Presence({ online, label }: { online: boolean; label?: string }) {
  return (
    <span className="monitor-status" data-tone={online ? 'ok' : 'idle'}>
      {label && label + ' · '}
      {online ? 'В сети' : 'Нет связи'}
    </span>
  );
}
function ComputerName({ name, open }: { name: string; open: () => void }) {
  return (
    <button className="monitor-name" onClick={open}>
      <StationModel />
      <b>{name}</b>
      <ChevronRight size={15} />
    </button>
  );
}

function MaintenanceCard({
  id,
  back,
  compare,
  fromModel,
  ...props
}: PageProps & { id: string; back: () => void; compare?: () => void; fromModel: boolean }) {
  const preparation = new URLSearchParams(location.hash.split('?')[1]).get('section') === 'preparation';
  const [view, setView] = useState(preparation ? 'Оборудование и графики' : 'Обслуживание');
  const report = useResource<MaintenancePage>(
    '/diagnostics/maintenance?stationId=' + encodeURIComponent(id),
    props,
    timing.poll.fleet,
  );
  const hardware = useResource<Hardware>(
    view === 'Обслуживание' ? '/agents/' + encodeURIComponent(id) + '/hardware' : null,
    props,
    timing.poll.fleet,
  );
  const pc = report.data?.rows.find((x) => x.id === id);
  const factors = hardware.data?.health?.factors || [];
  const goBack = (
    <button className="secondary" onClick={back}>
      <ArrowLeft size={16} />
      {fromModel ? 'К модели' : 'К списку'}
    </button>
  );
  if (!pc)
    return (
      <section className="panel">
        {goBack}
        <p>{report.error || (report.loading ? 'Загрузка…' : 'Станция не найдена')}</p>
      </section>
    );
  return (
    <div className="monitor-stack">
      <header className="station-heading">
        <div className="station-identity">
          <StationModel />
          <div>
            <h2>{pc.name}</h2>
            <span className="monitor-status" data-tone={pc.status}>
              {maintenanceLabels[pc.status]}
            </span>
          </div>
        </div>
        <div className="station-states">
          <Presence label="Агент" online={pc.agentOnline} />
          <Presence label="Служба" online={pc.serviceOnline} />
        </div>
        <div className="toolbar">
          {goBack}
          {compare && (
            <button onClick={compare}>
              <GitCompareArrows size={16} />
              Сравнить ПК
            </button>
          )}
        </div>
      </header>
      {report.error && <p role="alert">{report.error}</p>}
      <Sections
        label="Карточка обслуживания"
        items={['Обслуживание', 'Оборудование и графики', 'Проверки за сутки', 'Конфигурация']}
        value={view}
        onChange={setView}
      />
      {view === 'Обслуживание' && (
        <>
          <Metrics
            items={[
              { label: 'Оценка', value: number(pc.score, '%') },
              { label: 'Покрытие', value: number(pc.coverage, '%') },
              { label: 'Ошибки', value: number(pc.errors) },
              { label: 'Предупреждения', value: number(pc.warnings) },
            ]}
          />
          <div className="monitor-columns">
            <section className="panel monitor-stack">
              <div className="section-heading">
                <h3>Что проверить</h3>
                <small>{date(pc.measuredAt)}</small>
              </div>
              {pc.issues.length ? (
                <DataTable listOnly columns={['Причина и рекомендация']}>
                  {pc.issues.map((issue, i) => (
                    <tr key={issue.code + i}>
                      <td>
                        <div className="monitor-reason">
                          <span
                            className="monitor-status"
                            data-tone={
                              issue.severity === 'error'
                                ? 'urgent'
                                : issue.severity === 'warning'
                                  ? 'attention'
                                  : 'idle'
                            }
                          >
                            {issue.severity === 'error'
                              ? 'Срочно'
                              : issue.severity === 'warning'
                                ? 'Внимание'
                                : 'Сведения'}
                          </span>
                          {issue.observedAt && <small>{date(issue.observedAt)}</small>}
                          <strong>{issue.evidence}</strong>
                          <span>{issue.action}</span>
                        </div>
                      </td>
                    </tr>
                  ))}
                </DataTable>
              ) : (
                <p>По доступным данным замечаний нет.</p>
              )}
            </section>
            <section className="panel monitor-stack">
              <h3>Покрытие диагностики</h3>
              {hardware.error ? (
                <p role="alert">{hardware.error}</p>
              ) : !factors.length ? (
                <p>{hardware.loading ? 'Загрузка…' : 'Нет измерений'}</p>
              ) : (
                <>
                  <small>Последний снимок · {date(hardware.data?.latest?.at)}</small>
                  <DataTable listOnly columns={['Проверка', 'Оценка', 'Покрытие']}>
                    {factors.map((f) => (
                      <tr key={f.key}>
                        <td>
                          {f.detail ? (
                            <details>
                              <summary>{f.label}</summary>
                              <small>{f.detail}</small>
                            </details>
                          ) : (
                            f.label
                          )}
                        </td>
                        <td>{number(f.score, '%')}</td>
                        <td>{number(f.coverage, '%')}</td>
                      </tr>
                    ))}
                  </DataTable>
                </>
              )}
            </section>
          </div>
        </>
      )}
      {view === 'Оборудование и графики' && (
        <StationHardware {...props} stationId={id} initial={preparation ? 'Подготовка' : undefined} />
      )}
      {view === 'Проверки за сутки' && <DeviceCarePanel {...props} stationId={id} />}
      {view === 'Конфигурация' && <Configuration {...props} id={id} />}
    </div>
  );
}

type FpsRow = { id: string; fps: number | null; low1Fps: number | null; samples: number };
function compareResult(a: FpsRow | undefined, b: FpsRow | undefined, names: string[], min: number) {
  if (!a?.fps || !b?.fps || Math.min(a.samples, b.samples) < min)
    return 'Для сравнения FPS нужно хотя бы ' + min + ' замеров в одной игре на каждом ПК.';
  const lead = a.fps > b.fps ? 0 : 1,
    fast = lead ? b : a,
    slow = lead ? a : b;
  const gap = (Math.abs(a.fps - b.fps) * 100) / Math.min(a.fps, b.fps);
  if (gap < 5) return 'Средняя частота кадров отличается менее чем на 5 %. Явного лидера нет.';
  return (
    names[lead] +
    ' быстрее в этой игре на ' +
    number(gap, ' %') +
    ' по среднему FPS.' +
    (fast.low1Fps && slow.low1Fps
      ? fast.low1Fps > slow.low1Fps
        ? ' При просадках частота кадров тоже выше.'
        : fast.low1Fps < slow.low1Fps
          ? ' При просадках лучше ' + names[1 - lead] + '.'
          : ''
      : '') +
    ' Разрешение и настройки игры могут отличаться.'
  );
}
function capacityNotes(samples: (Sample | null | undefined)[], names: string[]) {
  const [a, b] = samples;
  if (!a || !b) return '';
  const more = (x: number | null | undefined, y: number | null | undefined, label: string) => {
    if (!x || !y || Math.abs(x - y) < Math.min(x, y) * 0.1) return '';
    return (
      'У ' +
      names[x > y ? 0 : 1] +
      ' больше ' +
      label +
      ' (' +
      bytes(Math.max(x, y)) +
      ' против ' +
      bytes(Math.min(x, y)) +
      ').'
    );
  };
  const video = (sample: Sample) =>
    sample.gpus?.length === 1 ? (sample.gpus[0].totalMiB || 0) * 1024 ** 2 : 0;
  return [more(video(a), video(b), 'видеопамяти'), more(a.ramTotal, b.ramTotal, 'оперативной памяти')]
    .filter(Boolean)
    .join(' ');
}
// Only order recognized desktop variants. Never infer speed from an arbitrary model number.
const desktopTiers = [
  ['4060'],
  ['4060 TI', '5060'],
  ['4070', '5060 TI'],
  ['4070 SUPER', '5070', '4070 TI'],
  ['4070 TI SUPER'],
  ['4080', '4080 SUPER', '5070 TI'],
  ['5080'],
  ['4090'],
  ['5090'],
];
function gpuTier(sample: Sample | null | undefined) {
  if (sample?.gpus?.length !== 1) return null;
  const model = sample.gpus[0].name
    ?.trim()
    .toUpperCase()
    .replace(/\s+/g, ' ')
    .match(/^(?:NVIDIA )?(?:GEFORCE )?RTX (\d{4}(?: TI)?(?: SUPER)?)$/)?.[1];
  if (!model) return null;
  const tier = desktopTiers.findIndex((list) => list.includes(model));
  return tier < 0 ? null : tier + 1;
}
type Reading = number | null | undefined;
function comparison(
  label: string,
  values: (string | null | undefined)[],
  scores: Reading[] = [],
  advantage = 'Выше',
  margin = 0,
) {
  const [x, y] = values.map((v) => v?.trim() || '—');
  const known = ![x, y].includes('—');
  const different = known && x.toLowerCase() !== y.toLowerCase();
  const [a, b] = scores;
  const leader =
    different && a != null && b != null && a !== b && Math.abs(a - b) >= Math.min(a, b) * margin
      ? a > b
        ? 0
        : 1
      : -1;
  return { label, values: [x, y], known, different, leader, advantage };
}
function CompareStations({
  initial,
  stations,
  back,
  ...props
}: PageProps & { initial: string; stations: Station[]; back: () => void }) {
  const [left, setLeft] = useState(initial || stations[0]?.id || ''),
    [right, setRight] = useState(stations.find((x) => x.id !== left)?.id || ''),
    [game, setGame] = useState('');
  const ids = [left, right].map((id) => (stations.some((s) => s.id === id) ? id : ''));
  const a = useResource<Hardware>(
    ids[0] ? '/agents/' + encodeURIComponent(left) + '/hardware' : null,
    props,
    timing.poll.fleet,
  );
  const b = useResource<Hardware>(
    ids[1] ? '/agents/' + encodeURIComponent(right) + '/hardware' : null,
    props,
    timing.poll.fleet,
  );
  const catalog = useResource<{ games: { name: string }[] }>('/analytics?days=7', props, 60000),
    games = catalog.data?.games || [];
  const subject = games.some((g) => g.name === game) ? game : games[0]?.name || '';
  const fps = useResource<{ minimumSamples: number; stations: FpsRow[] }>(
    subject ? '/analytics/performance?' + new URLSearchParams({ name: subject, hours: '168' }) : null,
    props,
    timing.poll.background,
  );
  const names = ids.map((id) => stations.find((pc) => pc.id === id)?.name || '—');
  const stats = ids.map((id) => fps.data?.stations.find((x) => x.id === id));
  const samples = [a.data?.latest?.sample, b.data?.latest?.sample];
  const issue = a.error || b.error || catalog.error || fps.error;
  const [onlyDiff, setOnlyDiff] = useState(false);
  const enough = stats.every((x) => x && x.samples >= (fps.data?.minimumSamples || 5)) && !fps.error;
  const cores = samples.map((s) => s?.parts?.processors?.[0]?.cores);
  const score = [a, b].map((x) => x.data?.health?.score);
  const rows = [
    comparison(
      'Процессор',
      samples.map((s) => s?.cpu),
    ),
    comparison(
      'Ядра',
      cores.map((x) => number(x)),
      cores,
      'Больше ядер',
    ),
    comparison(
      'Видеокарты',
      samples.map((s) =>
        s?.gpus
          ?.map((g) => g.name)
          .sort()
          .join(', '),
      ),
      samples.map(gpuTier),
      'Мощнее по классу',
    ),
    comparison(
      'Видеопамять',
      samples.map((s) =>
        s?.gpus
          ?.map((g) => number(g.totalMiB, ' МиБ'))
          .sort()
          .join(', '),
      ),
      samples.map((s) => (s?.gpus?.length === 1 ? s.gpus[0].totalMiB : null)),
      'Больше памяти',
      0.1,
    ),
    comparison(
      'Оперативная память',
      samples.map((s) => bytes(s?.ramTotal)),
      samples.map((s) => s?.ramTotal),
      'Больше памяти',
      0.1,
    ),
    comparison(
      'Материнская плата',
      samples.map((s) => s?.board),
    ),
    comparison(
      'Накопители',
      samples.map((s) =>
        s?.parts?.storage
          ?.map((d) => [d.model, d.capacity ? bytes(d.capacity) : ''].filter(Boolean).join(' · '))
          .sort()
          .join(', '),
      ),
    ),
    comparison(
      'Состояние',
      score.map((x) => number(x, '%')),
      score,
      'Выше оценка',
    ),
    comparison(
      'Средний FPS',
      stats.map((x) => number(x?.fps)),
      enough ? stats.map((x) => x?.fps) : [],
      'Выше FPS',
      0.05,
    ),
    comparison(
      'FPS при просадках',
      stats.map((x) => number(x?.low1Fps)),
      enough ? stats.map((x) => x?.low1Fps) : [],
      'Выше FPS',
      0.05,
    ),
    comparison(
      'Замеры',
      stats.map((x) => number(x?.samples)),
    ),
  ];
  const differences = rows.filter((row) => row.different);
  return (
    <section className="panel monitor-stack">
      <div className="section-heading">
        <h2>Сравнение ПК</h2>
        <button className="secondary" onClick={back}>
          <ArrowLeft size={16} />
          Назад
        </button>
      </div>
      <div className="monitor-match">
        {ids.map((id, i) => (
          <div key={i} className="monitor-match-pc">
            <StationModel />
            <SelectField
              label={i ? 'Второй ПК' : 'Первый ПК'}
              value={id}
              onChange={i ? setRight : setLeft}
              options={stations.map((s) => ({
                label: s.name,
                value: s.id,
                disabled: ids[1 - i] === s.id,
                detail: s.serviceOnline ? 'Есть связь' : 'Последний снимок',
              }))}
            />
          </div>
        ))}
      </div>
      {issue && <p role="alert">{issue}</p>}
      <div className="monitor-verdict">
        {games.length > 0 && (
          <SelectField
            label="Игра за 7 дней"
            value={subject}
            onChange={setGame}
            options={games.map((g) => ({ label: g.name, value: g.name }))}
          />
        )}
        <div>
          <h3>Игровая производительность</h3>
          <p>
            {!ids.every(Boolean)
              ? 'Выберите две станции.'
              : catalog.loading || fps.loading
                ? 'Загрузка…'
                : !subject
                  ? 'За 7 дней нет данных об играх.'
                  : fps.error
                    ? 'Нет свежих данных.'
                    : compareResult(stats[0], stats[1], names, fps.data?.minimumSamples || 5)}
          </p>
          <small>{capacityNotes(samples, names)}</small>
        </div>
      </div>
      <div className="section-heading">
        <strong>
          Различий · {differences.length} из {rows.filter((r) => r.known).length} сопоставимых
        </strong>
        <button className="secondary" aria-pressed={onlyDiff} onClick={() => setOnlyDiff(!onlyDiff)}>
          {onlyDiff ? 'Все параметры' : 'Только различия'}
        </button>
      </div>
      {onlyDiff && !differences.length ? (
        <small>Среди сопоставимых параметров нет различий.</small>
      ) : (
        <div className="monitor-vs">
          <table>
            <thead>
              <tr>
                <th scope="col">{names[0]}</th>
                <th scope="col">Параметры</th>
                <th scope="col">{names[1]}</th>
              </tr>
            </thead>
            <tbody>
              {(onlyDiff ? differences : rows).map((row) => {
                const cell = (i: number) => (
                  <td data-lead={row.leader === i}>
                    {row.values[i]}
                    {row.leader === i && <small>↑ {row.advantage}</small>}
                  </td>
                );
                return (
                  <tr key={row.label} data-diff={row.different}>
                    {cell(0)}
                    <th scope="row">
                      {row.label}
                      {row.different && <small>Различаются</small>}
                    </th>
                    {cell(1)}
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
      <small>
        Снимки · {names[0]} — {date(a.data?.latest?.at)} · {names[1]} — {date(b.data?.latest?.at)}
      </small>
      {rows.some((r) => r.advantage === 'Мощнее по классу' && r.leader >= 0) && (
        <small>
          Класс видеокарты оценён по модели настольной GeForce RTX. Реальная скорость в игре зависит от
          настроек и разрешения.
        </small>
      )}
    </section>
  );
}

const partIcons: Record<string, typeof Cpu> = {
  cpu: Cpu,
  gpu: GpuIcon,
  board: CircuitBoard,
  ram: MemoryStick,
  disk: HardDrive,
  network: Network,
  peripheral: Mouse,
  monitor: Monitor,
};
function PartsCatalog({
  rows,
  total,
  open,
}: {
  rows: CatalogRow[];
  total: number;
  open: (row: CatalogRow) => void;
}) {
  const groups = new Map<string, CatalogRow[]>();
  for (const row of rows) {
    const list = groups.get(row.category) ?? [];
    list.push(row);
    groups.set(row.category, list);
  }
  return (
    <>
      <small>Моделей · {total}</small>
      {Array.from(groups, ([key, items]) => {
        const Icon = partIcons[key] || Cpu;
        return (
          <section className="parts-group" key={key}>
            <h3>
              <Icon size={18} />
              {categoryLabels[key] || key}
            </h3>
            <div>
              {items.map((item, index) => {
                const fresh = item.distribution.filter((x) => x.fresh).length;
                return (
                  <button className="secondary" key={index} onClick={() => open(item)}>
                    <span>{item.model}</span>
                    <ChevronRight size={16} />
                    <small>
                      {[item.manufacturer, item.capacityBytes ? bytes(item.capacityBytes) : '']
                        .filter(Boolean)
                        .join(' · ')}
                    </small>
                    <span className="parts-count" data-fresh={fresh === item.stations}>
                      Актуально · {fresh} из {item.stations} ПК
                    </span>
                  </button>
                );
              })}
            </div>
          </section>
        );
      })}
    </>
  );
}
function ModelCard({
  model,
  open,
  back,
  ...props
}: PageProps & { model: CatalogRow; open: (id: string) => void; back: () => void }) {
  // A search by station narrows the distribution. Look up the actual model before listing its peers.
  const filter = new URLSearchParams({
    category: model.category,
    query: model.model.slice(0, 128),
    size: '100',
    ...(model.manufacturer ? { manufacturer: model.manufacturer } : {}),
  });
  const detail = useResource<CatalogPage>('/hardware/catalog?' + filter, props, timing.poll.fleet);
  const current = detail.data?.rows.find(
    (x) =>
      x.model === model.model &&
      x.manufacturer === model.manufacturer &&
      x.capacityBytes === model.capacityBytes &&
      x.unit === model.unit,
  );
  const item = current || model;
  const units =
    item.unit === 'component' ? 'Компонентов' : item.unit === 'station' ? 'Станций' : 'Записей Windows';
  return (
    <div className="monitor-stack">
      <header className="station-heading">
        <div className="station-identity">
          <Cpu size={24} />
          <div>
            <h2>{item.model}</h2>
            <small>{categoryLabels[item.category]}</small>
          </div>
        </div>
        <button className="secondary" onClick={back}>
          <ArrowLeft size={16} />К комплектующим
        </button>
      </header>
      <Metrics
        items={[
          { label: 'Производитель', value: item.manufacturer || '—' },
          ...(item.capacityBytes != null ? [{ label: 'Ёмкость', value: bytes(item.capacityBytes) }] : []),
          { label: 'Станций', value: number(item.stations) },
          { label: units + ' по свежим данным', value: number(item.freshCount) },
          { label: 'По старым снимкам', value: number(item.lastKnownCount) },
        ]}
      />
      <section className="panel monitor-stack">
        <h3>Где установлена эта модель</h3>
        {detail.error && <p role="alert">{detail.error}</p>}
        {!current && (
          <small>
            {detail.loading ? 'Ищем все станции…' : 'Показаны только данные из последней выборки.'}
          </small>
        )}
        <DataTable listOnly columns={['Станция', units, 'Данные', 'Последний снимок']}>
          {item.distribution.map((s) => (
            <tr key={s.id}>
              <td>
                <ComputerName name={s.name} open={() => open(s.id)} />
              </td>
              <td>{s.quantity}</td>
              <td>
                <span className="monitor-status" data-tone={s.fresh ? 'ok' : 'idle'}>
                  {s.fresh ? 'Актуальны' : 'Устарели'}
                </span>
              </td>
              <td>{date(s.at)}</td>
            </tr>
          ))}
        </DataTable>
      </section>
    </div>
  );
}

function Monitoring(props: PageProps) {
  const [query, setQuery] = useState(''),
    [filter, setFilter] = useState(''),
    [page, setPage] = useState(0),
    [size, setSize] = useState(25);
  const [id, setId] = useState(stationFromHash),
    [model, setModel] = useState<CatalogRow | null>(null),
    [compare, setCompare] = useState(() => location.hash.split('?')[0] === '#compare'),
    [fresh, setFresh] = useState(false);
  const fleet = useFleet<Station>(props);
  const stations = [...(fleet.data ?? [])].sort((a, b) =>
    a.name.localeCompare(b.name, 'ru', { numeric: true }),
  );
  const parts = location.hash.split('?')[0] === '#parts',
    listing = !id && !compare && !model;
  const params = new URLSearchParams({
    page: String(page),
    size: String(size),
    ...(query.trim() ? { query: query.trim() } : {}),
    ...(filter ? { [parts ? 'category' : 'status']: filter } : {}),
    ...(parts && fresh ? { freshOnly: 'true' } : {}),
  });
  const service = useResource<MaintenancePage>(
    listing && !parts ? '/diagnostics/maintenance?' + params : null,
    props,
    timing.poll.fleet,
  );
  const catalog = useResource<CatalogPage>(
    listing && parts ? '/hardware/catalog?' + params : null,
    props,
    timing.poll.fleet,
  );
  const care = useResource<{ id: string; alerts: { priority: string }[] }[]>(
    listing && !parts ? '/device-care' : null,
    props,
    timing.poll.background,
  );
  const byStation = new Map(care.data?.map((s) => [s.id, s.alerts]));
  const actualTotal = parts ? catalog.data?.totalModels : service.data?.total;
  const [lastTotal, setLastTotal] = useState(0);
  useEffect(() => { if (actualTotal != null) setLastTotal(actualTotal); }, [actualTotal]);
  const total = actualTotal ?? lastTotal;
  const labels = parts ? categoryLabels : maintenanceLabels;
  const resource = parts ? catalog : service;
  useEffect(() => {
    if (resource.data && resource.data.pageIndex !== page) setPage(resource.data.pageIndex);
  }, [resource.data, page]);
  useEffect(() => {
    function sync() {
      if (!['#hardware', '#parts'].includes(location.hash.split('?')[0])) return;
      setId(stationFromHash());
      setCompare(false);
    }
    window.addEventListener('hashchange', sync);
    return () => window.removeEventListener('hashchange', sync);
  }, []);
  function open(station: string) {
    setId(station);
    location.hash = (parts ? 'parts' : 'hardware') + (station ? '?pc=' + encodeURIComponent(station) : '');
  }
  if (compare)
    return (
      <CompareStations
        {...props}
        initial={id}
        stations={stations}
        back={() => {
          if (location.hash.startsWith('#compare')) location.hash = 'analytics';
          else setCompare(false);
        }}
      />
    );
  const canCompare = stations.length >= 2 && !fleet.error;
  if (id)
    return (
      <MaintenanceCard
        key={id}
        {...props}
        id={id}
        back={() => open('')}
        fromModel={!!model}
        compare={canCompare ? () => setCompare(true) : undefined}
      />
    );
  if (model) return <ModelCard {...props} model={model} open={open} back={() => setModel(null)} />;
  return (
    <div className="monitor-stack">
      {!parts && <LiveLoad {...props} />}
      {!parts && <SeatPreferencesPanel {...props} />}
      <div className="section-heading">
        <h2>{parts ? 'Комплектующие' : 'ПК на обслуживание'}</h2>
        <button className="secondary" disabled={!canCompare} onClick={() => setCompare(true)}>
          <GitCompareArrows size={16} />
          Сравнить ПК
        </button>
      </div>
      <section className="panel monitor-stack">
        <div className="toolbar monitor-filters">
          <input
            type="search"
            aria-label="Поиск"
            placeholder={parts ? 'Модель или производитель' : 'ПК или причина проверки'}
            value={query}
            maxLength={128}
            onChange={(e) => {
              setQuery(e.target.value);
              setPage(0);
            }}
          />
          <SelectField
            label={parts ? 'Категория' : 'Приоритет'}
            value={filter}
            onChange={(v) => {
              setFilter(v);
              setPage(0);
            }}
            options={[
              { value: '', label: 'Все' },
              ...Object.entries(labels).map(([value, label]) => ({ value, label })),
            ]}
          />
          {parts && (
            <label className="parts-fresh">
              <input
                type="checkbox"
                checked={fresh}
                onChange={(e) => {
                  setFresh(e.target.checked);
                  setPage(0);
                }}
              />{' '}
              Только актуальные
            </label>
          )}
        </div>
        {resource.error && <p role="alert">{resource.error}</p>}
        {fleet.error && <p role="alert">{fleet.error}</p>}
        {!parts && care.error && <p role="alert">Проверки за сутки недоступны. {care.error}</p>}
        {parts ? (
          <div className="parts-page-window" aria-busy={catalog.loading && !catalog.data}>
            <PartsCatalog rows={catalog.data?.rows || []} total={actualTotal ?? 0} open={setModel} />
            {!catalog.data && <p role="status">{catalog.error ? 'Каталог недоступен.' : 'Загрузка…'}</p>}
            {catalog.data && !catalog.data.rows.length && <p role="status">Нет совпадений</p>}
          </div>
        ) : (
          <DataTable
            listOnly
            paged
            pageKey={params.toString()}
            loading={service.loading && !service.data}
            emptyLabel={service.error ? 'Отчёт недоступен.' : 'Нет совпадений'}
            summary={'Станций · ' + (actualTotal ?? '—')}
            columns={['Станция', 'Приоритет', 'Агент', 'Служба', 'Оценка', 'Покрытие', 'Устройства за сутки']}
          >
            {service.data?.rows.map((pc) => {
              const alerts = byStation.get(pc.id);
              return (
                <tr key={pc.id}>
                  <td>
                    <ComputerName name={pc.name} open={() => open(pc.id)} />
                  </td>
                  <td>
                    <span className="monitor-status" data-tone={pc.status}>
                      {labels[pc.status]}
                    </span>
                  </td>
                  <td>
                    <Presence online={pc.agentOnline} />
                  </td>
                  <td>
                    <Presence online={pc.serviceOnline} />
                  </td>
                  <td>{number(pc.score, '%')}</td>
                  <td>{number(pc.coverage, '%')}</td>
                  <td>
                    {alerts?.length ? (
                      <span
                        className="monitor-status"
                        data-tone={alerts.some((a) => a.priority === 'urgent') ? 'urgent' : 'attention'}
                      >
                        Проверить · {alerts.length}
                      </span>
                    ) : (
                      '—'
                    )}
                  </td>
                </tr>
              );
            })}
          </DataTable>
        )}
        <Pagination
          total={total}
          disabled={!resource.data}
          page={page}
          size={size}
          sizes={[25, 50, 100]}
          onPage={setPage}
          onSize={(v) => {
            setPage(0);
            setSize(v);
          }}
        />
      </section>
    </div>
  );
}
export function HardwarePanel({
  stationId,
  initial,
  ...props
}: PageProps & { stationId?: string; initial?: InitialHardware }) {
  return stationId ? (
    <StationHardware key={stationId} {...props} stationId={stationId} initial={initial} />
  ) : (
    <Monitoring {...props} />
  );
}
