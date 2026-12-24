import { releaseVersion, stableVersions } from './release.ts';

/** Минимальные версии отдельных возможностей. Выпуск новой панели их не меняет. */
export const minimum = {
  silentRestart: '1.1.7',
  rgbSdk: '1.1.16',
  noticeDuration: '1.1.18',
  linuxAgent: '1.1.24',
  boardAndMemory: '1.1.26',
  launcherDiagnostics: '1.1.27',
  combinedZapret: '1.1.34',
  discordGateway: '1.1.43',
} as const;

/** Версия публикации содержит три компонента. Номер сборки Windows допустим только явно. */
export function versionParts(value: unknown, windowsBuild = false): number[] | null {
  if (typeof value !== 'string') return null;
  const parts = value.split('.');
  if (parts.length !== 3 && !(windowsBuild && parts.length === 4)) return null;
  if (!parts.every((part) => /^(0|[1-9]\d{0,4})$/.test(part))) return null;
  return parts.slice(0, 3).map(Number);
}

/** Возвращает null при неполном отчёте. Неизвестная версия не подтверждает совместимость. */
export function compareVersions(actual: unknown, expected: string, windowsBuild = false): number | null {
  const a = versionParts(actual, windowsBuild),
    b = versionParts(expected);
  if (!a || !b) return null;
  return a[0] - b[0] || a[1] - b[1] || a[2] - b[2];
}

export function supportsVersion(actual: unknown, required: string, windowsBuild = false): boolean {
  const comparison = compareVersions(actual, required, windowsBuild);
  return comparison !== null && comparison >= 0;
}

/** Управление контроллером доступно только для выпусков из серверного списка совместимости. */
export function supportsLighting(agent: unknown, panel: string | undefined): boolean {
  return (
    panel === releaseVersion &&
    typeof agent === 'string' &&
    stableVersions.includes(agent) &&
    supportsVersion(agent, minimum.boardAndMemory)
  );
}

/** Данные из HTML позволяют распознать несовпадение страницы и установленного JS. */
export function panelVersion(): string | undefined {
  return document.documentElement.dataset.release;
}
