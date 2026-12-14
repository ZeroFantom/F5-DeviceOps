import {DataTable} from './DataTable';
import {SelectField,choices} from './WorkspaceUi';
import {useState} from 'react';
import {useResource,StationSelect,date,Metrics,number} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
interface EventRow {id:string;at:string;source:string;code:string;jobId:string|null;received:string}
interface StationIssue {id:string;stationId:string;component:string;at:string;receivedAt:string;severity:string;code:string;jobId:string|null;recommendation:string}
interface ServerIssue {id:string;at:string;severity:string;code:string;component:string;context:string;errorId:string|null;status:number|null;recommendation:string}
interface ServerIssues {entries:ServerIssue[];droppedSinceStart:number;retentionDays:number;maxEntries:number}
interface Worker {name:string;state:string;changedAt:string;failureCount:number;lastFailureAt:string|null;lastCode:string|null;recommendation:string|null}
export function DiagnosticsPanel(props:PageProps){
 const stations=useResource<Station[]>('/agents',props,15000),fleet=stations.data||[];
 const [station,setStation]=useState(''),[component,setComponent]=useState(''),[severity,setSeverity]=useState('');
 const stationIssues=useResource<StationIssue[]>('/diagnostics/stations?'+new URLSearchParams({limit:'100',...(station?{stationId:station}:{}),...(component?{component}:{}),...(severity?{severity}:{})}),props,30000);
 const server=useResource<ServerIssues>('/diagnostics/errors?limit=100'+(severity?'&severity='+severity:''),props,30000);
 const workers=useResource<Worker[]>('/diagnostics/workers',props,30000);
 const names=new Map(fleet.map(s=>[s.id,s.name]));
 const refresh=()=>{stations.refresh();stationIssues.refresh();server.refresh();workers.refresh();};
 return <div className="settings-stack">{stations.error&&<p role="alert">{stations.error}</p>}<section className="panel"><div className="section-heading"><div><h2>Централизованная диагностика</h2><p>Исторические предупреждения и ошибки, состояние фоновых задач и текущая доступность Agent/Service. Причина офлайн не устанавливается без поступивших данных.</p></div><button className="secondary" onClick={refresh}>Обновить</button></div>
 <Metrics items={[{label:'Agent и Service на связи',value:number(fleet.filter(s=>s.online&&s.serviceOnline).length)},{label:'Только Service',value:number(fleet.filter(s=>!s.online&&s.serviceOnline).length)},{label:'Только Agent',value:number(fleet.filter(s=>s.online&&!s.serviceOnline).length)},{label:'Обе роли офлайн',value:number(fleet.filter(s=>!s.online&&!s.serviceOnline).length)}]}/>
 <div className="toolbar"><StationSelect history stations={fleet} label="Станция" empty="Все ПК" value={station} onChange={setStation} disabled={!!stations.error}/><SelectField label="Компонент" value={component} onChange={setComponent} options={[{value:'',label:'Все'},...['agent','service','worker','updater'].map(x=>({value:x,label:x}))]}/><SelectField label="Уровень" value={severity} onChange={setSeverity} options={choices([['','Все'],['warning','Предупреждения'],['error','Ошибки']])}/></div>
 <h3>Диагностика станций</h3>{stationIssues.error&&<p role="alert">{stationIssues.error}</p>}{stationIssues.loading&&<p>Загрузка…</p>}<DataTable columns={["ПК / компонент", "Событие / приём", "Уровень / код", "Рекомендация"]}>{stationIssues.data?.map(x=><tr key={x.stationId+':'+x.id}><td>{names.get(x.stationId)||x.stationId} / {x.component}</td><td>{date(x.at)} / {date(x.receivedAt)}</td><td>{x.severity} / {x.code}</td><td>{x.recommendation}</td></tr>)}</DataTable>{stationIssues.data?.length===0&&<p>Нет поступивших событий по фильтру.</p>}</section>
 <section className="panel"><h3>Ошибки сервера и зависимостей</h3><p>До 100 записей по уровню; фильтры ПК и компонента действуют только на диагностику станций. История не является проверкой текущей доступности NAS.</p>{server.error&&<p role="alert">{server.error}</p>}{server.loading&&<p>Загрузка…</p>}{server.data&&<p>Хранение: {server.data.retentionDays} дней, до {server.data.maxEntries} событий. Потеряно с запуска: {server.data.droppedSinceStart}.</p>}<DataTable columns={["Время", "Компонент / код", "Контекст / HTTP", "ID ошибки", "Рекомендация"]}>{server.data?.entries.map(x=><tr key={x.id}><td>{date(x.at)}</td><td>{x.component} / {x.code}</td><td>{x.context} / {x.status??'—'}</td><td>{x.errorId||'—'}</td><td>{x.recommendation}</td></tr>)}</DataTable>{server.data?.entries.length===0&&<p>Нет записей по фильтру.</p>}</section>
 <section className="panel"><h3>Фоновые задачи сервера</h3><p>Running — задача запущена, не гарантия доступности зависимости. Счётчики с текущего запуска сервера.</p>{workers.error&&<p role="alert">{workers.error}</p>}{workers.loading&&<p>Загрузка…</p>}<DataTable columns={["Задача", "Состояние / изменено", "Сбоев", "Последняя ошибка", "Рекомендация"]}>{workers.data?.map(x=><tr key={x.name}><td>{x.name}</td><td>{x.state} / {date(x.changedAt)}</td><td>{x.failureCount}</td><td>{x.lastCode||'—'} / {date(x.lastFailureAt)}</td><td>{x.recommendation||'—'}</td></tr>)}</DataTable></section></div>;
}
function eventTitle(code:string){
 if(code==='download-suspected-cheat')return 'Подозрение на чит в загрузках';
 if(code==='download-alert-dismissed')return 'Отметка о загрузке снята';
 return code;
}
export function EventsPanel(props:PageProps){
 const fleet=useResource<Station[]>('/agents',props,15000),[id,setId]=useState(''),[limit,setLimit]=useState(200),[query,setQuery]=useState(''),[source,setSource]=useState('');
 const data=useResource<EventRow[]>((id?'/agents/'+encodeURIComponent(id)+'/events':'/events')+'?limit='+limit,props,10000);
 const rows=data.data||[],sources=[...new Set(rows.map(x=>x.source))].sort();
 const visible=rows.filter(x=>(!source||source===x.source)&&[x.code,eventTitle(x.code),x.source,x.jobId||''].some(v=>v.toLowerCase().includes(query.toLowerCase())));
 return <div className="settings-stack"><section className="panel"><div className="section-heading"><div><h2>Журнал событий</h2><p>События сервера и отдельных ПК за последние семь дней.</p></div><button className="secondary" onClick={()=>{fleet.refresh();data.refresh();}}>Обновить</button></div><div className="toolbar"><StationSelect history stations={fleet.data||[]} label="Источник" value={id} empty="Сервер" onChange={v=>{setId(v);setSource('');}} disabled={!!fleet.error}/><SelectField label="Компонент" value={source} onChange={setSource} options={[{value:'',label:'Все'},...sources.map(s=>({value:s,label:s}))]}/><SelectField label="Лимит" value={String(limit)} onChange={v=>setLimit(Number(v))} options={[100,200,500,1000,2000].map(n=>({value:String(n),label:String(n)}))}/><input aria-label="Поиск событий" placeholder="Код или ID задания" value={query} onChange={e=>setQuery(e.target.value)}/></div>{(data.error||fleet.error)&&<p role="alert">{data.error||fleet.error}</p>}{data.loading?<p role="status">Загрузка…</p>:<><DataTable columns={["Время", "Компонент", "Код", "Задание"]}>{visible.map((x,i)=><tr key={x.id+i}><td>{date(x.at)}</td><td>{x.source}</td><td title={x.code}>{eventTitle(x.code)}</td><td>{x.jobId||'—'}</td></tr>)}</DataTable>{!visible.length&&<p>Нет событий по фильтру.</p>}</>}</section></div>;
}
