import {stationFromHash} from './StationWorkspace';
import {useEffect,useState} from 'react';
import {writeAdmin,ApiError,messageOf} from './api';
import {useResource,Metrics,Rank,Trend,number,date} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
interface AppTraffic {name:string;downloadMbps:number;uploadMbps:number;routing:boolean}
interface Sample {downloadMbps:number|null;uploadMbps:number|null;localIps:string[];publicIp:string|null;applications?:AppTraffic[];applicationState?:string}
interface Traffic {id:string;name:string;fresh:boolean;latest:{at:string;observedIp:string|null;sample:Sample}|null;history:{at:string;downloadMbps:number|null;uploadMbps:number|null}[];country:string|null;region:string|null}
interface Limit {available:boolean;state:string;mbps:number|null;target:string|null;detail:string}
const speed=(n:number|null|undefined)=>number(n,' Мбит/с');
export function TrafficPanel(props:PageProps){
 const fleet=useResource<Traffic[]>('/network-traffic',props,10000),[id,setId]=useState(stationFromHash),[rate,setRate]=useState(100),[busy,setBusy]=useState(false),[error,setError]=useState('');
 const rows=fleet.data||[];
 useEffect(()=>{if(fleet.data&&!fleet.data.some(x=>x.id===id))setId(fleet.data[0]?.id||'');},[fleet.data,id]);
 const path=id?'/network-traffic/'+encodeURIComponent(id):null;
 const detail=useResource<Traffic>(path,props,10000),limit=useResource<Limit>(path?path+'/limit':null,props),l=limit.data,d=detail.data;
 useEffect(()=>{setRate(l?.mbps??100);setError('');},[id,l?.mbps]);
 const fresh=rows.filter(x=>x.fresh&&x.latest?.sample.downloadMbps!=null&&x.latest?.sample.uploadMbps!=null);
 const sum=(key:'downloadMbps'|'uploadMbps')=>fresh.length?fresh.reduce((n,x)=>n+(x.latest?.sample[key]||0),0):null;
 const available=!!l?.available&&l.state!=='error'&&l.state!=='conflict';
 async function change(remove:boolean){if(!path||!available||busy||(!remove&&(!Number.isInteger(rate)||rate<1||rate>10000)))return;if(!window.confirm((remove?'Снять ограничение с ':'Установить '+rate+' Мбит/с в каждом направлении для ')+(rows.find(x=>x.id===id)?.name||id)+'?'))return;
  setBusy(true);setError('');try{await writeAdmin(path+'/limit',props.session,{mbps:remove?0:rate,confirm:true});limit.refresh();}
  catch(e){if(e instanceof ApiError&&e.status===401)props.onExpire();else setError(messageOf(e));}finally{setBusy(false);}
 }
 const sample=d?.latest?.sample,apps=d?.fresh?sample?.applications||[]:[];
 return <div className="settings-stack"><Metrics items={[{label:'Входящий',value:speed(sum('downloadMbps'))},{label:'Исходящий',value:speed(sum('uploadMbps'))},{label:'Свежие измерения',value:fresh.length+' / '+rows.length}]}/>
 <section className="panel"><div className="toolbar"><label className="station-select">Рабочая станция<select value={id} disabled={busy} onChange={e=>setId(e.target.value)}><option value="">Выберите ПК</option>{rows.map(x=><option key={x.id} value={x.id}>{x.name}</option>)}</select></label><button className="secondary" disabled={busy} onClick={()=>{fleet.refresh();detail.refresh();limit.refresh();}}>Обновить</button></div>
 {fleet.error&&<p role="alert">{fleet.error}</p>}{detail.error&&<p role="alert">{detail.error}</p>}{fleet.loading?<p>Загрузка…</p>:<div className="table-scroll"><table><thead><tr><th>ПК</th><th>Входящий</th><th>Исходящий</th><th>Данные</th></tr></thead><tbody>{[...rows].sort((a,b)=>(b.fresh?(b.latest?.sample.downloadMbps||0)+(b.latest?.sample.uploadMbps||0):-1)-(a.fresh?(a.latest?.sample.downloadMbps||0)+(a.latest?.sample.uploadMbps||0):-1)).map(x=><tr key={x.id}><td><button className="secondary" disabled={busy} onClick={()=>setId(x.id)}>{x.name}</button></td><td>{speed(x.fresh?x.latest?.sample.downloadMbps:null)}</td><td>{speed(x.fresh?x.latest?.sample.uploadMbps:null)}</td><td>{x.fresh?'Свежие':'Нет свежих'}</td></tr>)}</tbody></table></div>}</section>
 {d&&<><section className="panel"><h3>{d.name} · {d.fresh?'Свежие данные':'Устаревшие данные'}</h3><p>Измерение: {date(d.latest?.at)}</p><p>LAN: {sample?.localIps?.join(', ')||'—'} · IP соединения: {d.latest?.observedIp||'—'}</p><p>Внешний IP: {sample?.publicIp||'—'} · {[d.country,d.region].filter(Boolean).join(' / ')||'Регион не определён'}</p></section>
 <Trend title="История трафика, Мбит/с" points={d.history||[]} gapMs={45000} series={[{label:'Входящий',read:p=>p.downloadMbps},{label:'Исходящий',read:p=>p.uploadMbps}]}/>
 <div className="settings-columns"><Rank title="Приложения · суммарная скорость" items={apps.filter(x=>!x.routing).map(x=>({name:x.name,value:x.downloadMbps+x.uploadMbps}))} format={speed}/><Rank title="Средства маршрутизации" items={apps.filter(x=>x.routing).map(x=>({name:x.name,value:x.downloadMbps+x.uploadMbps}))} format={speed}/></div></>}
 {id&&<section className="panel"><h3>Ограничение скорости через маршрутизатор</h3><p>{limit.loading?'Проверка…':l?.detail||limit.error||'Нет данных'}{l?.mbps!=null?' · '+speed(l.mbps):''}</p>{error&&<p role="alert">{error}</p>}<form className="toolbar" onSubmit={e=>{e.preventDefault();void change(false);}}><label>Мбит/с в каждом направлении<input type="number" min={1} max={10000} step={1} required value={Number.isFinite(rate)?rate:''} onChange={e=>setRate(e.target.valueAsNumber)} disabled={!available||busy}/></label><button disabled={!available||busy}>Применить</button><button type="button" className="secondary" disabled={!available||busy||l?.state==='none'} onClick={()=>void change(true)}>Снять</button></form></section>}</div>;
}
