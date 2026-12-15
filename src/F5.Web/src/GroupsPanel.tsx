import {useState} from 'react';
import {writeAdmin} from './api';
import {useResource} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
import {StationPicker,useMutation,Feedback,BlockReason} from './AdminUi';
export interface Group {id:string;name:string;club:string;agentIds:string[];tariffZone:string|null}
export interface Groups {revision:number;groups:Group[]}
interface Club {name:string|null;conflict:boolean}
interface Props extends PageProps {stations:Station[];canSelect:(id:string,rgb:boolean)=>boolean;selected:string[];onSelect:(ids:string[],command?:string)=>void;state:ReturnType<typeof useResource<Groups>>}
interface Draft {group:Group;revision:number;original:Group[]}
export function GroupsPanel(props:Props){
 const {state,stations}=props,club=useResource<Club>('/server-club',props),m=useMutation(props),[draft,setDraft]=useState<Draft|null>(null);
 const rows=state.data?.groups||[],name=club.data?.name;
 const allowed=!!name&&!club.data?.conflict&&!!state.data&&!state.error&&!club.error;
 function edit(g?:Group){if(!allowed||!state.data||!name)return;
  const occupied=new Set(rows.filter(x=>x.id!==g?.id).flatMap(x=>x.agentIds));
  const group=g||{id:Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join(''),name:'',club:name,agentIds:props.selected.filter(id=>!occupied.has(id)&&stations.some(s=>s.id===id&&s.club===name)),tariffZone:null};
  setDraft({group:{...group,agentIds:[...group.agentIds]},revision:state.data.revision,original:rows});
 }
 async function save(groups:Group[],revision:number,label:string){if(!allowed||!window.confirm(label))return;
  await m.run(async()=>{await writeAdmin('/station-groups',props.session,{confirm:true,revision,groups});setDraft(null);state.refresh();m.setNotice('Группы сохранены.');});
 }
 const available=draft?stations.filter(s=>s.club===draft.group.club&&!draft.original.some(g=>g.id!==draft.group.id&&g.agentIds.includes(s.id))):[];
 return <section className="panel"><div className="section-heading"><div><h2>Группы ПК</h2><p>Зоны клуба, тарифы и массовые команды.</p></div><div className="toolbar"><button disabled={m.busy||!allowed||rows.length>=200} onClick={()=>edit()}>Создать группу</button></div></div><Feedback error={state.error||club.error||m.error} notice={m.notice}/>
 <BlockReason reason={m.busy?'Выполняется запрос.':state.error||club.error?'Нет актуальных данных.':club.data?.conflict?'Конфликт клуба.':!name?'Сначала настройте клуб.':rows.length>=200?'Достигнут лимит 200 групп.':null}/><div className="settings-columns">{rows.map(g=>{const members=stations.filter(s=>g.agentIds.includes(s.id));
 const availableIds=g.agentIds.filter(id=>props.canSelect(id,false));
 const rgbIds=g.agentIds.filter(id=>props.canSelect(id,true));
 return <article className="settings-card" key={g.id}><div className="section-heading"><h3>{g.name}</h3><span>{members.filter(s=>s.online||s.serviceOnline).length} / {members.length} на связи</span></div><p>{g.club} · {g.tariffZone?.toUpperCase()||'Без тарифа'}</p><p>{members.map(s=>s.name).join(', ')||'Нет ПК'}</p><div className="toolbar"><button disabled={m.busy||!members.length} onClick={()=>props.onSelect(members.map(s=>s.id),'rollout')}>Назначить политики</button><button className="secondary" disabled={m.busy||!availableIds.length} onClick={()=>props.onSelect(availableIds)}>Выбрать доступные · {availableIds.length}</button><button className="secondary" disabled={m.busy||!rgbIds.length} onClick={()=>props.onSelect(rgbIds,'rgb-pc')}>Цвет ПК · {rgbIds.length}</button><button className="secondary" disabled={m.busy||!rgbIds.length} onClick={()=>props.onSelect(rgbIds,'rgb-mouse')}>Цвет мыши · {rgbIds.length}</button><button className="secondary" disabled={m.busy||!allowed||g.club!==name} onClick={()=>edit(g)}>Изменить</button><button className="secondary" disabled={m.busy||!allowed||g.club!==name} onClick={()=>void save(rows.filter(x=>x.id!==g.id),state.data!.revision,'Удалить группу '+g.name+'? Регистрация ПК сохранится.')}>Удалить</button></div></article>})}</div>
 {!rows.length&&!state.loading&&<p>Группы пока не созданы.</p>}
 {draft&&<form className="settings-card settings-form" onSubmit={e=>{e.preventDefault();const g={...draft.group,name:draft.group.name.trim()};if(!allowed){m.setError('Нет актуальных данных клуба и групп.');return;}if(!g.name){m.setError('Введите непустое название группы.');return;}if(!g.agentIds.length||g.agentIds.length>100){m.setError('Выберите от 1 до 100 ПК.');return;}if(g.agentIds.some(id=>!available.some(s=>s.id===id))){m.setError('Некоторые ПК уже заняты другой группой или принадлежат другому клубу. Обновите выбор.');return;}void save(draft.original.some(x=>x.id===g.id)?draft.original.map(x=>x.id===g.id?g:x):[...draft.original,g],draft.revision,'Сохранить группу '+g.name+'?');}}><h3>Редактор группы</h3><label>Название<input value={draft.group.name} required maxLength={60} disabled={m.busy} onChange={e=>setDraft({...draft,group:{...draft.group,name:e.target.value}})}/></label><label>Тариф<select value={draft.group.tariffZone||''} disabled={m.busy} onChange={e=>setDraft({...draft,group:{...draft.group,tariffZone:e.target.value||null}})}><option value="">Не назначен</option>{['standard','premium','vip','elite'].map(z=><option key={z} value={z}>{z.toUpperCase()}</option>)}</select></label><StationPicker stations={available} selected={draft.group.agentIds} disabled={m.busy} onChange={ids=>setDraft({...draft,group:{...draft.group,agentIds:ids}})}/><div className="toolbar"><button disabled={m.busy}>Сохранить</button><button type="button" className="secondary" disabled={m.busy} onClick={()=>setDraft(null)}>Отмена</button></div><Feedback error={m.error}/></form>}</section>;
}
