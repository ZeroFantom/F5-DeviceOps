import type { ReactNode } from 'react';
import {
  Activity,
  AppWindow,
  ChartNoAxesCombined,
  CircleCheckBig,
  ClipboardList,
  Download,
  FileClock,
  FolderClosed,
  HardDriveDownload,
  LifeBuoy,
  MessagesSquare,
  Monitor,
  Network,
  PanelsTopLeft,
  RadioTower,
  ScrollText,
  Send,
  ServerCog,
  Cpu,
  Settings2,
  ShieldCheck,
  TriangleAlert,
  Users,
  Workflow,
  Terminal,
  Layers,
  ArrowLeft,
  ChevronRight,
  Shield,
  Waypoints,
  Gauge,
  type LucideIcon,
} from 'lucide-react';
import { WorkspaceTabPanel, WorkspaceTabs } from '../../shared/ui/WorkspaceUi';
import './task-navigation.css';

type Link = readonly [id: string, label: string, icon: LucideIcon];
// Canonical task destinations. Station subviews keep their old URL and component
// identity, so moving between selection, commands and policy retains the scope.
export const groups: [string, Link[]][] = [
  [
    'Работа с ПК',
    [
      ['stations', 'Рабочие станции', Monitor],
      ['commands', 'Действия на ПК', Terminal],
      ['club', 'Настройки клуба', Settings2],
    ],
  ],
  [
    'Контроль',
    [
      ['hardware', 'Проблемы и логи', Activity],
      ['traffic', 'Сеть клуба', Network],
      ['parts', 'Инвентаризация', Cpu],
      ['analytics', 'Аналитика', ChartNoAxesCombined],
    ],
  ],
  [
    'Сервисы',
    [
      ['guests', 'Гости', Users],
      ['ai', 'Помощник ИИ', MessagesSquare],
      ['admin', 'Администрирование', ShieldCheck],
    ],
  ],
];
const sections: Record<string, Link[]> = {
  ai: [
    ['ai', 'Админский AI', Settings2],
    ['guestai', 'Гостевой AI', Users],
  ],
  hardware: [
    ['hardware', 'Что проверить', Gauge],
    ['incidents', 'Инциденты', TriangleAlert],
    ['events', 'Журнал событий', FileClock],
    ['diagnostics', 'Диагностика', Activity],
    ['operations', 'Операции', ClipboardList],
  ],
  guests: [
    ['guests', 'Профили гостей', Users],
    ['tickets', 'Обращения гостей', LifeBuoy],
    ['gamerooms', 'Игровые комнаты', PanelsTopLeft],
  ],
  traffic: [
    ['traffic', 'Трафик и адаптеры', ChartNoAxesCombined],
    ['segments', 'Шлюзы и нагрузка', Waypoints],
    ['network', 'Поиск в LAN', RadioTower],
  ],
  deployment: [
    ['deployment', 'Первое подключение', Download],
    ['remote', 'Удалённая установка', HardDriveDownload],
  ],
};
const actions: Link[] = [
  ['commands', 'Команды', Terminal],
  ['rollout', 'Политики', Layers],
  ['desktop', 'Рабочий стол', Monitor],
  ['studio', 'Сценарии', Workflow],
];
const settings: Record<string, Link[]> = {
  club: [
    ['groups', 'Группы и зоны', Layers],
    ['pin', 'PIN-доступ', Shield],
    ['policies', 'Браузеры и сайты', AppWindow],
  ],
  admin: [
    ['staff', 'Администраторы', Users],
    ['deployment', 'Развёртывание F5', Download],
    ['storage', 'Хранилище', FolderClosed],
    ['telegram', 'Telegram', Send],
    ['langame-vpn', 'VPN LANGAME', Network],
    ['api', 'Документация API', ScrollText],
  ],
};
const links: Link[] = [
  ['webrules', 'Правила сайтов', AppWindow],
  ['stations?view=policies&policy=check', 'Проверка правил', CircleCheckBig],
  ['stations?view=policies&policy=downloads', 'Читы в загрузках', ServerCog],
  ['compare', 'Сравнение ПК', Activity],
];
const pages = groups.flatMap(([, items]) => items);
const children = [...actions, ...Object.values(settings).flat(), ...Object.values(sections).flat(), ...links];
const parents = new Map(pages.map(([id]) => [id, id]));
for (const [parent, tabs] of Object.entries({ ...sections, ...settings, commands: actions }))
  for (const [id] of tabs) parents.set(id, parent);
parents.set('remote', 'admin');
parents.set('webrules', 'club');
parents.set('compare', 'analytics');
const views = new Set(['commands', 'rollout', 'desktop', 'groups', 'pin', 'policies']);
/** Формирует ссылку на раздел с сохранением общего контекста управления станциями. */
export function fragment(id: string) {
  return views.has(id) ? 'stations?view=' + id : id;
}
export const isFleetRoute = (id: string) => views.has(id) || ['stations', 'webrules', 'club'].includes(id);
/** Преобразует текущий адрес и устаревшие ссылки в поддерживаемый маршрут. */
export function getRoute() {
  const [id, query] = location.hash.slice(1).split('?');
  const params = new URLSearchParams(query);
  if (id === 'stations') return views.has(params.get('view') || '') ? params.get('view')! : 'stations';
  if (id === 'assets' || id === 'guestcatalog') return 'studio';
  if (id === 'releases' || id === 'acceptance') return 'deployment';
  if (id === 'adminai' || id === 'aisettings') return 'ai';
  if (id === 'deployment' && params.get('pc')) return 'remote';
  return parents.has(id) && !views.has(id) ? id : 'stations';
}
export const parentOf = (route: string) => parents.get(route) ?? 'stations';
/** Выбирает название страницы или активной вложенной настройки для заголовка. */
export function titleOf(route: string) {
  const key = route === 'webrules' ? 'policies' : route === 'remote' ? 'deployment' : route;
  if (settings[parentOf(key)] || ['compare', 'studio'].includes(key)) {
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
          id === parent ? groups.find(([, items]) => items.some(([key]) => key === id))?.[0] || group : group,
        description: descriptor,
      });
  }
  return [...index.values()];
}
const cues: Record<string, string> = {
  groups: 'Состав групп ПК, зоны и тарифы',
  pin: 'Общий код для всех станций клуба',
  policies: 'Инкогнито, доступ к сайтам и проверка загрузок',
  staff: 'Учётные записи, доступ и приглашения сотрудников',
  deployment: 'Подключение ПК, установки и обновления',
  storage: 'NAS, локальный диск и файлы',
  telegram: 'Бот, виджет и уведомления',
  api: 'Методы и структуры данных',
};
/** Выводит каталог прямых ссылок на настройки клуба либо администрирования. */
export function TaskDirectory({ id }: { id: 'admin' | 'club' }) {
  return (
    <div className="task-directory">
      {settings[id].map(([key, title, Icon]) => (
        <a key={key} href={'#' + fragment(key)} aria-label={title}>
          <span>
            <Icon size={20} />
          </span>
          <div>
            <strong>{title}</strong>
            <small>{cues[key]}</small>
          </div>
          <ChevronRight size={17} />
        </a>
      ))}
    </div>
  );
}
/** Переключает разделы действий, используя обработчик текущего рабочего пространства. */
export function ActionTabs({ view, change }: { view: string; change: (id: string) => void }) {
  return (
    <WorkspaceTabs
      id="fleet"
      label="Рабочее пространство парка"
      tabs={actions}
      value={view}
      onChange={change}
    />
  );
}
/** Добавляет навигацию раздела только для страниц без собственной панели вкладок. */
export function SectionTabs({ route, children }: { route: string; children: ReactNode }) {
  if (isFleetRoute(route)) return <>{children}</>;
  if (route === 'studio')
    return (
      <div className="section-workspace">
        <ActionTabs
          view={route}
          change={(id) => {
            location.hash = fragment(id);
          }}
        />
        <WorkspaceTabPanel id="fleet" value={route}>
          {children}
        </WorkspaceTabPanel>
      </div>
    );
  const parent = parentOf(route),
    root = route === 'remote' || route === 'deployment' ? 'deployment' : parent,
    tabs = sections[root];
  if (!tabs && parent === route) return <>{children}</>;
  return (
    <div className="section-workspace">
      {parent !== route && (parent === 'admin' || parent === 'analytics') && (
        <a className="task-back" href={'#' + parent}>
          <ArrowLeft size={15} />
          {titleOf(parent)}
        </a>
      )}
      {tabs ? (
        <>
          <WorkspaceTabs
            id={root}
            label={titleOf(route)}
            tabs={tabs}
            value={route}
            onChange={(id) => {
              if (id !== route) location.hash = fragment(id);
            }}
          />
          <WorkspaceTabPanel id={root} value={route}>
            {children}
          </WorkspaceTabPanel>
        </>
      ) : (
        children
      )}
    </div>
  );
}
