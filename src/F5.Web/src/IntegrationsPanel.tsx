import {useState} from 'react';
import {useResource,date,Metrics,StationSelect} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
interface Probe {state:string;at:string;sessionMonitor?:{mappingState:string;state:string;at?:string|null;stations:{stationId:string;externalStationId:string;externalSessionId?:string|null;state:string}[]};stations?:{externalId:string;hostName:string|null;displayName:string|null}[]}
const providers=[['LANGAME','P0'],['Gizmo','P0'],['SENET','P1'],['ggLeap','P1'],['iCafeCloud','P1'],['Smartlaunch','P2'],['Geto','P2'],['PICA','P2']];
const probeLabel=(state:string|undefined)=>state==='read-ok'?'Список получен':state==='not-configured'?'Не настроено':state==='unavailable'?'API недоступен':'Не проверено';
const mappingLabel=(state:string|undefined)=>state==='configured'?'Настроено':state==='invalid'?'Ошибка конфигурации':state==='not-configured'?'Не настроено':'Не проверено';
export function IntegrationsPanel(props:PageProps){
 const [enabled,setEnabled]=useState(false),[stationId,setStationId]=useState(''),[filter,setFilter]=useState('all');
 const result=useResource<Probe>(enabled?'/integrations/smartshell':null,props,30000),fleet=useResource<Station[]>(enabled?'/agents':null,props,30000);
 const p=result.data,monitor=p?.sessionMonitor,reachable=!!p&&!result.error,inventoryOk=reachable&&p?.state==='read-ok'&&Array.isArray(p.stations),sessionOk=reachable&&monitor?.mappingState==='configured'&&monitor.state==='read-ok';
 const external=inventoryOk?p!.stations!:[],sessions=monitor?.stations||[],f5=new Map((fleet.error?[]:fleet.data||[]).map(s=>[s.id,s])),aliases=new Map(external.map(s=>[s.externalId,s.displayName||s.externalId]));
 const mapping=new Map(sessions.map(session=>[session.stationId,session.externalStationId]));
 const linked=Array.from(f5.values()).filter(s=>mapping.has(s.id)).map(s=>{
  const id=mapping.get(s.id)!;
  return {...s,name:[s.name,aliases.get(id),id].filter((v,i,items)=>v&&items.indexOf(v)===i).join(' · ')};
 });
 const occupied=(s:typeof sessions[number])=>sessionOk&&s.state==='occupied';
 const visibleSessions=sessions.filter(s=>(!stationId||stationId===s.stationId)&&(filter==='all'||filter==='occupied'&&occupied(s)||filter==='unknown'&&!occupied(s)));
 const visibleInventory=external.filter(s=>!stationId||s.externalId===mapping.get(stationId));
 return <div className="settings-stack integration-workspace">
 <section className="panel"><div className="section-heading"><div><span className="eyebrow">F5 / CLUB INTEGRATIONS</span><h2>Интеграции клубного ПО</h2><p>Только чтение. Наблюдения не блокируют команды администратора и не подтверждают свободный ПК.</p></div></div>
 <div className="integration-provider"><div><h3>SmartShell</h3><span>Экспериментальный адаптер · инвентаризация и положительные наблюдения сессий</span></div><button className="secondary" disabled={enabled&&result.loading} onClick={()=>enabled?result.refresh():setEnabled(true)}>Проверить подключение</button></div>
 {enabled&&result.loading&&<p role="status">Проверка…</p>}{result.error&&<p role="alert">{result.error}</p>}
 <div className="integration-status"><article className="settings-card"><small>Инвентаризация API</small><strong>{result.error?'Ответ недоступен':probeLabel(p?.state)}</strong><small>Последний ответ: {date(p?.at)}</small></article><article className="settings-card"><small>Сопоставление F5 ↔ SmartShell</small><strong>{reachable?mappingLabel(monitor?.mappingState):'Не подтверждено'}</strong></article><article className="settings-card"><small>Наблюдения сессий</small><strong>{sessionOk?'Наблюдения доступны':enabled?'Не подтверждены':'Не проверены'}</strong><small>Последний опрос: {date(monitor?.at)}</small></article></div>
 <Metrics items={[{label:'Внешних ПК',value:inventoryOk?String(external.length):'—'},{label:'Сопоставлено',value:reachable&&monitor?.mappingState==='configured'?String(sessions.length):'—'},{label:'Активные наблюдения',value:sessionOk?String(sessions.filter(occupied).length):'—'},{label:'Статус неизвестен',value:sessionOk?String(sessions.filter(s=>!occupied(s)).length):'—'}]}/>
 <details><summary>Настройка подключения</summary><p>Задайте на сервере F5_SMARTSHELL_URL, F5_SMARTSHELL_TOKEN и F5_SMARTSHELL_STATION_MAP (JSON: F5 ID → внешний Host ID). Перезапустите сервер. Токен не вводится в веб-панели. Инвентаризация кешируется до одной минуты; опрос сессий выполняется отдельно. Автоматического сопоставления по имени нет.</p></details></section>
 <section className="panel"><div className="section-heading"><div><h3>SmartShell · инвентаризация</h3><p>Выбор ПК фильтрует инвентаризацию и гостевые сессии.</p></div>
 <StationSelect stations={linked} value={stationId} onChange={setStationId} label="ПК SmartShell" empty="Все ПК" disabled={!reachable||monitor?.mappingState!=='configured'||!!fleet.error}/></div>
 {inventoryOk?<>{external.length===0?<p>API вернул пустой список.</p>:<div className="table-scroll"><table><thead><tr><th>Внешний ID</th><th>Название</th><th>Сопоставление</th></tr></thead><tbody>{visibleInventory.map(s=>{const link=sessions.find(x=>x.externalStationId===s.externalId);return <tr key={s.externalId}><td>{s.externalId}</td><td>{s.displayName||'—'}</td><td>{link&&monitor?.mappingState==='configured'?(f5.get(link.stationId)?.name||'F5 ID: '+link.stationId):'Не подтверждено'}</td></tr>;})}</tbody></table>{!visibleInventory.length&&<p>Нет записей по запросу.</p>}</div>}</>:<p>Свежий список внешних ПК не подтверждён.</p>}</section>
 <section className="panel"><div className="section-heading"><div><h3>Гостевые сессии SmartShell</h3><p>Отсутствие наблюдения не означает отсутствие гостя.</p></div><label>Фильтр сессий<select aria-label="Фильтр сессий" value={filter} onChange={e=>setFilter(e.target.value)}><option value="all">Все сопоставленные</option><option value="occupied">Активное наблюдение</option><option value="unknown">Неизвестно</option></select></label></div>
 {!sessionOk&&<p role="status">Актуальные наблюдения сессий не подтверждены.</p>}
 {visibleSessions.map(x=><article className="integration-session settings-card" key={x.stationId}><div><strong>{aliases.get(x.externalStationId)||x.externalStationId}</strong><p>{occupied(x)?'Активная сессия · '+(x.externalSessionId||'—'):'Неизвестно'}</p><small>F5: {f5.get(x.stationId)?.name||x.stationId}</small></div>{f5.has(x.stationId)&&<a className="action secondary" href={'#stations?pc='+encodeURIComponent(x.stationId)}>Открыть ПК</a>}</article>)}{!visibleSessions.length&&<p>{sessions.length?'Нет записей по фильтру.':'Нет подтверждённых сопоставлений для отображения.'}</p>}</section>
 <section className="panel"><h3>Другие поставщики</h3><p>Запланированные адаптеры. Реальные подключения пока не реализованы.</p><div className="integration-catalog">{providers.map(([name,priority])=><article className="settings-card" key={name}><strong>{name}</strong><small>{priority} · адаптер не реализован</small></article>)}</div></section></div>;
}
