import {SelectField} from './WorkspaceUi';
import {stationAvailable} from './TelemetryUi';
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
export function StationPicker<T extends Station>({stations,selected,onChange,disabled=false,max=100,available=stationAvailable}:{
 stations:T[];selected:string[];onChange:(ids:string[])=>void;disabled?:boolean;max?:number;available?:(pc:T)=>boolean;
}){
 const prefix=useId(),[page,setPage]=useState(0),size=12;
 const [query,setQuery]=useState('');
 const rows=stations.filter(s=>s.name.toLowerCase().includes(query.trim().toLowerCase())).sort((a,b)=>a.name.localeCompare(b.name,'ru',{numeric:true}));
 const current=Math.min(page,Math.max(0,Math.ceil(rows.length/size)-1)),visible=rows.slice(current*size,(current+1)*size);
 const allowed=new Set(stations.filter(available).map(s=>s.id));
 const picked=new Set(selected);
 const remaining=selected.filter(id=>allowed.has(id));
 const addable=visible.filter(s=>allowed.has(s.id)&&!picked.has(s.id));
 const full=selected.length>=max;
 function add(id:string){
  if(disabled||full||!allowed.has(id)||picked.has(id))return;
  onChange([...selected,id]);setPage(Math.floor(rows.findIndex(s=>s.id===id)/size));
 }
 return <div className="station-picker">
  <div className="toolbar">
   {(stations.length>size||query)&&<input type="search" aria-label="Фильтр по имени ПК" placeholder="Найти в списке ПК…" disabled={disabled} value={query} onChange={e=>{setQuery(e.target.value);setPage(0);}}/>}
   <button type="button" className="secondary" disabled={disabled||full||!addable.length} onClick={()=>onChange([...selected,...addable.map(s=>s.id)].slice(0,max))}>Выбрать видимые</button>
   <button type="button" className="secondary" disabled={disabled||!selected.length} onClick={()=>onChange([])}>Снять выбор</button>
   <small>Выбрано {selected.length} / {max} · доступно {allowed.size}</small>
  </div>
  {remaining.length!==selected.length&&<div className="fleet-warning" role="status">Недоступно среди выбранных · {selected.length-remaining.length}
   <button type="button" className="secondary" disabled={disabled} onClick={()=>onChange(remaining)}>Оставить доступные</button>
  </div>}
  <BlockReason reason={!rows.length?(query?'По фильтру нет ПК.':'Нет доступных ПК.'):full?'Достигнут лимит выбора. Снимите отметку с одного ПК, чтобы выбрать другой.':null}/>
  <div className="station-options">{visible.map(s=>{
   const checked=picked.has(s.id),ok=allowed.has(s.id);
   return <div className="check-label station-option" data-available={ok} data-selected={checked} key={s.id}>
    <Checkbox.Root id={prefix+s.id} className="f5-checkbox" checked={checked} disabled={disabled||(!checked&&(full||!ok))}
     onCheckedChange={v=>v===true?add(s.id):onChange(selected.filter(id=>id!==s.id))}>
     <Checkbox.Indicator><svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true"><path d="m3 8 3 3 7-7" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round"/></svg></Checkbox.Indicator>
    </Checkbox.Root>
    <label htmlFor={prefix+s.id}>{s.name} <small>{!stationAvailable(s)?'Нет связи':!ok?'Недоступно':s.online&&s.serviceOnline?'В сети':s.online?'Только Agent':'Только Service'}</small></label>
   </div>;
  })}</div>
  {rows.length>size&&<Pagination total={rows.length} page={current} size={size} onPage={setPage} label="Страницы выбора ПК"/>}
 </div>;
}
