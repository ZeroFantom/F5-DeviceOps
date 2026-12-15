import {useEffect,useState} from 'react';
import {ArrowDown,ArrowLeft,ArrowUp,Monitor,Search,X} from 'lucide-react';
import {DataTable} from './DataTable';
import {StationModel} from './StationModel';
import {stationFromHash} from './StationWorkspace';
import {useResource,Trend,number,date,type PageProps} from './TelemetryUi';
import {TrafficActions,useTrafficActions} from './TrafficActions';
import {type Traffic,current,speed,trafficPath} from './TrafficModel';
import './traffic.css';

const traceLabels:Record<string,string>={starting:'Сбор событий Windows запускается.',denied:'Windows отклонила доступ службы к событиям ETW.',busy:'Ресурсы ETW заняты. Служба повторит подключение.',failed:'Не удалось запустить ETW. Служба повторит подключение.'};

function TrafficDetail({pc,live}:{pc:Traffic;live:boolean}){
 const sample=pc.latest?.sample,apps=live?sample?.applications||[]:[];
 const meta=[['LAN',sample?.localIps?.join(', ')],['IP соединения',pc.latest?.observedIp],['Внешний IP',sample?.publicIp],
  ['Регион',[pc.country,pc.region].filter(Boolean).join(' / ')]];
 return <>
  <div className="traffic-summary">
   <strong><StationModel/>{pc.name}</strong>
   <span><ArrowDown size={16}/>Приём <b>{speed(live?sample?.downloadMbps:null)}</b></span>
   <span><ArrowUp size={16}/>Отдача <b>{speed(live?sample?.uploadMbps:null)}</b></span>
   <small>{!live?'Нет свежих данных · ':''}{date(pc.latest?.at)}</small>
  </div>
  <details className="traffic-details"><summary>Адреса и регион · {sample?.localIps?.[0]||'—'}</summary>
   <dl>{meta.map(([label,value])=><div key={label}><dt>{label}</dt><dd>{value||'—'}</dd></div>)}</dl>
  </details>
  <div className="traffic-charts">
   <Trend key={pc.id} title="История трафика, Мбит/с" points={pc.history||[]} gapMs={45000}
    series={[{label:'Входящий',read:p=>p.downloadMbps},{label:'Исходящий',read:p=>p.uploadMbps}]}/>
   <section className="panel traffic-apps"><h3>Скорость по приложениям</h3>
    {apps.length?<DataTable listOnly columns={['Процесс','Приём','Отдача','Сумма']}>
     {apps.map((a,i)=><tr key={a.name+i}><td>{a.name}{a.routing&&<small>Маршрутизация</small>}</td>
      <td>{number(a.downloadMbps)}</td><td>{number(a.uploadMbps)}</td><td>{number(a.uploadMbps+a.downloadMbps)}</td>
     </tr>)}
    </DataTable>:<p>{!live?'Нет свежих измерений.':sample?.applicationState==='estimated'?'За интервал не зафиксирован обмен данными.':
     traceLabels[sample?.traceState||'']||'Служба не передаёт события ETW. Проверьте версию службы.'}</p>}
    <small>Мбит/с · оценка TCP и UDP, включая локальную сеть и туннели</small>
   </section>
  </div>
 </>;
}

export function TrafficPanel(props:PageProps&{stationId?:string}){
 const [query,setQuery]=useState(''),[selected,setSelected]=useState<string[]>([]),[focus,setFocus]=useState(stationFromHash);
 const [now,setNow]=useState(Date.now);
 const id=props.stationId||focus;
 const fleet=useResource<Traffic[]>(props.stationId?null:'/network-traffic',props,10000);
 const detail=useResource<Traffic>(id?trafficPath(id):null,props,10000);
 const d=detail.data?.id===id?detail.data:null;
 const rows=fleet.data||[];
 const {busy,send,feedback,revision}=useTrafficActions(props,d?[d,...rows.filter(x=>x.id!==d.id)]:rows,now,()=>{detail.refresh();fleet.refresh();});
 useEffect(()=>{
  const tick=()=>setNow(Date.now());
  const timer=window.setInterval(tick,2500);
  document.addEventListener('visibilitychange',tick);
  return ()=>{window.clearInterval(timer);document.removeEventListener('visibilitychange',tick);};
 },[]);
 useEffect(()=>{
  if(props.stationId)return;
  function follow(){setFocus(stationFromHash());}
  window.addEventListener('hashchange',follow);
  return ()=>window.removeEventListener('hashchange',follow);
 },[props.stationId]);

 const active=rows.filter(pc=>!fleet.error&&current(pc,now)),fresh=active.filter(pc=>pc.latest?.sample.downloadMbps!=null&&pc.latest?.sample.uploadMbps!=null);
 const sum=(key:'downloadMbps'|'uploadMbps')=>fresh.length?fresh.reduce((n,x)=>n+(x.latest?.sample[key]||0),0):null;
 const ordered=rows.filter(pc=>[pc.name,...pc.latest?.sample.localIps??[]].join(' ').toLowerCase().includes(query.trim().toLowerCase()))
  .sort((a,b)=>a.name.localeCompare(b.name,'ru',{numeric:true}));
 const selectable=ordered.filter(pc=>active.includes(pc));
 const all=selectable.length>0&&selectable.every(x=>selected.includes(x.id));
 const targets=id?(d?[d]:[]):rows.filter(pc=>selected.includes(pc.id));
 const blocked=id?!!detail.error||!d||!current(d,now):!!fleet.error||targets.length!==selected.length||targets.some(pc=>!current(pc,now));
 const toggle=(ids:string[],remove:boolean)=>setSelected(previous=>remove?previous.filter(x=>!ids.includes(x)):[...new Set([...previous,...ids])]);
 const composer=targets.length>0&&!blocked?<TrafficActions key={JSON.stringify([id,...targets.map(x=>x.id).sort()])} {...props} pcs={targets} busy={busy} send={send} revision={revision}/>:null;
 if(id)return <div className="traffic-workspace">
  {!props.stationId&&<button type="button" className="secondary traffic-back" onClick={()=>{location.hash='traffic';}}><ArrowLeft size={16}/>К списку</button>}
  {detail.error&&<p role="alert">{detail.error}</p>}
  {feedback}
  {d?<><TrafficDetail pc={d} live={!blocked}/>{composer}
   {d.latest?.sample.stationNetwork?.result&&!feedback&&<small>Последнее действие · {d.latest.sample.stationNetwork.result.message}</small>}
  </>:!detail.error&&<small>{detail.loading?'Загрузка…':'Станция недоступна'}</small>}
 </div>;

 return <div className="traffic-workspace">
  <div className="traffic-summary">
   <span><Monitor size={16}/>В сети <b>{active.length} / {rows.length}</b></span>
   <span><ArrowDown size={16}/>Приём <b>{speed(sum('downloadMbps'))}</b></span>
   <span><ArrowUp size={16}/>Отдача <b>{speed(sum('uploadMbps'))}</b></span>
   <label className="traffic-search"><Search size={16} aria-hidden/><input type="search" aria-label="Поиск станции" value={query} onChange={e=>setQuery(e.target.value)} placeholder="Имя ПК или IP"/></label>
  </div>
  {feedback}
  {fleet.error&&<p role="alert">{fleet.error}</p>}
  <section className="panel traffic-list">
   <div className="traffic-select">
    <label><input type="checkbox" aria-label="Выбрать доступные ПК" disabled={!selectable.length||busy} checked={all}
     onChange={()=>toggle(selectable.map(x=>x.id),all)}/>Доступные ПК · {selectable.length}</label>
    {selected.length>0&&<>
     <button type="button" className="secondary" disabled={busy} onClick={()=>setSelected([])}>Снять выбор</button>
     <div className="traffic-targets">
      {selected.map(value=>{
       const pc=rows.find(x=>x.id===value),label=pc?.name||'Недоступный ПК';
       return <button type="button" key={value} className="secondary" disabled={busy} aria-label={'Убрать '+label}
        data-invalid={!pc||!active.includes(pc)} onClick={()=>toggle([value],true)}>{label}<X size={12}/></button>;
      })}
     </div>
    </>}
   </div>
   {selected.length>0&&blocked&&<small className="traffic-warning">У отмеченных ПК нет свежих данных. Дождитесь связи или снимите с них выбор.</small>}
   {composer}
   {fleet.loading&&!fleet.data?<p>Загрузка…</p>:ordered.length?<DataTable listOnly key={query} columns={['Станция','Приём','Отдача','Zapret','WARP','Fixnet','Последний замер']}>
    {ordered.map(x=>{
     const live=active.includes(x),checked=selected.includes(x.id);
     return <tr key={x.id} data-selected={checked}>
      <td><div className="traffic-first">
       <input type="checkbox" checked={checked} disabled={busy||!live&&!checked} aria-label={'Выбрать '+x.name} onChange={()=>toggle([x.id],checked)}/>
       <button className="traffic-pc" type="button" aria-label={'Открыть трафик '+x.name} disabled={busy}
        onClick={()=>{location.hash='traffic?pc='+encodeURIComponent(x.id);}}>
        <StationModel/><span><b>{x.name}</b><small>{x.latest?.sample.localIps?.[0]||'—'}</small></span>
       </button>
      </div></td>
      <td data-field="Приём">{speed(live?x.latest?.sample.downloadMbps:null)}</td><td data-field="Отдача">{speed(live?x.latest?.sample.uploadMbps:null)}</td>
      {(['zapret','warp','fixnet'] as const).map((k,i)=>{
       const running=live?x.latest?.sample.tools?.[k]:null;
       return <td key={k} data-field={['Zapret','WARP','Fixnet'][i]}><span title="Состояние процесса на ПК" className="tool-state" data-live={running}>{running==null?'Нет данных':running?'Запущен':'Выключен'}</span></td>;
      })}
      <td>{live?date(x.latest?.at):'Нет связи'}</td>
     </tr>;
    })}
   </DataTable>:<small>Нет совпадений</small>}
  </section>
 </div>;
}
