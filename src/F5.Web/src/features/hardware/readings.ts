import type { Presence } from './peripherals/PeripheralPresencePanel';

const indirect = /^(?:virtual|file\s*backed\s*virtual|iscsi|9|14|15)$/i;

/** Older inventory snapshots still contain Windows placeholder zeros for nonphysical disks. */
export function diskWear(wear?: number | null, bus?: string | null) {
  if (wear == null || !Number.isFinite(wear) || wear < 0) return null;
  if (wear === 0 && (!bus?.trim() || indirect.test(bus.trim()))) return null;
  return wear;
}

export type Verdict = '' | 'pass' | 'fail';
export type AudioCheck = { id: string; verdict: Verdict };

export const availableAudio = (p: Presence) =>
  p.devices.filter((x) => x.kind === 'audio-endpoint' && x.errorCode === 0);

/** Keep choices across normal polls, invalidate them on removal, replacement or a gap in observations. */
export function audioIdentity(p: Presence) {
  const change = p.changes.filter((x) => x.device.kind === 'audio-endpoint').at(-1);
  return JSON.stringify([change?.at, availableAudio(p).map((x) => [x.instance, x.name])]);
}

export function audioVerdict(p: Presence, output: AudioCheck, input: AudioCheck) {
  const endpoints = new Set(availableAudio(p).map((x) => x.instance));
  if (p.state !== 'observed' || !endpoints.has(output.id) || !endpoints.has(input.id) || output.id === input.id)
    return '';
  if (output.verdict === 'fail' || input.verdict === 'fail') return 'fail';
  return output.verdict === 'pass' && input.verdict === 'pass' ? 'pass' : '';
}
