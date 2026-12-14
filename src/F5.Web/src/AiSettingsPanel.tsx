import {Bot,SlidersHorizontal,Monitor,RefreshCw,MessagesSquare,ShieldCheck} from 'lucide-react';
import {AdminAiChat} from './AdminAiPanel';
import {PanelCard,ActionLink} from './PanelCard';
import {FeatureSwitch,SelectField,choices} from './WorkspaceUi';
import {useResource,type PageProps} from './TelemetryUi';
import {Feedback} from './AdminUi';
import {useEffect,useRef,useState} from 'react';
import {readAdmin,writeAdmin,ApiError,messageOf} from './api';

interface Options {model:string;outputTokens:number;timeoutSeconds:number;style:string}
const defaults:Options={model:'',outputTokens:512,timeoutSeconds:45,style:'standard'};
interface Settings {revision:number;enabled:boolean;configured:boolean;canChange:boolean;provider:'local';settings?:Options|null}
interface Readiness {state:string;at:string;modelListed:boolean;memory:{state:string;availableMiB:number|null;outputTokens:number}}
const memoryLabels:Record<string,string>={unknown:'Память не измерена','low-memory':'Недостаточно RAM · генерация запрещена',economy:'Экономичный режим',standard:'Стандартный режим'};
const readinessLabels:Record<string,string>={'not-configured':'Модель не настроена',busy:'Локальный AI занят',unavailable:'Локальный API недоступен','invalid-response':'Некорректный ответ API',timeout:'Истекло время проверки','model-listed':'Модель найдена в списке API','model-not-listed':'Указанная модель отсутствует в списке API'};

function ModelOptions({initial,disabled,onSave}:{initial:Options;disabled:boolean;onSave:(o:Options)=>void}){
 const [draft,setDraft]=useState(initial);
 const invalid=!Number.isInteger(draft.timeoutSeconds)||draft.timeoutSeconds<10||draft.timeoutSeconds>90||
   !Number.isInteger(draft.outputTokens)||draft.outputTokens<128||draft.outputTokens>512||draft.model.includes('://');
 return <form className="model-options" onSubmit={e=>{e.preventDefault();if(!disabled&&!invalid)onSave({...draft,model:draft.model.trim()});}}>
  <label>Модель LM Studio<input placeholder="Из F5_ADMIN_AI_MODEL" maxLength={160} value={draft.model} disabled={disabled} onChange={e=>setDraft({...draft,model:e.target.value})}/></label>
  <SelectField label="Стиль ответа" value={draft.style} disabled={disabled} onChange={style=>setDraft({...draft,style})} options={choices([['brief','Краткий вывод'],['standard','Обычный'],['detailed','Подробный разбор']])}/>
  <label>Ответ, токенов<input type="number" min={128} max={512} required value={draft.outputTokens||''} disabled={disabled} onChange={e=>setDraft({...draft,outputTokens:Number(e.target.value)})}/></label>
  <label>Ожидание, с<input type="number" min={10} max={90} required value={draft.timeoutSeconds||''} disabled={disabled} onChange={e=>setDraft({...draft,timeoutSeconds:Number(e.target.value)})}/></label>
  <small>Укажите ID загруженной модели или оставьте поле пустым для настройки сервера. API LM Studio работает на 127.0.0.1:1234. Лимит ответа от 128 до 512 токенов зависит от свободной памяти. Ожидание от 10 до 90 секунд.</small>
  <button type="submit" disabled={disabled||invalid||JSON.stringify(initial)===JSON.stringify(draft)}>Сохранить параметры</button>
 </form>;
}

export function AiSettingsPanel(props:PageProps){
 const {session,onExpire}=props;
 const settings=useResource<Settings>('/diagnostics/ai-settings',props,5000);
 const [saved,setSaved]=useState<Settings|null>(null);
 const state=saved&&settings.data&&saved.revision>settings.data.revision?saved:settings.data;
 const [busy,setBusy]=useState(false),[error,setError]=useState(''),[notice,setNotice]=useState('');
 const [expanded,setExpanded]=useState(false);
 const pending=useRef(false),probe=useRef<AbortController|null>(null);
 const [readiness,setReadiness]=useState<Readiness|null>(null),[checking,setChecking]=useState(false);
 useEffect(()=>{
  setReadiness(null);setChecking(false);
  return()=>{probe.current?.abort();probe.current=null;};
 },[state?.revision,state?.configured,session]);
 async function check(){
  if(!state?.enabled||!state.configured||probe.current||pending.current)return;
  const c=new AbortController();probe.current=c;setChecking(true);setError('');setReadiness(null);
  try{const result=await readAdmin<Readiness>('/diagnostics/ai-readiness',session,c.signal);if(!c.signal.aborted&&probe.current===c)setReadiness(result);}
  catch(e){if(!c.signal.aborted){if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}}
  finally{if(probe.current===c){probe.current=null;setChecking(false);}}
 }
 async function change(enabled:boolean,options?:Options){
  if(!state?.canChange||pending.current||settings.error)return;
  if(!window.confirm(options?'Сохранить параметры и завершить текущие запросы Admin AI?':enabled?'Включить локальный Admin AI для администраторов клуба?':'Отключить Admin AI и отменить активный запрос?'))return;
  probe.current?.abort();probe.current=null;setChecking(false);setReadiness(null);
  pending.current=true;setBusy(true);setError('');setNotice('');
  try{
   const next=await writeAdmin<Settings>('/diagnostics/ai-settings',session,{revision:state.revision,enabled,confirm:true,settings:options});
   setSaved(next);setNotice(options?'Параметры сохранены.':enabled?'Режим разрешён.':'Admin AI отключён.');
   setExpanded(enabled&&!next.configured);
  }catch(e){if(e instanceof ApiError&&e.status===401)onExpire();else setError(e instanceof ApiError&&e.status===409?'Настройки уже изменились. Проверьте актуальные значения.':messageOf(e));}
  finally{pending.current=false;setBusy(false);settings.refresh();}
 }
 if(!state||settings.error)return <PanelCard icon={Bot} title="Админский AI" description={settings.error||'Чтение настроек…'} action={<button className="secondary" onClick={settings.refresh}>Обновить</button>}/>;
 const owner=state.canChange,active=state.enabled;
 return <div className="settings-stack ai-center">
  <PanelCard icon={Bot} className="ai-control" title={!active?'Admin AI выключен':state.configured?'Админский AI включён':'Требуется модель'}
   description={owner?'Диагностика на сервере клуба. Ответы доступны администраторам.':'Режим и параметры меняет старший администратор.'}
   action={<FeatureSwitch label="Разрешить Admin AI" checked={active} disabled={busy||!owner} onChange={v=>void change(v)}/>}>
   <Feedback error={error} notice={notice}/>
   {active&&<>
    <div className="toolbar">
     {owner&&<button className="secondary" aria-expanded={expanded} onClick={()=>setExpanded(!expanded)}><SlidersHorizontal size={16}/>Параметры модели</button>}
     <button className="secondary" disabled={busy||checking||!state.configured} onClick={()=>void check()}><ShieldCheck size={16}/>{checking?'Проверка…':'Проверить локальную модель'}</button>
     {!state.configured&&<small>Настройте LM Studio на сервере клуба.</small>}
    </div>
    {owner&&expanded&&<ModelOptions key={state.revision} initial={state.settings??defaults} disabled={busy} onSave={o=>void change(true,o)}/>}
    {readiness&&<div className="ai-readiness" role="status">
     <article className="settings-card"><h3>Локальный API</h3><p>{readinessLabels[readiness.state]||'Неизвестный результат'} · {new Date(readiness.at).toLocaleTimeString('ru-RU')}</p><small>Проверяется присутствие модели в списке API.</small></article>
     <article className="settings-card"><h3>Ресурсы сервера</h3><p>{readiness.memory.availableMiB==null?'RAM не измерена':(readiness.memory.availableMiB/1024).toLocaleString('ru-RU',{maximumFractionDigits:1})+' ГиБ доступно'} · {memoryLabels[readiness.memory.state]} · лимит ответа {readiness.memory.outputTokens} токенов</p></article>
    </div>}
   </>}
  </PanelCard>
  {active&&state.configured&&<AdminAiChat key={state.revision} {...props}/>}
 </div>;
}

interface GuestStation {id:string;name:string;club:string;online:boolean;networkTools:boolean;uiAutomation:boolean;displayChanges:boolean;peripheralChanges:boolean;windowExploration:boolean}
const access=[['networkTools','Сеть'],['uiAutomation','Сценарии'],['displayChanges','Экран'],['peripheralChanges','Устройства'],['windowExploration','Окна']] as const;
export function GuestAiStations(props:PageProps){
 const fleet=useResource<GuestStation[]>('/guest-support/enabled-stations',props,10000);
 const rows=[...fleet.data??[]].sort((a,b)=>a.name.localeCompare(b.name,'ru',{numeric:true}));
 return <PanelCard icon={MessagesSquare} title="Гостевой AI" description="Здесь только ПК с включённым помощником. Модель и разрешения задаются в карточке станции."
  action={<div className="toolbar"><button className="secondary" disabled={fleet.loading} onClick={fleet.refresh}><RefreshCw size={15}/>Обновить</button><ActionLink href="#stations">Все станции</ActionLink></div>}>
  <Feedback error={fleet.error}/>
  {fleet.loading&&!fleet.data?<p role="status">Загрузка…</p>:!fleet.error&&!rows.length?<p className="ai-empty">Пока нет станций с включённым AI. Откройте карточку ПК и выберите «Гостевой AI».</p>:
  <div className="ai-stations">{rows.map(pc=><article key={pc.id} className="settings-card ai-station">
   <div className="ai-station-title"><Monitor size={18}/><strong>{pc.name}</strong><span className={pc.online?'online':'muted'}>{pc.online?'В сети':'Нет связи'}</span></div>
   <div className="ai-tags"><span>Чат</span>{access.filter(([key])=>pc[key]).map(([key,title])=><span key={key}>{title}</span>)}</div>
   <ActionLink href={'#stations?pc='+encodeURIComponent(pc.id)+'&tab=ai'} aria-label={'Настроить AI на '+pc.name}>Настроить на ПК</ActionLink>
  </article>)}</div>}
 </PanelCard>;
}
