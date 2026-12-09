import {useState} from 'react';
import {writeAdmin} from './api';
import {useResource} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
import {useMutation,Feedback,StationPicker} from './AdminUi';
interface Category {id:string;name:string;domains:string[];enabled:boolean;agentIds:string[]}
interface Rules {revision:number;categories:Category[]}
interface Status {id:string;name:string;state:string;revision:number}
interface Draft {category:Category;domains:string;revision:number;original:Category[]}
const labels:Record<string,string>={applied:'Применено',pending:'Ожидание службы',conflict:'Конфликт',failed:'Ошибка'};
function guid(){return Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join('');}
export function WebsitePanel(props:PageProps){
 const rules=useResource<Rules>('/website-rules',props),status=useResource<Status[]>('/website-rules/status',props,10000),fleet=useResource<Station[]>('/agents',props),m=useMutation(props);
 const [draft,setDraft]=useState<Draft|null>(null),[filter,setFilter]=useState('');
 function edit(category?:Category){if(!rules.data)return;const c=category||{id:guid(),name:'',domains:[],enabled:false,agentIds:[]};setDraft({category:{...c},domains:c.domains.join('\n'),revision:rules.data.revision,original:rules.data.categories});}
 async function save(categories:Category[],revision:number){if(!window.confirm('Сохранить правила для выбранных компьютеров?'))return;
  await m.run(async()=>{await writeAdmin('/website-rules',props.session,{confirm:true,revision,categories});setDraft(null);rules.refresh();status.refresh();m.setNotice('Правила сохранены. Применение подтверждается службами ПК.');});
 }
 const rows=rules.data?.categories||[];
 return <div className="settings-stack"><section className="panel"><div className="section-heading"><div><h2>Правила сайтов</h2><p>Блокировка доменов вместе со всеми поддоменами в Chrome и Edge. Политика применяется выбранными ПК. Ревизия: {rules.data?.revision??'—'}</p></div><div className="toolbar"><button className="secondary" disabled={m.busy} onClick={()=>{rules.refresh();status.refresh();fleet.refresh();}}>Обновить</button><button disabled={m.busy||!rules.data||rows.length>=50} onClick={()=>edit()}>Новая категория</button></div></div>
 <Feedback error={rules.error||status.error||fleet.error||m.error} notice={m.notice}/><input aria-label="Поиск правил" placeholder="Название или домен" value={filter} onChange={e=>setFilter(e.target.value)}/>
 <div className="settings-columns">{rows.filter(c=>[c.name,...c.domains].some(v=>v.toLowerCase().includes(filter.toLowerCase()))).map(c=><article className="settings-card" key={c.id}><div className="section-heading"><h3>{c.name}</h3><span className={c.enabled?'online':'muted'}>{c.enabled?'Включена':'Выключена'}</span></div><p>{c.domains.length} доменов · {c.agentIds.length} ПК</p><p>{c.domains.slice(0,4).join(' · ')}</p><div className="toolbar"><button className="secondary" disabled={m.busy} onClick={()=>edit(c)}>Изменить</button><button className="secondary" disabled={m.busy} onClick={()=>void save(rows.map(x=>x.id===c.id?{...x,enabled:!x.enabled}:x),rules.data!.revision)}>{c.enabled?'Выключить':'Включить'}</button><button className="secondary" disabled={m.busy} onClick={()=>void save(rows.filter(x=>x.id!==c.id),rules.data!.revision)}>Удалить</button></div></article>)}</div></section>
 {draft&&<form className="panel settings-form" onSubmit={e=>{e.preventDefault();const c={...draft.category,name:draft.category.name.trim(),domains:[...new Set(draft.domains.split(/[\s,;]+/).filter(Boolean).map(x=>x.toLowerCase().replace(/^\*\./,'').replace(/^\./,'')))]};if(!c.name||c.domains.length>200||c.domains.some(x=>!/^([a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/.test(x))){m.setError('Проверьте название и домены без протокола или пути.');return;}const old=draft.original;void save(old.some(x=>x.id===c.id)?old.map(x=>x.id===c.id?c:x):[...old,c],draft.revision);}}>
 <h3>Редактор категории</h3><label>Название<input required maxLength={60} value={draft.category.name} disabled={m.busy} onChange={e=>setDraft({...draft,category:{...draft.category,name:e.target.value}})}/></label>
 <label>Домены и все их поддомены (по одному на строку)<textarea rows={7} value={draft.domains} disabled={m.busy} onChange={e=>setDraft({...draft,domains:e.target.value})}/></label><label className="check-label"><input type="checkbox" checked={draft.category.enabled} disabled={m.busy} onChange={e=>setDraft({...draft,category:{...draft.category,enabled:e.target.checked}})}/>Включить категорию</label>
 <StationPicker stations={fleet.data||[]} selected={draft.category.agentIds} disabled={m.busy} max={1000} onChange={ids=>setDraft({...draft,category:{...draft.category,agentIds:ids}})}/>
 <div className="toolbar"><button disabled={m.busy}>Сохранить</button><button type="button" className="secondary" disabled={m.busy} onClick={()=>setDraft(null)}>Отмена</button></div><Feedback error={m.error}/></form>}
 <section className="panel"><h3>Применение политик</h3><div className="table-scroll"><table><thead><tr><th>ПК</th><th>Состояние</th><th>Ревизия</th></tr></thead><tbody>{status.data?.map(x=><tr key={x.id}><td>{x.name}</td><td>{labels[x.state]||x.state}</td><td>{x.revision}</td></tr>)}</tbody></table></div><p>Запись example.org включает www.example.org и любые вложенные поддомены. Отдельные зеркала на других доменах добавляются отдельно. Правила других браузеров и DNS не изменяются.</p></section></div>;
}
