import {SelectField} from './WorkspaceUi';
import {useId,useRef,useState} from 'react';
import * as Checkbox from '@radix-ui/react-checkbox';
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
export function BlockReason({reason}:{reason?:string|null}){return reason?<p className="action-block-reason" role="status">{reason}</p>:null;}
export function Pagination({total,page,size,onPage,onSize,label='Страницы'}:{total:number;page:number;size:number;onPage:(p:number)=>void;onSize?:(n:number)=>void;label?:string}){
 const pages=Math.max(1,Math.ceil(total/size)),current=Math.min(page,pages-1);
 return <div className="pagination" role="group" aria-label={label}><span>{total?current*size+1:0}–{Math.min(total,(current+1)*size)} из {total}</span><div className="pagination-buttons"><button type="button" className="secondary" aria-label="Предыдущая страница" disabled={current===0} onClick={()=>onPage(current-1)}>‹</button><strong>{current+1} / {pages}</strong><button type="button" className="secondary" aria-label="Следующая страница" disabled={current+1>=pages} onClick={()=>onPage(current+1)}>›</button></div>{onSize&&<SelectField label="Количество на странице" value={String(size)} onChange={v=>onSize(Number(v))} options={[12,24,48].map(n=>({value:String(n),label:String(n)}))}/>}</div>;
}
export function StationPicker({stations,selected,onChange,disabled=false,max=100}:{stations:Station[];selected:string[];onChange:(ids:string[])=>void;disabled?:boolean;max?:number}){
 const prefix=useId();const [query,setQuery]=useState(''),[page,setPage]=useState(0);const size=12;const rows=stations.filter(s=>[s.name,s.club].some(x=>x.toLowerCase().includes(query.toLowerCase())));const current=Math.min(page,Math.max(0,Math.ceil(rows.length/size)-1)),visible=rows.slice(current*size,(current+1)*size);
 return <div className="station-picker"><div className="toolbar"><input aria-label="Поиск ПК" placeholder="Поиск ПК" value={query} onChange={e=>{setQuery(e.target.value);setPage(0);}}/><button type="button" className="secondary" disabled={disabled} onClick={()=>onChange([...new Set([...selected,...visible.map(s=>s.id)])].slice(0,max))}>Выбрать видимые</button><button type="button" className="secondary" disabled={disabled} onClick={()=>onChange([])}>Снять выбор</button></div><p>Выбрано {selected.length} / {max}</p><BlockReason reason={disabled?'Выбор временно недоступен.':!stations.length?'Нет доступных ПК.':!rows.length?'По запросу ничего не найдено.':selected.length>=max?'Достигнут лимит выбора. Снимите отметку с одного ПК, чтобы выбрать другой.':null}/><div className="station-options">{visible.map(s=><div className="check-label station-option" key={s.id}><Checkbox.Root id={prefix+s.id} className="f5-checkbox" checked={selected.includes(s.id)} disabled={disabled||(!selected.includes(s.id)&&selected.length>=max)} onCheckedChange={v=>onChange(v===true?[...selected.filter(id=>id!==s.id),s.id]:selected.filter(id=>id!==s.id))}><Checkbox.Indicator><svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true"><path d="m3 8 3 3 7-7" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round"/></svg></Checkbox.Indicator></Checkbox.Root><label htmlFor={prefix+s.id}>{s.name} <small>{s.online?'агент онлайн':s.serviceOnline?'только служба':'офлайн'}</small></label></div>)}</div><Pagination total={rows.length} page={current} size={size} onPage={setPage} label="Страницы выбора ПК"/></div>;
}
