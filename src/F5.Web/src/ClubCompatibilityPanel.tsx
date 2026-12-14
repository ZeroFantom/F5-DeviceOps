import {useState} from 'react';
import {Clock3,History,Info,RefreshCw} from 'lucide-react';
import {SelectField} from './WorkspaceUi';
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

 const [draft,setDraft]=useState<{mode:string;revision:number}|null>(null),[minutes,setMinutes]=useState(15);
 const saved=settings.error?null:settings.data,policy=saved?.policy,windowState=saved?.maintenance;
 const mode=draft&&draft.revision===policy?.revision?draft.mode:'';
 const modes:Record<string,string>={unknown:'Неизвестно',ordinary:'Обычный диск',frozen:'Замороженный образ',diskless:'Бездисковый образ'};
 async function save(){if(!policy||!mode||!window.confirm('Подтвердите режим диска этой станции. Существующее окно обслуживания будет закрыто.'))return;await m.run(async()=>{await writeAdmin(path+'/policy',props.session,{revision:policy.revision,mode,confirm:true});setDraft(null);settings.refresh();m.setNotice('Режим сохранён.');});}
 async function begin(){if(!policy||blocked||!window.confirm('Подтвердите, что станция подготовлена к обслуживанию. Это не отключает защиту и не подтверждает технический режим автоматически.'))return;await m.run(async()=>{await writeAdmin(path+'/maintenance',props.session,{revision:policy.revision,minutes,confirm:true});settings.refresh();m.setNotice('Окно объявлено.');});}
 async function end(){if(!windowState)return;await m.run(async()=>{await deleteAdmin(path+'/maintenance/'+encodeURIComponent(windowState.id),props.session);settings.refresh();m.setNotice('Окно закрыто.');});}

 const blocked=!row?.serviceOnline?'Дождитесь подключения Service.':
  !policy||policy.mode==='unknown'?'Сначала подтвердите режим диска.':
  mode&&mode!==policy.mode?'Сохраните режим диска или верните исходный выбор.':'';
 const release=saved?.releaseEvidence;
 const marker=row?.stationState||'unknown';
 const anomaly=marker==='foreign-marker'||marker==='changed-marker';
 const markers:Record<string,string>={
  'not-configured':'Каталог StationState не подготовлен','unavailable':'Маркер недоступен или каталог не прошёл проверку',
  'foreign-marker':'Маркер принадлежит другому ПК','baseline-created':'Сохранён первый маркер',
  'same-marker':'Маркер совпадает с исходным','changed-marker':'Маркер изменился. Возможен откат или замена состояния',
  unknown:'Нет свежих данных'
 };
 const versions:Record<string,string>={
  'no-completed-target':'Нет завершённого назначения','incomplete':'Недостаточно свежих данных Agent и Service',
  'reported-match':'Версии совпадают','version-mismatch':'Версии расходятся'
 };
 const loading=resource.loading||settings.loading||session.loading;
 const active=windowState&&Date.parse(windowState.until)>Date.now();
 return <section className="settings-card compat-panel">
  <div className="section-heading">
   <div><h3>Совместимость и обслуживание</h3>
    <p>{row?.serviceOnline?'Service на связи':row?'Service недоступен':'Нет данных Service'}{obs&&' · '+date(obs.observedAt)}</p></div>
   <div className="compat-actions">
    <a className="incident-pc" href={'#incidents?pc='+encodeURIComponent(props.pcId)}><History size={16}/>Инциденты ПК</a>
    <button className="secondary" onClick={()=>{resource.refresh();session.refresh();settings.refresh();}} disabled={loading||m.busy}><RefreshCw size={15}/>Обновить</button>
   </div>
  </div>
  {resource.error?<p role="alert">{resource.error}</p>:resource.loading&&!row?<p role="status">Получаем наблюдения…</p>:null}
  <dl className="compat-summary">
   <div><dt>Клубное ПО</dt><dd>{obs?.products.length?obs.products.map(p=><span key={p.product}>{names[p.product]||p.product} · {p.running?'работает':'служба найдена'}</span>):obs?.serviceScanComplete?'Службы не найдены':'Нет полного отчёта'}</dd></div>
   <div><dt>Сеанс клуба</dt><dd>Не подтверждён</dd></div>
   <div><dt>Профиль F5</dt><dd>{session.error?'Нет данных':profile?profile.nick:session.data?'Нет активного входа':'Проверяем…'}</dd></div>
   <div><dt>Защита диска</dt><dd>{protection[row?.protection||'unknown']||'Неизвестно'}</dd></div>
  </dl>
  {obs?.uwfCurrent==null?<p className="compat-note"><Info size={16}/>F5 Service не опрашивает UWF. Состояние фильтра неизвестно. Наличие клубной службы не подтверждает, что ПК свободен.</p>
   :<p>По отчёту станции UWF сейчас · {state(obs.uwfCurrent)}. После перезагрузки · {state(obs.uwfNext)}. Наличие других фильтров неизвестно.</p>}
  {session.error&&<p role="alert">{session.error}</p>}
  {profile&&<div className="compat-profile">
   <div><strong>{profile.nick}</strong><p>Вход {date(profile.started)} · токен действует до {date(profile.expires)}</p>
    <p>Вход по PIN сохраняет профиль. Завершайте его при смене гостя.</p></div>
   <button className="secondary" disabled={m.busy||session.loading} onClick={()=>void endGuest()}>Завершить гостевой F5-сеанс</button>
  </div>}
  {anomaly&&<p role="alert">{markers[marker]}</p>}
  {row?.firstMarkerAnomaly&&<p role="alert">Первый конфликт · {row.firstMarkerAnomaly.kind==='foreign-marker'?'чужая станция':'изменение маркера'} · {date(row.firstMarkerAnomaly.at)}. История сохраняется после восстановления маркера.</p>}
  {release?.state==='version-mismatch'&&<p role="alert">Версии расходятся. Ожидается {release.expected}, Agent {release.agent||'—'}, Service {release.service||'—'}. Проверьте обновление и возможный откат образа.</p>}
  {settings.error?<p role="alert">{settings.error}</p>:!policy?<p role="status">Получаем политику…</p>:<>
   <div className="compat-settings">
    <div>
     <h4>Настройки станции</h4>
     <div className="compat-actions">
      <SelectField label="Режим диска" value={mode||policy.mode} disabled={m.busy||settings.loading}
       onChange={v=>setDraft({mode:v,revision:policy.revision})} options={Object.entries(modes).map(([value,label])=>({value,label}))}/>
      <button className="secondary" disabled={m.busy||settings.loading||!mode||mode===policy.mode} onClick={()=>void save()}>Подтвердить режим</button>
     </div>
     <p>{policy.mode==='unknown'?'Режим ещё не выбран.':'Подтверждено · '+modes[policy.mode]}</p>
     {draft&&draft.revision!==policy.revision&&<p role="status">Режим изменился на сервере. Проверьте новое значение.</p>}
    </div>
    <div>
     <h4><Clock3 size={15}/>Окно обслуживания</h4>
     {windowState?<div className="compat-actions">
      <strong>{active?'Открыто до '+date(windowState.until):'Проверяем срок окна…'}</strong>
      <button className="secondary" disabled={m.busy||settings.loading} onClick={()=>void end()}>Закрыть окно</button>
     </div>:<div className="compat-actions">
      <SelectField label="Длительность" value={String(minutes)} onChange={v=>setMinutes(Number(v))} disabled={m.busy}
       options={[5,15,30,60].map(n=>({value:String(n),label:n+' мин.'}))}/>
      <button disabled={m.busy||settings.loading||resource.loading||!!blocked} onClick={()=>void begin()}>Объявить окно</button>
     </div>}
     <p>{!windowState&&blocked?blocked:'Окно закроется при смене режима или перезапуске Server. Защита диска сохранится.'}</p>
    </div>
   </div>
  </>}
  <Feedback error={m.error} notice={m.notice}/>
  <details className="compat-details">
   <summary>Состояние образа и версии компонентов</summary>
   <h4>Маркер StationState</h4><p>{markers[marker]||markers.unknown}</p>
   <p>Совпадение маркера не доказывает сохранность всего образа. Сверьте результат после контролируемого холодного старта.</p>
   {release&&<><h4>{versions[release.state]||'Версии неизвестны'}</h4>
    <p>Ожидалось {release.expected||'—'} · Agent {release.agent||'—'} · Service {release.service||'—'}</p>
    {release.completedAt&&<p>Завершение назначения · {date(release.completedAt)}</p>}</>}
  </details>
 </section>;
}
