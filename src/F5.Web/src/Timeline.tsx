import {Children,useEffect,useRef,useState,type ReactElement,type PointerEvent} from 'react';
import * as Tabs from '@radix-ui/react-tabs';
import {ZoomIn,ZoomOut,RotateCcw} from 'lucide-react';

export function Sections({label,items,value,onChange}:{label:string;items:string[];value:string;onChange:(name:string)=>void}){
 return <div className="segment-list" role="group" aria-label={label}>{items.map(name=><button type="button" key={name} aria-pressed={name===value} onClick={()=>onChange(name)}>{name}</button>)}</div>;
}
export function ChartDeck({children}:{children:ReactElement<{title:string}>[]}){
 const charts=Children.toArray(children) as ReactElement<{title:string}>[];
 return <Tabs.Root className="chart-deck" defaultValue="0">
  <Tabs.List className="segment-list" aria-label="Графики">
   {charts.map((c,i)=><Tabs.Trigger key={i} value={String(i)}>{c.props.title.split(' · ')[0]}</Tabs.Trigger>)}
  </Tabs.List>
  {charts.map((c,i)=><Tabs.Content key={i} value={String(i)}>{c}</Tabs.Content>)}
 </Tabs.Root>;
}
interface Timed {at:string}
type Series<T>={label:string;read:(p:T)=>number|null|undefined};
const format=(v?:number|null)=>v==null?'—':v.toLocaleString('ru-RU',{maximumFractionDigits:3});
const date=(t:number)=>new Date(t).toLocaleString('ru-RU');
const stamp=(t:number,span:number)=>new Date(t).toLocaleString('ru-RU',span>86400000?{day:'2-digit',month:'2-digit',hour:'2-digit',minute:'2-digit'}:{hour:'2-digit',minute:'2-digit',second:'2-digit'});
const colors=['#beaaff','#55e1bd','#68c9ff','#ffae79'];
export function Trend<T extends Timed>({title,points,series,max,gapMs=180000}:{title:string;points:T[];series:Series<T>[];max?:number;gapMs?:number}){
 const plot=useRef<SVGSVGElement>(null);
 const [width,setWidth]=useState(760),[range,setRange]=useState<[number,number]|null>(null);
 const [cursor,setCursor]=useState<number>(),[anchor,setAnchor]=useState<number>();
 const all=points.map(p=>({t:Date.parse(p.at),values:series.map(s=>s.read(p))})).filter(p=>Number.isFinite(p.t)).sort((a,b)=>a.t-b.t);
 const first=all[0]?.t,last=all.at(-1)?.t??0;
 const visible=range&&range[0]<=last&&range[1]>=first?all.filter(p=>p.t>=range[0]&&p.t<=range[1]):all;
 const rows=visible.length?visible:all;
 const ready=rows.some(p=>p.values.some(Number.isFinite));
 useEffect(()=>{
  if(!plot.current)return;
  const observer=new ResizeObserver(([entry])=>{if(entry.contentRect.width)setWidth(entry.contentRect.width);});
  observer.observe(plot.current);
  return ()=>observer.disconnect();
 },[ready]);
 if(!ready)return <section className="panel trend-panel"><h3>{title}</h3><p>Нет измерений за период.</p>{range&&<button onClick={()=>setRange(null)}>Весь период</button>}</section>;
 const start=rows[0].t,end=rows[rows.length-1].t,span=end-start;
 const left=width<450?54:78,right=width-16,top=16,bottom=width<500?220:280;
 const ceiling=rows.reduce((v,p)=>Math.max(v,...p.values.map(n=>n??0)),max||0)||1;
 const x=(t:number)=>span?left+(right-left)*(t-start)/span:(left+right)/2;
 const y=(n:number)=>bottom-(bottom-top)*n/ceiling;
 function nearest(t:number){return rows.reduce((a,b)=>Math.abs(a.t-t)<=Math.abs(b.t-t)?a:b);}
 const current=nearest(cursor??end);
 const ticks=span?Math.max(1,Math.floor((right-left)/(span>86400000?124:78))-1):0;
 function time(e:PointerEvent<SVGSVGElement>){
  const offset=e.clientX-e.currentTarget.getBoundingClientRect().left;
  return nearest(start+span*(offset-left)/(right-left)).t;
 }
 function zoom(factor:number){
  const count=Math.max(2,Math.round(rows.length*factor));
  if(count>=all.length){setRange(null);return;}
  const index=all.indexOf(cursor===undefined?rows[Math.floor(rows.length/2)]:current);
  const from=Math.min(all.length-count,Math.max(0,index-Math.floor(count/2)));
  setRange([all[from].t,all[from+count-1].t]);
 }
 const peaks=series.map((_,i)=>rows.reduce<typeof current|undefined>((best,p)=>(p.values[i]??-1)>(best?.values[i]??-1)?p:best,undefined));
 return <section className="panel trend-panel">
  <div className="section-heading"><h3>{title}</h3><div className="zoom-actions">
   <button type="button" className="secondary" aria-label="Приблизить" disabled={rows.length<=2} onClick={()=>zoom(.5)}><ZoomIn size={18}/></button>
   <button type="button" className="secondary" aria-label="Отдалить" disabled={!range} onClick={()=>zoom(2)}><ZoomOut size={18}/></button>
   <button type="button" className="secondary" disabled={!range} onClick={()=>{setRange(null);setCursor(undefined);}}><RotateCcw size={15}/> Весь период</button>
  </div></div>
  <div className="chart-readout"><strong>{date(current.t)}</strong>{series.map((s,i)=><span key={i}><i className={'series-dot series-'+i}/>{s.label} <b>{format(current.values[i])}</b></span>)}</div>
  <svg ref={plot} className="trend-chart" height={bottom+34} tabIndex={0} role="slider" aria-label={title+' · выделите интервал для увеличения'} aria-valuemin={0} aria-valuemax={rows.length-1} aria-valuenow={rows.indexOf(current)} aria-valuetext={date(current.t)+' '+current.values.map(format).join(', ')}
   onKeyDown={e=>{if(e.key==='Escape'){setRange(null);setCursor(undefined);}if(e.key==='ArrowRight'||e.key==='ArrowLeft'){e.preventDefault();setCursor(rows[Math.max(0,Math.min(rows.length-1,rows.indexOf(current)+(e.key==='ArrowRight'?1:-1)))].t);}}}
   onPointerDown={e=>{if(e.button!==0)return;e.currentTarget.setPointerCapture(e.pointerId);setAnchor(time(e));setCursor(time(e));}}
   onPointerMove={e=>setCursor(time(e))} onPointerCancel={()=>setAnchor(undefined)}
   onPointerUp={e=>{const t=time(e);if(anchor!==undefined&&Math.abs(x(t)-x(anchor))>6)setRange([Math.min(anchor,t),Math.max(anchor,t)]);setAnchor(undefined);setCursor(t);}}>
   {[0,1,2,3,4].map(i=><g key={i}><line x1={left} x2={right} y1={y(ceiling*i/4)} y2={y(ceiling*i/4)} className="chart-grid"/><text className="chart-text" x={left-9} y={y(ceiling*i/4)+4} textAnchor="end">{new Intl.NumberFormat('ru-RU',{maximumSignificantDigits:4,notation:ceiling>9999?'compact':'standard'}).format(ceiling*i/4)}</text></g>)}
   {Array.from({length:ticks+1},(_,i)=>{const t=start+span*i/(ticks||1);return <text key={i} x={x(t)} y={bottom+22} textAnchor={!ticks?'middle':!i?'start':i===ticks?'end':'middle'} className="chart-text">{width<345&&span>86400000?new Date(t).toLocaleDateString('ru-RU',{day:'2-digit',month:'2-digit'}):stamp(t,span)}</text>;})}
   {series.map((_,i)=>{
    const paths:string[][]=[];
    let prior:number|undefined;
    for(const p of rows){
     const n=p.values[i];
     if(n==null){prior=undefined;continue;}
     if(prior===undefined||p.t-prior>gapMs)paths.push([]);
     paths[paths.length-1].push(x(p.t).toFixed(2)+','+y(n).toFixed(2));
     prior=p.t;
    }
    return <g key={i}>{paths.map((path,k)=><polyline key={k} className={'trend-line series-'+i} points={path.length===1?path[0]+' '+path[0]:path.join(' ')}/>)}
     {current.values[i]!=null&&<circle cx={x(current.t)} cy={y(current.values[i]!)} r={4} fill={colors[i]}/>}</g>;
   })}
   <line x1={x(current.t)} x2={x(current.t)} y1={top} y2={bottom} stroke="currentColor" opacity=".5" strokeDasharray="4 4"/>
   {anchor!==undefined&&<rect x={Math.min(x(current.t),x(anchor))} y={top} width={Math.abs(x(current.t)-x(anchor))} height={bottom-top} fill="#b9a2ff" opacity=".18"/>}
  </svg>
  <div className="chart-peaks">{peaks.map((p,i)=>p&&<button key={i} type="button" className="secondary" onClick={()=>setCursor(p.t)}>{series[i].label} · пик {format(p.values[i])} · {date(p.t)}</button>)}</div>
  <small>Выделите участок для увеличения · ← → по замерам · {date(start)} — {date(end)}</small>
 </section>;
}
