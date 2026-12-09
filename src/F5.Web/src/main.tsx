import React,{useEffect,useState,useMemo} from 'react';
import type {FormEvent,Dispatch,SetStateAction} from 'react';
import {createRoot} from 'react-dom/client';
import {restore,login,logout,readAdmin,ApiError,messageOf} from './api';
import type {Session} from './api';
import {NasStoragePanel} from './NasStoragePanel';
import {TelegramPanel} from './TelegramPanel';
import {StaffPanel} from './StaffPanel';
import {HardwarePanel} from './HardwarePanel';
import {LanPanel} from './LanPanel';
import {TrafficPanel} from './TrafficPanel';
import {AnalyticsPanel} from './AnalyticsPanel';
import {WebsitePanel} from './WebsitePanel';
import {TicketsPanel} from './TicketsPanel';
import {ReleasesPanel} from './ReleasesPanel';
import {AssetsPanel} from './AssetsPanel';
import {DeploymentPanel} from './DeploymentPanel';
import {ApiPanel} from './ApiPanel';
import './style.css';

type NavItem=[string,string,string];
const groups: [string,NavItem[]][]=[
 ['Парк компьютеров',[['stations','Рабочие станции','M3 4h18v13H3z M8 21h8m-4-4v4'],['hardware','Мониторинг','M3 12h4l3-7 4 14 3-7h4']]],
 ['Инфраструктура',[['network','Локальная сеть','M4 4h6v6H4z M14 14h6v6h-6z M7 10v7h7'],['webrules','Правила сайтов','M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18M6 18 18 6'],['traffic','Трафик','M4 4v16h16M7 15l4-5 4 3 5-7'],['analytics','Аналитика','M5 19V9h3v10M11 19V4h3v15M17 19v-7h3v7'],['deployment','Развёртывание','M12 3v12m-5-5 5 5 5-5M4 16v4h16v-4'],['storage','Хранилище','M4 5c0-4 16-4 16 0v14c0 4-16 4-16 0ZM4 5c0 4 16 4 16 0']]],
 ['Управление',[['assets','Пакеты и сценарии','m3 7 9-4 9 4v10l-9 4-9-4V7Zm0 0 9 4 9-4m-9 4v10'],['releases','Обновления F5','M20 7v5h-5M4 17v-5h5m-4 0a7 7 0 0 1 12-5l3 5'],['operations','Центр операций','M4 4h16v16H4z M8 9h8M8 13h8M8 17h4'],['tickets','Обращения гостей','M4 5h16v12H9l-5 4zM8 9h8'],['events','Журнал событий','M9 5h12M9 12h12M9 19h12M3 5h1M3 12h1M3 19h1']]],
 ['Интеграции',[['telegram','Telegram','m3 10 18-7-5 18-5-6-4 3 1-5 13-10'],['staff','Администраторы','M12 4a3 3 0 1 0 0 6 3 3 0 0 0 0-6M5 20v-2a7 7 0 0 1 14 0v2'],['api','Документация API','m8 6-6 6 6 6m8-12 6 6-6 6']]]
];
const routes=groups.flatMap(([,items])=>items);
const native=new Set(['stations','operations','events']);
const getRoute=()=>{const v=location.hash.slice(1);return routes.some(r=>r[0]===v)?v:'stations';};
function Icon({path}:{path:string}){return <svg aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round"><path d={path}/></svg>;}
function Sidebar({route,open,setOpen}:{route:string;open:boolean;setOpen:Dispatch<SetStateAction<boolean>>}){
 return <aside><div className="brand"><b>F5</b><div>DeviceOps<small>OPERATIONS CENTER</small></div></div><button className="mobile-toggle" aria-expanded={open} aria-controls="react-nav" onClick={()=>setOpen(!open)}>Разделы</button><nav id="react-nav" className={open?'open':''} aria-label="Основные разделы">{groups.map(([group,items])=><section key={group}><h2>{group}</h2>{items.map(([id,label,icon])=><a key={id} href={'#'+id} aria-current={route===id?'page':undefined} onClick={()=>setOpen(false)}><Icon path={icon}/><span>{label}</span></a>)}</section>)}</nav><div className="foot">React Preview · пилот 1.1.0<br/><a href="/">Открыть текущую панель</a></div></aside>;
}
function Login({onLogin}:{onLogin:(session:Session)=>void}){const [busy,setBusy]=useState(false),[error,setError]=useState('');
 async function submit(e:FormEvent<HTMLFormElement>){e.preventDefault();if(busy)return;setBusy(true);setError('');const f=e.currentTarget;const data=new FormData(f),secret=String(data.get('secret')||'');const field=f.elements.namedItem('secret');if(field instanceof HTMLInputElement)field.value='';try{onLogin(await login(String(data.get('login')||'').trim(),secret));}catch(e){setError(e instanceof ApiError&&e.status===401?'Неверный логин, пароль или ключ.':messageOf(e));}finally{setBusy(false);}}
 return <form className="login" onSubmit={submit}><h2>Вход в F5 DeviceOps</h2><p>Личный аккаунт администратора. Для аварийного входа оставьте логин пустым.</p><label>Логин<input name="login" autoComplete="username"/></label><label>Пароль или ключ сервера<input name="secret" type="password" autoComplete="current-password" required/></label><button disabled={busy}>{busy?'Вход…':'Войти'}</button><p role="alert">{error}</p></form>;
}
function fmt(v?:string|null){if(!v)return '—';const d=new Date(v);return Number.isFinite(d.getTime())?d.toLocaleString('ru-RU'):'—';}
interface FleetRow { id?:string;name?:string;club?:string;online?:boolean;serviceOnline?:boolean;lastSeen?:string;kind?:string;status?:string;stage?:string;message?:string;text?:string;code?:string;component?:string;type?:string;detail?:string;updated?:string;at?:string;created?:string }
function ReadPanel({route,session,onExpire}:{route:string;session:Session;onExpire:()=>void}){
 const [rows,setRows]=useState<FleetRow[]|null>(null),[error,setError]=useState(''),[query,setQuery]=useState(''),[epoch,setEpoch]=useState(0);
 useEffect(()=>{const c=new AbortController();let disposed=false;setRows(null);setError('');const load=async()=>{try{const path=route==='stations'?'/agents':route==='operations'?'/operations':'/events?limit=100';const data=await readAdmin<FleetRow[]>(path,session,c.signal);if(!Array.isArray(data))throw Error('Неожиданный формат ответа');if(!disposed)setRows(data);}catch(e){if(disposed||c.signal.aborted)return;if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}};void load();return()=>{disposed=true;c.abort();};},[route,session,epoch,onExpire]);
 const items=useMemo(()=>Array.isArray(rows)?rows.filter(r=>!query.trim()||[r.name,r.club,r.kind,r.status,r.stage,r.message,r.text,r.code,r.component].some(v=>typeof v==='string'&&v.toLowerCase().includes(query.toLowerCase()))):[],[rows,query]);
 const metrics:[string,number][]=route==='stations'&&rows?[['Всего',rows.length],['В сети',rows.filter(a=>a.online).length],['Служба в сети',rows.filter(a=>a.serviceOnline).length],['Не в сети',rows.filter(a=>!a.online).length]]:[];
 return <><div className="metrics">{metrics.map(([k,v])=><article key={k}><span>{k}</span><strong>{v}</strong></article>)}</div><section className="panel"><div className="toolbar"><input aria-label="Поиск" placeholder="Поиск…" value={query} onChange={e=>setQuery(e.target.value)}/><button className="secondary" onClick={()=>setEpoch(x=>x+1)}>Обновить</button><a href={'/#'+route}>Все действия в текущей панели</a></div>{error?<p role="alert">{error}</p>:rows===null?<p role="status">Загрузка…</p>:items.length===0?<p>Нет данных по текущему фильтру.</p>:<div className="table-scroll"><table><thead>{route==='stations'?<tr><th>ПК</th><th>Клуб</th><th>Агент</th><th>Служба</th><th>Последняя связь</th></tr>:<tr><th>Тип</th><th>Состояние / описание</th><th>Время</th></tr>}</thead><tbody>{items.map((r,i)=>route==='stations'?<tr key={r.id||i}><td>{r.name||'—'}</td><td>{r.club||'—'}</td><td><span className={r.online?'online':'muted'}>{r.online?'В сети':'Не в сети'}</span></td><td>{r.serviceOnline?'В сети':'Не в сети'}</td><td>{fmt(r.lastSeen)}</td></tr>:<tr key={r.id||i}><td>{r.kind||r.code||r.component||r.type||'Событие'}</td><td>{[r.status,r.stage,r.message,r.text,r.detail].filter(v=>typeof v==='string').join(' · ')||'—'}</td><td>{fmt(r.updated||r.at||r.created)}</td></tr>)}</tbody></table></div>}</section></>;
}
function App(){const [route,setRoute]=useState(getRoute),[open,setOpen]=useState(false),[session,setSession]=useState<Session|null>(null),[loading,setLoading]=useState(true),[error,setError]=useState('');
 const expire=React.useCallback(()=>{setSession(null);setError('Сессия истекла. Войдите снова.');},[]);
 useEffect(()=>{const change=()=>setRoute(getRoute());window.addEventListener('hashchange',change);return()=>window.removeEventListener('hashchange',change);},[]);
 useEffect(()=>{const c=new AbortController();restore(c.signal).then(s=>{if(!c.signal.aborted)setSession(s);}).catch(e=>{if(!c.signal.aborted)setError(messageOf(e));}).finally(()=>{if(!c.signal.aborted)setLoading(false);});return()=>c.abort();},[]);
 useEffect(()=>{if(!session)return;const t=setTimeout(expire,Math.max(0,Date.parse(session.expiresAt)-Date.now()));return()=>clearTimeout(t);},[session,expire]);
 async function signout(){if(!session)return;try{await logout(session);setSession(null);setError('');}catch(e){if(e instanceof ApiError&&e.status===401)expire();else setError('Выход не подтверждён: '+messageOf(e));}}
 return <div className="shell"><Sidebar route={route} open={open} setOpen={setOpen}/><main><header><div><small>F5 / IT OPERATIONS</small><h1>{routes.find(r=>r[0]===route)?.[1]}</h1><p>Экспериментальная панель · рабочие операции остаются в основной версии.</p></div>{session&&<button className="secondary" onClick={signout}>Выйти</button>}</header>{error&&<p role="alert">{error}</p>}{loading?<p role="status">Проверка сессии…</p>:!session?<Login onLogin={s=>{setError('');setSession(s);}}/>:route==='webrules'?<WebsitePanel session={session} onExpire={expire}/>:route==='tickets'?<TicketsPanel session={session} onExpire={expire}/>:route==='releases'?<ReleasesPanel session={session} onExpire={expire}/>:route==='assets'?<AssetsPanel session={session} onExpire={expire}/>:route==='deployment'?<DeploymentPanel session={session} onExpire={expire}/>:route==='api'?<ApiPanel/>:route==='hardware'?<HardwarePanel session={session} onExpire={expire}/>:route==='network'?<LanPanel session={session} onExpire={expire}/>:route==='traffic'?<TrafficPanel session={session} onExpire={expire}/>:route==='analytics'?<AnalyticsPanel session={session} onExpire={expire}/>:route==='telegram'?<TelegramPanel session={session} onExpire={expire}/>:route==='staff'?<StaffPanel session={session} onExpire={expire}/>:route==='storage'?<NasStoragePanel session={session} onExpire={expire}/>:native.has(route)?<ReadPanel key={route} route={route} session={session} onExpire={expire}/>:<section className="panel"><h2>Раздел пока в текущей панели</h2><p>Функциональность не заменена заглушкой: откройте существующий рабочий раздел.</p><a className="action" href={'/#'+route}>Открыть раздел</a></section>}</main></div>;
}
const mount=document.getElementById('root');if(!mount)throw Error('Missing React root');createRoot(mount).render(<App/>);
