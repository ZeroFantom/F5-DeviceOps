import {useEffect,useRef,useState} from 'react';
import {Copy,Terminal} from 'lucide-react';
import {ApiError,readAdmin} from './api';
import {date,useResource,type PageProps} from './TelemetryUi';
import './ssh-console.css';

export interface SshEvidence {
 state:string;ip?:string|null;machine?:string|null;at?:string|null;probeState?:string|null;
 lastProbe?:string|null;fingerprint?:string|null;conflictObservation?:unknown;
 console?:{adminUser:string;ip:string;machine:string;expiresAt:string}|null;
}
interface Props extends PageProps {stationId:string;machine?:string|null;ip?:string;unavailable?:string}

function privateIp(ip:string){
 if(!/^(?:\d{1,3}\.){3}\d{1,3}$/.test(ip))return false;
 const bytes=ip.split('.').map(Number),[a,b]=bytes;
 return bytes.join('.')===ip&&bytes.every(v=>v<=255)&&(a===10||a===172&&b>=16&&b<=31||a===192&&b===168);
}
function command(r:SshEvidence|null,props:Props,now:number){
 const c=r?.console;
 if(!c||!r||props.unavailable||r.state!=='candidate'||r.probeState!=='verified'||r.conflictObservation||
  typeof c.adminUser!=='string'||!/^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,19}$/.test(c.adminUser)||
  typeof c.ip!=='string'||!privateIp(c.ip)||r.ip!==c.ip||props.ip&&c.ip!==props.ip||
  typeof c.machine!=='string'||!c.machine||c.machine!==r.machine||props.machine&&props.machine.toUpperCase()!==c.machine.toUpperCase()||
  !/^SHA256:[A-Za-z0-9+/]{43}$/.test(r.fingerprint||''))return null;
 const at=Date.parse(r.at||''),probe=Date.parse(r.lastProbe||''),expiry=Date.parse(c.expiresAt);
 if(!(at<=now+120000&&probe<=now&&now<Math.min(expiry,at+600000,probe+600000)))return null;
 return 'ssh -o StrictHostKeyChecking=yes -o PasswordAuthentication=no '+c.adminUser+'@'+c.ip;
}
const path=(id:string)=>'/agents/'+encodeURIComponent(id)+'/ssh-candidate';
export function StationConsole(props:Props){
 const result=useResource<SshEvidence>(path(props.stationId),props,15000);
 return <SshConsole {...props} data={result.data} unavailable={props.unavailable||(result.error?'Нет свежих данных SSH':'')}/>;
}

export function SshConsole({data,...props}:Props&{data:SshEvidence|null}){
 const field=useRef<HTMLInputElement>(null);
 const [now,tick]=useState(Date.now),[feedback,setFeedback]=useState(''),[busy,setBusy]=useState(false);
 const [revoked,revoke]=useState(false);
 useEffect(()=>{setFeedback('');revoke(false);tick(Date.now());},[data]);
 useEffect(()=>{
  if(!data?.console)return;
  const timer=window.setInterval(()=>tick(Date.now()),1000);
  return()=>window.clearInterval(timer);
 },[data]);
 const line=revoked?null:command(data,props,now);
 const reason=props.unavailable||(revoked?'Сведения изменились. Дождитесь обновления.':!data?'Получаем сведения…':
  data.state==='conflict'?'Конфликт ключа или адреса':data.state==='not-observed'?'Нет привязки ключа станции':
  data.probeState==='checking'?'Идёт проверка входа':data.probeState!=='verified'?'Вход не подтверждён':
  'Нужны действующая политика SSH и свежая проверка станции');
 async function copy(){
  const target=field.current;
  if(!line||busy||!target)return;
  setBusy(true);setFeedback('');
  try{
   // A previous verified report is not enough if the station changed while the page was open.
   const latest=await readAdmin<SshEvidence>(path(props.stationId),props.session);
   if(target!==field.current)return;
   if(command(latest,props,Date.now())!==line||latest.fingerprint!==data?.fingerprint||latest.machine!==data?.machine){
    revoke(true);return;
   }
   try{await navigator.clipboard.writeText(line);setFeedback('Команда скопирована');}
   catch{target.focus();target.select();setFeedback('Строка выделена. Нажмите Ctrl+C.');}
  }catch(e){
   if(e instanceof ApiError&&e.status===401)props.onExpire();
   else setFeedback('Не удалось перепроверить привязку. Повторите позже.');
  }finally{setBusy(false);}
 }
 return <section aria-label="Консоль SSH" className="station-ssh">
  <div className="station-ssh-line">
   <strong><Terminal size={16} aria-hidden="true"/>SSH</strong>
   {line?<><input aria-label="Команда SSH" readOnly ref={field} value={line} onFocus={e=>e.currentTarget.select()}/>
    <button type="button" className="secondary" disabled={busy} onClick={()=>void copy()} aria-label="Копировать команду SSH"><Copy size={14} aria-hidden="true"/>{busy?'Проверяем…':'Копировать'}</button>
   </>:<small>{reason}</small>}
  </div>
  {line&&<details><summary>Сервер подтвердил ключ и вход · {date(data?.lastProbe)}</summary>
   <code>{data?.fingerprint}</code>
   <small>Выполните на административном ПК с настроенным ключом и проверенной записью known_hosts. Если клиент не знает ключ хоста, сверьте отпечаток.</small>
  </details>}
  {line&&feedback&&<small role="status">{feedback}</small>}
 </section>;
}
