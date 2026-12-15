import {DataTable} from './DataTable';
import {useEffect,useRef,useState} from 'react';
import {writeAdmin,ApiError,messageOf} from './api';
import {bytes,date} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
import './processes.css';

interface Process {pid:number;name:string;startedUtcTicks:string;memoryBytes:number;canClose:boolean}
interface Snapshot {at:string|null;processes:Process[];result:string|null;pending:boolean}
interface Props extends PageProps {pcId:string;pcName:string;online:boolean}
interface Lease {id:string;pending:Promise<void>|null;latest:Snapshot|null;closing:boolean}
const lifetime=12_000;
function fresh(data:Snapshot|null){
 if(!data?.at)return false;
 const age=Date.now()-Date.parse(data.at);
 return age>=-lifetime&&age<lifetime;
}
function closable(p:Process){
 return p.canClose===true&&Number.isSafeInteger(p.pid)&&p.pid>0&&typeof p.startedUtcTicks==='string'&&/^[1-9]\d{0,18}$/.test(p.startedUtcTicks);
}

export function ProcessesPanel({pcId,pcName,online,session,onExpire}:Props){
 const lease=useRef<Lease|null>(null);
 const [running,setRunning]=useState(false),[busy,setBusy]=useState(false),[data,setData]=useState<Snapshot|null>(null);
 const [error,setError]=useState(''),[query,setQuery]=useState(''),[allowedOnly,setAllowedOnly]=useState(false);
 const path='/agents/'+encodeURIComponent(pcId)+'/process-view';
 function release(){
  const l=lease.current;
  lease.current=null;
  if(!l)return;
  // Finish the in-flight renewal first so it cannot re-open a released view.
  const end=()=>writeAdmin(path+'/stop',session,{leaseId:l.id}).catch(()=>{});
  void (l.pending||Promise.resolve()).then(end,end);
 }
 function stop(){
  release();setRunning(false);setData(null);setBusy(false);setQuery('');setAllowedOnly(false);
 }
 useEffect(()=>{
  const hidden=()=>{if(document.hidden)stop();};
  document.addEventListener('visibilitychange',hidden);
  return()=>{document.removeEventListener('visibilitychange',hidden);release();};
 },[pcId,session]);
 useEffect(()=>{if(!online)stop();},[online]);
 useEffect(()=>{
  if(!data?.at||!fresh(data))return;
  // A hung refresh must not keep old process rows actionable.
  const timer=window.setTimeout(()=>setData(previous=>previous===data?null:previous),Date.parse(data.at)+lifetime-Date.now());
  return()=>window.clearTimeout(timer);
 },[data]);
 useEffect(()=>{
  const current=lease.current;
  if(!running||!current)return;
  const poll=()=>{
   if(lease.current!==current||current.pending||current.closing||document.hidden)return;
   current.pending=(async()=>{
    try{
     const next=await writeAdmin<Snapshot>(path,session,{leaseId:current.id});
     if(lease.current!==current)return;
     current.latest=next;setData(next);setError('');
    }catch(e){
     if(lease.current!==current)return;
     current.latest=null;setData(null);setError(messageOf(e));
     if(e instanceof ApiError&&e.status===401){stop();onExpire();}
     else if(e instanceof ApiError&&e.status===409)stop();
    }finally{current.pending=null;}
   })();
  };
  poll();const timer=window.setInterval(poll,2000);return()=>window.clearInterval(timer);
 },[running,pcId,session,onExpire]);
 function start(){
  if(lease.current||!online||document.hidden)return;
  const id=Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join('');
  lease.current={id,pending:null,closing:false,latest:null};
  setError('');setData(null);setRunning(true);
 }
 async function close(p:Process){
  const l=lease.current;
  if(!online||!l||l.closing||document.hidden||!closable(p)||!fresh(data)||data?.pending)return;
  l.closing=true;setBusy(true);setError('');
  try{
   if(l.pending)await l.pending;
   if(lease.current!==l||document.hidden)return;
   // A PID may have been reused between the click and the most recent refresh.
   const latest=l.latest;
   if(!fresh(latest)||latest?.pending!==false||!latest.processes.some(row=>
    row.pid===p.pid&&row.startedUtcTicks===p.startedUtcTicks&&row.name===p.name&&closable(row))){
    setError('Список изменился. Выберите процесс ещё раз.');return;
   }
   if(!window.confirm('Закрыть окно '+p.name+' (PID '+p.pid+') на '+pcName+'? Несохранённые данные могут быть потеряны.'))return;
   if(lease.current!==l||document.hidden)return;
   if(!fresh(latest)){setError('Список устарел. Дождитесь обновления.');return;}
   l.pending=writeAdmin<void>(path+'/close',session,{leaseId:l.id,pid:p.pid,startedUtcTicks:p.startedUtcTicks});
   await l.pending;
   if(lease.current===l){
    l.latest={...latest,pending:true,result:null};
    setData(l.latest);
   }
  }catch(e){
   if(lease.current!==l)return;
   l.latest=null;setData(null);setError(messageOf(e));
   if(e instanceof ApiError&&e.status===401){stop();onExpire();}
  }finally{
   l.pending=null;l.closing=false;
   if(lease.current===l)setBusy(false);
  }
 }
 const live=online&&running&&fresh(data),all=live&&data?data.processes:[];
 const text=query.trim().toLowerCase();
 const rows=all.filter(p=>(!allowedOnly||closable(p))&&(p.name.toLowerCase().includes(text)||String(p.pid).includes(text)))
  .sort((a,b)=>Number(closable(b))-Number(closable(a))||b.memoryBytes-a.memoryBytes);
 return <section className="settings-card process-list" aria-label={'Активные процессы · '+pcName}>
  <header className="process-controls"><div><h3>Активные процессы</h3><strong>{pcName}</strong></div>
   {running?<button type="button" className="secondary" onClick={stop}>Остановить просмотр</button>:
    <button type="button" disabled={!online} onClick={start}>Начать просмотр</button>}
  </header>
  {error&&<p role="alert">{error}</p>}
  <small role="status">{!online?'Агент не в сети':!running?'Просмотр завершится при уходе со страницы.':
   !live?'Ожидаем свежий ответ агента':data?.pending?'Закрытие выполняется':data?.result||'Обновлено · '+date(data?.at)}</small>
  {running&&<>
   <div className="process-controls">
    <input type="search" aria-label="Поиск процесса" placeholder="Имя или PID" value={query} onChange={e=>setQuery(e.target.value)}/>
    <button type="button" className="secondary" aria-pressed={allowedOnly} onClick={()=>setAllowedOnly(!allowedOnly)}>Можно закрыть</button>
   </div>
   {live&&(rows.length?<DataTable listOnly initialSize={6} columns={['Процесс','Действие']}>
    {rows.map(p=><tr key={p.pid+':'+p.startedUtcTicks}><td><strong>{p.name}</strong><small>PID {p.pid} · {bytes(p.memoryBytes)}</small></td>
     <td>{closable(p)?<button type="button" className="secondary" aria-label={'Закрыть окно '+p.name+' · PID '+p.pid}
      disabled={busy||!!data?.pending} onClick={()=>void close(p)}>Закрыть окно</button>:<small>Только просмотр</small>}</td>
    </tr>)}
   </DataTable>:<p>{all.length?'Нет совпадений':'Нет процессов для показа'}</p>)}
  </>}
 </section>;
}
