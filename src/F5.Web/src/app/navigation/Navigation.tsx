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

import { routeGroups, routeSections, routeActions, routeSettings, fragment, parentOf, titleOf, isFleetRoute, descriptionFor, type RouteLink } from './routeCatalog.ts';
export { fragment, getRoute, parentOf, titleOf, isFleetRoute, searchIndex } from './routeCatalog.ts';

type Link = readonly [id: string, label: string, icon: LucideIcon];
const icons: Record<string, LucideIcon> = { Activity, AppWindow, ChartNoAxesCombined, CircleCheckBig, ClipboardList, Cpu, Download, FileClock, FolderClosed, Gauge, HardDriveDownload, Layers, LifeBuoy, MessagesSquare, Monitor, Network, PanelsTopLeft, RadioTower, ScrollText, Send, ServerCog, Settings2, Shield, ShieldCheck, Terminal, TriangleAlert, Users, Waypoints, Workflow };
const withIcon = ([id, label, icon]: RouteLink): Link => [id, label, icons[icon]];
const withIcons = (items: Record<string, RouteLink[]>) =>
  Object.fromEntries(Object.entries(items).map(([id, links]) => [id, links.map(withIcon)]));
export const groups: [string, Link[]][] = routeGroups.map(([group, items]) => [group, items.map(withIcon)]);
const sections = withIcons(routeSections);
const actions = routeActions.map(withIcon);
const settings = withIcons(routeSettings);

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
            <small>{descriptionFor(key)}</small>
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
    root = route === 'remote' || route === 'deployment' || route === 'releases' ? 'deployment' : parent,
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
