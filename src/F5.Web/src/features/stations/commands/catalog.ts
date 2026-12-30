import { elevatedUpdates } from '../../../config/updateKinds';
import { commandId } from '../../../config/commands.ts';
import { openDevice, signalMode } from './special';
import { appCommands, appGroup, appGroups } from './DesktopApps';

export const keyboardService: ReadonlySet<string> = new Set([
  commandId.UpdateKeyboardCheck,
  commandId.UpdateKeyboardCache,
  commandId.UpdateKeyboardInstall,
]);
export const keyboardColors: ReadonlySet<string> = new Set([
  commandId.RgbKeyboardPersist,
  commandId.RgbKeyboard,
  commandId.RgbKeyboardRestore,
]);
export const usbOptions = [
  { value: commandId.UsbReconnectHeadset, label: 'Гарнитура' },
  { value: commandId.UsbReconnectMouse, label: 'Мышь' },
  { value: commandId.UsbReconnectKeyboard, label: 'Клавиатура' },
] as const;
export const usbKinds = new Set<string>(usbOptions.map((x) => x.value));
export const usbTitle = 'Переподключить USB';
export const usbScope =
  'Служба по очереди переподключит все подходящие устройства выбранного типа на этом ПК (до трёх). Перед каждым следующим она проверит, что предыдущее снова доступно.';
export const usbWarning =
  'Windows удалит узел каждого устройства и заново обнаружит его. Пакеты драйверов сохранятся, ПК не перезагрузится.';
/** Identifiers are part of the wire contract. Command grouping changes only the UI. */
export const commands = [
  ...appCommands,
  ['Проверить Chrome и Selenium', commandId.ChromeCheck],
  ['Проверить загрузку Steam', commandId.ChromeCheckSteam],
  ['Проверить загрузку Discord', commandId.ChromeCheckDiscord],
  ['Проверить загрузку YouTube', commandId.ChromeCheckYoutube],
  ['Проверить SSH, BIOS и WoL', commandId.PreparationRecheck],
  ['Закрыть процесс', 'process-close'],
  ...usbOptions.map(({ value, label }) => [usbTitle + ' · ' + label, value] as const),
  ['Обновить инвентаризацию', commandId.Inventory],
  ['Проверка устройств через сайты', commandId.DeviceTest],
  ['Локальная диагностика периферии', commandId.DeviceTestLocal],
  ['Открыть агент', commandId.AgentFullscreen],
  ['Диагностика Windows', commandId.FixWindowsDiagnose],
  ['SMART', commandId.FixStorageHealth],
  ['BCD / EFI / WinRE', commandId.FixBootDiagnose],
  ['Диагностика Apex', commandId.FixApexDiagnose],
  ['Диагностика сети игр', commandId.FixGameNetworkDiagnose],
  ['Подготовка проверенного пакета Zapret', commandId.FixNetworkStageZapret],
  ['Запустить Zapret', commandId.FixApexNetwork],
  ['Перезапустить утверждённый профиль Zapret', commandId.FixApexNetworkRestart],
  ['Zapret → WARP', commandId.FixApexWarp],
  ['CHKDSK · чтение', commandId.FixWindowsChkdskRead],
  ['SFC · проверка', commandId.FixWindowsSfcVerify],
  ['DISM · быстрая проверка', commandId.FixWindowsDismCheck],
  ['DISM · полная проверка', commandId.FixWindowsDismScan],
  ['DISM · восстановление', commandId.FixWindowsDismRestore],
  ['SFC · восстановление', commandId.FixWindowsSfcRepair],
  ['Остановить Zapret', commandId.NetworkStopZapret],
  ['Отключить WARP', commandId.NetworkStopWarp],
  ['Отключить WARP и остановить Zapret', commandId.NetworkStopBoth],
  ['Восстановить FACEIT AC', commandId.FixFaceitAc],
  ['Проверка ПО', commandId.UpdateSoftwareScan],
  ['Проверка NVIDIA', commandId.UpdateNvidiaCheck],
  ['Обновление драйвера NVIDIA', commandId.UpdateNvidiaDriver],
  ['Обновление NVIDIA App', commandId.UpdateNvidiaApp],
  ['Обновление G HUB', commandId.UpdateGhub],
  ['Обслужить Steam', 'update-launcher-steam'],
  ['Обслужить Epic Games Launcher', 'update-launcher-epic'],
  ['Обслужить Riot Client', 'update-launcher-riot'],
  ['Обслужить Battle.net', 'update-launcher-battlenet'],
  ['Обслужить TLauncher', 'update-launcher-tlauncher'],
  ['Обслужить EA app', 'update-launcher-ea-app'],
  ['Обслужить Ubisoft Connect', 'update-launcher-ubisoft'],
  ['Обслужить GOG GALAXY', 'update-launcher-gog'],
  ['Защитить данные Chrome и Edge', commandId.FixBrowserPrivacy],
  ['Откатить защиту Chrome и Edge', commandId.FixBrowserPrivacyRollback],
  ['Гостевая приватность', commandId.BrowserOverrides],
  ['Подсветка ПК', commandId.RgbPc],
  ['Подсветка платы', commandId.RgbMsiBoard],
  ['Подсветка памяти', commandId.RgbMsiDram],
  ['Подсветка мыши', commandId.RgbMouse],
  ['Подсветка клавиатуры', commandId.RgbKeyboardPersist],
  ['Временный цвет', commandId.RgbKeyboard],
  ['Вернуть эффект клавиатуры', commandId.RgbKeyboardRestore],
  ['Проверить клавиатуру', commandId.UpdateKeyboardCheck],
  ['Загрузить пакеты в кэш', commandId.UpdateKeyboardCache],
  ['Установить Redragon 2.0', commandId.UpdateKeyboardInstall],
  ['Установить библиотеки подсветки', commandId.UpdateRgbSdk],
  ['Включить SignalRGB', commandId.RgbSignalOn],
  ['Выключить SignalRGB', commandId.RgbSignalOff],
  ['Яркость SignalRGB', commandId.RgbSignalBrightness],
  ['Цвет устройства OpenRGB', openDevice],
  ['G HUB · настройки по умолчанию', commandId.RgbSetupGhub],
  ['MSI Center · настройка Mystic Light', commandId.RgbSetupMsi],
  ['Перезагрузка', commandId.RestartPc],
  ['Перезагрузка в UEFI', commandId.RestartFirmware],
] as const;
/** These read-only tasks can be prepared from history. Never reuse job IDs, payloads or approvals. */
export const diagnosticShortcuts = [
  ['После замены USB', commandId.Inventory],
  ['Проверить игровые сайты', commandId.FixGameNetworkDiagnose],
  ['Проверить диски', commandId.FixStorageHealth],
] as const;
export const repeatableDiagnostics: ReadonlySet<string> = new Set([
  ...diagnosticShortcuts.map(([, kind]) => kind),
  commandId.PreparationRecheck,
  commandId.FixWindowsDiagnose,
  commandId.FixBootDiagnose,
  commandId.FixApexDiagnose,
  commandId.UpdateSoftwareScan,
]);
export const servicing: ReadonlySet<string> = new Set([
  commandId.FixWindowsChkdskRead,
  commandId.FixWindowsSfcVerify,
  commandId.FixWindowsDismCheck,
  commandId.FixWindowsDismScan,
  commandId.FixWindowsDismRestore,
  commandId.FixWindowsSfcRepair,
]);
export const preparationNotice =
  'Проверка подготовки назначена. Результат появится в карточке ПК на вкладке «История команд».';
export const networkFix: ReadonlySet<string> = new Set([
  commandId.FixApexNetwork,
  commandId.FixApexNetworkRestart,
  commandId.FixApexWarp,
]);
export const vendorUpdates = elevatedUpdates;
/** Сводит варианты одной команды к общей позиции в каталоге, сохраняя исходный ключ отправки. */
export function representative(key: string) {
  if (keyboardColors.has(key)) return commandId.RgbKeyboardPersist;
  if (keyboardService.has(key)) return commandId.UpdateKeyboardCheck;
  if (signalMode.has(key)) return commandId.RgbSignalOn;
  if (key === commandId.FixBrowserPrivacyRollback) return commandId.FixBrowserPrivacy;
  if (usbKinds.has(key)) return usbOptions[0].value;
  if (key.startsWith('network-stop-')) return commandId.NetworkStopZapret;
  if (key.startsWith('app-')) return appGroup(key);
  if (networkFix.has(key)) return commandId.FixApexNetwork;
  if (key.startsWith('update-launcher-')) return 'app-refresh-steam';
  if (vendorUpdates.has(key)) return commandId.UpdateGhub;
  return key === commandId.RestartFirmware ? commandId.RestartPc : key;
}
export const groupTitles: Record<string, string> = {
  ...appGroups,
  [commandId.RgbKeyboardPersist]: 'Подсветка клавиатуры',
  [commandId.UpdateKeyboardCheck]: 'Обслуживание Redragon',
  [commandId.RgbSignalOn]: 'SignalRGB',
  [commandId.FixBrowserPrivacy]: 'Защита Chrome и Edge',
  [usbOptions[0].value]: usbTitle,
  [commandId.NetworkStopZapret]: 'Отключение Zapret и WARP',
  [commandId.FixApexNetwork]: 'Zapret и WARP',
  [commandId.UpdateGhub]: 'G HUB и NVIDIA',
};
export const commandCards = commands
  .filter(([, key]) => representative(key) === key)
  .map(([label, key]) => [groupTitles[key] || label, key] as const);
export const groupSearch = Object.fromEntries(
  Object.keys(groupTitles).map((k) => [
    k,
    commands
      .filter(([, key]) => representative(key) === k)
      .flat()
      .join(' '),
  ]),
);
export const names = new Map<string, string>(commands.map(([label, kind]) => [kind, label]));
groupSearch[commandId.AppOpenRoblox] = 'Роблокс фикс восстановление Player';
groupSearch[commandId.RgbMsiBoard] = 'OpenRGB MSI Center Mystic Light MB материнская плата FlaUI';
groupSearch[commandId.RgbMsiDram] = 'OpenRGB PawnIO MSI Center Mystic Light DRAM оперативная память FlaUI';
groupSearch[commandId.RgbMouse] = 'G HUB Logitech SDK мышь';
groupSearch[commandId.RgbKeyboardPersist] += ' Redragon USB UCAL PRO MAX клавиатура';
// Historical jobs can still refer to the former controller-specific commands.
names.set(commandId.RgbOpenrgbPc, 'Подсветка ПК');
names.set(commandId.RgbOpenrgbBoard, 'Подсветка платы');
names.set(commandId.RgbOpenrgbDram, 'Подсветка памяти');
names.set(commandId.RgbOpenrgbBoth, 'Подсветка платы и памяти');
names.set(commandId.RgbMsiBoth, 'Подсветка платы и памяти');
names.set(commandId.UpdateRgbSdk, 'Библиотеки подсветки');
names.set(commandId.UpdateKeyboardCheck, 'Проверка клавиатуры и ПО Redragon');
names.set(commandId.UpdateKeyboardCache, 'Загрузка пакетов клавиатуры в кэш');
names.set(commandId.UpdateKeyboardInstall, 'Установка ПО Redragon · UCAL и ELF K649PY-RGB');
names.set(commandId.RgbKeyboard, 'Временный цвет клавиатуры');
names.set(commandId.RgbKeyboardRestore, 'Возврат эффекта клавиатуры');
export const browsers = [
  ['all', 'Все браузеры'],
  ['edge', 'Microsoft Edge'],
  ['yandex', 'Яндекс Браузер'],
  ['firefox', 'Firefox'],
  ['chrome', 'Google Chrome'],
] as const;
for (const [key, label] of browsers) {
  names.set('browser-' + key + '-force', label + ' · принудительное инкогнито');
  names.set('browser-' + key + '-normal', label + ' · обычный режим');
}
export const jobStates: Record<string, string> = {
  'release-applying': 'На ПК устанавливается обновление F5',
  'queue-failed': 'Ошибка при постановке задания в очередь',
  skipped: 'Пропущено',
  'region-blocked': 'Для внешнего IP не подтверждён регион Россия',
  queued: 'В очереди',
  sent: 'Команда передана',
  uncertain: 'Результат не подтверждён',
  delivered: 'Выполняется',
  unknown: 'Задание отсутствует в истории',
  stale: 'Нет свежих данных о выполнении',
  completed: 'Завершено',
  failed: 'Ошибка',
  declined: 'Отклонено',
  expired: 'Истекло',
  cancelled: 'Отменено',
  busy: 'Занят',
  offline: 'Не в сети',
  'service-offline': 'Служба не в сети',
  'old-service': 'Требуется совместимая служба',
  'old-agent': 'Обновите агент',
  'automation-not-ready': 'FlaUI не готов',
  'not-ready': 'Обслуживание недоступно',
  'firmware-unavailable': 'Вход в UEFI не подтверждён',
  'network-profile-not-ready': 'Нет проверенного профиля Zapret на ПК или пакета клуба на сервере',
  'warp-profile-not-ready': 'Проверьте пакеты Zapret и WARP в network-profiles на сервере',
  'not-found': 'ПК не найден',
  'admin-required': 'Нужен администратор',
};
