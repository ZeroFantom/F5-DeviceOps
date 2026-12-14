import {DataTable} from './DataTable';
import {ActionLink} from './PanelCard';
import {useState} from 'react';
import {writeAdmin} from './api';
import {StationSelect,useResource} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
import {useMutation,Feedback,StationPicker} from './AdminUi';
interface Category {useGitHub?:boolean;id:string;name:string;domains:string[];enabled:boolean;agentIds:string[]}
interface Feed {id:string;domains:string[];updated:string|null;failed:boolean}
const builtin=(c:Category)=>c.id==='casino'||c.id==='adult';
interface Rules {feeds?:Feed[]|null;revision:number;categories:Category[]}
interface Status {id:string;name:string;state:string;revision:number;reportedRevision?:number|null;receivedAt?:string|null;checkedAt?:string|null;serviceOnline?:boolean;reason?:string|null;browser?:string|null;categoryCount?:number;domainLimit?:number;domainCount?:number;domains?:string[]}
interface Draft {category:Category;domains:string;revision:number;original:Category[]}
const labels:Record<string,string>={applied:'Реестр подтверждён',pending:'Ожидание подтверждения',conflict:'Конфликт',failed:'Ошибка'};
const reasons:Record<string,string>={'verified':'Правила Chrome и Edge совпадают с настройкой F5.','service-offline':'Служба ПК не на связи.','no-report':'Служба ещё не прислала отчёт.','report-stale':'Отчёт службы устарел.','revision-mismatch':'Служба ещё не подтвердила новую ревизию.','check-stale':'Давно не было фактической проверки реестра.','external-policy':'Обнаружена внешняя политика браузера. F5 не перезаписывает её.','ownership-invalid':'Повреждён локальный файл владения правилами.','invalid-policy':'Недопустимый набор правил.','unsupported':'Платформа не поддерживается.','access-denied':'Недостаточно прав для реестра или файла настроек.','registry-write':'Запись реестра не завершена.','ownership-write':'Не удалось сохранить файл владения правилами.','rollback-unverified':'Не удалось подтвердить откат. Требуется проверка ПК.','unexpected':'Не удалось проверить правила.'};
const when=(value?:string|null)=>value&&Number.isFinite(Date.parse(value))?new Date(value).toLocaleString('ru-RU'):'—';
const browserName=(value?:string|null)=>value==='chrome'?'Chrome':value==='edge'?'Edge':'';
function hostOf(value:string){
 try{const trimmed=value.trim();if(!trimmed)return '';const u=new URL(trimmed.includes('://')?trimmed:'https://'+trimmed);if(!['http:','https:'].includes(u.protocol)||u.username||u.password)return '';const host=u.hostname.toLowerCase().replace(/\.$/,'');return /^[a-z0-9-]+(?:\.[a-z0-9-]+)+$/.test(host)?host:'';}catch{return '';}
}
const covers=(domain:string,host:string)=>host===domain||host.endsWith('.'+domain);
function guid(){return Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join('');}
function DomainList({title,domains}:{title:string;domains:string[]}){
 const [open,setOpen]=useState(false),[filter,setFilter]=useState('');
 const matches=open?domains.filter(d=>d.includes(filter.trim().toLowerCase())):[];
 return <details onToggle={e=>setOpen(e.currentTarget.open)}>
  <summary>{title}</summary>
  {open&&<>
   <input type="search" aria-label="Найти в списке доменов" placeholder="Поиск по доменам" value={filter} onChange={e=>setFilter(e.target.value)}/>
   <div className="website-domain-list">{matches.map(d=><span key={d}>{d}</span>)}{!matches.length&&<span>Совпадений нет</span>}</div>
  </>}
 </details>;
}
export function WebsitePanel(props:PageProps&{diagnostics:boolean;stations:Station[];fleetError:string;refreshFleet:()=>void}){
 const {stations,fleetError,refreshFleet}=props;
 const rules=useResource<Rules>('/website-rules',props,60000),status=useResource<Status[]>('/website-rules/status',props,10000),m=useMutation(props);
 const [draft,setDraft]=useState<Draft|null>(null),[filter,setFilter]=useState('');
 const [statusFilter,setStatusFilter]=useState('all'),[stationId,setStationId]=useState(''),[checkHost,setCheckHost]=useState('');
 const statusRows=status.data||[],connected=(id:string)=>!fleetError&&stations.some(s=>s.id===id&&s.serviceOnline),fresh=!status.error&&!rules.error&&!!status.data&&!!rules.data;
 const actualState=(s:Status)=>!fresh||s.revision!==rules.data?.revision?'pending':s.state;
 const counts={all:statusRows.length,applied:statusRows.filter(s=>actualState(s)==='applied').length,pending:statusRows.filter(s=>actualState(s)==='pending').length,conflict:statusRows.filter(s=>actualState(s)==='conflict').length,failed:statusRows.filter(s=>actualState(s)==='failed').length};
 const checked=statusRows.find(s=>s.id===stationId&&connected(s.id)),host=hostOf(checkHost),matches=host&&checked?.domains?.filter(d=>covers(d,host));
 function edit(category?:Category){if(!rules.data)return;const c=category||{id:guid(),name:'',domains:[],enabled:false,agentIds:[]};setDraft({category:{...c},domains:c.domains.join('\n'),revision:rules.data.revision,original:rules.data.categories});}
 async function save(categories:Category[],revision:number){if(rules.error||!rules.data||rules.data.revision!==revision){m.setError('Правила изменились или данные устарели. Обновите список и откройте редактор заново.');return;}if(!window.confirm('Сохранить правила для выбранных компьютеров?'))return;
  await m.run(async()=>{await writeAdmin('/website-rules',props.session,{confirm:true,revision,categories});setDraft(null);rules.refresh();status.refresh();m.setNotice('Правила сохранены. Применение подтверждается службами ПК.');});
 }
 const rows=rules.data?.categories||[];
 const source=(c:Category)=>rules.data?.feeds?.find(f=>f.id===c.id);
 const imported=(c:Category)=>c.useGitHub===false?[]:source(c)?.domains??[];
 async function refreshFeeds(){
  await m.run(async()=>{
   await writeAdmin('/website-rules/refresh',props.session,{});
   rules.refresh();status.refresh();m.setNotice('Проверка завершена. Статус каждого списка показан в карточке категории.');
  });
 }
 return <div className="settings-stack">
 <Feedback error={rules.error||status.error||fleetError||m.error} notice={m.notice}/>
 {!props.diagnostics?<><section className="panel"><div className="section-heading"><div><h2>Правила сайтов</h2><p>Блокировка доменов вместе со всеми поддоменами в Chrome и Edge. Политика применяется выбранными ПК. Ревизия: {rules.data?.revision??'—'}</p></div><div className="toolbar"><button className="secondary" disabled={m.busy} onClick={()=>{rules.refresh();status.refresh();refreshFleet();}}>Обновить</button><button disabled={m.busy||!rules.data||rows.length>=50} onClick={()=>edit()}>Новая категория</button></div></div>
 <div className="section-heading"><div><strong>GitHub · The Block List Project</strong>
 <p>Ежедневно для назначенных категорий. Сначала действуют ваши домены, затем популярные сайты по рейтингу CrUX. Лимит на ПК — 1 000 правил, у прежней службы — 200.</p></div>
 <button className="secondary" disabled={m.busy||!!draft} onClick={()=>void refreshFeeds()}>Обновить из GitHub</button></div>
 <input aria-label="Поиск правил" placeholder="Название или домен" value={filter} onChange={e=>setFilter(e.target.value)}/>
 {!rows.length&&rules.data&&<p>Пока нет категорий. Создайте первую, чтобы назначить правила на ПК.</p>}
 <div className="settings-columns">{rows.filter(c=>[c.name,...c.domains,...imported(c)].some(v=>v.toLowerCase().includes(filter.toLowerCase()))).map(c=><article className="settings-card" key={c.id}><div className="section-heading"><h3>{c.name}</h3><span className={c.enabled?'online':'muted'}>{c.enabled?'Включена':'Выключена'}</span></div><p>Вручную · {c.domains.length} доменов · {c.agentIds.length} ПК</p>
 {builtin(c)&&(c.useGitHub===false?<p>GitHub отключён</p>:<>
 <p>GitHub · {source(c)?.updated?'отобрано '+imported(c).length+' · '+when(source(c)?.updated):'ожидается первая загрузка'}</p>
 {source(c)?.failed&&<p role="status">{source(c)?.updated?'Загрузка не удалась. Сохранена предыдущая версия.':'Источник недоступен. Действуют ваши правила.'}</p>}
 {!!imported(c).length&&<DomainList title="Посмотреть домены из GitHub" domains={imported(c)}/>}
 </>)}<p>{c.domains.slice(0,4).join(' · ')}</p><div className="toolbar"><button className="secondary" disabled={m.busy} onClick={()=>edit(c)}>Изменить</button><button className="secondary" disabled={m.busy} onClick={()=>void save(rows.map(x=>x.id===c.id?{...x,enabled:!x.enabled}:x),rules.data!.revision)}>{c.enabled?'Выключить':'Включить'}</button><button className="secondary" disabled={m.busy} onClick={()=>void save(rows.filter(x=>x.id!==c.id),rules.data!.revision)}>Удалить</button></div></article>)}</div></section>
 {draft&&<form className="panel settings-form" onSubmit={e=>{e.preventDefault();const c={...draft.category,name:draft.category.name.trim(),domains:[...new Set(draft.domains.split(/[\s,;]+/).filter(Boolean).map(x=>x.toLowerCase().replace(/^\*\./,'').replace(/^\./,'')))]};if(c.agentIds.some(id=>!draft.original.find(row=>row.id===c.id)?.agentIds.includes(id)&&!connected(id))){m.setError('Проверьте доступность выбранных ПК.');return;}if(!c.name||c.name.length>60||/[\x00-\x1f\x7f-\x9f]/.test(c.name)){m.setError('Название категории: от 1 до 60 символов без управляющих символов.');return;}if(draft.original.some(x=>x.id!==c.id&&x.name.toLowerCase()===c.name.toLowerCase())){m.setError('Категория с таким названием уже существует.');return;}if(c.domains.length>200){m.setError('В категории допускается не более 200 уникальных доменов.');return;}const bad=c.domains.findIndex(x=>x.length<4||x.length>253||/^\d+(?:\.\d+)+$/.test(x)||!/^([a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/.test(x));if(bad>=0){m.setError('Домен № '+(bad+1)+': требуется DNS-имя от 4 до 253 символов, без IP, протокола, порта и пути.');return;}if(fleetError||c.agentIds.some(id=>!stations.some(s=>s.id===id))){m.setError('Список ПК изменился или недоступен. Обновите выбор станций.');return;}const old=draft.original;void save(old.some(x=>x.id===c.id)?old.map(x=>x.id===c.id?c:x):[...old,c],draft.revision);}}>
 <h3>Редактор категории</h3><label>Название<input required maxLength={60} value={draft.category.name} disabled={m.busy} onChange={e=>setDraft({...draft,category:{...draft.category,name:e.target.value}})}/></label>
 {builtin(draft.category)&&<label className="check-label"><input type="checkbox" checked={draft.category.useGitHub!==false} disabled={m.busy} onChange={e=>setDraft({...draft,category:{...draft.category,useGitHub:e.target.checked}})}/>Добавлять актуальные домены из GitHub</label>}
 <label>Домены и все их поддомены (по одному на строку)<textarea rows={7} value={draft.domains} disabled={m.busy} onChange={e=>setDraft({...draft,domains:e.target.value})}/></label><label className="check-label"><input type="checkbox" checked={draft.category.enabled} disabled={m.busy} onChange={e=>setDraft({...draft,category:{...draft.category,enabled:e.target.checked}})}/>Включить категорию</label>
 <StationPicker stations={stations} selected={draft.category.agentIds} available={s=>s.serviceOnline} disabled={m.busy||!!fleetError} max={1000} onChange={ids=>setDraft({...draft,category:{...draft.category,agentIds:ids}})}/>
 <div className="toolbar"><button disabled={m.busy}>Сохранить</button><button type="button" className="secondary" disabled={m.busy} onClick={()=>setDraft(null)}>Отмена</button></div><Feedback error={m.error}/></form>}
 </>:
 <section className="panel website-diagnostics"><div className="section-heading"><div><h3>Применение политик</h3><p>Здесь видно, какие ПК подтвердили запись правил в реестр Windows.</p></div><button type="button" className="secondary" disabled={m.busy} onClick={()=>{status.refresh();rules.refresh();}}>Обновить статус</button></div>
 {!fresh&&<p role="status">Нет актуального подтверждения состояния политик.</p>}
 <div className="fleet-summary" role="group" aria-label="Состояния политик">{(['all','applied','pending','conflict','failed'] as const).map(key=><button type="button" className="fleet-summary-card" aria-pressed={statusFilter===key} key={key} onClick={()=>setStatusFilter(key)}><span>{key==='all'?'Все ПК':labels[key]}</span><strong>{fresh?counts[key]:'—'}</strong></button>)}</div>
 <div className="website-check"><div className="form-grid">
 <StationSelect label="Компьютер" stations={stations} value={stationId} onChange={setStationId} disabled={!!fleetError} empty="Все ПК" available={s=>s.serviceOnline&&statusRows.some(row=>row.id===s.id)}/>
 <label>Домен или URL<input disabled={!checked} placeholder={checked?"www.example.org":"Сначала выберите ПК"} maxLength={500} value={checkHost} onChange={e=>setCheckHost(e.target.value)}/></label></div>{checked&&checkHost&&<p role="status">{!host?'Введите корректный домен или HTTP(S) URL.':!fresh||checked.revision!==rules.data?.revision||!checked.domains?'Нет актуального списка правил.':matches&&matches.length?'Совпадение: '+matches.join(', ')+'. '+(actualState(checked)==='applied'?'Реестр подтверждён.':'Применение ещё не подтверждено.'):'Нет совпадения с назначенными правилами F5.'}</p>}</div>
 <DataTable columns={["ПК", "Состояние", "Домены", "Ревизия службы / сервера", "Проверено"]}>{statusRows.filter(x=>(statusFilter==='all'||actualState(x)===statusFilter)&&(!stationId||x.id===stationId)).map(x=><tr key={x.id}><td><ActionLink href={'#stations?pc='+encodeURIComponent(x.id)}>{x.name}</ActionLink><small>{x.serviceOnline===undefined?'':x.serviceOnline?'Service в сети':'Service офлайн'}</small></td><td><strong className={actualState(x)==='applied'?'online':'muted'}>{labels[actualState(x)]||actualState(x)}</strong><small>{!fresh||x.revision!==rules.data?.revision?'Обновите данные.':(x.reason&&reasons[x.reason])||'Подробная причина не передана.'}{fresh&&browserName(x.browser)?' · '+browserName(x.browser):''}</small></td><td>{x.domainCount??'—'}{x.domainLimit?' / '+x.domainLimit:''}{x.domains&&x.domains.length>0&&<DomainList title="Список" domains={x.domains}/>}</td><td>{x.reportedRevision??'—'} / {rules.data?.revision??x.revision}</td><td>{when(x.checkedAt)}<small>Отчёт: {when(x.receivedAt)}</small></td></tr>)}</DataTable>
 <p>Проверка сравнивает домен с назначенными правилами без запроса к сайту. Правило для example.org охватывает все его поддомены. Зеркала на других доменах добавляйте отдельно.</p></section>}</div>;
}
