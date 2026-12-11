import {useState} from 'react';
import {writeAdmin,deleteAdmin} from './api';
import {useMutation,Feedback} from './AdminUi';
import {useResource,date} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
interface Observation {observedAt:string;serviceScanComplete:boolean;products:{product:string;running:boolean}[];uwfCurrent:boolean|null;uwfNext:boolean|null}
interface Compatibility {id:string;name:string;serviceOnline:boolean;protection:string;guestSession:string;observation:Observation|null;stationState?:string;firstMarkerAnomaly?:{kind:string;at:string}|null}
const names:Record<string,string>={langame:'LANGAME',gizmo:'Gizmo',ccboot:'CCBOOT'};
const protection:Record<string,string>={'uwf-enabled':'UWF включён','uwf-disabled-other-unknown':'UWF выключен; другие фильтры не проверены',unknown:'Неизвестно'};
const state=(v:boolean|null|undefined)=>v===true?'Включён':v===false?'Выключен':'Неизвестно';
export function ClubCompatibilityPanel(props:PageProps&{pcId:string}){
 const resource=useResource<Compatibility[]>('/station-compatibility',props,15000);
 const row=resource.error?null:resource.data?.find(x=>x.id===props.pcId),obs=row?.observation;
 const path='/station-compatibility/'+encodeURIComponent(props.pcId);
 const settings=useResource<{policy:{revision:number;mode:string};maintenance:{id:string;until:string}|null;sessionState:string;releaseEvidence?:{state:string;expected:string|null;agent:string|null;service:string|null;completedAt:string|null}|null}>(path+'/policy',props,15000);
 const m=useMutation(props);
 const session=useResource<{profile:{profileId:string;nick:string;sessionId:string;started:string;expires:string}|null;clubSession:string}>('/guest-accounts/stations/'+encodeURIComponent(props.pcId)+'/session',props,5000);
 const profile=session.error?null:session.data?.profile;
 async function endGuest(){
   const current=profile;
   if(!current||!window.confirm('Завершить F5-профиль '+current.nick+' на этом ПК? Это не завершает оплаченный сеанс LANGAME/Gizmo и не закрывает игру.'))return;
   await m.run(async()=>{try{await writeAdmin('/guest-accounts/end-session',props.session,{profileId:current.profileId,sessionId:current.sessionId,confirmed:true});m.setNotice('Гостевой F5-сеанс завершён.');}finally{session.refresh();}});
 }

 const [mode,setMode]=useState(''),[minutes,setMinutes]=useState(15);
 const saved=settings.error?null:settings.data,policy=saved?.policy,windowState=saved?.maintenance;
 const modes:Record<string,string>={unknown:'Неизвестно',ordinary:'Обычный диск',frozen:'Замороженный образ',diskless:'Бездисковый образ'};
 async function save(){if(!policy||!mode||!window.confirm('Подтвердите режим диска этой станции. Существующее окно обслуживания будет закрыто.'))return;await m.run(async()=>{await writeAdmin(path+'/policy',props.session,{revision:policy.revision,mode,confirm:true});setMode('');settings.refresh();m.setNotice('Режим сохранён.');});}
 async function begin(){if(!policy||!window.confirm('Подтвердите, что станция подготовлена к обслуживанию. Это не отключает защиту и не подтверждает технический режим автоматически.'))return;await m.run(async()=>{await writeAdmin(path+'/maintenance',props.session,{revision:policy.revision,minutes,confirm:true});settings.refresh();m.setNotice('Окно объявлено.');});}
 async function end(){if(!windowState)return;await m.run(async()=>{await deleteAdmin(path+'/maintenance/'+encodeURIComponent(windowState.id),props.session);settings.refresh();m.setNotice('Окно закрыто.');});}

 return <section className="settings-card"><div className="section-heading"><div><h3>Совместимость с клубным ПО</h3><p>Наблюдения F5 Service, без изменения конфигурации.</p></div><button className="secondary" onClick={resource.refresh} disabled={resource.loading}>Обновить</button></div>
 {resource.error?<p role="alert">Не удалось получить свежие данные: {resource.error}</p>:resource.loading&&!row?<p role="status">Получаем наблюдения…</p>:null}
 <dl><dt>Защита диска</dt><dd>{protection[row?.protection||'unknown']||'Неизвестно'}</dd><dt>Клубный сеанс</dt><dd>Не подтверждён</dd><dt>UWF сейчас</dt><dd>{state(obs?.uwfCurrent)}</dd><dt>UWF после перезагрузки</dt><dd>{state(obs?.uwfNext)}</dd><dt>Последнее наблюдение</dt><dd>{date(obs?.observedAt)}</dd></dl>
 <h4>Постоянное состояние StationState</h4><p role={row?.stationState==='changed-marker'||row?.stationState==='foreign-marker'?'alert':undefined}>{({'not-configured':'Защищённый каталог не подготовлен','unavailable':'Маркер недоступен или каталог не прошёл проверку защиты','foreign-marker':'Маркер принадлежит другой станции','baseline-created':'Сервер сохранил первый наблюдаемый маркер','same-marker':'Маркер совпадает с исходным','changed-marker':'Маркер изменился: возможен откат, удаление или замена состояния',unknown:'Нет свежих подтверждённых данных'} as Record<string,string>)[row?.stationState||'unknown']||'Неизвестно'}</p>{row?.firstMarkerAnomaly&&<p role="alert">Первый конфликт маркера: {row.firstMarkerAnomaly.kind==='foreign-marker'?'чужая станция':'изменение маркера'} · {date(row.firstMarkerAnomaly.at)}. История сохраняется даже после восстановления исходного маркера.</p>}<p>Совпадение маркера не доказывает сохранность всего образа. Сверьте результат после контролируемого холодного старта; токены и гостевые данные не хранятся в этом каталоге.</p>
 <h4>Признаки клубного ПО</h4>{obs?.products.length?<div className="account-list">{obs.products.map(p=><article key={p.product} className="diagnostic-row"><strong>{names[p.product]||p.product}</strong><p>{p.running?'Обнаружена работающая служба':'Найдена служба, работа не подтверждена'}</p></article>)}</div>:<p>{obs?.serviceScanComplete?'Службы с распознаваемыми именами не найдены.':'Нет полного свежего наблюдения служб.'}</p>}
 <p>Наличие службы не подтверждает технический режим, платную сессию или отсутствие другого фильтра заморозки.</p>
 <h4>Гостевой профиль F5</h4>
 {session.error?<p role="alert">{session.error}</p>:session.loading&&!session.data?<p role="status">Получаем гостевой сеанс…</p>:profile?<div className="settings-card"><strong>{profile.nick}</strong><p>Вход: {date(profile.started)} · аренда токена до {date(profile.expires)}</p><button className="secondary" disabled={m.busy||session.loading} onClick={()=>void endGuest()}>Завершить гостевой F5-сеанс</button></div>:<p>Нет активного F5-профиля. Это не означает, что ПК свободен.</p>}
 <p>Временный вход администратора по PIN не завершает этот профиль. Завершайте его при фактической смене гостя, если клубное ПО не сообщает границу сеанса.</p>
 <h4>Настройки станции</h4>
 {settings.error?<p role="alert">{settings.error}</p>:!policy?<p>Получаем политику…</p>:<>
 <p>Подтверждённый режим: {modes[policy.mode]||'Неизвестно'}</p>
 {saved?.releaseEvidence&&<div className="diagnostic-row"><h4>Версии после обновления</h4><p role={saved.releaseEvidence.state==='version-mismatch'?'alert':undefined}>{({'no-completed-target':'Нет текущего завершённого назначения обновления','incomplete':'Недостаточно свежих данных обеих частей','reported-match':'Обе части сообщают ожидаемую версию','version-mismatch':'Обнаружено расхождение версий после завершённого обновления'} as Record<string,string>)[saved.releaseEvidence.state]||'Неизвестно'}</p><p>Ожидалось: {saved.releaseEvidence.expected||'—'} · Agent: {saved.releaseEvidence.agent||'—'} · Service: {saved.releaseEvidence.service||'—'}</p>{saved.releaseEvidence.completedAt&&<p>Завершение назначения: {date(saved.releaseEvidence.completedAt)}</p>}{saved.releaseEvidence.state==='version-mismatch'&&<p>Возможен откат образа или неполное обновление. Проверьте станцию в техническом режиме; автоматической переустановки нет.</p>}<p>Совпадение версий не подтверждает сохранность после холодного старта и целостность файлов.</p></div>}
 <div className="toolbar"><label>Режим диска<select value={mode||policy.mode} disabled={m.busy||settings.loading} onChange={e=>setMode(e.target.value)}>{Object.entries(modes).map(([v,label])=><option key={v} value={v}>{label}</option>)}</select></label><button disabled={m.busy||settings.loading||!mode||mode===policy.mode} onClick={()=>void save()}>Подтвердить режим</button></div>
 <h4>Окно обслуживания</h4>{windowState?<div className="toolbar"><p>Объявлено до {date(windowState.until)}</p><button className="secondary" disabled={m.busy} onClick={()=>void end()}>Закрыть окно</button></div>:<div className="toolbar"><label>Длительность<select value={minutes} onChange={e=>setMinutes(Number(e.target.value))}>{[5,15,30,60].map(n=><option key={n} value={n}>{n} мин.</option>)}</select></label><button disabled={m.busy||settings.loading||policy.mode==='unknown'||!row?.serviceOnline} onClick={()=>void begin()}>Объявить окно</button></div>}
 <p>Окно — отметка администратора, а не разрешение на произвольное вмешательство. Закрывается при перезапуске или смене режима диска.</p></>}
 <Feedback error={m.error} notice={m.notice}/></section>;
}
