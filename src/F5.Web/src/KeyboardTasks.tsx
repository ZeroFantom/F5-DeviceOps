import {useEffect,useLayoutEffect,useRef,useState} from 'react';
import {Download,Keyboard,Palette,RotateCcw,ScanLine} from 'lucide-react';
import {askConfirm} from './ActionDialog';
import {Feedback,useMutation} from './AdminUi';
import {writeAdmin} from './api';
import {date,type PageProps,type Station} from './TelemetryUi';
import {linuxMode} from './LinuxStation';
import {recentObservation,ucalKeyboard,type Observation} from './PeripheralPresencePanel';

const tasks=[
 {kind:'update-keyboard-check',icon:ScanLine,label:'Проверить клавиатуру',
  detail:'Определить модель UCAL по USB и проверить программу Redragon 2.0 и её профиль по SHA-256.'},
 {kind:'update-keyboard-cache',icon:Download,label:'Загрузить в кэш',
  detail:'Архив Redragon для UCAL PRO / PRO-MAX и подходящий драйвер Windows Update. Без установки.'}
] as const;
type Kind=typeof tasks[number]['kind']|'rgb-keyboard'|'rgb-keyboard-restore';
const lighting=(kind:string)=>kind==='rgb-keyboard'||kind==='rgb-keyboard-restore';
interface Job {id:string;kind:string;state:string;created:string;updated?:string|null;progress?:string|null;result?:string|null;cancelRequested?:boolean;color?:string|null}
export interface KeyboardStation extends Station {serviceVersion?:string|null;jobs:Job[];snapshot?:{agentVersion?:string|null;os?:string}|null}
interface Response {id:string;status:string;jobId?:string|null}
const labels:Record<string,string>={
 queued:'В очереди',delivered:'Выполняется',completed:'Завершено',failed:'Ошибка',cancelled:'Отменено',declined:'Отклонено',expired:'Истекло время',
 busy:'ПК занят',offline:'ПК не в сети','service-offline':'Служба не в сети','old-service':'Обновите службу Windows',
 'old-agent':'Обновите агент Windows','not-ready':'Команда недоступна','not-found':'ПК не найден','admin-required':'Нужен администратор'
};
const active=(job:Job)=>job.state==='queued'||job.state==='delivered';
function JobStatus({job,fresh}:{job:Job;fresh:boolean}){
 const running=active(job);
 const action=job.kind==='rgb-keyboard-restore'?'Возврат эффекта · ':job.kind==='rgb-keyboard'?(job.color||'Цвет')+' · ':'';
 const status=running&&job.cancelRequested?'Запрошена отмена':labels[job.state]||job.state;
 const tone=running?'attention':job.state==='failed'?'urgent':undefined;
 return <div className="hw-keyboard-status">
  <div className="hw-heading">
   <span className="monitor-status" data-tone={fresh?tone:undefined}>{!fresh?'Последние данные · ':''}{action}{status}</span>
   <small>{date(job.updated||job.created)}</small>
  </div>
  {running&&fresh&&<progress aria-label={status}/>}
  <span>{running?job.progress||'Ожидаем ответ ПК':job.result||'ПК не передал подробности.'}</span>
 </div>;
}
export function KeyboardTasks({station,observation,stale,refresh,...props}:PageProps&{station:KeyboardStation;observation:Observation;stale:boolean;refresh:()=>void}){
 const m=useMutation(props);
 const [waiting,setWaiting]=useState<{id:string;kind:Kind}|null>(null);
 const [color,setColor]=useState('#AC9BFF');
 const valid=/^#[0-9A-F]{6}$/.test(color);
 const {id,name,serviceOnline,serviceVersion,jobs=[]}=station;
 const release=document.documentElement.dataset.release;
 const busy=!!waiting||jobs.some(active);
 const other=jobs.some(j=>active(j)&&!lighting(j.kind)&&!tasks.some(t=>t.kind===j.kind));
 const reason=stale?'Нет свежих данных о ПК.':!release?'Версия панели не определена.':other?'На ПК уже выполняется другое задание.':'';
 const serviceIssue=!serviceOnline?'Служба Windows не в сети.':serviceVersion!==release?'Для проверки и загрузки нужна служба Windows '+release+'.':'';
 const agentIssue=!station.online?'Агент не в сети.':station.snapshot?.agentVersion!==release?'Для подсветки нужен агент Windows '+release+'.':
  !station.policyRgbReady?'Агент не принимает команды подсветки. Проверьте разрешение удалённых команд.':'';
 // A passport or a prior successful task is never proof of a keyboard connected now.
 const keys=recentObservation(observation)?observation.data?.devices.filter(d=>d.kind==='keyboard'):null;
 const model=keys?.length===1&&keys[0].errorCode===0&&ucalKeyboard(keys[0])?keys[0].name:null;
 const modelIssue=!keys?'Ожидаем свежий список USB-устройств.':keys.length>1?'Подключено несколько клавиатур. Оставьте одну.':
  !model?'Нужна исправная Redragon K673RGB-PRO или PRO-MAX по USB с подтверждённым кодом HID.':'';
 const blocked=!!reason||busy||!!linuxMode(station);
 const canService=!blocked&&!serviceIssue,canRestore=!blocked&&!agentIssue,canApply=canRestore&&!!model&&valid;
 // A fleet update can arrive while the confirmation dialog is open.
 const serviceReady=useRef(false);
 useLayoutEffect(()=>{serviceReady.current=canService;return()=>{serviceReady.current=false;};},[canService,id]);
 useEffect(()=>{
  if(waiting&&jobs.some(j=>j.id===waiting.id&&j.kind===waiting.kind))setWaiting(null);
 },[waiting,jobs]);
 async function send(kind:Kind){
  if(kind==='rgb-keyboard'?!canApply||!recentObservation(observation):kind==='rgb-keyboard-restore'?!canRestore:!canService)return;
  await m.run(async()=>{
   if(kind==='update-keyboard-cache'&&!await askConfirm('Загрузить пакеты для клавиатуры в кэш на '+name+'?\n\nДля UCAL PRO / PRO-MAX служба проверит SHA-256 официального архива Redragon 2.0 и установщика. Драйвер Windows Update загрузится только при точном совпадении и разрешении политики.\n\nУстановка и запуск программ не выполняются.'))return;
   if(!lighting(kind)&&!serviceReady.current)return;
   const request=kind==='rgb-keyboard'?{agentIds:[id],kind,color}:kind==='rgb-keyboard-restore'?{agentIds:[id],kind}:{agentIds:[id],kind,confirmServicing:true};
   const rows=await writeAdmin<Response[]>('/jobs/batch',props.session,request);
   const row=rows.find(r=>r.id===id);
   if(row?.status!=='queued'||!row.jobId){
    m.setError('Задание не принято · '+(row?.status&&row.status!=='queued'?labels[row.status]||row.status:'нет подтверждения'));
   }else setWaiting({id:row.jobId,kind});
   refresh();
  });
 }
 function report(label:string,accepts:(kind:string)=>boolean){
  const pending=waiting&&accepts(waiting.kind);
  const job=pending?jobs.find(j=>j.id===waiting.id&&j.kind===waiting.kind):jobs.filter(j=>accepts(j.kind)).at(-1);
  return <div role="status" aria-label={label}>
   {job?<JobStatus job={job} fresh={!stale}/>:pending&&<small>В очереди · ожидаем отчёт ПК</small>}
  </div>;
 }
 if(linuxMode(station))return null;
 return <section className="panel hw-panel hw-keyboard">
  <header className="hw-heading">
   <h3><Keyboard size={18} aria-hidden/>Клавиатура · {name}</h3>
   <small>Служба Windows · {serviceVersion||'версия неизвестна'}</small>
  </header>
  {(reason||serviceIssue)&&<small role="status">{reason||serviceIssue}</small>}
  <div className="hw-keyboard-tasks">{tasks.map(({kind,icon:Icon,label,detail})=>
   <div key={kind}>
    <button type="button" className="secondary" disabled={!canService||m.busy} onClick={()=>void send(kind)}><Icon size={16} aria-hidden/>{label}</button>
    <small>{detail}</small>
    {report(label,k=>k===kind)}
   </div>
  )}</div>
  <section className="hw-keyboard-light">
   <div className="hw-heading">
    <strong>Подсветка по USB</strong>
    {model&&<span className="monitor-status" data-tone="ok">{model}</span>}
   </div>
   <small>Цвет действует, пока запущен агент. Профили клавиатуры сохраняются без изменений.</small>
   {(agentIssue||modelIssue)&&<small className="hw-keyboard-issue">{agentIssue||modelIssue}</small>}
   <div className="rgb-main">
    <label className="rgb-native">Цвет<input type="color" value={valid?color:'#000000'} disabled={!canRestore||!model||m.busy} onChange={e=>setColor(e.target.value.toUpperCase())}/></label>
    <label className="rgb-hex">HEX<input aria-label="HEX подсветки клавиатуры" maxLength={7} autoComplete="off" spellCheck={false} placeholder="#RRGGBB"
     disabled={!canRestore||!model||m.busy} aria-invalid={!valid} value={color} onChange={e=>setColor(e.target.value.toUpperCase())}/></label>
    <button type="button" disabled={!canApply||m.busy} onClick={()=>void send('rgb-keyboard')}><Palette size={16} aria-hidden/>Применить</button>
    <button type="button" className="secondary" disabled={!canRestore||m.busy} onClick={()=>void send('rgb-keyboard-restore')}><RotateCcw size={16} aria-hidden/>Вернуть эффект</button>
   </div>
   {!valid&&<small role="alert">Введите цвет в формате #RRGGBB.</small>}
   {report('Подсветка клавиатуры',lighting)}
  </section>
  <Feedback error={m.error}/>
 </section>;
}
