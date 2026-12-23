import {PanelMenu} from './PanelMenu';
import {ActionDialog} from "./ActionDialog";
import {Maximize,Minimize,PanelsTopLeft,LogOut} from 'lucide-react';
import {ChartProvider} from './ChartMode';
import {SectionSearch} from './SectionSearch';
import React,{useEffect,useState} from 'react';
import type {FormEvent,Dispatch,SetStateAction} from 'react';
import {createRoot} from 'react-dom/client';
import {restore,login,logout,ApiError,messageOf} from './api';
import type {Session} from './api';
import {NasStoragePanel} from './NasStoragePanel';
import {TelegramPanel} from './TelegramPanel';
import {StaffPanel} from './StaffPanel';
import {IncidentsPanel} from './IncidentsPanel';
import {HardwarePanel} from './HardwarePanel';
import {LanPanel} from './LanPanel';
import {TrafficPanel} from './TrafficPanel';
import {AnalyticsPanel} from './AnalyticsPanel';
import {groups,getRoute,parentOf,titleOf,SectionTabs,searchIndex,fragment,TaskDirectory,isFleetRoute} from './Navigation';
import {TicketsPanel} from './TicketsPanel';
import {GuestAccountsPanel} from './GuestAccountsPanel';
import {GameRoomsPanel} from './GameRoomsPanel';
import {ScenarioStudio} from './ScenarioStudio';
import {DeploymentPanel,RemoteInstall} from './DeploymentPanel';
import {ApiPanel} from './ApiPanel';
import {AiSettingsPanel,GuestAiStations} from './AiSettingsPanel';

import {StationsPanel} from './StationsPanel';
import {OperationsPanel} from './OperationsPanel';
import {EventsPanel,DiagnosticsPanel} from './EventsPanel';
import {DownloadAlertsProvider,DownloadNotice} from './DownloadAlerts';
import {RealtimeProvider,RealtimeStatus} from './Realtime';
import {InitializationWizard} from './InitializationWizard';
import {FormValidationFeedback} from './FormValidation';
import './style.css';
import './components.css';
import './workspace.css';
import './surfaces.css';
import './analytics.css';
import './incidents.css';
import './station-maintenance.css';
import './fleet-refinements.css';
import './operation-status.css';
import './simple-mode.css';
import './desktop-workspace.css';
import './workspace-layouts.css';
import './fleet-surface.css';
import {WorkspaceContext,WorkspacePicker,usePreferences} from './Workspace';

function Icon({path}:{path:string}){return <svg aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round"><path d={path}/></svg>;}
function Brand(){return <div className="brand"><b>F5</b><div>DeviceOps<small>LOCAL · УПРАВЛЕНИЕ</small></div></div>;}
function Sidebar({route,open,setOpen}:{route:string;open:boolean;setOpen:Dispatch<SetStateAction<boolean>>}){
 const toggle=React.useRef<HTMLButtonElement>(null);
 const [collapsed,setCollapsed]=useState<string[]>([]);
 const activeGroup=groups.find(([,items])=>items.some(([id])=>id===route))?.[0];
 // A deep link, browser history or profile shortcut must always reveal its current page.
 useEffect(()=>{setCollapsed(previous=>previous.includes(activeGroup??'')?previous.filter(group=>group!==activeGroup):previous);},[activeGroup]);
 function toggleGroup(group:string){if(group!==activeGroup)setCollapsed(previous=>previous.includes(group)?previous.filter(item=>item!==group):[...previous,group]);}
 useEffect(()=>{
  if(!open)return;
  const close=(e:KeyboardEvent)=>{if(e.key!=='Escape'||!toggle.current?.getClientRects().length)return;e.preventDefault();setOpen(false);toggle.current.focus({preventScroll:true});};
  window.addEventListener('keydown',close);return()=>window.removeEventListener('keydown',close);
 },[open,setOpen]);
 function navigate(){setOpen(false);if(toggle.current?.getClientRects().length)document.getElementById('main-content')?.focus({preventScroll:true});}
 return <aside className="sidebar"><div className="sidebar-top"><Brand/><button ref={toggle} type="button" className="mobile-toggle secondary" aria-expanded={open} aria-controls="react-nav" onClick={()=>setOpen(v=>!v)}><Icon path={open?'M6 6l12 12M18 6 6 18':'M4 6h16M4 12h16M4 18h16'}/>Разделы</button></div><nav id="react-nav" className={open?'open':''} aria-label="Основные разделы">{groups.map(([group,items],index)=>{
  const active=group===activeGroup, expanded=active||!collapsed.includes(group), sectionId='react-nav-group-'+index;
  return <section key={group}><h2><button type="button" className="nav-group-toggle" aria-expanded={expanded} aria-controls={sectionId} aria-disabled={active||undefined} onClick={()=>toggleGroup(group)}><span>{group}</span><Icon path={expanded?'M6 9l6 6 6-6':'M9 6l6 6-6 6'}/></button></h2><div id={sectionId} hidden={!expanded}>{items.map(([id,label,NavIcon])=><a key={id} href={'#'+fragment(id)} aria-current={route===id?'page':undefined} onClick={navigate}><NavIcon aria-hidden="true" size={17} strokeWidth={1.7}/><span>{label}</span></a>)}</div></section>;
 })}</nav><div className="foot"><span>F5 · локальная панель</span></div></aside>;
}
const descriptions:Record<string,string>={club:'Группы, зоны, PIN и правила доступа.',admin:'Администраторы, установка F5, NAS и Telegram.',parts:'Комплектующие, модели и распределение по ПК.',compare:'Сравнить оборудование и производительность двух ПК.',segments:'Подключения к шлюзам, каналы, нагрузка локальной сети и пропускная способность.', 'stations?view=rollout':'Применить политику к ПК, группе или всему клубу.', 'stations?view=commands':'Выполнить команду, изменить подсветку, отправить уведомление.', 'stations?view=desktop':'Эталоны, обои, блокировка и ярлыки.', 'stations?view=pin':'Единый код на всех ПК.', 'stations?view=groups':'Состав групп и тарифы.',remote:'Установка на обнаруженную станцию по WinRM или SSH.',diagnostics:'Ошибки станций, сервера и фоновых задач.','stations?view=policies&policy=downloads':'Списки читов из GitHub и свои названия для CS2 и Dota 2.','stations?view=policies&policy=check':'Состояние политик на ПК и проверка домена.','stations?view=policies':'Принудительное инкогнито и режимы браузеров.',stations:'Состояние компьютеров, группы и команды обслуживания.',hardware:'Телеметрия, диагностика и контроль комплектации.',incidents:'Свидетельства перезагрузок по всему клубу.',network:'Обнаружение устройств и доверенные каналы управления.',webrules:'Политики доступа к сайтам для выбранных станций.',traffic:'Скорость сети, история измерений и ограничения.',analytics:'Использование приложений, игр и сетевых ресурсов.',deployment:'Регистрация и установка компонентов F5.',storage:'Подключение сетевого хранилища и управление файлами.',studio:'Запись и редактирование действий на ПК.',operations:'Текущие и завершённые операции сервера.',gamerooms:'Создание игровых комнат на выбранном ПК, настройки и приглашения.',guests:'Учётные записи клуба, текущие ПК и гостевые сеансы.',tickets:'Запросы гостей и очередь обслуживания.',events:'Аудит и события компонентов.',telegram:'Уведомления и команды локального бота.',staff:'Личные аккаунты, доступ и привязка Telegram.',ai:'Admin AI · локальный помощник и настройки AI.',guestai:'Модели и доступ на станциях.',api:'Контракты REST API и структуры данных.'};
const sections=searchIndex(descriptions);
const pages:Record<string,React.ComponentType<{session:Session;onExpire:()=>void}>>={stations:StationsPanel,parts:HardwarePanel,compare:HardwarePanel,segments:TrafficPanel,hardware:HardwarePanel,incidents:IncidentsPanel,network:LanPanel,webrules:StationsPanel,diagnostics:DiagnosticsPanel,remote:RemoteInstall,traffic:TrafficPanel,analytics:AnalyticsPanel,deployment:DeploymentPanel,storage:NasStoragePanel,studio:ScenarioStudio,operations:OperationsPanel,gamerooms:GameRoomsPanel,guests:GuestAccountsPanel,tickets:TicketsPanel,events:EventsPanel,telegram:TelegramPanel,staff:StaffPanel,ai:AiSettingsPanel,guestai:GuestAiStations,api:ApiPanel};
function Login({onLogin}:{onLogin:(session:Session)=>void}){const [busy,setBusy]=useState(false),[error,setError]=useState('');
 async function submit(e:FormEvent<HTMLFormElement>){e.preventDefault();if(busy)return;setBusy(true);setError('');const f=e.currentTarget;const data=new FormData(f),secret=String(data.get('secret')||'');const field=f.elements.namedItem('secret');if(field instanceof HTMLInputElement)field.value='';try{onLogin(await login(String(data.get('login')||'').trim(),secret));}catch(e){setError(e instanceof ApiError&&e.status===401?'Неверный логин, пароль или ключ.':messageOf(e));}finally{setBusy(false);}}
 return <form className="login" onSubmit={submit}><div className="login-icon"><Icon path="M5 10h14v11H5z M8 10V7a4 4 0 0 1 8 0v3 M12 14v3"/></div><h2>Вход в F5 DeviceOps</h2><p>Личный аккаунт администратора. Для аварийного входа оставьте логин пустым.</p><label>Логин<input name="login" autoComplete="username"/></label><label>Пароль или ключ сервера<input name="secret" type="password" autoComplete="current-password" required/></label><button disabled={busy}>{busy?'Вход…':'Войти'}</button><p role="alert">{error}</p></form>;
}
function FullscreenSwitch(){
 const [active,setActive]=useState(!!document.fullscreenElement);
 const [failed,setFailed]=useState(false);
 useEffect(()=>{
  const sync=()=>{setActive(!!document.fullscreenElement);setFailed(false);};
  document.addEventListener('fullscreenchange',sync);
  return ()=>{
   document.removeEventListener('fullscreenchange',sync);
   if(document.fullscreenElement===document.documentElement)void document.exitFullscreen().catch(()=>{});
  };
 },[]);
 if(!document.fullscreenEnabled)return null;
 async function toggle(){
  try{
   if(document.fullscreenElement)await document.exitFullscreen();
   else await document.documentElement.requestFullscreen();
  }catch{setFailed(true);}
 }
 return <><button type="button" className="secondary simple-expand" aria-label={active?'Выйти из полноэкранного режима':'На весь экран'} title={active?'Выйти из полноэкранного режима':'На весь экран'} aria-pressed={active} onClick={toggle}>
  {active?<Minimize size={16}/>:<Maximize size={16}/>}<span>{active?'Выйти из полноэкранного режима':'На весь экран'}</span>
 </button>{failed&&<span role="alert">Браузер заблокировал полноэкранный режим.</span>}</>;
}
function App(){const [currentRoute,setRoute]=useState(getRoute),[open,setOpen]=useState(false),[session,setSession]=useState<Session|null>(null),[loading,setLoading]=useState(true),[error,setError]=useState('');
 const prefs=usePreferences(session),simple=prefs.data.simple;
 const route=simple?'stations':currentRoute;
 function changeWorkspace(){
  location.hash='stations';prefs.update({simple:!simple});setOpen(false);
 }
 const expire=React.useCallback(()=>{setSession(null);setError('Сессия истекла. Войдите снова.');},[]);
 useEffect(()=>{const change=()=>setRoute(getRoute());window.addEventListener('hashchange',change);return()=>window.removeEventListener('hashchange',change);},[]);
 useEffect(()=>{const c=new AbortController();restore(c.signal).then(s=>{if(!c.signal.aborted)setSession(s);}).catch(e=>{if(!c.signal.aborted)setError(messageOf(e));}).finally(()=>{if(!c.signal.aborted)setLoading(false);});return()=>c.abort();},[]);
 useEffect(()=>{if(!session?.expiresAt)return;const t=setTimeout(expire,Math.max(0,Date.parse(session.expiresAt)-Date.now()));return()=>clearTimeout(t);},[session,expire]);
 async function signout(){if(!session)return;try{await logout(session);setSession(null);setError('');}catch(e){if(e instanceof ApiError&&e.status===401)expire();else setError('Выход не подтверждён: '+messageOf(e));}}
 const parent=parentOf(route),page=isFleetRoute(route)?StationsPanel:pages[route],group=groups.find(([,items])=>items.some(r=>r[0]===parent))?.[0],title=titleOf(route);
 useEffect(()=>{document.title=title+' · F5 DeviceOps';window.scrollTo(0,0);setOpen(false);},[route,title]);
 if(loading||!session)return <div className="auth-shell"><div className="auth-brand"><Brand/><span>Локальное управление инфраструктурой клуба</span></div><main className="auth-main">{error&&<p role="alert" className="feedback error">{error}</p>}{loading?<div className="login" role="status">Проверка сессии…</div>:<Login onLogin={s=>{setError('');setSession(s);}}/>}<p className="auth-note">Данные и настройки остаются на сервере клуба.</p></main></div>;
 const Page=page;
 return <WorkspaceContext.Provider value={prefs}><RealtimeProvider session={session}><DownloadAlertsProvider session={session} onExpire={expire}><div data-layout={prefs.layout} className={simple?"shell simple-shell":"shell"}><a href="#main-content" className="skip-link" onClick={e=>{e.preventDefault();document.getElementById('main-content')?.focus();}}>К содержимому</a>{!simple&&<Sidebar route={parent} open={open} setOpen={setOpen}/>}<main id="main-content" tabIndex={-1}><header className="page-header">{simple&&<span className="simple-logo" aria-hidden>F5</span>}<div className="page-title"><div className="eyebrow"><span>{simple?"F5 DeviceOps · Local":group}</span></div><h1>{simple?"Управление станциями":title}</h1>{!simple&&<p>{descriptions[route]}</p>}</div><div className="header-actions">
    {simple?<FullscreenSwitch/>:<SectionSearch sections={sections} onNavigate={()=>setOpen(false)}/>}
    <WorkspacePicker/>
    <button type="button" className="secondary mode-toggle" onClick={changeWorkspace} aria-label={simple?'Полная панель':'Простой режим'}>
     <PanelsTopLeft size={16} aria-hidden/>{simple?'Расширенный':'Простой режим'}
    </button>
    <PanelMenu account label="Меню профиля" trigger={<><span className="avatar">{(session.name||'А').slice(0,1).toUpperCase()}<RealtimeStatus/></span></>}>
     <strong>{session.name||'Администратор'}</strong>
     {!simple&&session.accountId&&<a href="#staff?tab=profile">Мой профиль</a>}
     <button type="button" onClick={signout}><LogOut size={15} aria-hidden/>Выйти</button>
    </PanelMenu>
   </div></header><DownloadNotice/>{prefs.state==='failed'&&<div role="alert" className="fleet-warning">Оформление изменено только на этой странице. Не удалось сохранить профиль.<button className="secondary" onClick={()=>prefs.update({})}>Повторить</button></div>}{error&&<p className="feedback error" role="alert">{error}</p>}<div className="page-content" key={isFleetRoute(route)?'fleet':parent}><SectionTabs route={route}>{simple?<StationsPanel simple session={session} onExpire={expire}/>:route==='admin'?<TaskDirectory id="admin"/>:Page&&<Page session={session} onExpire={expire}/>}</SectionTabs></div></main></div></DownloadAlertsProvider></RealtimeProvider></WorkspaceContext.Provider>;
}
const mount=document.getElementById('root');if(!mount)throw Error('Missing React root');// The server will expose /setup only during mandatory initialization. Do not mount ordinary session restoration here.
createRoot(mount).render(<>{location.pathname==='/setup'?<InitializationWizard onComplete={()=>location.replace('/')}/>:<ChartProvider><App/></ChartProvider>}<ActionDialog/><FormValidationFeedback/></>);
