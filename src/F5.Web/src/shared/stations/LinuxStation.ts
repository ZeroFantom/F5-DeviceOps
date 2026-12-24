import { commandId } from '../../config/commands.ts';
import { minimum, versionParts, supportsVersion } from '../../config/compatibility';
// Display hints only. The Linux client always enforces the supported operations locally.
export interface StationOs {
  snapshot?: unknown;
  policyRgbReady?: boolean;
}
export function linuxMode(station?: StationOs) {
  const snapshot = station?.snapshot;
  if (!snapshot || typeof snapshot !== 'object' || !('os' in snapshot)) return null;
  const os = snapshot.os;
  if (typeof os !== 'string' || !os.includes(' · Linux ')) return null;
  return os.endsWith(' · без окна') ? 'headless' : 'desktop';
}
export function linuxGuestAi(station: StationOs) {
  const snapshot = station.snapshot;
  if (
    linuxMode(station) !== 'desktop' ||
    !snapshot ||
    typeof snapshot !== 'object' ||
    !('agentVersion' in snapshot)
  )
    return false;
  return (
    versionParts(snapshot.agentVersion)?.[0] === 1 &&
    supportsVersion(snapshot.agentVersion, minimum.linuxAgent)
  );
}
export function linuxLighting(station: StationOs) {
  const snapshot = station.snapshot;
  return (
    !!linuxMode(station) &&
    station.policyRgbReady === true &&
    !!snapshot &&
    typeof snapshot === 'object' &&
    'linuxLightingCommands' in snapshot &&
    snapshot.linuxLightingCommands === true
  );
}
export const openRgbSetup =
  'Linux · запустите SDK Server в OpenRGB на 127.0.0.1:6742. Поддерживаются платы MSI и мыши Logitech.';
export function linuxLabel(station: StationOs) {
  const mode = linuxMode(station);
  return mode === 'desktop' ? 'Linux · с окном' : mode === 'headless' ? 'Linux · терминал' : null;
}
export function linuxIssue(station: StationOs, kind: string) {
  const mode = linuxMode(station);
  if (!mode || kind === commandId.Inventory) return null;
  if (kind === commandId.RgbPc || kind === commandId.RgbMouse)
    return linuxLighting(station)
      ? null
      : 'Для OpenRGB обновите агент Linux до ' + minimum.linuxAgent + ' или новее';
  if (kind === 'toast' || kind === commandId.AgentFullscreen)
    return mode === 'headless' ? 'Агент Linux запущен без окна' : null;
  return kind === 'center' ? 'Блокировка ввода недоступна на Linux' : 'Эта команда недоступна на Linux';
}
