import {useState} from 'react';
import {writeAdmin,deleteAdmin} from './api';
import {useResource,Metrics,date} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
import {useMutation,Feedback,StationPicker,BlockReason} from './AdminUi';
import {UpdaterTransitionPanel} from './UpdaterTransitionPanel';
interface Target {id:string;version:string;state:string;detail:string;updated:string;repairId?:string|null;repairExpires?:string|null}
interface ReleaseStation extends Station {serviceVersion?:string|null;serviceLastSeen?:string|null;snapshot?:{agentVersion?:string|null}|null;updater?:{version?:string|null;state:string;target?:string|null}|null}
interface Releases {automaticStatus?:string;versions:string[];targets:Target[]}
const updaterStates:Record<string,string>={missing:'Updater не обнаружен',unconfirmed:'Не подтверждён',idle:'Версия прочитана',staged:'Пакет подготовлен','attempt-pending':'Попытка начата; итог неизвестен','recovery-required':'Требуется восстановление',completed:'Замена подтверждена','rolled-back':'Откат подтверждён'};
const states:Record<string,string>={cancelled:'Отменено',queued:'Назначено',waiting:'Ожидание свободного ПК',downloading:'Загрузка',applying:'Установка',completed:'Установлено',failed:'Ошибка','rolled-back':'Откат'};
export function ReleasesPanel(props:PageProps){
 const data=useResource<Releases>('/releases',props,10000),fleet=useResource<ReleaseStation[]>('/agents',props,15000),m=useMutation(props);
 const [version,setVersion]=useState(''),[selected,setSelected]=useState<string[]>([]),[filter,setFilter]=useState(''),[repairId,setRepairId]=useState(''),[acceptRollback,setAcceptRollback]=useState(false),[allowOffline,setAllowOffline]=useState(false);
 const [transitionBusy,setTransitionBusy]=useState(false);
 const targets=data.data?.targets||[],stations=fleet.data||[],v=version&&!data.data?.versions.includes(version)?'':version||data.data?.versions[0]||'';
 const names=new Map(stations.map(s=>[s.id,s.name]));
 const ids=selected.filter(id=>names.has(id));
 const active=(state:string)=>['queued','waiting','downloading','applying'].includes(state);
 const versions=new Intl.Collator('en',{numeric:true});
 const chosen=stations.filter(s=>ids.includes(s.id));
 const blocked=chosen.filter(s=>!s.serviceVersion||versions.compare(s.serviceVersion,v)>0);
 const outstanding=stations.filter(s=>s.serviceVersion&&versions.compare(s.serviceVersion,v)<0&&
  s.serviceOnline&&!targets.some(t=>t.id===s.id&&active(t.state)));
 const stale=!!data.error||!!fleet.error||!data.data||!fleet.data;
 const canAssign=!m.busy&&!stale&&!!v&&ids.length>0&&ids.length<=100&&!blocked.length&&ids.length===selected.length;
 function hint(x:Target){
  if(x.state==='queued'&&Date.now()-Date.parse(x.updated)>10*60*1000)
   return 'Нет ответа более 10 минут. Проверьте задачу SYSTEM, версию Updater в Setup и HTTPS до Local.';
  if(x.state==='waiting')return 'Проверьте активные задания, приложения и пользовательские сеансы. Повторять назначение не нужно.';
  if(x.state==='failed')return 'Проверьте журнал, ключ выпуска, подпись и свободное место перед новым назначением.';
  if(x.state==='applying')return 'Дождитесь подтверждения от службы. Не выключайте станцию.';
 }
 const repairStation=stations.find(s=>s.id===repairId);
 const repairVersion=repairStation?.serviceVersion||'';
 const repairTarget=targets.find(t=>t.id===repairId);
 const offline=!!repairStation&&(!repairStation.online||!repairStation.serviceOnline);
 const canRepair=!!repairStation&&(!offline||allowOffline)&&!!repairVersion&&((!repairStation.online&&allowOffline)?(!repairStation.snapshot?.agentVersion||repairStation.snapshot.agentVersion===repairVersion):repairStation.snapshot?.agentVersion===repairVersion)&&!!data.data?.versions.includes(repairVersion)&&!active(repairTarget?.state||'')&&!data.error&&!fleet.error;
 const assignReason=transitionBusy?'Выполняется переход Updater.':m.busy?'Выполняется запрос.':data.error||fleet.error?'Нет актуальных данных сервера.':!v?'Нет доступного релиза.':!ids.length?'Выберите хотя бы один ПК.':ids.length>100?'Максимум 100 ПК за назначение.':null;
 const repairReason=transitionBusy?'Выполняется переход Updater.':m.busy?'Выполняется запрос.':data.error||fleet.error?'Нет актуальных данных сервера.':!repairStation?'Выберите станцию.':offline&&!allowOffline?'Станция недоступна. При необходимости отдельно подтвердите восстановление офлайн.':!repairVersion?'Версия Service неизвестна.':active(repairTarget?.state||'')?'У станции уже есть активное назначение.':!data.data?.versions.includes(repairVersion)?'Подписанный выпуск установленной версии отсутствует на сервере.':!canRepair?'Версии Agent и Service не согласованы.':!acceptRollback?'Подтвердите риск возврата исходных файлов.':null;
 const stateLabel=(x:Target)=>x.repairId?({queued:'Ожидает совместимый Updater',waiting:'Ожидание свободного ПК',downloading:'Проверка и загрузка',applying:'Восстановление',completed:'Восстановление подтверждено',failed:'Восстановление не выполнено','rolled-back':'Возвращены прежние файлы'} as Record<string,string>)[x.state]||x.state:states[x.state]||x.state;
 async function repair(){
  if(m.busy||transitionBusy||!canRepair||!acceptRollback||!repairStation)return;
  if(!window.confirm('Восстановить '+repairStation.name+' (v'+repairVersion+')? При ошибке могут быть возвращены повреждённые исходные файлы.'))return;
  await m.run(async()=>{await writeAdmin('/releases/repair/'+encodeURIComponent(repairStation.id),props.session,{version:repairVersion,confirm:true,acceptOriginalRollback:true,allowOffline:offline&&allowOffline});setAcceptRollback(false);setAllowOffline(false);data.refresh();fleet.refresh();m.setNotice('Восстановление назначено; ожидается совместимый Updater. Результат ещё не подтверждён.');});
 }
 return <div className="settings-stack"><Metrics items={[{label:'Доступные релизы',value:String(data.data?.versions.length??0)},{label:'В очереди',value:String(targets.filter(x=>['queued','waiting'].includes(x.state)).length)},{label:'Выполняются',value:String(targets.filter(x=>['downloading','applying'].includes(x.state)).length)},{label:'Установлено',value:String(targets.filter(x=>x.state==='completed').length)}]}/>
 {data.data?.automaticStatus&&<p className="settings-card" role="status">{data.data.automaticStatus}</p>}
 <form className="panel settings-form" onSubmit={e=>{e.preventDefault();if(!canAssign||assignReason||!window.confirm('Назначить v'+v+' для '+ids.length+' ПК?'))return;void m.run(async()=>{await writeAdmin('/releases/assign',props.session,{version:v,agentIds:ids});setSelected([]);data.refresh();m.setNotice('Обновление назначено. Применение зависит от состояния рабочих станций.');});}}>
 <div className="section-heading"><div><h2>Назначить обновление</h2><p>Только версии, уже доступные в хранилище релизов сервера. При переходе с опубликованных версий 1.1.2 и 1.1.4 сначала замените Updater. Updater 1.1.5 принимает совместимые подписанные пакеты 1.x без замены при каждом выпуске. Версия Server должна поддерживать рабочие API выпуска.</p></div><button type="button" className="secondary" disabled={transitionBusy||m.busy} onClick={()=>{data.refresh();fleet.refresh();}}>Обновить</button></div><Feedback error={data.error||fleet.error||m.error} notice={m.notice}/><label>Версия<select value={v} disabled={transitionBusy||m.busy||!data.data?.versions.length} onChange={e=>setVersion(e.target.value)}><option value="">Нет релизов</option>{data.data?.versions.map(x=><option key={x} value={x}>v{x}</option>)}</select></label><div className="toolbar">
  <button type="button" className="secondary" disabled={!v||stale||m.busy||!outstanding.length||outstanding.length>100} onClick={()=>setSelected(outstanding.map(s=>s.id))}>Выбрать онлайн с более старой службой · {outstanding.length}</button>
  {outstanding.length>100&&<small>Выберите до 100 станций вручную.</small>}
 </div>
 {blocked.length>0&&<p role="alert">Версия Service неизвестна или выше выбранной: {blocked.map(s=>s.name).join(', ')}</p>}
 {version&&!v&&<p role="alert">Выбранный выпуск недоступен. Выберите версию заново.</p>}
 <StationPicker stations={stations} selected={ids} onChange={setSelected} disabled={transitionBusy||m.busy}/><BlockReason reason={assignReason}/><button disabled={!canAssign||!!assignReason}>Назначить обновление</button></form>
 <section className="panel updater-observations"><div className="section-heading"><div><h2>Фактические версии компонентов</h2><p>Updater наблюдается через Service независимо от Agent. Состояние журнала не означает, что задача планировщика сейчас запущена.</p></div></div><div className="table-scroll"><table><thead><tr><th>ПК</th><th>Agent</th><th>Service</th><th>Updater</th><th>Самообновление</th></tr></thead><tbody>{stations.map(s=>{
 const u=!fleet.error&&s.serviceOnline?s.updater:null;
 return <tr key={s.id}><td><a href={'#stations?pc='+encodeURIComponent(s.id)}>{s.name}</a></td><td>{!fleet.error&&s.online?s.snapshot?.agentVersion||'—':'—'}</td><td>{!fleet.error&&s.serviceOnline?s.serviceVersion||'—':'—'}</td><td>{u?.version||'—'}</td><td>{u?updaterStates[u.state]||'Не подтверждён':s.serviceOnline&&!fleet.error?'Нет данных от Service':'Нет свежих данных'}{u?.target?' · цель '+u.target:''}{u&&s.serviceLastSeen&&<small> · {date(s.serviceLastSeen)}</small>}</td></tr>;
 })}</tbody></table></div>{stations.length===0&&<p>Нет доступных станций.</p>}</section>
 <UpdaterTransitionPanel {...props} stations={fleet.error?[]:stations} activeIds={targets.filter(t=>active(t.state)).map(t=>t.id)} disabled={m.busy||!!data.error||!!fleet.error} onBusy={setTransitionBusy} onRefresh={()=>{data.refresh();fleet.refresh();}}/>
 <section className="panel settings-form"><h2>Восстановление установленной версии</h2><p>Для зарегистрированной станции с известной версией Service и подписанным выпуском. Updater проверит установленную версию, файлы и отсутствие пользовательских сеансов. Назначение действительно 30 минут до начала применения.</p>
 <label>Станция<select value={repairId} disabled={transitionBusy||m.busy} onChange={e=>{setRepairId(e.target.value);setAcceptRollback(false);setAllowOffline(false);}}><option value="">Выберите ПК</option>{stations.map(s=><option key={s.id} value={s.id}>{s.name} · {s.serviceVersion||'версия неизвестна'}{s.online&&s.serviceOnline?'':' · офлайн'}</option>)}</select></label>
 {repairStation&&<p>Agent: {repairStation.snapshot?.agentVersion||'—'} · Service: {repairVersion||'—'}{repairTarget&&active(repairTarget.state)?' · Есть активное назначение':''}</p>}
 {offline&&<label><input type="checkbox" checked={allowOffline} disabled={transitionBusy||m.busy} onChange={e=>{setAllowOffline(e.target.checked);setAcceptRollback(false);}}/> Разрешаю восстановление при недоступном Agent или Service. Версии могут быть историческими; исполнение только существующим Updater после локальных проверок.</label>}
 <label><input type="checkbox" checked={acceptRollback} disabled={transitionBusy||m.busy||!canRepair} onChange={e=>setAcceptRollback(e.target.checked)}/> Принимаю, что при откате могут вернуться повреждённые исходные файлы.</label>
 <BlockReason reason={repairReason}/><button type="button" className="secondary" disabled={!!repairReason} onClick={()=>void repair()}>Назначить восстановление</button>
 <p>Совместимость Updater заранее не подтверждена. Отсутствие результата не означает успешного восстановления; старые Updater не получают назначение.</p></section>
 <section className="panel"><h3>Состояние назначений</h3><input aria-label="Поиск назначений" placeholder="ПК, версия, статус" value={filter} onChange={e=>setFilter(e.target.value)}/><div className="account-list">{targets.filter(x=>[names.get(x.id)||x.id,x.version,stateLabel(x),x.repairId?'восстановление':'обновление'].some(v=>v.toLowerCase().includes(filter.toLowerCase()))).map(x=><article className="settings-card" key={x.id}><div className="section-heading"><strong>{names.get(x.id)||x.id} · v{x.version}</strong><span>{stateLabel(x)}</span></div>{x.repairId&&<p>Восстановление · <code>{x.repairId}</code>{x.repairExpires?' · начало до '+date(x.repairExpires):''}</p>}{hint(x)&&<small>{hint(x)}</small>}<p>{x.detail} · {date(x.updated)}</p>{x.repairId&&x.state==='rolled-back'&&<p role="alert">Исходные файлы возвращены, их целостность не подтверждена. Требуется проверка администратора.</p>}{x.state!=='applying'&&<button className="secondary" disabled={transitionBusy||m.busy} onClick={()=>{if(window.confirm('Снять назначение? Уже начатая установка не прерывается.'))void m.run(async()=>{await deleteAdmin('/releases/targets/'+encodeURIComponent(x.id),props.session);data.refresh();});}}>Снять назначение</button>}</article>)}</div></section></div>;
}
