import { ApiError, readAdmin, type Session } from '../../../shared/api/api.ts';
import { type StationEvent } from '../../diagnostics/recoveryEvents.ts';
import { type UpdateReleases } from '../../deployment/updateDiagnosis.ts';
import { connectionEvidence } from '../../deployment/rolloutEvidence.ts';
import { missingLabel, names } from '../../hardware/peripherals/peripheralStatus.ts';
import type { Pc } from '../types.ts';

export interface Finding {
  code: string;
  evidence: string;
  action: string;
  severity: 'info' | 'warning' | 'error';
  observedAt?: string | null;
}

interface Report {
  stationId: string;
  evaluatedAt: string;
  hardwareAt?: string | null;
  networkAt?: string | null;
  softwareAt?: string | null;
  recommendations: Finding[];
}
interface Safety {
  persistence?: { decision?: { state: string; allowed: boolean } } | null;
}
interface Transition { state: string; target?: string; detail?: string }

/** One operator-initiated read. A failed secondary source does not hide a disk or network issue. */
export async function inspectStation(id: string, session: Session, signal: AbortSignal) {
  const key = encodeURIComponent(id);
  async function get<T>(path: string) {
    try {
      return await readAdmin<T>(path, session, signal);
    } catch (error) {
      if (error instanceof ApiError && error.status === 401) throw error;
      return null;
    }
  }
  const [data, events, releases, policy, transition] = await Promise.all([
    get<Report>('/diagnostics/recommendations/' + key),
    get<StationEvent[]>('/agents/' + key + '/events?limit=100'),
    get<UpdateReleases>('/releases'),
    get<Safety>('/station-compatibility/' + key + '/policy'),
    get<Transition>('/agents/' + key + '/legacy-transition'),
  ]);
  const report = data?.stationId === id && Number.isFinite(Date.parse(data.evaluatedAt)) &&
    Array.isArray(data.recommendations) ? data : null;
  return { report, events, releases, policy, transition };
}
export type Inspection = Awaited<ReturnType<typeof inspectStation>>;

const priority = { error: 0, warning: 1, info: 2 };

/** The server decides freshness of its samples. Only live Service data proves peripheral presence. */
export function stationFindings(pc: Pc, report: Report | null): Finding[] {
  const list = (report?.recommendations ?? []).filter((row) =>
    row.code !== 'agent-offline' && row.code !== 'service-offline');
  if (!pc.online || !pc.serviceOnline) {
    list.push({
      code: 'connection', severity: 'warning',
      evidence: pc.online ? 'Нет связи со службой' : pc.serviceOnline ? 'Агент не отвечает' : 'Оба компонента вне сети',
      action: connectionEvidence(pc, false),
    });
  }
  const links = pc.serviceOnline ? pc.peripheralLinks : null;
  const absent = missingLabel(links);
  if (absent) {
    list.push({ code: 'disconnected', severity: 'warning', evidence: absent, observedAt: links?.at,
      action: 'Проверьте кабель и питание устройства. После подключения дождитесь нового отчёта службы.' });
  }
  if (pc.online && pc.snapshot?.inventoryError) {
    list.push({ code: 'inventory-error', severity: 'warning', evidence: 'Агент не смог обновить список устройств',
      action: 'Сверьте события агента и повторите инвентаризацию в разделе команд.' });
  }
  if (pc.serviceOnline && pc.automationStatus === 'provider-failed') {
    list.push({ code: 'automation-unavailable', severity: 'warning', evidence: 'Недоступна автоматизация окон',
      action: 'Проверьте сеанс Windows и готовность FlaUI Worker перед запуском сценария.' });
  }
  const job = pc.jobs.find((j) => j.state === 'queued' || j.state === 'delivered');
  if (job) {
    list.push({ code: 'pending', severity: 'info', observedAt: job.created,
      evidence: job.state === 'queued' ? 'Задание в очереди' : 'Задание доставлено, результата пока нет',
      action: 'Сверьте задание № ' + job.id.slice(0, 8) + ' в истории команд перед повтором.' });
  }
  return list.sort((a, b) => priority[a.severity] - priority[b.severity]);
}

export function evidenceTimes(pc: Pc, report: Report | null) {
  const rows = [
    { label: 'Оборудование', at: report?.hardwareAt, code: 'hardware-stale' },
    { label: 'Сеть', at: report?.networkAt, code: 'network-stale' },
    { label: 'Программы', at: report?.softwareAt, code: 'software-stale' },
  ].map(({ label, at, code }) => ({
    label, at,
    state: !Number.isFinite(Date.parse(at ?? '')) ? 'Нет замера'
      : !pc.serviceOnline || report?.recommendations.some((r) => r.code === code) ? 'Архив' : 'Есть отчёт',
  }));
  const links = pc.serviceOnline ? pc.peripheralLinks : null;
  const devices = Object.keys(names).map((kind) => links?.devices.find((d) => d.kind === kind)?.connected);
  const known = devices.filter((state) => state != null);
  const unknown = devices.length - known.length;
  const summary = 'На связи ' + known.filter(Boolean).length + ' из ' + devices.length;
  rows.push({ label: 'Периферия', at: links?.at, state: !known.length
    ? 'Нет отчёта' : summary + (unknown ? ' · неизвестно ' + unknown : '') });
  return rows;
}
