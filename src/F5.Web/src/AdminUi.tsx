import {useRef,useState} from 'react';
import {ApiError,messageOf} from './api';
import type {PageProps,Station} from './TelemetryUi';
export function useMutation({onExpire}:PageProps){
 const lock=useRef(false),[busy,setBusy]=useState(false),[error,setError]=useState(''),[notice,setNotice]=useState('');
 async function run(action:()=>Promise<void>){if(lock.current)return;lock.current=true;setBusy(true);setError('');setNotice('');
  try{await action();}catch(e){if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}
  finally{lock.current=false;setBusy(false);}
 }
 return {busy,error,notice,setError,setNotice,run};
}
export function Feedback({error,notice}:{error?:string;notice?:string}){return <>{error&&<p role="alert" className="feedback error">{error}</p>}{notice&&<p role="status" className="feedback success">{notice}</p>}</>;}
export function StationPicker({stations,selected,onChange,disabled=false,max=100}:{stations:Station[];selected:string[];onChange:(ids:string[])=>void;disabled?:boolean;max?:number}){
 const [query,setQuery]=useState('');const rows=stations.filter(s=>[s.name,s.club].some(x=>x.toLowerCase().includes(query.toLowerCase())));
 return <div className="station-picker"><div className="toolbar"><input aria-label="Поиск ПК" placeholder="Поиск ПК" value={query} onChange={e=>setQuery(e.target.value)}/><button type="button" className="secondary" disabled={disabled} onClick={()=>onChange([...new Set([...selected,...rows.map(s=>s.id)])].slice(0,max))}>Выбрать видимые</button><button type="button" className="secondary" disabled={disabled} onClick={()=>onChange([])}>Снять выбор</button></div><p>Выбрано {selected.length} / {max}</p><div className="station-options">{rows.map(s=><label className="check-label" key={s.id}><input type="checkbox" checked={selected.includes(s.id)} disabled={disabled||(!selected.includes(s.id)&&selected.length>=max)} onChange={e=>onChange(e.target.checked?[...selected,s.id]:selected.filter(id=>id!==s.id))}/>{s.name} <small>{s.online?'онлайн':'офлайн'}</small></label>)}</div></div>;
}
