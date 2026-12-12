import {useEffect,useState} from 'react';
import {readAdmin,ApiError,messageOf} from './api';
import type {Session} from './api';
import {useRealtime} from './Realtime';
export interface PageProps {session:Session;onExpire:()=>void}
export interface Station {id:string;name:string;club:string;online:boolean;serviceOnline:boolean;launcherWorkflowReady?:boolean}
export function useResource<T>(path:string|null,{session,onExpire}:PageProps,interval=0){
 const {subscribe}=useRealtime();
 const [result,setResult]=useState<{path:string;data:T}|null>(null),[error,setError]=useState(''),[loading,setLoading]=useState(true),[epoch,setEpoch]=useState(0);
 useEffect(()=>{
  if(!path){setResult(null);setLoading(false);setError('');return;}
  const controller=new AbortController();let pending=false,dirty=false,last=0;let delayed:number|undefined;setResult(old=>old?.path===path?old:null);setLoading(true);setError('');
  async function load(){if(pending||controller.signal.aborted)return;pending=true;last=Date.now();
   try{const data=await readAdmin<T>(path!,session,controller.signal);if(!controller.signal.aborted){setResult({path:path!,data});setError('');}}
   catch(e){if(!controller.signal.aborted){if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}}
   finally{pending=false;if(!controller.signal.aborted){setLoading(false);if(dirty){dirty=false;schedule();}}}
  }
  function schedule(){if(controller.signal.aborted||document.hidden)return;if(pending){dirty=true;return;}if(delayed!==undefined)return;
   delayed=window.setTimeout(()=>{delayed=undefined;void load();},Math.max(0,2000-(Date.now()-last)));
  }
  const route=path.split('?')[0];const events=route==='/events'||route.endsWith('/events')||route==='/incidents';
  const fleet=route==='/lan'||route==='/agents'||route.startsWith('/agents/')||route==='/guest-tickets'||route==='/releases'||route==='/operations'||route==='/peripheral-assets'||route==='/peripheral-faults';
  const unsubscribe=subscribe(hint=>{if(events&&hint==='EventsChanged'||fleet&&hint==='FleetChanged')schedule();});
  const visible=()=>{if(!document.hidden)schedule();};document.addEventListener('visibilitychange',visible);
  void load();const timer=interval>0?window.setInterval(()=>{if(!document.hidden)void load();},interval):undefined;
  return()=>{controller.abort();unsubscribe();document.removeEventListener('visibilitychange',visible);window.clearTimeout(delayed);if(timer!==undefined)window.clearInterval(timer);};
 },[path,session,onExpire,epoch,interval,subscribe]);
 return {data:result?.path===path?result.data:null,error,loading,refresh:()=>setEpoch(x=>x+1)};
}
export function StationSelect({stations,value,onChange,all=false,disabled=false}:{stations:Station[];value:string;onChange:(id:string)=>void;all?:boolean;disabled?:boolean}){
 return <label className="station-select">Рабочая станция<select value={value} onChange={e=>onChange(e.target.value)} disabled={disabled}>
 <option value="">{all?'Весь клуб':'Выберите ПК'}</option>{stations.map(s=><option key={s.id} value={s.id}>{s.name}{s.online?'':s.serviceOnline?' · только служба':' · офлайн'}</option>)}</select></label>;
}
export const number=(n:number|null|undefined,suffix='')=>n==null||!Number.isFinite(n)?'—':n.toLocaleString('ru-RU',{maximumFractionDigits:1})+suffix;
export const date=(v:string|null|undefined)=>v&&Number.isFinite(Date.parse(v))?new Date(v).toLocaleString('ru-RU'):'—';
export function bytes(n:number|null|undefined){if(n==null||!Number.isFinite(n))return '—';const units=['Б','КиБ','МиБ','ГиБ','ТиБ'];let i=0;while(n>=1024&&i<units.length-1){n/=1024;i++;}return number(n,' '+units[i]);}
export function Metrics({items}:{items:{label:string;value:string;detail?:string}[]}){return <div className="metrics">{items.map(x=><article key={x.label}><span>{x.label}</span><strong>{x.value}</strong>{x.detail&&<small>{x.detail}</small>}</article>)}</div>;}
export function Rank({title,items,format=number}:{title:string;items:{name:string;value:number}[];format?:(n:number)=>string}){
 const rows=items.filter(x=>Number.isFinite(x.value)&&x.value>0).sort((a,b)=>b.value-a.value),max=rows[0]?.value||1;
 return <section className="panel rank-panel"><h3>{title}</h3>{rows.length?rows.slice(0,30).map((x,i)=><div className="rank-row" key={x.name+i}><div><span>{x.name}</span><strong>{format(x.value)}</strong></div><progress value={x.value} max={max}/></div>):<p>Нет измерений.</p>}</section>;
}
export interface Timed {at:string}
export function Trend<T extends Timed>({title,points,series,max,gapMs=180000}:{title:string;points:T[];series:{label:string;read:(p:T)=>number|null|undefined}[];max?:number;gapMs?:number}){
 const rows=points.filter(p=>Number.isFinite(Date.parse(p.at))).sort((a,b)=>Date.parse(a.at)-Date.parse(b.at)).slice(-1440);
 const start=Date.parse(rows[0]?.at||''),end=Date.parse(rows.at(-1)?.at||''),span=Math.max(1,end-start);
 const ceiling=Math.max(1,max??0,...rows.flatMap(p=>series.map(s=>s.read(p)??0)));
 const hasData=rows.some(p=>series.some(s=>{const v=s.read(p);return v!=null&&Number.isFinite(v);}));
 function segments(read:(p:T)=>number|null|undefined){const result:string[]=[];let d='',previous=0;for(const p of rows){const t=Date.parse(p.at),v=read(p);if(v==null||!Number.isFinite(v)){if(d)result.push(d);d='';continue;}const x=40+820*(t-start)/span,y=176-152*Math.max(0,Math.min(v,ceiling))/ceiling;if(d&&t-previous>gapMs){result.push(d);d='';}d+=(d?' L':'M')+x.toFixed(2)+' '+y.toFixed(2);previous=t;}if(d)result.push(d);return result;}
 return <section className="panel trend-panel"><h3>{title}</h3>{!hasData?<p>Нет измерений.</p>:<><svg viewBox="0 0 880 205" role="img" aria-label={title} className="trend-chart">
 {[0,1,2,3,4].map(i=><g key={i}><line x1="40" x2="860" y1={176-i*38} y2={176-i*38} className="chart-grid"/><text x="34" y={180-i*38} textAnchor="end" className="chart-text">{number(ceiling*i/4)}</text></g>)}
 {series.map((s,i)=>segments(s.read).map((d,j)=><path key={i+'-'+j} d={d} className={'trend-line series-'+i}/>))}
 </svg><div className="trend-legend">{series.map((s,i)=><span key={s.label}><i className={'series-dot series-'+i}/>{s.label}</span>)}</div><div className="trend-times"><span>{date(rows[0]?.at)}</span><span>{date(rows.at(-1)?.at)}</span></div></>}</section>;
}
