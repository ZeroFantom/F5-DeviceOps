import {useState} from 'react';
import {writeAdmin,deleteAdmin} from './api';
import {useResource,Metrics,date} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
import {useMutation,Feedback,StationPicker} from './AdminUi';
interface Target {id:string;version:string;state:string;detail:string;updated:string}
interface Releases {versions:string[];targets:Target[]}
const states:Record<string,string>={queued:'Назначено',waiting:'Ожидание свободного ПК',downloading:'Загрузка',applying:'Установка',completed:'Установлено',failed:'Ошибка','rolled-back':'Откат'};
export function ReleasesPanel(props:PageProps){
 const data=useResource<Releases>('/releases',props,10000),fleet=useResource<Station[]>('/agents',props,15000),m=useMutation(props);
 const [version,setVersion]=useState(''),[selected,setSelected]=useState<string[]>([]),[filter,setFilter]=useState('');
 const targets=data.data?.targets||[],stations=fleet.data||[],v=data.data?.versions.includes(version)?version:data.data?.versions[0]||'';
 const names=new Map(stations.map(s=>[s.id,s.name]));
 const ids=selected.filter(id=>names.has(id));
 return <div className="settings-stack"><Metrics items={[{label:'Доступные релизы',value:String(data.data?.versions.length??0)},{label:'В очереди',value:String(targets.filter(x=>['queued','waiting'].includes(x.state)).length)},{label:'Выполняются',value:String(targets.filter(x=>['downloading','applying'].includes(x.state)).length)},{label:'Установлено',value:String(targets.filter(x=>x.state==='completed').length)}]}/>
 <form className="panel settings-form" onSubmit={e=>{e.preventDefault();if(!v||!ids.length||ids.length>100||!window.confirm('Назначить v'+v+' для '+ids.length+' ПК?'))return;void m.run(async()=>{await writeAdmin('/releases/assign',props.session,{version:v,agentIds:ids});setSelected([]);data.refresh();m.setNotice('Обновление назначено. Применение зависит от состояния рабочих станций.');});}}>
 <div className="section-heading"><div><h2>Назначить обновление</h2><p>Только версии, уже доступные в хранилище релизов сервера.</p></div><button type="button" className="secondary" disabled={m.busy} onClick={()=>{data.refresh();fleet.refresh();}}>Обновить</button></div><Feedback error={data.error||fleet.error||m.error} notice={m.notice}/><label>Версия<select value={v} disabled={m.busy||!data.data?.versions.length} onChange={e=>setVersion(e.target.value)}><option value="">Нет релизов</option>{data.data?.versions.map(x=><option key={x} value={x}>v{x}</option>)}</select></label><StationPicker stations={stations} selected={ids} onChange={setSelected} disabled={m.busy}/><button disabled={m.busy||!v||!ids.length}>Назначить обновление</button></form>
 <section className="panel"><h3>Состояние назначений</h3><input aria-label="Поиск назначений" placeholder="ПК, версия, статус" value={filter} onChange={e=>setFilter(e.target.value)}/><div className="account-list">{targets.filter(x=>[names.get(x.id)||x.id,x.version,states[x.state]||x.state].some(v=>v.toLowerCase().includes(filter.toLowerCase()))).map(x=><article className="settings-card" key={x.id}><div className="section-heading"><strong>{names.get(x.id)||x.id} · v{x.version}</strong><span>{states[x.state]||x.state}</span></div><p>{x.detail} · {date(x.updated)}</p>{x.state!=='applying'&&<button className="secondary" disabled={m.busy} onClick={()=>{if(window.confirm('Снять назначение? Уже начатая установка не прерывается.'))void m.run(async()=>{await deleteAdmin('/releases/targets/'+encodeURIComponent(x.id),props.session);data.refresh();});}}>Снять назначение</button>}</article>)}</div></section></div>;
}
