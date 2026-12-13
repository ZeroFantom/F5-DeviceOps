import {Sections} from './Timeline';
import {StationPoolPanel} from './StationPoolPanel';
import {NavAction} from './WorkspaceUi';
import {useEffect,useRef,useState} from 'react';
import {readAdmin,writeAdmin,ApiError,messageOf} from './api';
import type {Session} from './api';

interface Settings {revision:number;enabled:boolean;configured:boolean;canChange:boolean;provider:'local'}
interface Readiness {state:string;at:string;modelListed:boolean;memory:{state:string;availableMiB:number|null;outputTokens:number}}
const memoryLabels:Record<string,string>={unknown:'Память не измерена','low-memory':'Недостаточно RAM · генерация запрещена',economy:'Экономичный режим',standard:'Стандартный режим'};
const readinessLabels:Record<string,string>={'not-configured':'Модель не настроена',busy:'Локальный AI занят',unavailable:'Локальный API недоступен','invalid-response':'Некорректный ответ API',timeout:'Истекло время проверки','model-listed':'Модель найдена в списке API','model-not-listed':'Указанная модель отсутствует в списке API'};
export function AiSettingsPanel({session,onExpire}:{session:Session;onExpire:()=>void}){
 const [state,setState]=useState<Settings|null>(null),[busy,setBusy]=useState(false),[error,setError]=useState(''),[notice,setNotice]=useState('');
 const pending=useRef(false),probe=useRef<AbortController|null>(null);
 const [readiness,setReadiness]=useState<Readiness|null>(null),[checking,setChecking]=useState(false);
 useEffect(()=>{setReadiness(null);setChecking(false);return()=>{probe.current?.abort();probe.current=null;};},[state?.revision,state?.enabled,state?.configured,session]);
 useEffect(()=>{if(!state?.enabled||!state.configured){probe.current?.abort();probe.current=null;setChecking(false);}},[state?.enabled,state?.configured]);
 async function check(){if(!state?.enabled||!state.configured||probe.current||pending.current)return;
  const c=new AbortController();probe.current=c;setChecking(true);setError('');setReadiness(null);
  try{const result=await readAdmin<Readiness>('/diagnostics/ai-readiness',session,c.signal);if(!c.signal.aborted&&probe.current===c)setReadiness(result);}
  catch(e){if(!c.signal.aborted&&probe.current===c){if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}}
  finally{if(probe.current===c){probe.current=null;setChecking(false);}}
 }
 useEffect(()=>{const c=new AbortController();let reading=false;
  async function load(){if(reading||pending.current)return;reading=true;try{const next=await readAdmin<Settings>('/diagnostics/ai-settings',session,c.signal);if(!c.signal.aborted&&!pending.current){setState(next);setError('');}}catch(e){if(!c.signal.aborted){setState(null);if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}}finally{reading=false;}}
  void load();const timer=window.setInterval(load,5000);return()=>{c.abort();clearInterval(timer);};
 },[session,onExpire]);
 async function change(){if(!state?.canChange||pending.current)return;
  const enabled=!state.enabled;
  if(!window.confirm(enabled?'Включить локальный Admin AI для администраторов клуба? Запросы будут обрабатываться моделью на сервере.':'Выключить Admin AI и отменить активный запрос?'))return;
  probe.current?.abort();probe.current=null;setChecking(false);setReadiness(null);
  pending.current=true;setBusy(true);setError('');setNotice('');
  try{const next=await writeAdmin<Settings>('/diagnostics/ai-settings',session,{revision:state.revision,enabled,confirm:true});setState(next);setNotice(next.enabled?'Режим разрешён.':'Admin AI отключён.');}
  catch(e){setState(null);if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}
  finally{pending.current=false;setBusy(false);}
 }
 const [part,setPart]=useState('Admin AI');
 return <div className="settings-stack"><Sections label="Разделы AI" value={part} onChange={setPart} items={['Admin AI','Гостевой AI','Пул станций']}/>
 {part==='Admin AI'&&<section className="panel"><div className="section-heading"><div><h2>Admin AI</h2><p>Локальный диагностический помощник. По умолчанию отключён.</p></div></div>
 {state?<><article className="feature-card"><div className="feature-text"><strong>Разрешить Admin AI</strong><p>{state.canChange?'Включение и выключение доступно старшему администратору.':'Изменить режим может только старший администратор.'}</p></div><button type="button" className="feature-switch" role="switch" aria-label="Разрешить Admin AI" aria-checked={state.enabled} disabled={busy||!state.canChange} onClick={()=>void change()}><span/></button></article>
 <p role="status">{!state.enabled?'Отключён':state.configured?'Разрешён · модель указана, доступность не проверена':'Разрешён · требуется настройка модели на сервере'}</p><div className="toolbar"><button type="button" className="secondary" disabled={busy||checking||!state.enabled||!state.configured} onClick={()=>void check()}>{checking?'Проверка…':'Проверить локальную модель'}</button></div>{readiness&&state.enabled&&state.configured&&<div className="ai-readiness"><article className="settings-card"><h3>Локальный API</h3><p role="status">{readinessLabels[readiness.state]||'Неизвестный результат'} · {new Date(readiness.at).toLocaleString('ru-RU')}</p><small>Наличие в списке не подтверждает загрузку или качество ответов.</small></article><article className="settings-card"><h3>Ресурсы сервера</h3><p>RAM сервера: {readiness.memory.availableMiB==null?'нет данных':(readiness.memory.availableMiB/1024).toLocaleString('ru-RU',{maximumFractionDigits:1})+' ГиБ доступно'} · {memoryLabels[readiness.memory.state]||'Неизвестно'} · лимит ответа: {readiness.memory.outputTokens} токенов. VRAM не измеряется.</p><small>Снимок ручной проверки, не непрерывный мониторинг. Память проверяется сервером перед генерацией.</small></article></div>}</>:<p role="status">Настройки пока недоступны.</p>}
 <p>LM Studio устанавливается и настраивается вручную только на сервере клуба. Включение режима не устанавливает программы ни на сервер, ни на ПК администратора. Облачные AI-провайдеры не поддерживаются.</p>
 {error&&<p role="alert" className="feedback error">{error}</p>}{notice&&<p role="status">{notice}</p>}</section>
 }{part==='Гостевой AI'&&<section className="panel"><h2>AI-поддержка на гостевых ПК</h2><p>Каждый администратор может отдельно включить или выключить AI-чат и виджет на выбранной станции. Новые станции получают выключенный режим. Подготовка локальной модели и LM Studio на Agent разрешена только после включения поддержки и входа гостя. Выключение отменяет подготовку, но не удаляет уже установленные компоненты.</p><div className="toolbar"><NavAction to="#stations">Настроить AI на рабочих станциях</NavAction></div></section>}<div hidden={part!=='Пул станций'}><StationPoolPanel session={session} onExpire={onExpire}/></div></div>;
}
