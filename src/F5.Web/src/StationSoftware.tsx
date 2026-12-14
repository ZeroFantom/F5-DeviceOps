import {appHelp,appCommands} from './DesktopApps';
import {Play,Globe,Download} from 'lucide-react';
import {WorkerStatus,workerReason} from './StationReadiness';
import {DataTable} from './DataTable';
import {ActionLink} from './PanelCard';
import {useState} from 'react';
import {useResource,Metrics,date} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
import {useMutation,Feedback,Pagination} from './AdminUi';
import {writeAdmin} from './api';

interface Component {key:string;state:string;version?:string|null;activity?:string|null;evidence?:string|null;installDrive?:string|null}
interface Assessment {key:string;state:string;label:string;available?:string|null;source?:string|null;sourceUrl?:string|null;stale:boolean}
interface Game {name:string;launcher:string;drive?:string|null;productId?:string|null;buildVersion?:string|null}
interface GameDiagnostic {key:string;name:string;state:string;label:string;evidence:string[];next:string}
interface AntiCheat {key:string;state:string}
interface GameMaintenance {mode:string;windowUntil?:string|null;activity:string;ready:boolean;sessionState:string;reviewPending?:boolean}
interface RecoveryReview {outcome:string;note:string;actor:string;at:string}
interface RecoveryJob {id:string;kind:string;state:string;created:string;updated?:string|null;result?:string|null;gameMaintenanceWindowId?:string|null;gameDeliveredAt?:string|null;gameReview?:RecoveryReview|null}
const recoveryGames:Record<string,string>={'game-update-pubg':'PUBG: BATTLEGROUNDS · обновление','game-update-phasmophobia':'Phasmophobia · обновление','game-recovery-pubg':'PUBG: BATTLEGROUNDS','game-recovery-phasmophobia':'Phasmophobia','game-recovery-warzone':'Warzone','game-recovery-fortnite':'Fortnite','game-recovery-roblox':'Roblox'};
const commandStates:Record<string,string>={queued:'В очереди',delivered:'Выдано агенту; получение не подтверждено',completed:'Агент завершил команду',failed:'Ошибка команды',declined:'Команда отклонена',expired:'Срок команды истёк'};
const outcomeNames:Record<string,string>={'verified-working':'Проверено сотрудником: игра запускается','verified-failed':'Проверено сотрудником: проблема осталась','stopped-unverified':'Операция завершена/остановлена; итог не подтверждён'};
function needsReview(j:RecoveryJob){return !j.gameReview&&(!!j.gameDeliveredAt||!!j.gameMaintenanceWindowId&&['delivered','completed','failed','expired'].includes(j.state));}
function RecoveryEvidenceCard({job,busy,onReview}:{job:RecoveryJob;busy:boolean;onReview:(job:string,outcome:string,note:string)=>void}){
 const [note,setNote]=useState(''),[outcome,setOutcome]=useState(''),[confirmed,setConfirmed]=useState(false);
 const pending=needsReview(job),canReview=pending&&['completed','failed','declined','expired'].includes(job.state);
 return <article className="settings-card"><h4>{recoveryGames[job.kind]||job.kind}</h4>
 <p>{date(job.created)} · {commandStates[job.state]||job.state}</p>{job.result&&<p>{job.result}</p>}
 <p>{job.gameReview?outcomeNames[job.gameReview.outcome]||'Зафиксирован итог сотрудника':pending?'Фактический результат не подтверждён':'Нет подтверждённого запуска проверки'}</p>
 {job.state==='delivered'&&<p>Задание выдано однократно. При потере ответа дождитесь истечения срока и проверьте фактическое состояние лаунчера; повторной выдачи не будет.</p>}
 {job.gameReview&&<p>{job.gameReview.note} · {date(job.gameReview.at)} · {job.gameReview.actor}</p>}
 {canReview&&<div className="settings-stack"><label>Результат проверки<select value={outcome} onChange={e=>{setOutcome(e.target.value);setConfirmed(false);}}><option value="">Выберите итог</option>{Object.entries(outcomeNames).map(([key,label])=><option key={key} value={key}>{label}</option>)}</select></label>
 <label>Примечание сотрудника<textarea value={note} maxLength={500} onChange={e=>setNote(e.target.value)}/></label>
 <label><input type="checkbox" checked={confirmed} onChange={e=>setConfirmed(e.target.checked)}/> Проверил выбранную игру и убедился, что операция лаунчера больше не выполняется; для успешного исхода проверил запуск игры.</label>
 <button type="button" disabled={busy||!confirmed||!outcome||!note.trim()} onClick={()=>onReview(job.id,outcome,note.trim())}>Зафиксировать итог</button></div>}
 </article>;
}
interface RepairGuide {key:string;name:string;steps:string;sourceUrl:string}
interface SoftwareView {sample:{at:string;components:Component[];launchers?:Component[]|null;additionalLaunchers?:Component[]|null;antiCheats?:AntiCheat[]|null;games:Game[];notes:string[]}|null;assessments:Assessment[];gameDiagnostics:GameDiagnostic[];repairGuides?:RepairGuide[];repairPreconditions?:string;repairCompletion?:string}
const names:Record<string,string>={nvidia:'NVIDIA Driver', 'nvidia-app':'NVIDIA App',ghub:'Logitech G HUB',msi:'MSI Center',warp:'Cloudflare WARP',zapret:'Zapret',fixnet:'Fixnet',signalrgb:'SignalRGB','fury-ctrl':'Kingston FURY CTRL',openrgb:'OpenRGB',steam:'Steam',epic:'Epic Games Launcher',riot:'Riot Client',battlenet:'Battle.net',tlauncher:'TLauncher','ea-app':'EA app',ubisoft:'Ubisoft Connect',gog:'GOG GALAXY'};
const antiCheatNames:Record<string,string>={'vanguard-service':'Riot Vanguard · служба','vanguard-driver':'Riot Vanguard · драйвер','eac-legacy':'Easy Anti-Cheat','eac-eos':'Easy Anti-Cheat EOS','battleye-service':'BattlEye · служба','battleye-driver':'BattlEye · драйвер','ea-javelin-service':'EA Javelin · служба'};
const antiCheatStates:Record<string,string>={registered:'Запись регистрации обнаружена','not-detected':'Известная запись не обнаружена',unknown:'Не удалось проверить регистрацию'};
const states:Record<string,string>={installed:'Обнаружено', 'not-detected':'Не обнаружено',unknown:'Не определено'};
const sources:Record<string,string>={baseline:'Эталон клуба',catalog:'Каталог поставщика','device-catalog':'Каталог для оборудования'};
interface LauncherMaintenanceEntry {launcher:string;state:string;beforeVersion:string;afterVersion?:string|null;started:string;finished?:string|null;actor:string;finishedBy?:string|null;note?:string|null}
function ManualLauncherMaintenance({pc,launcher,...props}:PageProps&{pc:Station;launcher:string}){
 const path='/agents/'+encodeURIComponent(pc.id)+'/launcher-maintenance/'+encodeURIComponent(launcher),resource=useResource<{entry:LauncherMaintenanceEntry|null}>(path,props,15000),m=useMutation(props);
 const [note,setNote]=useState(''),entry=resource.data?.entry,active=entry?.state==='active';
 const labels:Record<string,string>={'active':'Ожидает обслуживания и новой проверки ПО','unchanged':'Версия не изменилась','version-increased':'Наблюдаемая версия увеличилась','version-decreased':'Наблюдаемая версия уменьшилась','changed-unclassified':'Версия изменилась; направление не подтверждено','unverified':'Завершено без подтверждения'};
 async function change(action:'start'|'finish'|'cancel'){
  if(m.busy||resource.error||resource.loading&&!resource.data)return;
  if(action==='start'&&!window.confirm('Записать исходную версию клиента без запуска установки?'))return;
  if(action==='finish'&&!window.confirm('Подтвердите, что обслуживание завершено, и после него выполнена новая проверка ПО. Изменение версии не подтверждает запуск клиента или сохранность игр.'))return;
  if(action==='cancel'&&!note.trim())return;
  await m.run(async()=>{await writeAdmin(path+'/'+action,props.session,{confirm:true,note:note.trim()||null});setNote('');resource.refresh();m.setNotice('Запись обслуживания сохранена.');});
 }
 return <div className="settings-card"><h4>{names[launcher]||launcher} · ручная сверка</h4>
 <p>Резервный ручной цикл: фиксирует исходную версию и итог после новой описи. Используйте при отсутствии подтверждённого автоматического метода или для разбора ошибки.</p>
 
 <Feedback error={resource.error||m.error} notice={m.notice}/>
 {entry&&<><p>{labels[entry.state]||'Неизвестный результат'} · {date(entry.started)} · {entry.actor}</p><p>Версия до: {entry.beforeVersion} · после: {entry.afterVersion||'не подтверждена'}</p>{entry.finished&&<p>{date(entry.finished)} · {entry.finishedBy}{entry.note?' · '+entry.note:''}</p>}</>}
 {active&&<><p>Выполните обслуживание вручную, затем нажмите «Проверить ПО» в карточке ПК. Дождитесь нового отчёта, после чего завершите операцию.</p><label>Примечание<textarea maxLength={500} value={note} onChange={e=>setNote(e.target.value)}/></label></>}
 <div className="toolbar"><button type="button" className="secondary" disabled={m.busy} onClick={resource.refresh}>Обновить запись</button><button type="button" disabled={m.busy||!!resource.error||!resource.data||active||!pc.serviceOnline} onClick={()=>void change('start')}>Зафиксировать исходную версию</button>
 <button type="button" disabled={m.busy||!active||!!resource.error} onClick={()=>void change('finish')}>Сверить итоговую версию</button><button type="button" className="secondary" disabled={m.busy||!active||!note.trim()||!!resource.error} onClick={()=>void change('cancel')}>Завершить без подтверждения</button></div>
 <p>Хранится последняя операция; её запись не резервирует ПК и не останавливает другие задачи. Не возвращайте ПК гостям до ручной проверки.</p>
 </div>;
}
export function StationSoftware({pc,...props}:PageProps&{pc:Station}){
 const path='/agents/'+encodeURIComponent(pc.id)+'/software',resource=useResource<SoftwareView>(path,props,15000),m=useMutation(props);
 const maintenance=useResource<GameMaintenance>('/agents/'+encodeURIComponent(pc.id)+'/game-maintenance',props,15000);
 const readiness=maintenance.error?null:maintenance.data;
 const recoveryJobs=useResource<RecoveryJob[]>('/agents/'+encodeURIComponent(pc.id)+'/game-recovery-jobs',props,15000);
 const [query,setQuery]=useState(''),[filter,setFilter]=useState('all'),[page,setPage]=useState(0),[manualLauncher,setManualLauncher]=useState('');
 const view=resource.error?null:resource.data,sample=view?.sample,stamp=Date.parse(sample?.at||'');
 const fresh=!!sample&&Number.isFinite(stamp)&&stamp<=Date.now()+60000&&Date.now()-stamp<=3600000;
 const components=sample?.components||[],launchers=[...(sample?.launchers||[]),...(sample?.additionalLaunchers||[])],games=sample?.games||[];
 const assessments=new Map((view?.assessments||[]).map(a=>[a.key,a]));
 const filtered=games.filter(g=>(filter==='all'||g.launcher===filter)&&[g.name,g.launcher,g.drive||'',g.productId||'',g.buildVersion||''].some(x=>x.toLocaleLowerCase('ru').includes(query.toLocaleLowerCase('ru'))));
 const size=12,current=Math.min(page,Math.max(0,Math.ceil(filtered.length/size)-1));
 function canUpdate(c:Component){return !workerReason(pc)&&pc.launcherWorkflowReady===true&&fresh&&Date.now()-stamp<=180000&&c.state==='installed'&&c.installDrive==='C:'&&!!c.version;}
 async function updateLauncher(c:Component){
  if(!canUpdate(c)||m.busy||!window.confirm('Обслужить клиент '+(names[c.key]||c.key)+' на '+pc.name+'? Порядок: CLI → FlaUI до трёх попыток → утверждённая переустановка. Вход в аккаунт лаунчера не выполняется.'))return;
  await m.run(async()=>{
   const result=await writeAdmin<{id:string;status:string;jobId:string|null}[]>('/jobs/batch',props.session,{agentIds:[pc.id],kind:'update-launcher-'+c.key,confirmInstallation:true});
   const row=result.find(x=>x.id===pc.id);
   if(row?.status!=='queued'){m.setError('Обслуживание не поставлено в очередь: '+(row?.status||'нет подтверждения')+'. Проверьте допуск пилота, окно и готовность Worker.');return;}
   m.setNotice('Задание поставлено в очередь: '+row.jobId+'. Смотрите этапы и фактический результат во вкладке заданий ПК.');resource.refresh();
  });
 }
 async function scan(){
  if(!pc.serviceOnline||m.busy||!window.confirm('Запросить инвентаризацию ПО на '+pc.name+'? Проверка не устанавливает обновления.'))return;
  await m.run(async()=>{const result=await writeAdmin<{id:string;status:string;jobId:string|null}[]>('/jobs/batch',props.session,{agentIds:[pc.id],kind:'update-software-scan',confirmInstallation:true});
   const row=result.find(x=>x.id===pc.id);
   if(row?.status!=='queued'){m.setError('Проверка не поставлена в очередь: '+(row?.status||'нет подтверждения'));return;}
   m.setNotice('Проверка поставлена в очередь. Результат появится после нового отчёта службы.');resource.refresh();
  });
 }
 async function recovery(game:string,name:string,action:'repair'|'update'='repair'){
  if(!readiness?.ready||m.busy||!window.confirm('Выполнить на '+pc.name+' для '+name+' действие «'+(action==='update'?'целевое обновление игры':'проверка и ремонт')+'»? Действие выполняет техник на станции.'))return;
  await m.run(async()=>{const job=await writeAdmin<{id:string;state:string}>('/agents/'+encodeURIComponent(pc.id)+'/game-recovery/'+encodeURIComponent(game),props.session,action==='update'?{confirm:true,action}:{confirm:true});
   if(job.state!=='queued'){m.setError('Задание не подтверждено сервером.');return;}
   m.setNotice('Задание поставлено в очередь: '+job.id+'. Проверьте журнал и фактический итог в лаунчере.');maintenance.refresh();recoveryJobs.refresh();
  });
 }
 async function review(jobId:string,outcome:string,note:string){
  await m.run(async()=>{
   await writeAdmin<RecoveryJob>('/agents/'+encodeURIComponent(pc.id)+'/game-recovery-jobs/'+encodeURIComponent(jobId)+'/review',props.session,{outcome,note,confirm:true});
   m.setNotice('Итог сотрудника сохранён. Повторное обслуживание требует отдельного решения.');recoveryJobs.refresh();maintenance.refresh();
  });
 }
 async function desktopApp(kind:string){
  const label=appCommands.find(([,key])=>key===kind)?.[0];
  if(!label||m.busy||!pc.desktopAppsReady||!pc.online||!pc.serviceOnline||!window.confirm(label+' · '+pc.name+'\n'+appHelp(kind)))return;
  await m.run(async()=>{
   const [r]=await writeAdmin<{id:string;status:string;jobId:string|null}[]>('/jobs/batch',props.session,{agentIds:[pc.id],kind,confirmInstallation:kind.startsWith('app-refresh-')});
   if(r?.id!==pc.id||r.status!=='queued'||!r.jobId){m.setError('Команда не принята. Проверьте готовность станции и историю заданий.');return;}
   m.setNotice(label+' · команда поставлена в очередь. Результат появится в заданиях ПК.');
  });
 }
 function launcherControls(c:Component){
  const enabled=pc.desktopAppsReady&&pc.online&&pc.serviceOnline&&!m.busy;
  const located=fresh&&c.state==='installed'&&['C:','D:'].includes(c.installDrive||'');
  const native=c.key==='riot'||c.key==='tlauncher';
  const client=names[c.key]||c.key;
  return <div className="toolbar app-actions">
    <button type="button" aria-label={'Открыть '+client} disabled={!enabled||!located} onClick={()=>void desktopApp('app-open-'+c.key)}><Play size={15}/>Открыть</button>
    <button type="button" className="secondary" aria-label={'Обновить у издателя · '+client} disabled={!enabled||!located||c.installDrive!=='C:'||!native&&!c.version} onClick={()=>void desktopApp('app-refresh-'+c.key)}><Download size={15}/>{native?'Обновить вручную':'Обновить'}</button>
    <button type="button" className="secondary" aria-label={'Сайт издателя · '+client} disabled={!enabled} onClick={()=>void desktopApp('app-site-'+c.key)}><Globe size={15}/>Сайт</button>
  </div>;
 }
 function rows(items:Component[],launcher=false){return items.map(c=>{const a=assessments.get(c.key);
  return <article className="settings-card software-component" key={c.key}><h4>{names[c.key]||c.key}</h4>
   <p>{fresh?(states[c.state]||'Не определено'):'Устаревшее наблюдение'} · {c.version||'Версия неизвестна'}</p>
   <p>{fresh&&!a?.stale?(a?.label||'Актуальность не подтверждена'):'Нужен свежий отчёт'}</p>
   {a?.available&&<p>Версия для сравнения: {a.available} · {sources[a.source||'']||'Источник не определён'}</p>}
   {launcher&&<p>{!fresh?'Расположение: устаревшие данные':c.installDrive==='C:'?'Диск C: · '+(c.state==='installed'&&c.version?'кандидат для обслуживания клиента':'версия клиента не подтверждена'):c.installDrive==='D:'?'Диск D: · исключён из обслуживания':c.installDrive==='ambiguous'?'Расположение неоднозначно · обслуживание заблокировано':'Расположение не подтверждено · обслуживание заблокировано'}</p>}{launcher&&launcherControls(c)}{launcher&&<button type="button" className="secondary" disabled={m.busy||!canUpdate(c)} onClick={()=>void updateLauncher(c)}>Обслужить клиент · {names[c.key]||c.key}</button>}{c.evidence&&<small>{c.evidence}</small>}{c.activity&&<p>{c.activity}</p>}
  </article>;
 });}
 return <div className="settings-stack"><div className="section-heading"><div><h3>Программы и игры</h3><p>Инвентаризация {pc.name} · только наблюдения, не гарантия запуска.</p></div><div className="toolbar"><button type="button" className="secondary" onClick={resource.refresh}>Обновить отчёт</button><button type="button" disabled={!pc.serviceOnline||m.busy} onClick={()=>void scan()}>Проверить ПО</button></div></div>
 <Feedback error={resource.error||m.error} notice={m.notice}/>
 <WorkerStatus pc={pc}/>
 {!view?<p role="status">{resource.loading?'Чтение отчёта…':'Отчёт недоступен.'}</p>:!sample?<p>Нет отчёта об установленном ПО. Запросите проверку.</p>:<>
 <p role="status">Последний отчёт: {date(sample.at)} · {fresh?'Свежий по времени получения':'Устаревший или некорректный'}. {pc.serviceOnline?'Служба на связи.':'Служба не в сети; сохранённые данные.'}</p>
 <Metrics items={[{label:'Компоненты в отчёте',value:String(components.length)},{label:'Лаунчеры в отчёте',value:String(launchers.length)},{label:'Записи об играх',value:String(games.length)},{label:'Требуют обновления',value:fresh?String(view.assessments.filter(a=>!a.stale&&a.state==='update').length):'—',detail:'По сопоставимому каталогу или эталону'}]}/>
 <h3>Системное и клубное ПО</h3><div className="settings-columns">{rows(components)}</div>
 <h3>Лаунчеры</h3><p>{pc.desktopAppsReady?'Открытие и обновление доступны на этом ПК. Если потребуется вход, используйте официальное окно на станции.':'Для запуска приложений нужны обновлённые Agent и Service и открытый сеанс Windows без гостя и активной игры.'}</p><p role="status">{pc.launcherWorkflowReady?'Launcher Manager доступен. Сервер проверит допуск пилотной станции.':'Новый Launcher Manager Worker не готов или не подтверждён.'}</p><p>Единый пилот обслуживания клиента на C: CLI, до трёх безопасных попыток FlaUI без входа в аккаунт, затем утверждённая переустановка. Для запуска нужны свежая опись, локальный профиль и допуск сервера. Не является обновлением игровых файлов.</p>{!sample.additionalLaunchers&&<p>Расширенный отчёт EA app, Ubisoft Connect и GOG GALAXY ещё не получен.</p>}{launchers.length?<div className="settings-columns">{rows(launchers,true)}</div>:<p>Этот отчёт не содержит сведений о лаунчерах.</p>}
 <details><summary>Ручная сверка обслуживания лаунчера</summary><label>Лаунчер<select value={manualLauncher} onChange={e=>setManualLauncher(e.target.value)}><option value="">Выберите лаунчер</option>{launchers.map(x=><option key={x.key} value={x.key}>{names[x.key]||x.key}</option>)}</select></label>{manualLauncher&&<ManualLauncherMaintenance key={pc.id+":"+manualLauncher} launcher={manualLauncher} pc={pc} {...props}/>}</details>
 <h3>Античиты</h3><p>Только регистрация известных компонентов защиты. Не подтверждает работу, совместимость или необходимость ремонта.</p>
 {sample.antiCheats?.length?<div className="settings-columns">{sample.antiCheats.map(c=><article className="settings-card" key={c.key}><h4>{antiCheatNames[c.key]||'Неизвестный компонент защиты'}</h4><p>{fresh?(antiCheatStates[c.state]||'Не удалось проверить регистрацию'):'Устаревшее наблюдение'}</p></article>)}</div>:<p>Отчёт об античитах ещё не получен. Обновите службу и запросите проверку ПО.</p>}
 <h3>Диагностика известных игр</h3><div className="settings-columns">{view.gameDiagnostics.map(g=><article className="settings-card" key={g.key}><h4>{g.name}</h4><p>{fresh?g.label:'Нужен свежий отчёт'}</p>{fresh&&g.evidence.map((e,i)=><small key={i}>{e}</small>)}<p>{g.next}</p></article>)}</div>
 <h3>Готовность к обслуживанию игр</h3>
 {!readiness?<p role="status">Готовность не подтверждена. {maintenance.error||'Получаем сведения об окне обслуживания.'}</p>:<div className="settings-card"><p>{readiness.mode==='ordinary'?'Обычная установка Windows':'Требуется подтверждённая обычная установка Windows'} · окно до {date(readiness.windowUntil)}</p><p>{readiness.activity==='game-observed'?'Обнаружена запущенная игра':readiness.activity==='no-known-game'?'Известные игровые процессы не обнаружены':'Нет свежих данных об играх'}</p><p role="status">{readiness.ready?'Предварительные условия выполнены. Свободную станцию подтверждает сотрудник.':'Восстановление заблокировано'}</p></div>}
 <div className="toolbar"><button type="button" className="secondary" onClick={maintenance.refresh}>Проверить готовность</button>{[{key:'pubg',name:'PUBG: BATTLEGROUNDS'},{key:'phasmophobia',name:'Phasmophobia'}].map(g=><button type="button" key={g.key} disabled={!readiness?.ready||m.busy||!fresh||!view.gameDiagnostics.some(d=>d.key===g.key&&d.state==='manifest'&&d.evidence.some(e=>e.split(' · ')[1]==='Steam'))} onClick={()=>void recovery(g.key,g.name)}>Запросить проверку: {g.name}</button>)}{[{key:'pubg',name:'PUBG: BATTLEGROUNDS',app:'578080'},{key:'phasmophobia',name:'Phasmophobia',app:'739630'}].map(g=><button type="button" key={'update-'+g.key} disabled={!readiness?.ready||m.busy||!fresh||Date.now()-stamp>180000||games.filter(x=>x.launcher==='Steam'&&x.productId===g.app&&!!x.buildVersion).length!==1} onClick={()=>void recovery(g.key,g.name,'update')}>Запросить обновление: {g.name}</button>)}</div><p>Обновление игры — отдельный запрос сотрудника. Доступно только на настроенном пилотном ПК; фонового поиска обновлений игр нет.</p>
 <p>Экспериментальная проверка Steam: только точная игра, локальное согласие и подходящее окно. Не запускается автоматически и не гарантирует завершение проверки.</p>
 <h3>История восстановления и подтверждение результата</h3>
 {readiness?.reviewPending&&<p role="status">Новые восстановления заблокированы до проверки результата предыдущего задания.</p>}
 {recoveryJobs.error?<p role="status">История восстановления недоступна: {recoveryJobs.error}</p>:recoveryJobs.loading&&!recoveryJobs.data?<p>Получаем историю…</p>:!recoveryJobs.data?.length?<p>Нет заданий восстановления.</p>:<div className="settings-columns">{recoveryJobs.data.map(j=><RecoveryEvidenceCard key={pc.id+':'+j.id} job={j} busy={m.busy} onReview={(id,outcome,note)=>void review(id,outcome,note)}/>)}</div>}
 <h3>Штатная проверка и восстановление</h3>
 {view.repairGuides?.length?<><p>{view.repairPreconditions}</p><p>Инструкции для сотрудника; открытие справки не отправляет команду на ПК.</p><div className="settings-columns">{view.repairGuides.map(g=><article className="settings-card" key={g.key}><h4>Проверка: {g.name}</h4><p>{g.steps}</p><ActionLink href={g.sourceUrl} target="_blank" rel="noopener noreferrer">Официальная инструкция</ActionLink></article>)}</div><p>{view.repairCompletion}</p></>:<p>Каталог процедур недоступен на этой версии сервера.</p>}
 <h3>Каталог обнаруженных игр</h3><div className="toolbar"><input aria-label="Поиск игры" placeholder="Название игры" value={query} onChange={e=>{setQuery(e.target.value);setPage(0);}}/><label>Источник<select value={filter} onChange={e=>{setFilter(e.target.value);setPage(0);}}><option value="all">Все источники</option>{[...new Set(games.map(g=>g.launcher))].sort().map(l=><option key={l}>{l}</option>)}</select></label></div>
 {!filtered.length?<p>Нет подходящих записей.</p>:<DataTable columns={["Игра", "Источник обнаружения", "Диск", "ID лаунчера", "Локальная сборка"]}>{filtered.slice(current*size,(current+1)*size).map((g,i)=><tr key={current*size+i}><td>{g.name}</td><td>{g.launcher}</td><td>{g.drive||'—'}</td><td>{g.productId||'—'}</td><td>{g.buildVersion||'Не определена'}</td></tr>)}</DataTable>}
 <Pagination total={filtered.length} page={current} size={size} onPage={setPage} label="Страницы каталога игр"/>
 {sample.notes.length>0&&<details><summary>Ограничения инвентаризации</summary>{sample.notes.map((n,i)=><p key={i}>{n}</p>)}</details>}
 </>}</div>;
}
