import { commandId } from '../../../config/commands.ts';
import { writeAdmin, type Session } from '../../../shared/api/api.ts';
import type { BatchResult, Job, Pc } from '../types';
import { perStation } from './targets.ts';

/** OpenRGB Direct addresses one hardware identifier per station, outside the generic job catalog. */
export const openDevice = 'rgb-openrgb-device';
export const signalMode = new Map<string, string>([
  [commandId.RgbSignalOn, 'on'],
  [commandId.RgbSignalOff, 'off'],
  [commandId.RgbSignalBrightness, 'brightness'],
]);
export const scopedCommand = (kind: string) =>
  kind === commandId.PreparationRecheck ||
  kind === commandId.FixBrowserPrivacyRollback ||
  kind === openDevice ||
  signalMode.has(kind);

/** A rollback must refer to the most recent browser change made on this particular PC. */
export function browserBackup(pc: Pc) {
  const change = pc.jobs
    .slice()
    .reverse()
    .find(
      (j) =>
        j.kind === commandId.FixBrowserPrivacy ||
        j.kind === commandId.FixBrowserPrivacyRollback ||
        j.kind.startsWith('browser-'),
    );
  return change?.kind === commandId.FixBrowserPrivacy &&
    change.state === 'completed' &&
    /^[a-f0-9]{32}$/i.test(change.id)
    ? change.id
    : null;
}

type Options = { brightness: number; color: string; devices: Record<string, string> };
export function directDevices(pc: Pc) {
  const list = pc.snapshot?.rgb?.openRgb || [];
  return list.filter(
    (d) =>
      d.direct &&
      d.leds &&
      d.leds > 0 &&
      d.target &&
      /^[a-f0-9]{64}$/i.test(d.target) &&
      list.filter((x) => x.target === d.target).length === 1,
  );
}

/** Keep target keys and backups bound to the exact station reviewed by the operator. */
export async function submitScoped(
  session: Session,
  pcs: readonly Pc[],
  kind: string,
  options: Options,
  onExpire: () => void,
): Promise<BatchResult[]> {
  const mode = signalMode.get(kind);
  const mismatch = 'Нет подтверждения от сервера. Проверьте историю заданий перед повтором.';
  return perStation(
    pcs,
    async (pc): Promise<BatchResult> => {
      const id = pc.id,
        base = '/agents/' + encodeURIComponent(id) + '/';
      if (kind === commandId.PreparationRecheck) {
        const response = await writeAdmin<BatchResult[]>(base + 'hardware/preparation-recheck', session, {
          confirm: true,
        });
        if (
          !Array.isArray(response) ||
          response.length !== 1 ||
          response[0]?.id !== id ||
          typeof response[0].status !== 'string' ||
          (response[0].status === 'queued' && !response[0].jobId)
        )
          throw Error(mismatch);
        return response[0];
      }
      let job: Job;
      if (kind === commandId.FixBrowserPrivacyRollback) {
        const backupId = browserBackup(pc);
        if (!backupId) throw Error('Нет подходящей резервной копии на этом ПК.');
        job = await writeAdmin<Job>(base + 'browser-privacy/rollback', session, { confirm: true, backupId });
      } else if (mode) {
        const brightness = mode === 'brightness' ? options.brightness : undefined;
        if (brightness !== undefined && (!Number.isInteger(brightness) || brightness < 0 || brightness > 100))
          throw Error('Допустимая яркость от 0 до 100%.');
        job = await writeAdmin<Job>(base + 'signal-rgb', session, { confirm: true, mode, brightness });
      } else if (kind === openDevice) {
        const target = options.devices[id];
        if (!target || !directDevices(pc).some((d) => d.target === target))
          throw Error('Выберите доступное устройство OpenRGB.');
        job = await writeAdmin<Job>(base + 'open-rgb', session, {
          confirm: true,
          target,
          color: options.color,
        });
      } else throw Error('Неизвестная команда.');
      if (!job || job.kind !== kind || !job.state || (job.state === 'queued' && !job.id))
        throw Error(mismatch);
      return { id, status: job.state, jobId: job.id || null };
    },
    (pc, detail) => ({ id: pc.id, status: 'failed', jobId: null, detail }),
    onExpire,
  );
}
