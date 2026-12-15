import {StationModel} from './StationModel';
import {DataTable} from './DataTable';
import {Sections} from './Timeline';
import {SelectField} from './WorkspaceUi';
import {stationFromHash} from './StationWorkspace';
import {useEffect,useState} from 'react';
import {writeAdmin,ApiError,messageOf} from './api';
import {useResource,Metrics,Trend,number,date} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
interface AppTraffic {name:string;downloadMbps:number;uploadMbps:number;routing:boolean}
interface Sample {tools?:{zapret:boolean;warp:boolean;fixnet:boolean}|null;traceState?:string;stationNetwork?:NetworkState;downloadMbps:number|null;uploadMbps:number|null;localIps:string[];publicIp:string|null;applications?:AppTraffic[];applicationState?:string}
interface Traffic {id:string;name:string;fresh:boolean;latest:{at:string;observedIp:string|null;sample:Sample}|null;history:{at:string;downloadMbps:number|null;uploadMbps:number|null}[];country:string|null;region:string|null}
interface Limit {available:boolean;state:string;mbps:number|null;target:string|null;detail:string}
const speed=(n:number|null|undefined)=>number(n,' Мбит/с');
export function TrafficPanel(props:PageProps&{stationId?:string}){
 const fleet=useResource<Traffic[]>(props.stationId?null:'/network-traffic',props,10000),[selection,setId]=useState(stationFromHash()),[rate,setRate]=useState(100),[busy,setBusy]=useState(false),[error,setError]=useState('');
 const [query,setQuery]=useState('');
 const [tab,setTab]=useState(props.stationId||stationFromHash()?'График':'Все станции');
 const id=props.stationId||selection,rows=fleet.data||[];
 useEffect(()=>{if(!props.stationId&&!id&&fleet.data&&tab!=='Все станции')setId(fleet.data.find(x=>x.fresh)?.id||'');},[fleet.data,id,props.stationId,tab]);
 const path=id?'/network-traffic/'+encodeURIComponent(id):null;
 const detail=useResource<Traffic>(path,props,10000),limit=useResource<Limit>(path&&tab==='Маршрутизатор'?path+'/limit':null,props),l=limit.data,d=detail.data;
 useEffect(()=>{setRate(l?.mbps??100);setError('');},[id,l?.mbps]);
 const fresh=rows.filter(x=>x.fresh&&x.latest?.sample.downloadMbps!=null&&x.latest?.sample.uploadMbps!=null);
 const sum=(key:'downloadMbps'|'uploadMbps')=>fresh.length?fresh.reduce((n,x)=>n+(x.latest?.sample[key]||0),0):null;
 const available=!detail.error&&!fleet.error&&!!d?.fresh&&!!l?.available&&l.state!=='error'&&l.state!=='conflict';
 async function change(remove:boolean){if(!path||!available||busy||(!remove&&(!Number.isInteger(rate)||rate<1||rate>10000)))return;if(!window.confirm((remove?'Снять ограничение с ':'Установить '+rate+' Мбит/с в каждом направлении для ')+(d?.name||rows.find(x=>x.id===id)?.name||id)+'?'))return;
  setBusy(true);setError('');try{await writeAdmin(path+'/limit',props.session,{mbps:remove?0:rate,confirm:true});limit.refresh();}
  catch(e){if(e instanceof ApiError&&e.status===401)props.onExpire();else setError(messageOf(e));}finally{setBusy(false);}
 }
 const sample=d?.latest?.sample,apps=d?.fresh?sample?.applications||[]:[];
 return <div className="settings-stack"><Sections label="Трафик" value={tab} onChange={setTab} items={[...(props.stationId?[]:['Все станции']),'График','Приложения','Адаптеры','Лимит на ПК','Маршрутизатор']}/>
 {tab==='Все станции'&&<Metrics items={[{label:'Входящий',value:speed(sum('downloadMbps'))},{label:'Исходящий',value:speed(sum('uploadMbps'))},{label:'Свежие измерения',value:fresh.length+' / '+rows.length}]}/>}
 <section className={tab==='Все станции'?'panel':'traffic-bar'}>
 <div className="toolbar">
 {tab==='Все станции'?<input type="search" aria-label="Поиск станции" value={query} onChange={e=>setQuery(e.target.value)} placeholder="Имя ПК или IP"/>:
 !props.stationId&&<SelectField label="Рабочая станция" value={id} disabled={busy||!!fleet.error} onChange={setId} options={rows.map(x=>({value:x.id,label:x.name,disabled:!x.fresh,detail:!x.fresh?'Нет свежих данных':undefined}))}/>}
 {d&&tab!=='Все станции'&&<details className="network-meta"><summary>{d.name} · {d.fresh?'Данные':'Нет связи'} · {date(d.latest?.at)}</summary><p>LAN · {sample?.localIps?.join(', ')||'—'} · IP соединения · {d.latest?.observedIp||'—'} · Внешний IP · {sample?.publicIp||'—'} · {[d.country,d.region].filter(Boolean).join(' / ')||'Регион не определён'}</p></details>}
 </div>
 {fleet.error&&<p role="alert">{fleet.error}</p>}{detail.error&&<p role="alert">{detail.error}</p>}
 {tab==='Все станции'&&(fleet.loading?<p>Загрузка…</p>:<DataTable listOnly key={query} columns={['Станция','Приём','Отдача','Zapret','WARP','Fixnet','Последний замер']}>
  {rows.filter(x=>[x.name,...x.latest?.sample.localIps??[]].join(' ').toLowerCase().includes(query.trim().toLowerCase())).sort((a,b)=>a.name.localeCompare(b.name,'ru',{numeric:true})).map(x=>
   <tr key={x.id}>
    <td><button className="traffic-pc" disabled={busy||!x.fresh||!!fleet.error} onClick={()=>{setId(x.id);setTab('График');}}><StationModel/><span><b>{x.name}</b><small>{x.latest?.sample.localIps?.[0]||'—'}</small></span></button></td>
    <td>{speed(x.fresh?x.latest?.sample.downloadMbps:null)}</td><td>{speed(x.fresh?x.latest?.sample.uploadMbps:null)}</td>
    {(['zapret','warp','fixnet'] as const).map(k=>{
      const active=x.fresh?x.latest?.sample.tools?.[k]:null;
      return <td key={k}><span title="Состояние процесса на ПК" className="tool-state" data-live={active}>{active==null?'Нет данных':active?'Запущен':'Выключен'}</span></td>;
    })}
    <td>{x.fresh?date(x.latest?.at):'Нет связи'}</td>
   </tr>)}
 </DataTable>)}</section>
 {d&&tab!=='Все станции'&&<>
 {tab==='График'&&<Trend key={'traffic-'+id} title="История трафика, Мбит/с" points={d.history||[]} gapMs={45000} series={[{label:'Входящий',read:p=>p.downloadMbps},{label:'Исходящий',read:p=>p.uploadMbps}]}/>}

 {tab==='Приложения'&&<section className="panel"><h3>Скорость по приложениям</h3>
 {apps.length?<DataTable columns={["Процесс", "Приём", "Отдача", "Сумма"]}>
 {apps.map(a=><tr key={a.name}><td>{a.name}{a.routing?' · маршрутизация':''}</td><td>{speed(a.downloadMbps)}</td><td>{speed(a.uploadMbps)}</td><td>{speed(a.uploadMbps+a.downloadMbps)}</td></tr>)}</DataTable>:
 <p>{!d.fresh?'Нет свежей телеметрии.':sample?.applicationState==='estimated'?'За интервал нет событий сетевого обмена.':traceLabels[sample?.traceState||'']||'Служба не передаёт события ETW. Проверьте версию Service.'}</p>}
 <small>Оценка TCP и UDP по событиям Windows за последний интервал. Включает локальные соединения и туннели.</small></section>}
 <NetworkControls {...props} key={'control-'+id} pc={d} tab={tab} state={detail.error||fleet.error?undefined:sample?.stationNetwork} refresh={detail.refresh}/>
 </>}
  {id&&tab==='Маршрутизатор'&&<section className="panel"><h3>Ограничение скорости через маршрутизатор</h3><p>{limit.loading?'Проверка…':l?.detail||limit.error||'Нет данных'}{l?.mbps!=null?' · '+speed(l.mbps):''}</p>{error&&<p role="alert">{error}</p>}<form className="toolbar" onSubmit={e=>{e.preventDefault();void change(false);}}><label>Мбит/с в каждом направлении<input type="number" min={1} max={10000} step={1} required value={Number.isFinite(rate)?rate:''} onChange={e=>setRate(e.target.valueAsNumber)} disabled={!available||busy}/></label><button disabled={!available||busy}>Применить</button><button type="button" className="secondary" disabled={!available||busy||l?.state==='none'} onClick={()=>void change(true)}>Снять</button></form></section>}</div>;
}
interface Adapter {id:string;name:string;description:string;enabled:boolean;connected:boolean;linkMbps?:number|null;linkOptions?:number[]|null}
interface NetworkState {adapters:Adapter[];uploadLimitMbps:number|null;result?:{id:string;success:boolean;message:string}}
const traceLabels:Record<string,string>={starting:'Сбор событий ETW запускается.',denied:'Windows отклонила доступ Service к ETW.',busy:'Ресурсы ETW заняты. Служба повторит подключение.',failed:'Не удалось запустить ETW. Служба повторит подключение.'};
function NetworkControls({pc,tab,state,refresh,session,onExpire}:PageProps&{pc:Traffic;tab:string;state?:NetworkState;refresh:()=>void}){
 const [rate,setRate]=useState(100),[error,setError]=useState(''),[busy,setBusy]=useState(false);
 const [pending,setPending]=useState<{id:string;expires:string}>();
 useEffect(()=>{
  if(!pending)return;
  if(state?.result?.id===pending.id){setPending(undefined);return;}
  const timer=setTimeout(()=>{setPending(undefined);setError('Результат не получен. Проверьте состояние ПК.');refresh();},Math.max(0,Date.parse(pending.expires)-Date.now()+15000));
  return ()=>clearTimeout(timer);
 },[pending,state,refresh]);
 if(tab!=='Адаптеры'&&tab!=='Лимит на ПК')return null;
 const blocked=busy||!!pending||!pc.fresh||!state;
 async function send(action:string,title:string,adapter?:Adapter,mbps=0){
  if(blocked||!window.confirm(pc.name+' · '+title+(adapter?' · '+adapter.name:'')+'?'+(action==='link'?' Адаптер переподключится, режим изменится и для локальной сети. При потере связи служба попытается вернуть прежний режим.':adapter&&adapter.enabled?' При потере связи служба попытается включить адаптер обратно.':'')))return;
  setBusy(true);setError('');
  try{
   setPending(await writeAdmin<{id:string;expires:string}>('/network-traffic/'+pc.id+'/control',session,{action,adapterId:adapter?.id??null,mbps,confirm:true}));
  }catch(e){if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}
  finally{setBusy(false);}
 }
 return <section className="panel settings-form">
 {error&&<p role="alert">{error}</p>}
 {pending?<p role="status">Ожидаем подтверждения от службы…</p>:state?.result&&<p role={state.result.success?'status':'alert'}>{state.result.message}</p>}
 {!state||!pc.fresh?<p>Для управления нужен свежий отчёт обновлённой службы Windows.</p>:tab==='Адаптеры'?<>
 <h3>Сетевые подключения Windows</h3>
 {state.adapters.length===0&&<p>Адаптеры не обнаружены.</p>}
 {state.adapters.map(a=><div key={a.id} className="feature-card"><div className="feature-text"><strong>{a.name}</strong><p>{a.description} · {a.connected?'Подключён':a.enabled?'Без связи':'Отключён'}</p></div>
 <div className="toolbar">{a.enabled&&<button className="secondary" disabled={blocked} onClick={()=>void send('restart','Перезапустить',a)}>Перезапустить</button>}
 <button className="secondary" disabled={blocked} onClick={()=>void send(a.enabled?'disable':'enable',a.enabled?'Отключить':'Включить',a)}>{a.enabled?'Отключить':'Включить'}</button></div></div>)}
 </>:<>
 <h3>Исходящий трафик · Windows QoS</h3>
 <p>{state.uploadLimitMbps===null?'Компонент QoS недоступен.':state.uploadLimitMbps?'Действующая политика F5 · '+speed(state.uploadLimitMbps):'Лимит F5 снят.'} Лимит действует на каждый исходящий поток. Суммарная скорость нескольких соединений может быть выше.</p>
 <form className="toolbar" onSubmit={e=>{e.preventDefault();void send('limit','Ограничить отдачу до '+speed(rate),undefined,rate);}}><label>Отдача, Мбит/с<input type="number" min={1} max={10000} required value={Number.isFinite(rate)?rate:''} onChange={e=>setRate(e.target.valueAsNumber)}/></label>
 <button disabled={blocked||state.uploadLimitMbps===null}>Применить на ПК</button><button type="button" className="secondary" disabled={blocked||!state.uploadLimitMbps} onClick={()=>void send('limit','Снять лимит')}>Снять</button></form>
 <h3>Приём и отдача · Ethernet</h3>
 <p>Режим порта ограничивает всю проводную сеть, включая LAN. Выберите режим, совместимый с коммутатором. Автосогласование возвращает обычную работу порта.</p>
 {state.adapters.some(a=>a.enabled&&a.linkOptions?.length)?state.adapters.filter(a=>a.enabled&&a.linkOptions?.length).map(a=>
  <div className="feature-card" key={a.id}><div className="feature-text"><strong>{a.name}</strong><p>{a.description}</p></div>
   <div className="toolbar">{a.linkOptions!.map(m=>{
    const label=m?speed(m):'Автосогласование';
    return <button key={m} aria-pressed={a.linkMbps===m} disabled={blocked||a.linkMbps===m} className={a.linkMbps===m?'':'secondary'} onClick={()=>void send('link','Изменить режим порта на '+label,a,m)}>{label}</button>;
   })}</div>
  </div>):<p>Драйверы активных адаптеров не сообщили доступные режимы Ethernet.</p>}
 </>}
 </section>;
}
