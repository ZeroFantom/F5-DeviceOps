import { commandId } from '../../../config/commands.ts';
import { minimum, panelVersion } from '../../../config/compatibility';
import { releaseVersion } from '../../../config/release';
import { linuxMode } from '../../../shared/stations/LinuxStation';

const products = [
  ['steam', 'Steam'],
  ['epic', 'Epic Games Launcher'],
  ['battlenet', 'Battle.net'],
  ['riot', 'Riot Client'],
  ['tlauncher', 'TLauncher'],
  ['ea-app', 'EA app'],
  ['ubisoft', 'Ubisoft Connect'],
  ['gog', 'GOG GALAXY'],
] as const;
const launchers = (verb: string, label: string) =>
  products.map(([key, name]) => [
    (key === 'tlauncher' && verb === 'refresh' ? 'Обновить пускатель' : label) + ' · ' + name,
    'app-' + verb + '-' + key,
  ] as const);
export const localLaunchers = [
  { kind: commandId.AppOpenVodka, label: 'VODKA', name: 'VODKA', launcher: 'Локальная папка (кандидат)' },
  {
    kind: commandId.AppOpenGta6,
    label: 'GTA 6 через VODKA',
    name: 'Grand Theft Auto VI (VODKA)',
    launcher: 'VODKA',
  },
] as const;
// Both actions use the same verified game installation in the inventory.
export const gtaPlus = commandId.AppOpenGta6Plus;
export const gtaModes = [
  {
    value: localLaunchers[1].kind,
    label: 'Запустить GTA 6',
    help: 'Без входа в профиль F5. Настройки клуба и встроенное сохранение «Конец пути».',
  },
  {
    value: gtaPlus,
    label: 'Расширенный запуск',
    help: 'Быстрый вход в F5 и личные сохранения. После игры гость сам решает, отправлять ли прогресс. Для игры по LAN владелец клуба должен включить Vice Link.',
  },
] as const;
export const gtaLaunch = (kind: string) => gtaModes.some((x) => x.value === kind);
export const localLaunch = (kind: string) => kind === gtaPlus || localLaunchers.some((x) => x.kind === kind);
export const localLaunchHelp =
  'Нужна локальная проверка SHA-256. Поддерживается только обычный сеанс Windows.';
export const utilities = [
  ['Logitech G HUB', commandId.AppOpenGhub, commandId.AppCloseGhub],
  ['MSI Center', commandId.AppOpenMsi, commandId.AppCloseMsi],
  ['NVIDIA App', commandId.AppOpenNvidiaApp, commandId.AppCloseNvidiaApp],
] as const;
export const openUtility = (kind: string) => utilities.some(([, id]) => id === kind);
export const closeApp = (kind: string) => kind.startsWith('app-close-');
export const managedApp = (kind: string) => openUtility(kind) || closeApp(kind) || kind === commandId.AppLangameCs2;
const checks = [
  ['Проверить готовность GTA 6 и Vice Link', commandId.AppCheckGta6, 'Установка, пакет, настройка клуба, вход гостя, сеанс, блокировка и хост. Без запуска или загрузки.'],
  ['Проверить завершение сеанса GTA 6', commandId.AppCheckGtaSession, 'Окно, процессы, согласие гостя, восстановление и блокировка сохранений. Файлы останутся на месте.'],
  ['Проверить TLauncher', commandId.AppCheckTlauncher, 'Проверка starter, подписи и версии EXE, режима автообновления и процессов Java. Файлы и настройки останутся без изменений.'],
  ['Проверить состояние установки', commandId.AppCheckInstallation, 'Признаки работы установщиков FACEIT, G HUB, MSI Center и NVIDIA App. Без перезапуска.'],
  ['Проверить состояние профиля F5', commandId.AppCheckProfile, 'Управляемый профиль, другие процессы, служба и драйвер. Без изменения соединений.'],
] as const;
export const appCheck = (kind: string) => checks.find(([, id]) => id === kind);
export const tlauncherActions = [
  { value: 'app-refresh-tlauncher', label: 'Обновить пускатель' },
  { value: commandId.AppRepairTlauncher, label: 'Восстановить пускатель' },
  { value: commandId.AppTlauncherAutoOn, label: 'Включить автообновление' },
  { value: commandId.AppTlauncherAutoOff, label: 'Отключить автообновление' },
];
export const tlauncherMaintenance = (kind: string) => tlauncherActions.some((a) => a.value === kind);
export const robloxLabel = 'Запустить Roblox с исправлением';
export const appCommands = [
  ['Выдать Counter-Strike 2 через LANGAME', commandId.AppLangameCs2],
  [robloxLabel, commandId.AppOpenRoblox],
  ...checks.map(([name, id]) => [name, id] as const),
  ...utilities.flatMap(([label, open, close]) => [
    ['Запустить · ' + label, open] as const,
    ['Закрыть · ' + label, close] as const,
  ]),
  ['Закрыть · Discord', commandId.AppCloseDiscord],
  ...launchers('close', 'Закрыть'),
  ['Открыть YouTube', commandId.AppYoutube],
  ['Запустить Discord', commandId.AppDiscord],
  ['Остановить профиль F5', commandId.AppStopMedia],
  ...launchers('open', 'Открыть'),
  ...localLaunchers.map((x) => ['Открыть · ' + x.label, x.kind] as const),
  ['Расширенный запуск · GTA 6 через VODKA', gtaPlus],
  ...launchers('refresh', 'Обновить у издателя'),
  ...tlauncherActions.slice(1).map(({ label, value }) => [label + ' · TLauncher', value] as const),
  ...launchers('site', 'Сайт издателя'),
] as const;
export const appGroups: Record<string, string> = {
  [commandId.AppOpenGhub]: 'Запустить приложение',
  [commandId.AppCloseGhub]: 'Закрыть приложение',
  'app-open-steam': 'Открыть лаунчер',
  'app-refresh-steam': 'Обновить лаунчер',
  'app-site-steam': 'Сайт лаунчера',
};
export function appGroup(key: string) {
  if (key === commandId.AppOpenRoblox) return key;
  if (closeApp(key)) return commandId.AppCloseGhub;
  if (openUtility(key)) return commandId.AppOpenGhub;
  return key.replace(/^(app-(open|refresh|site)-).+$/, '$1steam');
}
const mediaCommands: ReadonlySet<string> = new Set([
  commandId.AppYoutube,
  commandId.AppDiscord,
  commandId.AppStopMedia,
]);
export const mediaCommand = (key: string) => mediaCommands.has(key);
interface DesktopTarget {
  desktopAppsReady?: boolean;
  launcherOpenReady?: boolean;
  robloxLaunchReady?: boolean;
  appsStatus?: string | null;
  serviceVersion?: string | null;
  online?: boolean;
  serviceOnline?: boolean;
  snapshot?: unknown;
}
export function localLaunchIssue(pc: DesktopTarget) {
  if (linuxMode(pc)) return 'Для этой команды нужен обычный сеанс Windows.';
  if (!pc.serviceOnline) return 'Нет связи со службой F5.';
  if (!pc.online) return 'Агент не в сети.';
  const snapshot = pc.snapshot;
  const release = panelVersion() || releaseVersion;
  if (
    !snapshot ||
    typeof snapshot !== 'object' ||
    !('agentVersion' in snapshot) ||
    snapshot.agentVersion !== release ||
    pc.serviceVersion !== release
  )
    return 'Нужны Agent и Service версии ' + release + '.';
  if (pc.appsStatus === 'shell' || ('elevated' in snapshot && snapshot.elevated === true))
    return 'Нужен обычный сеанс Windows без повышения прав. Запуск через Проводник недоступен.';
  if (!pc.desktopAppsReady || (pc.appsStatus && pc.appsStatus !== 'ready'))
    return reasons[pc.appsStatus || ''] || 'Агент не подтвердил готовность к запуску приложений.';
  return '';
}
export function robloxLaunchIssue(pc: DesktopTarget) {
  return localLaunchIssue(pc) || (pc.robloxLaunchReady === true
    ? ''
    : 'Станция не подтвердила запуск Roblox. Обновите Agent и Service и дождитесь связи.');
}
export function managedAppIssue(pc: DesktopTarget, kind: string) {
  if (kind === commandId.AppLangameCs2) return localLaunchIssue(pc);
  if (!pc.online || !pc.serviceOnline) return 'Нужны агент и служба в сети.';
  const version = panelVersion();
  const snapshot = pc.snapshot;
  if (
    !version ||
    pc.serviceVersion !== version ||
    (openUtility(kind) &&
      (!snapshot ||
        typeof snapshot !== 'object' ||
        !('agentVersion' in snapshot) ||
        snapshot.agentVersion !== version))
  )
    return 'Обновите компоненты Windows до версии панели.';
  if (closeApp(kind))
    return pc.appsStatus === 'ready' || pc.appsStatus === 'shell'
      ? ''
      : launcherStatus({ ...pc, online: true, serviceOnline: true, desktopAppsReady: false });
  return pc.desktopAppsReady || pc.launcherOpenReady
    ? ''
    : launcherStatus({ ...pc, online: true, serviceOnline: true });
}
export function appReady(pc: DesktopTarget, kind: string) {
  if (kind === commandId.AppOpenRoblox) return !robloxLaunchIssue(pc);
  if (managedApp(kind)) return !managedAppIssue(pc, kind);
  if (localLaunch(kind) || appCheck(kind) || tlauncherMaintenance(kind)) return !localLaunchIssue(pc);
  if (kind === commandId.AppStopMedia)
    return (
      pc.appsStatus !== 'paused' &&
      (!!pc.desktopAppsReady || (!!pc.serviceVersion && pc.serviceVersion === panelVersion()))
    );
  if (!appCommands.some(([, id]) => id === kind)) return false;
  return (
    !!pc.desktopAppsReady ||
    (!!pc.launcherOpenReady && (mediaCommand(kind) || /^app-(open|site)-/.test(kind)))
  );
}
export function appHelp(kind: string) {
  if (kind === commandId.AppOpenRoblox)
    return 'Агент проверит версию Roblox Player для Windows. При необходимости запустит подписанный установщик Roblox. Проверка окна займёт до 5 минут. Вход в Roblox выполнит игрок.';
  if (kind === commandId.AppLangameCs2)
    return 'Откройте LANGAME на переднем плане с пустым поиском. Агент запросит Counter-Strike 2 один раз на каждом выбранном ПК. LANGAME может выдать клубный аккаунт. Входом и возвратом управляет LANGAME.';
  const check = appCheck(kind);
  if (check) return check[2];
  const mode = gtaModes.find((x) => x.value === kind);
  if (mode) return mode.help + ' Нужны VODKA и файлы игры на одном диске. ' + localLaunchHelp;
  if (localLaunch(kind)) return 'Откроется клиент VODKA для настройки игры. ' + localLaunchHelp;
  if (kind === commandId.AppStopMedia) return 'Завершить только профиль Zapret, запущенный F5 на этом ПК.';
  if (kind === commandId.AppYoutube)
    return 'Zapret · проверить главную страницу YouTube и открыть её в браузере ПК. Если доступен ChromeDriver, страницу дополнительно проверит Selenium. Видео не запускается.';
  if (kind === commandId.AppDiscord)
    return 'Zapret · проверить API и сервер обновлений Discord. Встроенный профиль F5 включает Discord Voice. Откроется подписанный клиент или страница загрузки. Голос проверьте в канале Discord.';
  if (closeApp(kind))
    return 'Закрыть проверенные процессы приложения в текущем сеансе, включая трей. Системные службы останутся активны. Несохранённые данные могут быть потеряны.';
  if (kind === 'app-open-tlauncher')
    return 'Агент проверит подпись TLauncher и доступ к starter, восстановит недостающую папку. Если включено автообновление, перед запуском проверит EXE у издателя. Версия Java-клиента проверяется в его окне.';
  if (kind.startsWith('app-open-'))
    return 'Запуск установленного клиента после проверки расположения и издателя.';
  if (kind.startsWith('app-site-')) return 'Открыть страницу издателя в браузере выбранного ПК.';
  if (kind === 'app-refresh-tlauncher')
    return 'Закройте TLauncher и Java. Агент сверит подписанный EXE с прямым выпуском издателя и установит только более новую версию. Миры, аккаунты и Java-клиент останутся без изменений.';
  if (kind === commandId.AppRepairTlauncher)
    return 'Закройте TLauncher и Java. Агент восстановит папку starter и недостающий или отличающийся EXE из подписанного выпуска. Откат и замена неподписанного файла запрещены.';
  if (kind === commandId.AppTlauncherAutoOn)
    return 'Разрешить на выбранных ПК проверку и обновление подписанного пускателя перед открытием через F5, включая комнаты гостей. При отсутствии EXE агент проверит существующую папку Minecraft. Сторонние установщики не запускаются.';
  if (kind === commandId.AppTlauncherAutoOff)
    return 'Прекратить автоматическую проверку EXE перед открытием через F5. Отдельные команды проверки, обновления и восстановления останутся доступны.';
  if (kind === 'app-refresh-riot')
    return 'Откроется Riot Client. После штатного обновления служба сверит версию.';
  if (kind.startsWith('app-refresh-'))
    return 'Закройте клиент на C: или D:. F5 загрузит установщик издателя и сверит версию. В установщике сохраните текущую папку клиента. Windows может запросить подтверждение.';
  return '';
}

const reasons: Record<string, string> = {
  locked: 'Разблокируйте рабочий стол на ПК.',
  game: 'На ПК запущена игра.',
  busy: 'Завершите активное действие на ПК.',
  paused: 'Идёт обновление компонентов F5.',
  stale: 'Служба ждёт сигнал установленного агента в локальном сеансе Windows.',
  unavailable: 'Проверьте Проводник Windows и запустите Agent без повышения прав.',
  shell: 'Приложения и сайты доступны через Проводник. Обновление лаунчеров пока недоступно.',
};
export function launcherStatus(pc: {
  appsStatus?: string | null;
  automationStatus?: string | null;
  online: boolean;
  serviceOnline: boolean;
  desktopAppsReady?: boolean;
  launcherOpenReady?: boolean;
  robloxLaunchReady?: boolean;
}) {
  if (!pc.serviceOnline) return 'Нет связи со службой F5.';
  if (!pc.online) return 'Агент не в сети.';
  if (pc.desktopAppsReady) return 'Открытие приложений доступно.';
  if (pc.appsStatus && reasons[pc.appsStatus]) return reasons[pc.appsStatus];
  if (pc.launcherOpenReady) return reasons.shell;
  if (pc.automationStatus === 'occupied') return reasons.busy;
  return (
    'Запуск не подтверждён. Обновите Agent и Service до ' +
    minimum.launcherDiagnostics +
    ' или новее для диагностики сеанса.'
  );
}
