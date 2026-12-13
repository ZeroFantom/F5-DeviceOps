import {useEffect,useState} from 'react';
import {ApiError,messageOf,readAdmin,writeAdmin,type Session} from './api';

type Policy={revision:number;enabled:boolean;hosts:string[];gameHosts:string[]};
type Station={id:string;name:string;club:string};
type View={
 policy:Policy;canChange:boolean;queued:number;nodes:{id:string;state:string}[];
 worlds:{id:string;report:{version:string;players:number;capacity:number}|null}[];
 recent:{source:string;host:string;waitMs:number;at:string}[];
};
const labels:Record<string,string>={offline:'Нет связи',ready:'Готов',occupied:'Станция занята','no-model':'Модель не загружена','no-memory':'Мало памяти',running:'Готовит ответ'};

export function StationPoolPanel({session,onExpire}:{session:Session;onExpire:()=>void}){
 const [view,setView]=useState<View|null>(null),[stations,setStations]=useState<Station[]>([]);
 const [draft,setDraft]=useState<Policy|null>(null),[saving,setSaving]=useState(false),[error,setError]=useState(''),[loadError,setLoadError]=useState('');
 useEffect(()=>{
  const controller=new AbortController();let reading=false;
  async function load(){
   if(reading)return;reading=true;
   try{
    const next=await readAdmin<View>('/station-pool',session,controller.signal);
    if(!controller.signal.aborted){setView(next);setLoadError('');}
    const list=await readAdmin<Station[]>('/station-pool/stations',session,controller.signal);
    if(!controller.signal.aborted)setStations(list);
   }catch(e){if(!controller.signal.aborted){if(e instanceof ApiError&&e.status===401)onExpire();else setLoadError(messageOf(e));}}
   finally{reading=false;}
  }
  void load();const timer=setInterval(load,5000);
  return()=>{controller.abort();clearInterval(timer);};
 },[session,onExpire]);
 const policy=draft??view?.policy;
 function role(id:string,value:string){
  if(!policy)return;
  setDraft({...policy,hosts:[...policy.hosts.filter(x=>x!==id),...(value==='ai'?[id]:[])],
   gameHosts:[...policy.gameHosts.filter(x=>x!==id),...(value==='minecraft'?[id]:[])]});
 }
 async function save(){
  if(!draft||saving)return;
  setSaving(true);setError('');
  try{
   await writeAdmin('/station-pool',session,draft);
   setView(await readAdmin<View>('/station-pool',session));setDraft(null);
  }catch(e){if(e instanceof ApiError&&e.status===401)onExpire();else setError(e instanceof ApiError&&e.status===409?'Настройки уже изменились. Сбросьте правки и повторите выбор.':messageOf(e));}
  finally{setSaving(false);}
 }
 const name=(id:string)=>stations.find(x=>x.id===id)?.name??id;
 return <section className="panel"><div className="section-heading"><div><h2>Пул станций клуба</h2><p>Выберите, какие ПК отвечают на вопросы гостей и на каких доступны выделенные миры Minecraft Java.</p></div></div>
 {loadError&&<p role="alert">{loadError}</p>}
 {policy&&view&&<><fieldset disabled={saving||!view.canChange}><label><input type="checkbox" checked={policy.enabled} onChange={e=>setDraft({...policy,enabled:e.target.checked})}/> Направлять вопросы гостевого AI на свободные ПК своего клуба</label>
 <div className="settings-stack">{stations.map(s=>{
  const assigned=policy.hosts.includes(s.id)?'ai':policy.gameHosts.includes(s.id)?'minecraft':'';
  const world=view.worlds.find(w=>w.id===s.id)?.report,node=view.nodes.find(n=>n.id===s.id);
  return <article className="feature-card" key={s.id}><div className="feature-text"><strong>{s.name}</strong><p>{s.club}{node?' · '+(labels[node.state]??node.state):''}{view.policy.gameHosts.includes(s.id)?' · '+(world?'Minecraft '+world.version+' · '+world.players+'/'+world.capacity+' игроков':'Мир недоступен'):''}</p></div>
  <select value={assigned} aria-label={'Роль станции '+s.name} onChange={e=>role(s.id,e.target.value)}><option value="">Без роли</option><option value="ai">Гостевой AI</option><option value="minecraft">Мир Minecraft</option></select></article>;
 })}</div>
 {stations.length===0&&<p>Зарегистрированные станции появятся здесь.</p>}
 {view.canChange&&draft&&<div className="toolbar"><button type="button" disabled={draft.enabled&&!draft.hosts.length} onClick={()=>void save()}>Сохранить</button><button type="button" className="secondary" onClick={()=>{setDraft(null);setError('');}}>Сбросить правки</button></div>}</fieldset>
 {policy.enabled&&!policy.hosts.length&&<p>Выберите хотя бы один ПК для гостевого AI.</p>}
 <p>В очереди AI: {view.queued}</p>
 {view.recent.length>0&&<details><summary>Последние назначения AI</summary><ul>{view.recent.slice(0,8).map(x=><li key={x.at+x.source}>{name(x.source)} → {name(x.host)} · ожидание {(x.waitMs/1000).toLocaleString('ru-RU',{maximumFractionDigits:1})} с</li>)}</ul></details>}
 {!view.canChange&&<p>Роли станций меняет владелец сервера.</p>}</>}
 {error&&<p role="alert" className="feedback error">{error}</p>}</section>;
}
