export type RouteLink = readonly [id: string, label: string, icon: string];
// Canonical task destinations. Station subviews keep their old URL and component
// identity, so moving between selection, commands and policy retains the scope.
export const routeGroups: [string, RouteLink[]][] = [
  [
    'Работа с ПК',
    [
      ['stations', 'Рабочие станции', 'Monitor'],
      ['commands', 'Действия на ПК', 'Terminal'],
      ['club', 'Настройки клуба', 'Settings2'],
    ],
  ],
  [
    'Контроль',
    [
      ['hardware', 'Проблемы и логи', 'Activity'],
      ['traffic', 'Сеть клуба', 'Network'],
      ['parts', 'Инвентаризация', 'Cpu'],
      ['analytics', 'Аналитика', 'ChartNoAxesCombined'],
    ],
  ],
  [
    'Сервисы',
    [
      ['guests', 'Гости', 'Users'],
      ['ai', 'Помощник ИИ', 'MessagesSquare'],
      ['admin', 'Администрирование', 'ShieldCheck'],
    ],
  ],
];
export const routeSections: Record<string, RouteLink[]> = {
  ai: [
    ['ai', 'Админский AI', 'Settings2'],
    ['guestai', 'Гостевой AI', 'Users'],
  ],
  hardware: [
    ['hardware', 'Что проверить', 'Gauge'],
    ['incidents', 'Инциденты', 'TriangleAlert'],
    ['events', 'Журнал событий', 'FileClock'],
    ['diagnostics', 'Диагностика', 'Activity'],
    ['operations', 'Операции', 'ClipboardList'],
  ],
  guests: [
    ['guests', 'Профили гостей', 'Users'],
    ['guestmode', 'Гостевой режим', 'Settings2'],
    ['tickets', 'Обращения гостей', 'LifeBuoy'],
    ['gamerooms', 'Игровые комнаты', 'PanelsTopLeft'],
  ],
  traffic: [
    ['traffic', 'Трафик и адаптеры', 'ChartNoAxesCombined'],
    ['segments', 'Шлюзы и нагрузка', 'Waypoints'],
    ['network', 'Поиск в LAN', 'RadioTower'],
  ],
  deployment: [
    ['deployment', 'Первое подключение', 'Download'],
    ['remote', 'Удалённая установка', 'HardDriveDownload'],
    ['releases', 'Обновления F5', 'ClipboardList'],
  ],
};
export const routeActions: RouteLink[] = [
  ['commands', 'Команды', 'Terminal'],
  ['rollout', 'Политики', 'Layers'],
  ['desktop', 'Рабочий стол', 'Monitor'],
  ['studio', 'Сценарии', 'Workflow'],
];
export const routeSettings: Record<string, RouteLink[]> = {
  club: [
    ['groups', 'Группы и зоны', 'Layers'],
    ['pin', 'PIN-доступ', 'Shield'],
    ['policies', 'Браузеры и сайты', 'AppWindow'],
  ],
  admin: [
    ['staff', 'Администраторы', 'Users'],
    ['deployment', 'Развёртывание F5', 'Download'],
    ['storage', 'Хранилище', 'FolderClosed'],
    ['telegram', 'Telegram', 'Send'],
    ['langame-vpn', 'VPN LANGAME', 'Network'],
    ['api', 'Документация API', 'ScrollText'],
  ],
};
export const routeLinks: RouteLink[] = [
  ['webrules', 'Правила сайтов', 'AppWindow'],
  ['stations?view=policies&policy=check', 'Проверка правил', 'CircleCheckBig'],
  ['stations?view=policies&policy=downloads', 'Читы в загрузках', 'ServerCog'],
  ['compare', 'Сравнение ПК', 'Activity'],
];
const pages = routeGroups.flatMap(([, items]) => items);
const children = [...routeActions, ...Object.values(routeSettings).flat(), ...Object.values(routeSections).flat(), ...routeLinks];
const parents = new Map(pages.map(([id]) => [id, id]));
for (const [parent, tabs] of Object.entries({ ...routeSections, ...routeSettings, commands: routeActions }))
  for (const [id] of tabs) parents.set(id, parent);
parents.set('remote', 'admin');
parents.set('releases', 'admin');
parents.set('webrules', 'club');
parents.set('compare', 'analytics');
const views = new Set(['commands', 'rollout', 'desktop', 'groups', 'pin', 'policies']);
/** Формирует ссылку на раздел с сохранением общего контекста управления станциями. */
export function fragment(id: string) {
  return views.has(id) ? 'stations?view=' + id : id;
}
export const isFleetRoute = (id: string) => views.has(id) || ['stations', 'webrules', 'club'].includes(id);
/** Преобразует текущий адрес и устаревшие ссылки в поддерживаемый маршрут. */
export function parseHash(hash: string) {
  const [id, query] = hash.replace(/^#/, '').split('?', 2);
  return { id, params: new URLSearchParams(query) };
}

export function getRoute(hash = location.hash) {
  const { id, params } = parseHash(hash);
  if (id === 'stations') return views.has(params.get('view') || '') ? params.get('view')! : 'stations';
  if (id === 'assets' || id === 'guestcatalog') return 'studio';
  if (id === 'acceptance') return 'deployment';
  if (id === 'adminai' || id === 'aisettings') return 'ai';
  if (id === 'deployment' && params.get('pc')) return 'remote';
  return parents.has(id) && !views.has(id) ? id : 'stations';
}
export const parentOf = (route: string) => parents.get(route) ?? 'stations';
/** Выбирает название страницы или активной вложенной настройки для заголовка. */
export function titleOf(route: string) {
  const key = route === 'webrules' ? 'policies' : route === 'remote' || route === 'releases' ? 'deployment' : route;
  if (routeSettings[parentOf(key)] || ['compare', 'studio'].includes(key)) {
    const child = children.find(([id]) => id === key);
    if (child) return child[1];
  }
  return pages.find(([id]) => id === parentOf(route))?.[1] ?? 'F5 DeviceOps';
}
/** Объединяет совпадающие адреса разделов и вкладок в одну строку поиска. */
export function searchIndex(descriptions: Record<string, string>) {
  const index = new Map<string, { id: string; label: string; group: string; description: string }>();
  for (const [id, label] of [...pages, ...children]) {
    const target = fragment(id);
    const parent = id.startsWith('stations?') ? 'club' : parentOf(id);
    const group = pages.find(([key]) => key === parent)?.[1] || '';
    const descriptor = descriptions[target] ?? descriptions[id] ?? '';
    if (index.has(target)) {
      const existing = index.get(target)!;
      existing.description = [label, descriptor].filter(Boolean).join(' · ');
    } else
      index.set(target, {
        id: target,
        label,
        group:
          id === parent ? routeGroups.find(([, items]) => items.some(([key]) => key === id))?.[0] || group : group,
        description: descriptor,
      });
  }
  return [...index.values()];
}

export const descriptions: Record<string, string> = {
  club: 'Группы, зоны, PIN и правила доступа.',
  admin: 'Администраторы, установка F5, NAS, Telegram и VPN LANGAME.',
  parts: 'Комплектующие, модели и распределение по ПК.',
  compare: 'Сравнить оборудование и производительность двух ПК.',
  segments: 'Подключения к шлюзам, каналы, нагрузка локальной сети и пропускная способность.',
  'stations?view=rollout': 'Применить политику к ПК, группе или всему клубу.',
  'stations?view=commands': 'Выполнить команду, изменить подсветку, отправить уведомление.',
  'stations?view=desktop': 'Эталоны, обои, блокировка и ярлыки.',
  'stations?view=pin': 'Единый код на всех ПК.',
  'stations?view=groups': 'Состав групп и тарифы.',
  remote: 'Установка на обнаруженную станцию по WinRM или SSH.',
  releases: 'Подтверждённые этапы, фактические версии компонентов, допуск сохранности, повтор неудачных назначений и переход Updater.',
  diagnostics: 'Ошибки станций, сервера и фоновых задач.',
  'stations?view=policies&policy=downloads': 'Списки читов из GitHub и свои названия для CS2 и Dota 2.',
  'stations?view=policies&policy=check': 'Состояние политик на ПК и проверка домена.',
  'stations?view=policies': 'Принудительное инкогнито и режимы браузеров.',
  stations: 'Состояние компьютеров, группы и команды обслуживания.',
  hardware: 'Телеметрия, диагностика и контроль комплектации.',
  incidents: 'Свидетельства перезагрузок по всему клубу.',
  network: 'Обнаружение устройств и доверенные каналы управления.',
  webrules: 'Политики доступа к сайтам для выбранных станций.',
  traffic: 'Скорость сети, история измерений и ограничения.',
  analytics: 'Использование приложений, игр и сетевых ресурсов.',
  deployment: 'Регистрация и установка компонентов F5.',
  storage: 'Подключение сетевого хранилища и управление файлами.',
  studio: 'Запись и редактирование действий на ПК.',
  operations: 'Текущие и завершённые операции сервера.',
  gamerooms: 'Создание игровых комнат на выбранном ПК, настройки и приглашения.',
  guests: 'Учётные записи клуба, текущие ПК и гостевые сеансы.',
  tickets: 'Запросы гостей и очередь обслуживания.',
  events: 'Аудит и события компонентов.',
  telegram: 'Уведомления и команды локального бота.',
  'langame-vpn': 'Локальная настройка API-токена переключателя VPN.',
  staff: 'Личные аккаунты, доступ и привязка Telegram.',
  ai: 'Admin AI · локальный помощник и настройки AI.',
  guestai: 'Модели и доступ на станциях; массовое изменение текущих ПК.',
  guestmode: 'Гостевые аккаунты на станциях клуба, независимые от AI.',
  api: 'Контракты REST API и структуры данных.',
};

/** A single canonical description for navigation, task directories and help. */
export function descriptionFor(route: string) {
  return descriptions[fragment(route)] ?? descriptions[route] ?? '';
}

export const sectionIndex = searchIndex(descriptions);
const helpTargets = new Set(sectionIndex.map(row => row.id));

/** Map an arbitrary current hash to a safe documented destination. Never propagate
 * station IDs, unknown parameters or legacy alias payloads into a help link. */
export function helpTarget(hash: string) {
  const route = getRoute(hash);
  const { params } = parseHash(hash);
  if (route === 'policies') {
    const policy = params.get('policy');
    if (policy === 'sites') return 'webrules';
    if (policy === 'check' || policy === 'downloads') return 'stations?view=policies&policy=' + policy;
  }
  const target = fragment(route);
  return helpTargets.has(target) ? target : 'stations';
}
