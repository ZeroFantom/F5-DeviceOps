import { minimum, supportsVersion, versionParts } from '../../../config/compatibility.ts';
import type { Pc } from '../types';

/** Explain mixed Service versions without implying all stations can verify the Gateway. */
export function zapretChecks(targets: readonly Pick<Pc, 'serviceVersion'>[]) {
  const counts = { legacy: 0, combined: 0, gateway: 0, unknown: 0 };
  for (const pc of targets) {
    const version = pc.serviceVersion;
    if (!versionParts(version)) counts.unknown++;
    else if (!supportsVersion(version, minimum.combinedZapret)) counts.legacy++;
    else if (!supportsVersion(version, minimum.discordGateway)) counts.combined++;
    else counts.gateway++;
  }
  const notes: string[] = [];
  function add(count: number, message: string) {
    if (!count) return;
    const prefix =
      targets.length === 1
        ? targets[0].serviceVersion
          ? 'Служба ' + targets[0].serviceVersion + '. '
          : ''
        : count + ' из ' + targets.length + ' ПК · ';
    notes.push(prefix + message);
  }
  add(
    counts.gateway,
    'На одном ALT служба проверит ответ шлюза Discord (WebSocket HELLO), доступ к обновлениям Discord и главной странице YouTube.',
  );
  add(
    counts.combined,
    'Discord и YouTube проверяются на одном ALT без подтверждения ответа шлюза по WebSocket.',
  );
  add(counts.legacy, 'Старая служба может выбрать ALT только по Discord, без проверки YouTube.');
  add(counts.unknown, 'Версия службы неизвестна. Набор проверок не подтверждён.');
  if (counts.legacy || counts.combined || counts.unknown)
    notes.push('Для проверки WebSocket обновите службу до ' + minimum.discordGateway + ' или новее.');
  notes.push(
    'Проверяются только разрешённые в клубе сервисы. Приложения не открываются. Вход в Discord и голосовая связь не проверяются.',
  );
  return notes.join(' ');
}
