import {useEffect,useRef,useState} from 'react';
import {writeAdmin,ApiError,messageOf} from './api';
import {bytes,date} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
interface Process {pid:number;name:string;startedUtcTicks:string;memoryBytes:number;canClose:boolean}
interface Snapshot {at:string|null;processes:Process[];result:string|null;pending:boolean}
interface Props extends PageProps {pcId:string;pcName:string;online:boolean}
interface Lease {id:string;stopped:boolean;pending:Promise<void>|null}
export function ProcessesPanel({pcId,pcName,online,session,onExpire}:Props){
 const lease=useRef<Lease|null>(null),[running,setRunning]=useState(false),[data,setData]=useState<Snapshot|null>(null),[error,setError]=useState(''),[query,setQuery]=useState(''),[busy,setBusy]=useState(false);
 const path='/agents/'+encodeURIComponent(pcId)+'/process-view';
 function release(l:Lease){l.stopped=true;const stop=()=>writeAdmin(path+'/stop',session,{leaseId:l.id}).catch(()=>{});void (l.pending||Promise.resolve()).finally(stop);}
 function stop(){const l=lease.current;lease.current=null;if(l)release(l);setRunning(false);setData(null);setBusy(false);}
 useEffect(()=>{const hidden=()=>{if(document.hidden)stop();};document.addEventListener('visibilitychange',hidden);return()=>{document.removeEventListener('visibilitychange',hidden);const l=lease.current;lease.current=null;if(l)release(l);};},[pcId,session]);
 useEffect(()=>{if(!online)stop();},[online]);
 useEffect(()=>{if(!running)return;const l=lease.current;if(!l)return;
  function poll(){if(l!.stopped||l!.pending||document.hidden)return;
   l!.pending=(async()=>{try{const next=await writeAdmin<Snapshot>(path,session,{leaseId:l!.id});if(lease.current===l&&!l!.stopped){setData(next);setError('');}}
   catch(e){if(lease.current===l&&!l!.stopped){setData(null);setError(messageOf(e));if(e instanceof ApiError&&e.status===401){stop();onExpire();}else if(e instanceof ApiError&&e.status===409)stop();}}
   finally{l!.pending=null;}})();
  }
  poll();const timer=window.setInterval(poll,2000);return()=>window.clearInterval(timer);
 },[running,pcId,session,onExpire]);
 function start(){if(lease.current||!online||document.hidden)return;lease.current={id:Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join(''),stopped:false,pending:null};setError('');setData(null);setRunning(true);}
 const fresh=!!data?.at&&Date.now()-Date.parse(data.at)<12000;
 async function close(p:Process){const l=lease.current;if(!l||l.stopped||l.pending||busy||data?.pending||!fresh||!p.canClose)return;if(!window.confirm('Закрыть окно '+p.name+' (PID '+p.pid+') на '+pcName+'? Несохранённые данные могут быть потеряны.'))return;
  setBusy(true);setError('');
  l.pending=(async()=>{try{await writeAdmin(path+'/close',session,{leaseId:l.id,pid:p.pid,startedUtcTicks:p.startedUtcTicks});if(lease.current===l)setData(prev=>prev?{...prev,pending:true}:null);}
  catch(e){if(lease.current===l){setError(messageOf(e));if(e instanceof ApiError&&e.status===401){stop();onExpire();}}}finally{l.pending=null;if(lease.current===l)setBusy(false);}})();
  await l.pending;
 }
 const rows=fresh?(data?.processes||[]).filter(p=>p.name.toLowerCase().includes(query.toLowerCase())||String(p.pid).includes(query)).sort((a,b)=>b.memoryBytes-a.memoryBytes):[];
 return <section className="settings-card"><div className="section-heading"><div><h3>Активные процессы</h3><p>Сбор только по запросу. Завершается при уходе со страницы или скрытии вкладки.</p></div><div className="toolbar"><button disabled={running||!online} onClick={start}>Начать просмотр</button><button className="secondary" disabled={!running} onClick={stop}>Остановить</button></div></div>{error&&<p role="alert">{error}</p>}<p role="status">{!running?'Сбор выключен':fresh?'Измерение: '+date(data?.at):'Ожидаем свежий ответ агента'}{data?.pending?' · Закрытие выполняется':''}{data?.result?' · '+data.result:''}</p>{running&&<><input aria-label="Поиск процесса" placeholder="Имя или PID" value={query} onChange={e=>setQuery(e.target.value)}/><div className="table-scroll"><table><thead><tr><th>Процесс</th><th>PID</th><th>Память</th><th>Действие</th></tr></thead><tbody>{rows.map(p=><tr key={p.pid+':'+p.startedUtcTicks}><td>{p.name}</td><td>{p.pid}</td><td>{bytes(p.memoryBytes)}</td><td><button className="secondary" disabled={!p.canClose||busy||!!data?.pending} onClick={()=>void close(p)}>Закрыть окно</button></td></tr>)}</tbody></table></div></>}</section>;
}
