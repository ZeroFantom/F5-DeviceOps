import { type Station } from '../../shared/stations/types';
import { panelVersion } from '../../config/compatibility';
import { releaseVersion } from '../../config/release';
import { ApiError, messageOf, writeAdmin, type Session } from '../../shared/api/api';
import { emptyDesktop, type DesktopDraft, type DesktopData } from './PolicyDesktop';
import { transferTitle } from '../desktop/DesktopTransfer';
import { initialLights, supportsBoardAndDram, zones, type Lights } from './PolicyColors';
import { linuxLighting, linuxMode } from '../../shared/stations/LinuxStation';

export interface PolicyStation extends Station {
  policyBrowsers?: string[];
  policyRgbReady?: boolean;
  serviceVersion?: string | null;
  serverHost?: boolean;
  remoteCommands?: boolean;
  stationToolsReady?: boolean;
  snapshot?: {
    agentVersion?: string;
    maintenanceAllowed?: boolean;
    rgb?: { setupAvailable?: boolean } | null;
  } | null;
  jobs: { id: string; state: string; cancelRequested?: boolean; result?: string }[];
  browserModes?: { key: string; state: string; override?: string | null; clubState?: string | null }[] | null;
}
export type Layouts = DesktopData;
export type Plan = {
  id: string;
  planId: string;
  created: string;
  steps: { kind: string; color?: string | null; state: string; jobId?: string | null }[];
};
export type Receipt = { id: string; planId?: string | null; status: string };
export type ActionReport = { names: string[]; action: string; ok: boolean; message: string };
export const browsers = [
  ['chrome', 'Google Chrome'],
  ['edge', 'Microsoft Edge'],
  ['yandex', 'Яндекс Браузер'],
  ['firefox', 'Firefox'],
] as const;
export type BrowserKey = (typeof browsers)[number][0];
export type BrowserDraft = Record<BrowserKey, 'skip' | 'normal' | 'forced'>;
export const emptyModes: BrowserDraft = { chrome: 'skip', edge: 'skip', yandex: 'skip', firefox: 'skip' };
export const modeText = { skip: 'Не менять', normal: 'Обычный', forced: 'Инкогнито' };
export const ongoing = (state: string) => ['waiting', 'queued', 'delivered'].includes(state);
const active = (plan: Plan) => plan.steps.some((s) => ongoing(s.state));
export type Draft = { modes: BrowserDraft; lights: Lights; desk: DesktopDraft } | { ucal: true };
export function buildReview(targets: PolicyStation[], plans: Plan[], layouts: Layouts | null, draft: Draft) {
  const ucal = 'ucal' in draft;
  const { modes, lights, desk } = ucal
    ? { modes: emptyModes, lights: initialLights, desk: emptyDesktop }
    : draft;
  const source = desk.sourceId && layouts?.profiles.find((p) => p.sourceId === desk.sourceId);
  const sourcePc = targets.find((s) => s.id === desk.sourceId);
  const updates = browsers.flatMap(([key]) => (modes[key] === 'skip' ? [] : [{ key, state: modes[key] }]));
  const enabled = zones.filter(({ unit }) => lights[unit].enabled);
  const hasLights = enabled.length > 0;
  const deskBusy = new Set(layouts?.tasks.filter((t) => ongoing(t.state)).map((t) => t.agentId));
  const pending = new Set(plans.filter(active).map((p) => p.id));
  const recipients = targets.map((p) => {
    const notes: string[] = [];
    const busy = pending.has(p.id);
    if (busy && (ucal || updates.length || hasLights)) notes.push('Ещё выполняется предыдущее назначение');
    const linux = linuxMode(p);
    if (linux) notes.push('Linux · только подсветка через OpenRGB');
    let browser = !linux && !busy && updates.length > 0;
    if (browser && updates.some((u) => !p.policyBrowsers?.includes(u.key))) {
      browser = false;
      notes.push('Нет отчёта о режиме браузеров');
    }
    const rgbReady = p.policyRgbReady && (!linux || linuxLighting(p));
    if (!busy && hasLights && !rgbReady) notes.push('Нет совместимого агента или разрешения на подсветку');
    const current = !linux && !!p.snapshot?.agentVersion && p.snapshot.agentVersion === panelVersion();
    const colors =
      busy || !rgbReady
        ? []
        : enabled.filter(({ unit, label }) => {
            if (unit === 'keyboard' && !current) {
              notes.push(label + ' · нужен актуальный агент Windows');
              return false;
            }
            if (unit === 'dram' && linux) {
              notes.push('Память · доступно только на Windows');
              return false;
            }
            if (!linux && (unit === 'pc' || unit === 'dram') && !supportsBoardAndDram(p.snapshot)) {
              notes.push(label + ' · обновите агент Windows и дождитесь отчёта о подсветке');
              return false;
            }
            return true;
          });
    const color = colors.length > 0;
    const useSource = !linux && !!desk.sourceId && desk.sourceId !== p.id;
    let layout = useSource && !desk.skipGrid,
      wall = (!linux && !!desk.image) || (useSource && !!desk.profileBackgrounds);
    if (desk.sourceId === p.id) notes.push('Эталон · свои настройки пропускаем');
    if (layout || wall) {
      const reason = deskBusy.has(p.id)
        ? 'Рабочий стол занят'
        : !p.online
          ? 'ПК вне сети · рабочий стол пропущен'
          : p.snapshot?.agentVersion !== panelVersion()
            ? 'Для рабочего стола обновите агент'
            : !p.stationToolsReady || !p.remoteCommands
              ? 'Рабочий стол недоступен'
              : '';
      if (reason) {
        layout = false;
        wall = false;
        notes.push(reason);
      }
    }
    if (ucal && p.serverHost) notes.push('Установка на сервере недоступна');
    const install = ucal && !linux && !busy && !p.serverHost;
    const waits =
      (browser && !p.serviceOnline) || (color && !p.online) || (install && (!p.online || !p.serviceOnline));
    if (waits) notes.push('После подключения');
    if (install && (p.serviceVersion !== releaseVersion || p.snapshot?.agentVersion !== releaseVersion))
      notes.push('Потребуются агент и служба ' + releaseVersion);
    if (install && !p.remoteCommands) notes.push('Потребуется разрешение на удалённые команды');
    if ((install || browser || color) && p.jobs.some((j) => ongoing(j.state)))
      notes.push('После текущего задания');
    if (browser && p.browserModes?.some((b) => b.override && updates.some((u) => u.key === b.key)))
      notes.push('Личные исключения сохранятся');
    return {
      id: p.id,
      name: p.name,
      browser,
      color,
      colors,
      layout,
      wall,
      install,
      notes,
      waits,
      send: install || browser || color || layout || wall,
    };
  });
  const count = (field: 'browser' | 'color' | 'layout' | 'wall' | 'send') =>
    recipients.filter((r) => r[field]).length;
  const summary: { title: string; detail: string; count: number; hex?: string }[] = [];
  if (ucal)
    summary.push({
      title: 'Redragon 2.0',
      detail: 'При обнаружении UCAL PRO / PRO-MAX · 24 ч',
      count: count('send'),
    });
  if (updates.length) {
    const all = updates.length === 4 && updates.every((u) => u.state === updates[0].state);
    const title = all ? 'Все браузеры' : 'Браузеры';
    const detail = all
      ? modeText[updates[0].state]
      : updates.map((u) => browsers.find((b) => b[0] === u.key)?.[1] + ' · ' + modeText[u.state]).join(', ');
    summary.push({ title, detail, count: count('browser') });
  }
  for (const zone of enabled) {
    const hex = lights[zone.unit].value;
    summary.push({
      title: 'Подсветка ' + zone.name,
      detail: hex,
      hex,
      count: recipients.filter((r) => r.colors.includes(zone)).length,
    });
  }
  if (source && !desk.skipGrid)
    summary.push({ title: transferTitle[desk.transfer], detail: source.sourceName, count: count('layout') });
  if (source && desk.profileBackgrounds)
    summary.push({
      title: 'Фоны из эталона',
      detail:
        source.sourceName +
        ' · ' +
        { desktop: 'Рабочий стол', lock: 'Экран блокировки', both: 'Оба экрана' }[desk.profileBackgrounds],
      count: count('wall'),
    });
  if (desk.image)
    summary.push({
      title: 'Обои',
      detail:
        desk.file +
        ' · ' +
        { desktop: 'Рабочий стол', lock: 'Экран блокировки', both: 'Оба экрана' }[desk.screen],
      count: count('wall'),
    });
  return {
    ucal,
    recipients,
    summary,
    count: count('send'),
    updates,
    desk,
    lights,
    sourcePc,
    archive: source ? source.archive : null,
  };
}
export type Review = ReturnType<typeof buildReview>;

// Confirmation freezes exact recipients and profile revision. A late refresh may only cause
// a server rejection. It cannot append recipients or substitute another version of a layout.
export async function submitReview(review: Review, session: Session, report: (row: ActionReport) => void) {
  const { recipients, updates, lights, desk } = review;
  type Row = (typeof recipients)[number];
  const reasons: Record<string, string> = {
    'not-ready': 'Недостаточно данных или прав',
    busy: 'Выполняется другое назначение',
    'not-found': 'ПК удалён',
  };
  async function batches(action: string, rows: Row[], send: (list: Row[]) => Promise<void>) {
    for (let i = 0; i < rows.length; i += 100) {
      const list = rows.slice(i, i + 100);
      try {
        await send(list);
      } catch (e) {
        if (e instanceof ApiError && e.status === 401) throw e;
        report({
          names: list.map((p) => p.name),
          action,
          ok: false,
          message: messageOf(e) + ' · проверьте историю перед повтором',
        });
      }
    }
  }
  async function policy(action: string, rows: Row[], settings: object) {
    await batches(action, rows, async (list) => {
      const agentIds = list.map((p) => p.id);
      const answer = await writeAdmin<Receipt[]>('/station-policies', session, {
        agentIds,
        confirm: true,
        ...settings,
      });
      if (
        !Array.isArray(answer) ||
        answer.length !== list.length ||
        new Set(answer.map((x) => x.id)).size !== list.length ||
        answer.some((x) => !agentIds.includes(x.id) || !x.status || (x.status === 'accepted' && !x.planId))
      )
        throw new Error('Неполный ответ сервера');
      for (const status of new Set(answer.map((x) => x.status))) {
        const ids = new Set(answer.filter((x) => x.status === status).map((x) => x.id));
        report({
          names: list.filter((r) => ids.has(r.id)).map((r) => r.name),
          action,
          ok: status === 'accepted',
          message: status === 'accepted' ? 'Назначено' : reasons[status] || 'Отклонено',
        });
      }
    });
  }
  if (review.ucal) {
    return policy(
      'Redragon 2.0 при обнаружении',
      recipients.filter((r) => r.install),
      { installUcal: true, confirmInstallation: true },
    );
  }
  // Group only identical capabilities. Each station still receives one plan.
  const groups = new Map<string, Row[]>();
  for (const row of recipients) {
    if (!row.browser && !row.color) continue;
    const key = [row.browser, ...row.colors.map((z) => z.unit)].join('/');
    const list = groups.get(key);
    if (list) list.push(row);
    else groups.set(key, [row]);
  }
  for (const rows of groups.values()) {
    const { browser, color, colors } = rows[0];
    const action = browser && color ? 'Браузеры и подсветка' : browser ? 'Браузеры' : 'Подсветка';
    await policy(action, rows, {
      browsers: browser ? updates : undefined,
      ...Object.fromEntries(colors.map(({ field, unit }) => [field, lights[unit].value])),
    });
  }
  // The reference PC may get wallpaper, but must never receive its own shortcut layout.
  for (const layout of [true, false]) {
    const action = layout
      ? transferTitle[desk.transfer] + (desk.image || desk.profileBackgrounds ? ' и обои' : '')
      : 'Обои';
    await batches(
      action,
      recipients.filter((r) => r.layout === layout && (r.wall || r.layout)),
      async (list) => {
        await writeAdmin('/desktop/rollout', session, {
          confirm: true,
          agentIds: list.map((p) => p.id),
          ...(layout || desk.profileBackgrounds
            ? { sourceId: desk.sourceId, capturedAt: desk.capturedAt }
            : {}),
          ...(layout
            ? {
                includeContent: desk.transfer !== 'positions',
                ...(desk.transfer === 'exact' ? { exact: true } : {}),
              }
            : {}),
          ...(desk.profileBackgrounds
            ? { profileBackgrounds: desk.profileBackgrounds, ...(!layout ? { skipGrid: true } : {}) }
            : {}),
          ...(desk.image ? { background: { jpeg: desk.image, target: desk.screen } } : {}),
        });
        report({ names: list.map((p) => p.name), action, ok: true, message: 'Отправлено' });
      },
    );
  }
}
