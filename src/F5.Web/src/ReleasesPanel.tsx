import {useState} from 'react';
import {writeAdmin,deleteAdmin} from './api';
import {useResource,Metrics,date} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
import {useMutation,Feedback,StationPicker} from './AdminUi';
interface Target {id:string;version:string;state:string;detail:string;updated:string;repairId?:string|null;repairExpires?:string|null}
interface ReleaseStation extends Station {serviceVersion?:string|null;snapshot?:{agentVersion?:string|null}|null}
interface Releases {versions:string[];targets:Target[]}
const states:Record<string,string>={queued:'Назначено',waiting:'Ожидание свободного ПК',downloading:'Загрузка',applying:'Установка',completed:'Установлено',failed:'Ошибка','rolled-back':'Откат'};
export function ReleasesPanel(props:PageProps){
 const data=useResource<Releases>('/releases',props,10000),fleet=useResource<ReleaseStation[]>('/agents',props,15000),m=useMutation(props);
 const [version,setVersion]=useState(''),[selected,setSelected]=useState<string[]>([]),[filter,setFilter]=useState(''),[repairId,setRepairId]=useState(''),[acceptRollback,setAcceptRollback]=useState(false),[allowOffline,setAllowOffline]=useState(false);
 const targets=data.data?.targets||[],stations=fleet.data||[],v=data.data?.versions.includes(version)?version:data.data?.versions[0]||'';
 const names=new Map(stations.map(s=>[s.id,s.name]));
 const ids=selected.filter(id=>names.has(id));
 const active=(state:string)=>['queued','waiting','downloading','applying'].includes(state);
 const repairStation=stations.find(s=>s.id===repairId);
 const repairVersion=repairStation?.serviceVersion||'';
 const repairTarget=targets.find(t=>t.id===repairId);
 const offline=!!repairStation&&(!repairStation.online||!repairStation.serviceOnline);
 const canRepair=!!repairStation&&(!offline||allowOffline)&&!!repairVersion&&((!repairStation.online&&allowOffline)?(!repairStation.snapshot?.agentVersion||repairStation.snapshot.agentVersion===repairVersion):repairStation.snapshot?.agentVersion===repairVersion)&&!!data.data?.versions.includes(repairVersion)&&!active(repairTarget?.state||'')&&!data.error&&!fleet.error;
 const stateLabel=(x:Target)=>x.repairId?({queued:'Ожидает совместимый Updater',waiting:'Ожидание свободного ПК',downloading:'Проверка и загрузка',applying:'Восстановление',completed:'Восстановление подтверждено',failed:'Восстановление не выполнено','rolled-back':'Возвращены прежние файлы'} as Record<string,string>)[x.state]||x.state:states[x.state]||x.state;
 async function repair(){
  if(m.busy||!canRepair||!acceptRollback||!repairStation)return;
  if(!window.confirm('Восстановить '+repairStation.name+' (v'+repairVersion+')? При ошибке могут быть возвращены повреждённые исходные файлы.'))return;
  await m.run(async()=>{await writeAdmin('/releases/repair/'+encodeURIComponent(repairStation.id),props.session,{version:repairVersion,confirm:true,acceptOriginalRollback:true,allowOffline:offline&&allowOffline});setAcceptRollback(false);setAllowOffline(false);data.refresh();fleet.refresh();m.setNotice('Восстановление назначено; ожидается совместимый Updater. Результат ещё не подтверждён.');});
 }
 return <div className="settings-stack"><Metrics items={[{label:'Доступные релизы',value:String(data.data?.versions.length??0)},{label:'В очереди',value:String(targets.filter(x=>['queued','waiting'].includes(x.state)).length)},{label:'Выполняются',value:String(targets.filter(x=>['downloading','applying'].includes(x.state)).length)},{label:'Установлено',value:String(targets.filter(x=>x.state==='completed').length)}]}/>
 <form className="panel settings-form" onSubmit={e=>{e.preventDefault();if(!v||!ids.length||ids.length>100||!window.confirm('Назначить v'+v+' для '+ids.length+' ПК?'))return;void m.run(async()=>{await writeAdmin('/releases/assign',props.session,{version:v,agentIds:ids});setSelected([]);data.refresh();m.setNotice('Обновление назначено. Применение зависит от состояния рабочих станций.');});}}>
 <div className="section-heading"><div><h2>Назначить обновление</h2><p>Только версии, уже доступные в хранилище релизов сервера.</p></div><button type="button" className="secondary" disabled={m.busy} onClick={()=>{data.refresh();fleet.refresh();}}>Обновить</button></div><Feedback error={data.error||fleet.error||m.error} notice={m.notice}/><label>Версия<select value={v} disabled={m.busy||!data.data?.versions.length} onChange={e=>setVersion(e.target.value)}><option value="">Нет релизов</option>{data.data?.versions.map(x=><option key={x} value={x}>v{x}</option>)}</select></label><StationPicker stations={stations} selected={ids} onChange={setSelected} disabled={m.busy}/><button disabled={m.busy||!v||!ids.length}>Назначить обновление</button></form>
 <section className="panel settings-form"><h2>Восстановление установленной версии</h2><p>Для зарегистрированной станции с известной версией Service и подписанным выпуском. Updater проверит установленную версию, файлы и отсутствие пользовательских сеансов. Назначение действительно 30 минут до начала применения.</p>
 <label>Станция<select value={repairId} disabled={m.busy} onChange={e=>{setRepairId(e.target.value);setAcceptRollback(false);setAllowOffline(false);}}><option value="">Выберите ПК</option>{stations.map(s=><option key={s.id} value={s.id}>{s.name} · {s.serviceVersion||'версия неизвестна'}{s.online&&s.serviceOnline?'':' · офлайн'}</option>)}</select></label>
 {repairStation&&<p>Agent: {repairStation.snapshot?.agentVersion||'—'} · Service: {repairVersion||'—'}{repairTarget&&active(repairTarget.state)?' · Есть активное назначение':''}</p>}
 {offline&&<label><input type="checkbox" checked={allowOffline} disabled={m.busy} onChange={e=>{setAllowOffline(e.target.checked);setAcceptRollback(false);}}/> Разрешаю восстановление при недоступном Agent или Service. Версии могут быть историческими; исполнение только существующим Updater после локальных проверок.</label>}
 <label><input type="checkbox" checked={acceptRollback} disabled={m.busy||!canRepair} onChange={e=>setAcceptRollback(e.target.checked)}/> Принимаю, что при откате могут вернуться повреждённые исходные файлы.</label>
 <button type="button" className="secondary" disabled={m.busy||!canRepair||!acceptRollback} onClick={()=>void repair()}>Назначить восстановление</button>
 <p>Совместимость Updater заранее не подтверждена. Отсутствие результата не означает успешного восстановления; старые Updater не получают назначение.</p></section>
 <section className="panel"><h3>Состояние назначений</h3><input aria-label="Поиск назначений" placeholder="ПК, версия, статус" value={filter} onChange={e=>setFilter(e.target.value)}/><div className="account-list">{targets.filter(x=>[names.get(x.id)||x.id,x.version,stateLabel(x),x.repairId?'восстановление':'обновление'].some(v=>v.toLowerCase().includes(filter.toLowerCase()))).map(x=><article className="settings-card" key={x.id}><div className="section-heading"><strong>{names.get(x.id)||x.id} · v{x.version}</strong><span>{stateLabel(x)}</span></div>{x.repairId&&<p>Восстановление · <code>{x.repairId}</code>{x.repairExpires?' · начало до '+date(x.repairExpires):''}</p>}<p>{x.detail} · {date(x.updated)}</p>{x.repairId&&x.state==='rolled-back'&&<p role="alert">Исходные файлы возвращены, их целостность не подтверждена. Требуется проверка администратора.</p>}{x.state!=='applying'&&<button className="secondary" disabled={m.busy} onClick={()=>{if(window.confirm('Снять назначение? Уже начатая установка не прерывается.'))void m.run(async()=>{await deleteAdmin('/releases/targets/'+encodeURIComponent(x.id),props.session);data.refresh();});}}>Снять назначение</button>}</article>)}</div></section></div>;
}
