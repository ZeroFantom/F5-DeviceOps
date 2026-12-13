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
import {IntegrationsPanel} from './IntegrationsPanel';
import {HardwarePanel} from './HardwarePanel';
import {ClubMapPanel} from './ClubMapPanel';
import {LanPanel} from './LanPanel';
import {TrafficPanel} from './TrafficPanel';
import {AnalyticsPanel} from './AnalyticsPanel';
import {WebsitePanel} from './WebsitePanel';
import {TicketsPanel} from './TicketsPanel';
import {GuestAccountsPanel} from './GuestAccountsPanel';
import {GameRoomsPanel} from './GameRoomsPanel';
import {ReleasesPanel} from './ReleasesPanel';
import {AssetsPanel} from './AssetsPanel';
import {ScenarioStudio} from './ScenarioStudio';
import {DeploymentPanel} from './DeploymentPanel';
import {ApiPanel} from './ApiPanel';
import {AiSettingsPanel} from './AiSettingsPanel';
import {AdminAiPanel} from './AdminAiPanel';
import {StationsPanel} from './StationsPanel';
import {OperationsPanel} from './OperationsPanel';
import {EventsPanel} from './EventsPanel';
import {RealtimeProvider,RealtimeStatus} from './Realtime';
import {InitializationWizard} from './InitializationWizard';
import {FormValidationFeedback} from './FormValidation';
import './style.css';
import './components.css';
import './workspace.css';

type NavItem=[string,string,string];
const groups: [string,NavItem[]][]=[
 ['Парк компьютеров',[['stations','Рабочие станции','M3 4h18v13H3z M8 21h8m-4-4v4'],['hardware','Мониторинг','M3 12h4l3-7 4 14 3-7h4'],['incidents','Инциденты','M12 3 2 21h20L12 3zm0 6v5m0 3v1'],['clubmap','Карта клуба','M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z']]],
 ['Инфраструктура',[['network','Локальная сеть','M4 4h6v6H4z M14 14h6v6h-6z M7 10v7h7'],['webrules','Правила сайтов','M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18M6 18 18 6'],['traffic','Трафик','M4 4v16h16M7 15l4-5 4 3 5-7'],['analytics','Аналитика','M5 19V9h3v10M11 19V4h3v15M17 19v-7h3v7'],['deployment','Развёртывание','M12 3v12m-5-5 5 5 5-5M4 16v4h16v-4'],['storage','Хранилище','M4 5c0-4 16-4 16 0v14c0 4-16 4-16 0ZM4 5c0 4 16 4 16 0']]],
 ['Управление',[['assets','Пакеты и сценарии','m3 7 9-4 9 4v10l-9 4-9-4V7Zm0 0 9 4 9-4m-9 4v10'],['studio','Студия сценариев','M4 5h6v5H4z M14 14h6v5h-6z M10 7h7v7'],['releases','Обновления F5','M20 7v5h-5M4 17v-5h5m-4 0a7 7 0 0 1 12-5l3 5'],['operations','Центр операций','M4 4h16v16H4z M8 9h8M8 13h8M8 17h4'],['gamerooms','Игровые комнаты','M6 9h12l3 7-3 3-4-4h-4l-4 4-3-3z M7 11v4m-2-2h4m7 0h2'],['guests','Профили гостей','M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zm-8 8v-2a6 6 0 0 1 6-6h4a6 6 0 0 1 6 6v2'],['tickets','Обращения гостей','M4 5h16v12H9l-5 4zM8 9h8'],['integrations','Интеграции','M8 3v6m8-6v6M6 9h12v3a6 6 0 0 1-12 0zm6 9v3'],['events','Журнал событий','M9 5h12M9 12h12M9 19h12M3 5h1M3 12h1M3 19h1']]],
 ['Интеграции',[['telegram','Telegram','m3 10 18-7-5 18-5-6-4 3 1-5 13-10'],['staff','Администраторы','M12 4a3 3 0 1 0 0 6 3 3 0 0 0 0-6M5 20v-2a7 7 0 0 1 14 0v2'],['adminai','Admin AI','M5 5h14v11H9l-4 4z M9 9h6m-6 3h4'],['aisettings','Настройки AI','M12 3v3m0 12v3M3 12h3m12 0h3M7 7h10v10H7z'],['api','Документация API','m8 6-6 6 6 6m8-12 6 6-6 6']]]
];
const routes=groups.flatMap(([,items])=>items);
const getRoute=()=>{const v=location.hash.slice(1).split('?')[0];return routes.some(r=>r[0]===v)?v:'stations';};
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
  return <section key={group}><h2><button type="button" className="nav-group-toggle" aria-expanded={expanded} aria-controls={sectionId} aria-disabled={active||undefined} onClick={()=>toggleGroup(group)}><span>{group}</span><Icon path={expanded?'M6 9l6 6 6-6':'M9 6l6 6-6 6'}/></button></h2><div id={sectionId} hidden={!expanded}>{items.map(([id,label,icon])=><a key={id} href={'#'+id} aria-current={route===id?'page':undefined} onClick={navigate}><Icon path={icon}/><span>{label}</span></a>)}</div></section>;
 })}</nav><div className="foot"><span>F5 · локальная панель</span></div></aside>;
}
const descriptions:Record<string,string>={stations:'Состояние компьютеров, группы и команды обслуживания.',hardware:'Телеметрия, диагностика и контроль комплектации.',incidents:'Свидетельства перезагрузок по всему клубу.',integrations:'Проверка подключения внешних клубных систем.',clubmap:'Физическая планировка рабочих мест и слои мониторинга.',network:'Обнаружение устройств и доверенные каналы управления.',webrules:'Политики доступа к сайтам для выбранных станций.',traffic:'Скорость сети, история измерений и ограничения.',analytics:'Использование приложений, игр и сетевых ресурсов.',deployment:'Регистрация и установка компонентов F5.',storage:'Подключение сетевого хранилища и управление файлами.',assets:'Пакеты и сценарии обслуживания.',studio:'Визуальное создание, проверка и симуляция сценариев FlaUI.',releases:'Назначение версий и отслеживание обновлений.',operations:'Текущие и завершённые операции сервера.',gamerooms:'Создание игровых комнат на выбранном ПК, настройки и приглашения.',guests:'Учётные записи клуба, текущие ПК и гостевые сеансы.',tickets:'Запросы гостей и очередь обслуживания.',events:'Аудит и события компонентов.',telegram:'Уведомления и команды локального бота.',staff:'Личные аккаунты, доступ и привязка Telegram.',adminai:'Диагностика клуба с локальной моделью.',aisettings:'Локальный Admin AI и гостевая поддержка.',api:'Контракты REST API и структуры данных.'};
const pages:Record<string,React.ComponentType<{session:Session;onExpire:()=>void}>>={stations:StationsPanel,hardware:HardwarePanel,incidents:IncidentsPanel,integrations:IntegrationsPanel,clubmap:ClubMapPanel,network:LanPanel,webrules:WebsitePanel,traffic:TrafficPanel,analytics:AnalyticsPanel,deployment:DeploymentPanel,storage:NasStoragePanel,assets:AssetsPanel,studio:ScenarioStudio,releases:ReleasesPanel,operations:OperationsPanel,gamerooms:GameRoomsPanel,guests:GuestAccountsPanel,tickets:TicketsPanel,events:EventsPanel,telegram:TelegramPanel,staff:StaffPanel,adminai:AdminAiPanel,aisettings:AiSettingsPanel,api:ApiPanel};
function Login({onLogin}:{onLogin:(session:Session)=>void}){const [busy,setBusy]=useState(false),[error,setError]=useState('');
 async function submit(e:FormEvent<HTMLFormElement>){e.preventDefault();if(busy)return;setBusy(true);setError('');const f=e.currentTarget;const data=new FormData(f),secret=String(data.get('secret')||'');const field=f.elements.namedItem('secret');if(field instanceof HTMLInputElement)field.value='';try{onLogin(await login(String(data.get('login')||'').trim(),secret));}catch(e){setError(e instanceof ApiError&&e.status===401?'Неверный логин, пароль или ключ.':messageOf(e));}finally{setBusy(false);}}
 return <form className="login" onSubmit={submit}><div className="login-icon"><Icon path="M5 10h14v11H5z M8 10V7a4 4 0 0 1 8 0v3 M12 14v3"/></div><h2>Вход в F5 DeviceOps</h2><p>Личный аккаунт администратора. Для аварийного входа оставьте логин пустым.</p><label>Логин<input name="login" autoComplete="username"/></label><label>Пароль или ключ сервера<input name="secret" type="password" autoComplete="current-password" required/></label><button disabled={busy}>{busy?'Вход…':'Войти'}</button><p role="alert">{error}</p></form>;
}
function App(){const [simple,setSimple]=useState(()=>{try{return localStorage.getItem('f5.simple')==='true';}catch{return false;}}),[currentRoute,setRoute]=useState(getRoute),[open,setOpen]=useState(false),[session,setSession]=useState<Session|null>(null),[loading,setLoading]=useState(true),[error,setError]=useState('');
 const route=simple?'stations':currentRoute;
 function changeWorkspace(){
  try{localStorage.setItem('f5.simple',String(!simple));}catch{/* Storage may be disabled. */}
  location.hash='stations';setSimple(!simple);setOpen(false);
 }
 const expire=React.useCallback(()=>{setSession(null);setError('Сессия истекла. Войдите снова.');},[]);
 useEffect(()=>{const change=()=>setRoute(getRoute());window.addEventListener('hashchange',change);return()=>window.removeEventListener('hashchange',change);},[]);
 useEffect(()=>{const c=new AbortController();restore(c.signal).then(s=>{if(!c.signal.aborted)setSession(s);}).catch(e=>{if(!c.signal.aborted)setError(messageOf(e));}).finally(()=>{if(!c.signal.aborted)setLoading(false);});return()=>c.abort();},[]);
 useEffect(()=>{if(!session)return;const t=setTimeout(expire,Math.max(0,Date.parse(session.expiresAt)-Date.now()));return()=>clearTimeout(t);},[session,expire]);
 async function signout(){if(!session)return;try{await logout(session);setSession(null);setError('');}catch(e){if(e instanceof ApiError&&e.status===401)expire();else setError('Выход не подтверждён: '+messageOf(e));}}
 const page=pages[route],group=groups.find(([,items])=>items.some(r=>r[0]===route))?.[0],title=routes.find(r=>r[0]===route)?.[1]||'F5 DeviceOps';
 useEffect(()=>{document.title=title+' · F5 DeviceOps';window.scrollTo(0,0);setOpen(false);},[route,title]);
 if(loading||!session)return <div className="auth-shell"><div className="auth-brand"><Brand/><span>Локальное управление инфраструктурой клуба</span></div><main className="auth-main">{error&&<p role="alert" className="feedback error">{error}</p>}{loading?<div className="login" role="status">Проверка сессии…</div>:<Login onLogin={s=>{setError('');setSession(s);}}/>}<p className="auth-note">Данные и настройки остаются на сервере клуба.</p></main></div>;
 const Page=page;
 return <RealtimeProvider session={session}><div className={simple?"shell simple-shell":"shell"}><a href="#main-content" className="skip-link" onClick={e=>{e.preventDefault();document.getElementById('main-content')?.focus();}}>К содержимому</a>{!simple&&<Sidebar route={route} open={open} setOpen={setOpen}/>}<main id="main-content" tabIndex={-1}><header className="page-header"><div className="page-title"><div className="eyebrow"><span>{simple?"F5 DeviceOps · Local":group}</span></div><h1>{simple?"Управление станциями":title}</h1>{!simple&&<p>{descriptions[route]}</p>}</div><div className="header-actions"><button type="button" className="secondary" onClick={changeWorkspace}>{simple?"Полная панель":"Простой режим"}</button>{!simple&&<SectionSearch sections={groups.flatMap(([group,items])=>items.map(([id,label])=>({id,label,group,description:descriptions[id]})))} onNavigate={()=>setOpen(false)}/>}<RealtimeStatus/>{!simple&&<a className="profile-link" href="#staff" aria-label="Мой профиль"><Icon path="M12 4a3 3 0 1 0 0 6 3 3 0 0 0 0-6M5 20v-2a7 7 0 0 1 14 0v2"/><span>{session.name||'Администратор'}</span></a>}<button className="secondary" onClick={signout}>Выйти</button></div></header>{error&&<p className="feedback error" role="alert">{error}</p>}<div className="page-content" key={route}>{simple?<StationsPanel simple session={session} onExpire={expire}/>:Page&&<Page session={session} onExpire={expire}/>}</div></main></div></RealtimeProvider>;
}
const mount=document.getElementById('root');if(!mount)throw Error('Missing React root');// The server will expose /setup only during mandatory initialization. Do not mount ordinary session restoration here.
createRoot(mount).render(<>{location.pathname==='/setup'?<InitializationWizard onComplete={()=>location.replace('/')}/>:<App/>}<FormValidationFeedback/></>);
