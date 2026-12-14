import type {ReactNode} from 'react';
import {Activity, AppWindow, Boxes, ChartNoAxesCombined, CircleCheckBig, ClipboardList, Download,
 FileClock, FolderClosed, HardDriveDownload, LifeBuoy, Map as MapIcon, MessagesSquare, Monitor, MonitorDown,
 Network, PanelsTopLeft, RadioTower, RefreshCw, ScrollText, Send, ServerCog,
 Settings2, ShieldCheck, TriangleAlert, Users, Workflow, type LucideIcon} from 'lucide-react';
import {WorkspaceTabPanel,WorkspaceTabs} from './WorkspaceUi';

type Link = readonly [id:string,label:string,icon:LucideIcon];
export const groups: [string,Link[]][]=[
 ['Парк компьютеров',[
  ['stations','Рабочие станции',Monitor],['hardware','Мониторинг',Activity],
  ['operations','Центр операций',ClipboardList],['clubmap','Карта клуба',MapIcon],
 ]],
 ['Инфраструктура',[
  ['network','Сеть',Network],['deployment','Развёртывание F5',MonitorDown],
  ['storage','Хранилище',FolderClosed],['analytics','Аналитика',ChartNoAxesCombined],
 ]],
 ['Управление',[
  ['guests','Гости',Users],['gamerooms','Игровые комнаты',PanelsTopLeft],
  ['studio','Сценарии',Workflow],['ai','AI',MessagesSquare],
 ]],
 ['Администрирование',[
  ['telegram','Telegram',Send],
  ['staff','Администраторы',ShieldCheck],
  ['api','Документация API',ScrollText],
 ]],
];

// Keep published fragments as direct links to tabs, including LAN deployment links.
const sections:Record<string,Link[]>={
 studio:[['studio','Студия сценариев',Workflow],['assets','Пакеты и сценарии',Boxes],['guestcatalog','Гостевые сценарии',AppWindow]],
 ai:[['ai','Админский AI',Settings2],['guestai','Гостевой AI',Users]],
 operations:[['operations','Операции',ClipboardList],['incidents','Инциденты',TriangleAlert],['events','Журнал событий',FileClock],['diagnostics','Диагностика',Activity]],
 guests:[['guests','Профили гостей',Users],['tickets','Обращения гостей',LifeBuoy]],
 network:[['network','Локальная сеть',RadioTower],['traffic','Трафик',ChartNoAxesCombined]],
 deployment:[['deployment','Первое подключение',Download],['remote','Удалённая установка',HardDriveDownload],['acceptance','Приёмка',CircleCheckBig],['releases','Обновления F5',RefreshCw]],
};
const aliases:Link[]=[['webrules','Правила сайтов',AppWindow],['stations?view=policies','Политики браузеров',ServerCog],['stations?view=policies&policy=check','Проверка правил',CircleCheckBig],['stations?view=policies&policy=downloads','Читы в загрузках',AppWindow]];
const routes=groups.flatMap(([,items])=>items);
const parents=new Map(routes.map(([id])=>[id,id]));
for(const [parent,tabs] of Object.entries(sections))for(const [id] of tabs)parents.set(id,parent);
parents.set('webrules','stations');
export function getRoute(){
 const [id,query]=location.hash.slice(1).split('?');
 if(id==='adminai'||id==='aisettings')return 'ai';
 if(id==='deployment'&&new URLSearchParams(query).get('pc'))return 'remote';
 return parents.has(id)?id:'stations';
}
export const parentOf=(route:string)=>parents.get(route)??'stations';
export const titleOf=(route:string)=>routes.find(([id])=>id===parentOf(route))?.[1]??'F5 DeviceOps';
export function searchIndex(descriptions:Record<string,string>){
 return groups.flatMap(([group,items])=>items.flatMap(([id,label])=>{
  const children=id==='stations'?aliases:sections[id]??[];
  const primary=children.find(([key])=>key===id);
  return [{id,label,group,description:[primary?.[1],descriptions[id]].filter(Boolean).join(' · ')},
   ...children.filter(([key])=>key!==id).map(([key,name])=>({id:key,label:name,group:label,description:descriptions[key]}))];
 }));
}
export function SectionTabs({route,children}:{route:string;children:ReactNode}){
 const parent=parentOf(route),tabs=sections[parent];
 if(!tabs)return <>{children}</>;
 return <div className="section-workspace">
  <WorkspaceTabs id={parent} label={titleOf(route)} tabs={tabs} value={route} onChange={id=>{if(id!==route)location.hash=id;}}/>
  <WorkspaceTabPanel id={parent} value={route}>{children}</WorkspaceTabPanel>
 </div>;
}
