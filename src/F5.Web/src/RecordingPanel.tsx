import {useEffect,useRef,useState} from 'react';
import {ArrowDown,ArrowUp,CircleDot,Download,Monitor,MousePointer2,Pause,Play,Square,Trash2} from 'lucide-react';
import {ApiError,messageOf,writeAdmin} from './api';
import {StationSelect,useResource,type PageProps,type Station} from './TelemetryUi';
import {WorkerStatus} from './StationReadiness';
import './recording.css';

type Step={atMs:number;kind:'button'|'tab';name:string;window:string;automationId:string};
type Frame={id:string;phase:string;steps:Step[];sha256?:string;application?:string;error?:string;hint?:string};
type Report={target:string;command:string;frame:Frame};
type Lease={path:string;leaseId:string};
const targets=[
 ['update-ghub','Logitech G HUB'],['update-nvidia-app','NVIDIA App'],['update-nvidia-driver','Драйвер NVIDIA'],
 ['application','Окно приложения'],['mouse','Мышь'],['sound','Звук'],
 ...[['steam','Steam'],['epic','Epic Games Launcher'],['riot','Riot Client'],['battlenet','Battle.net'],['tlauncher','TLauncher'],['ea-app','EA app'],['ubisoft','Ubisoft Connect'],['gog','GOG GALAXY']].map(([key,title])=>['update-launcher-'+key,'Установщик · '+title])
];
const phases:Record<string,string>={requested:'Подключение',waiting:'Выбор окна на ПК',recording:'Идёт запись',paused:'Пауза',stopped:'Запись завершена',failed:'Запись прервана'};
const hints:Record<string,string>={waiting:'Дождитесь подключения к окну на ПК.',focus:'Покажите выбранное окно на переднем плане. Действия в других окнах пропускаются.',missed:'Один из элементов стал недоступен. Проверьте последовательность.',listening:'Окно подключено. Выполняйте действия на станции.'};
const reasons:Record<string,string>={expired:'Станция не ответила вовремя или истёк срок записи.',cancelled:'Оператор отменил запись.',busy:'Станция занята или заблокирована.',unavailable:'Не удалось прочитать окно через FlaUI. Проверьте подключение и сеанс.',unsupported:'Окно не предоставляет события UI Automation.',package:'Не удалось проверить или открыть установщик. Проверьте файл и подпись издателя.'};
const guid=()=>Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join('');
const complete=(f:Frame)=>['stopped','failed'].includes(f.phase);
const timestamp=(ms:number)=>[Math.floor(ms/60000),Math.floor(ms/1000)%60].map(n=>String(n).padStart(2,'0')).join(':');

export function RecordingPanel({active,...props}:PageProps&{active:boolean}){
 const {session,onExpire}=props;
 const fleet=useResource<Station[]>(active?'/agents':null,props,8000);
 const [pc,setPc]=useState(''),[target,setTarget]=useState(targets[0][0]);
 const [report,setReport]=useState<Report>(),[steps,setSteps]=useState<Step[]>([]);
 const [notice,setNotice]=useState(''),[error,setError]=useState(''),[busy,setBusy]=useState(false);
 const [lease,setLease]=useState<Lease>(),current=useRef<Lease|undefined>(undefined),sequence=useRef(0);
 const station=fleet.data?.find(s=>s.id===pc);
 const frame=report?.frame,finished=!!frame&&complete(frame),running=!!lease;
 const installer=target.startsWith('update-'),launcher=target.startsWith('update-launcher-'),dialog=target==='mouse'||target==='sound';
 const eligible=station?.online&&station.serviceOnline&&station.automationStatus==='on-demand';
 const startAllowed=!!eligible&&!fleet.error&&!busy&&!running;
 const displayed=finished?steps:frame?.steps||[];
 function accept(ticket:Lease,result:Report,n:number){
  if(current.current!==ticket||n!==sequence.current)return;
  setReport(result);setSteps(result.frame.steps);setError('');
  if(complete(result.frame)){
   current.current=undefined;setLease(undefined);fleet.refresh();
  }
 }
 function failure(e:unknown){
  if(e instanceof ApiError&&e.status===401)onExpire();
  setError(messageOf(e));
 }
 async function control(command:string){
  if(busy)return;
  const start=command==='start';
  if(start&&(!startAllowed||displayed.length>0&&!window.confirm('Начать новую запись? Текущие шаги будут заменены.')))return;
  const ticket=start?{path:'/agents/'+pc+'/recording',leaseId:guid()}:current.current;
  if(!ticket)return;
  if(start){current.current=ticket;setReport(undefined);setSteps([]);}
  const n=++sequence.current;
  setBusy(true);setError('');setNotice('');
  try{
   const r=await writeAdmin<Report>(ticket.path,session,{leaseId:ticket.leaseId,command,target:start?target:undefined});
   if(current.current!==ticket)return;
   if(start)setLease(ticket);
   accept(ticket,r,n);
  }catch(e){if(start)current.current=undefined;failure(e);}
  finally{setBusy(false);}
 }
 useEffect(()=>{
  if(!active)return;
  function leave(){
   const ticket=current.current;
   if(!ticket)return;
   current.current=undefined;setLease(undefined);
   setReport(r=>{if(!r)return r;return {...r,frame:{...r.frame,phase:'failed',error:'cancelled'}};});
   void writeAdmin(ticket.path,session,{leaseId:ticket.leaseId,command:'stop'}).catch(()=>{});
  }
  window.addEventListener('pagehide',leave);
  return ()=>{window.removeEventListener('pagehide',leave);leave();};
 },[active,session]);
 useEffect(()=>{
  if(!lease||busy||!active)return;
  const ticket=lease,abort=new AbortController();
  let timer=0;
  async function poll(){
   const n=++sequence.current;
   try{
    const r=await writeAdmin<Report>(ticket.path,session,{leaseId:ticket.leaseId,command:'read'},abort.signal);
    if(!abort.signal.aborted)accept(ticket,r,n);
   }catch(e){
    if(abort.signal.aborted)return;
    failure(e);
    if(e instanceof ApiError&&[401,404].includes(e.status)){
     current.current=undefined;setLease(undefined);
     setReport(r=>r?{...r,frame:{...r.frame,phase:'failed',error:'expired'}}:r);
     return;
    }
   }
   if(!abort.signal.aborted&&current.current===ticket)timer=window.setTimeout(poll,1000);
  }
  timer=window.setTimeout(poll,500);
  return ()=>{abort.abort();window.clearTimeout(timer);};
 },[active,lease,busy,session]);
 function edit(index:number,offset:number){
  const next=steps.slice(),[step]=next.splice(index,1);
  if(offset)next.splice(index+offset,0,step);
  setSteps(next);setNotice('');
 }
 function scenario(){
  return {Schema:1,Kind:target,Sha256:frame?.sha256,Steps:steps.map(s=>({Window:s.window,Name:s.name,AutomationId:s.automationId}))};
 }
 function save(){
  const output=installer&&frame?.phase==='stopped'?scenario():{schema:1,kind:'manual-guide',application:frame?.application,steps};
  const link=document.createElement('a'),url=URL.createObjectURL(new Blob([JSON.stringify(output,null,2)],{type:'application/json'}));
  link.href=url;link.download='F5-'+target+'.json';link.click();window.setTimeout(()=>URL.revokeObjectURL(url),1500);
 }
 async function submit(){
  if(!steps.length||busy||!finished||frame?.phase!=='stopped')return;
  if(installer&&!window.confirm('Утвердить показанные действия для этого SHA-256? Сценарий с таким же хешем будет заменён.'))return;
  setBusy(true);setError('');
  try{
   if(dialog){
    await writeAdmin('/guest-scenario-drafts',session,{key:guid(),revision:0,scenarioId:null,name:null,description:null,dialog:target,days:7,steps:steps.map(({kind,name})=>({kind,name}))});
    setNotice('Черновик сохранён. Откройте его в линейном редакторе.');
   }else if(installer&&!launcher){
    await writeAdmin('/scenarios',session,scenario());
    setNotice('Сценарий опубликован. Он применяется при совпадении SHA-256 и разрешении центральных сценариев на ПК.');
   }
  }catch(e){failure(e);}finally{setBusy(false);}
 }
 const pending=report?.command==='stop'&&running;
 const recording=frame?.phase==='recording',paused=frame?.phase==='paused';
 const selectionLocked=running||busy||!!frame;
 return <section className="recorder">
  <article className="settings-card recorder-setup">
   <h3><Monitor size={19}/> Источник записи</h3>
   <StationSelect label="ПК для записи" value={pc} onChange={setPc} stations={fleet.data||[]} available={s=>s.online&&s.serviceOnline} disabled={selectionLocked}/>
   <label>Что записать<select value={target} onChange={e=>setTarget(e.target.value)} disabled={selectionLocked}>
    {targets.map(([key,title])=><option key={key} value={key}>{title}</option>)}
   </select></label>
   {station&&!running&&!finished&&<WorkerStatus pc={station}/>}
   {station?.automationReady&&!finished&&!running&&<p>Перед записью закройте вручную запущенный Worker.</p>}
   <p>{installer?'На станции администратор выбирает подписанный EXE и подтверждает его запуск. Установка реальная.':dialog?'Откройте на ПК классическое окно настроек. Для линейного сценария оставьте до четырёх разрешённых шагов.':'Выберите окно на станции. Действия можно сохранить как инструкцию для ручного выполнения.'}</p>
   <small>Только кнопки и вкладки выбранного окна. Без ввода с клавиатуры и снимков экрана. До 15 минут и 40 шагов.</small>
   {!running&&!finished&&<button disabled={!startAllowed} onClick={()=>void control('start')}><CircleDot size={17}/>Начать запись</button>}
   {running&&<div className="toolbar">
    {(recording||paused)&&<button className="secondary" disabled={busy||pending||frame?.hint==='local-pause'} onClick={()=>void control(paused?'resume':'pause')}>{paused?<Play size={16}/>:<Pause size={16}/>}{paused?'Продолжить':'Пауза'}</button>}
    <button className="rec-stop" disabled={busy||pending} onClick={()=>void control('stop')}><Square size={15}/>Остановить</button>
   </div>}
   {finished&&<button className="secondary" disabled={busy} onClick={()=>{if(!steps.length||window.confirm('Очистить текущий список шагов и выбрать новый источник?')){setReport(undefined);setSteps([]);setError('');setNotice('');}}}>Новая запись</button>}
   {(error||fleet.error)&&<p role="alert">{error||fleet.error}</p>}
  </article>
  <article className="settings-card rec-timeline">
   <div className="section-heading"><h3>Действия · {displayed.length}</h3>
    <span role="status" className="rec-phase" data-phase={frame?.phase}>{pending?'Завершаем…':frame?phases[frame.phase]:'До начала записи'}</span>
   </div>
   {frame?.error&&<p role="alert">{reasons[frame.error]}</p>}
   {running&&<p>{frame?.phase==='requested'?'Ожидаем Agent. Проверьте запрос Windows на выбранном ПК.':frame?.phase==='waiting'?'На станции выберите источник в окне «Запись действий».':paused?'Если пауза включена на ПК, продолжите запись там же.':(hints[frame?.hint||'']||'Остановка записи не закрывает приложение. При выходе из редактора запись завершится.')}</p>}
   {frame?.application&&<strong>{frame.application}</strong>}
   {frame?.sha256&&<small className="rec-hash">SHA-256 · {frame.sha256}</small>}
   {displayed.length===0?<div className="rec-empty"><MousePointer2 size={26}/><b>{finished?'Действий нет':'Здесь появятся шаги'}</b><span>{finished?'Проверьте, поддерживает ли окно события UI Automation.':'После подключения выполните действия на выбранном ПК.'}</span></div>:
    <ol>{displayed.map((s,i)=><li key={i}>
     <span className="rec-number">{i+1}</span><div><b>{s.name}</b>
      <small>{timestamp(s.atMs)} · {s.kind==='button'?'Кнопка':'Вкладка'}{s.window?' · '+s.window:''}{s.automationId?' · '+s.automationId:''}</small></div>
     {finished&&<div className="rec-tools">
      <button className="secondary" disabled={busy||i===0} aria-label={'Шаг '+(i+1)+' выше'} onClick={()=>edit(i,-1)}><ArrowUp size={15}/></button>
      <button className="secondary" disabled={busy||i===steps.length-1} aria-label={'Шаг '+(i+1)+' ниже'} onClick={()=>edit(i,1)}><ArrowDown size={15}/></button>
      <button className="secondary" disabled={busy} aria-label={'Удалить шаг '+(i+1)} onClick={()=>edit(i,0)}><Trash2 size={15}/></button>
     </div>}
    </li>)}</ol>}
   {finished&&steps.length>0&&<>
    {launcher&&<p>Для лаунчера импортируйте JSON в локальный редактор сценариев и утвердите его на станции.</p>}
    {dialog&&steps.length>4&&<p>Оставьте до четырёх шагов для сохранения черновика.</p>}
    <div className="toolbar">
     {frame?.phase==='stopped'&&(installer&&!launcher||dialog)&&<button disabled={busy||dialog&&steps.length>4} onClick={()=>void submit()}>{dialog?'Сохранить черновик':'Утвердить и опубликовать'}</button>}
     <button className="secondary" onClick={save}><Download size={16}/>Скачать JSON</button>
    </div>
   </>}
   {notice&&<p role="status">{notice}</p>}
  </article>
 </section>;
}
