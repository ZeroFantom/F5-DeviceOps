import {Boxes,FolderOpen,FileJson,AppWindow} from 'lucide-react';
import {PanelCard} from './PanelCard';
import {useRef,useState} from 'react';
import {writeAdmin,deleteAdmin,messageOf} from './api';
import {useResource,Metrics,bytes} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
import {useMutation,Feedback} from './AdminUi';
interface Stats {packages:number;bytes:number;quota:number;ttlHours:number;scenarios:number;nasWrites:number;nasRestores:number;nasFailures:number}
interface Step {window:string;name:string;automationId:string}
interface Scenario {schema:number;kind:string;sha256:string;steps:Step[]}
interface Catalog {revision:number;source:string;maxSteps:number;dialogs:{name:string;tabs:string[];buttons:string[]}[]}
const kinds=['update-ghub','update-nvidia-app','update-nvidia-driver','update-steam'];
function parseScenario(raw:unknown):Scenario{
 const obj=(value:unknown):Record<string,unknown>=>{if(!value||typeof value!=='object'||Array.isArray(value))throw Error('Неверная структура сценария.');return value as Record<string,unknown>;};
 const get=(x:Record<string,unknown>,k:string)=>x[k]??x[k[0].toUpperCase()+k.slice(1)];
 const x=obj(raw),schema=get(x,'schema'),kind=get(x,'kind'),sha256=get(x,'sha256'),steps=get(x,'steps');
 if(schema!==1||typeof kind!=='string'||!kinds.includes(kind)||typeof sha256!=='string'||!/^[a-f0-9]{64}$/i.test(sha256)||!Array.isArray(steps)||!steps.length||steps.length>40)throw Error('Неверная структура сценария.');
 return {schema,kind,sha256,steps:steps.map(s=>{const r=obj(s),window=get(r,'window'),name=get(r,'name'),automationId=get(r,'automationId');if(typeof window!=='string'||typeof name!=='string'||typeof automationId!=='string')throw Error('Неверный селектор.');return {window,name,automationId};})};
}
export function AssetsPanel(props:PageProps){
 const fileInput=useRef<HTMLInputElement>(null);
 const stats=useResource<Stats>('/assets',props),scenarios=useResource<Scenario[]>('/scenarios',props),m=useMutation(props),[draft,setDraft]=useState<Scenario|null>(null),[fileName,setFileName]=useState(''),generation=useRef(0);
 function refresh(){stats.refresh();scenarios.refresh();}
 async function choose(file?:File){const id=++generation.current;setDraft(null);setFileName(file?.name||'');m.setError('');if(!file)return;try{if(file.size>65536)throw Error('Максимальный размер — 64 КиБ.');const parsed=parseScenario(JSON.parse(await file.text()));if(id===generation.current)setDraft(parsed);}catch(e){if(id===generation.current)m.setError(messageOf(e));}}
 return <div className="settings-stack"><Metrics items={[{label:'Пакеты',value:String(stats.data?.packages??'—')},{label:'Кеш',value:bytes(stats.data?.bytes),detail:'Лимит '+bytes(stats.data?.quota)},{label:'Срок хранения',value:stats.data?stats.data.ttlHours+' ч':'—'},{label:'Сценарии',value:String(stats.data?.scenarios??'—')}]}/><PanelCard title="Пакеты обслуживания" icon={Boxes}
  description={'Копии на NAS · '+(stats.data?.nasWrites??'—')+'    /    Восстановления · '+(stats.data?.nasRestores??'—')+'    /    Ошибки · '+(stats.data?.nasFailures??'—')}
  action={<button className="secondary" disabled={m.busy} onClick={refresh}>Обновить</button>}>
  <Feedback error={stats.error||scenarios.error||m.error} notice={m.notice}/>
  <div className="scenario-upload" onDragOver={e=>e.preventDefault()} onDrop={e=>{
    e.preventDefault();
    if(m.busy)return;
    if(e.dataTransfer.files.length!==1){void choose();m.setError('Выберите один JSON-файл.');return;}
    void choose(e.dataTransfer.files[0]);
  }}>
   <FileJson size={28} aria-hidden="true"/>
   <div><strong>{fileName||'Перетащите сценарий сюда'}</strong><small>JSON до 64 КиБ · перед публикацией проверьте список действий</small></div>
   <input type="file" ref={fileInput} hidden aria-label="JSON сценария" accept=".json,application/json" disabled={m.busy} onChange={e=>{void choose(e.target.files?.[0]);e.target.value='';}}/>
   <button type="button" className="secondary" disabled={m.busy} onClick={()=>fileInput.current?.click()}><FolderOpen size={16}/> Выбрать файл</button>
  </div>
 {draft&&<div className="settings-card"><h3>Проверка перед публикацией</h3><p>{draft.kind} · {draft.steps.length} шагов</p><code className="break-code">{draft.sha256}</code><ol>{draft.steps.map((x,i)=><li key={i}>{x.window} · {x.name} · {x.automationId}</li>)}</ol><button disabled={m.busy} onClick={()=>{if(window.confirm('Утвердить показанные действия для этого SHA-256?'))void m.run(async()=>{await writeAdmin('/scenarios',props.session,draft);setDraft(null);setFileName('');refresh();m.setNotice('Сценарий опубликован.');});}}>Опубликовать</button></div>}
 <h3>Опубликованные сценарии</h3>{scenarios.data?.length===0&&<p>Здесь появятся проверенные и опубликованные сценарии.</p>}{scenarios.data?.map(s=><article className="settings-card" key={s.kind+s.sha256}><div className="section-heading"><strong>{s.kind}</strong><button className="secondary" disabled={m.busy} onClick={()=>{if(window.confirm('Отозвать сценарий? Уже начатые задания и локальные копии не изменятся.'))void m.run(async()=>{await deleteAdmin('/scenarios/'+encodeURIComponent(s.kind)+'/'+encodeURIComponent(s.sha256),props.session);refresh();});}}>Отозвать</button></div><details><summary>{s.steps.length} шагов · {s.sha256.slice(0,12)}</summary>{s.steps.map((x,i)=><p key={i}>{x.window} · {x.name} · {x.automationId}</p>)}</details></article>)}</PanelCard>
 </div>;
}
export function GuestCatalog(props:PageProps){
 const catalog=useResource<Catalog>('/guest-scenarios',props);
 return <PanelCard icon={AppWindow} title="Каталог гостевых сценариев"
  description="Гость подтверждает действия на своём ПК."
  action={<button className="secondary" disabled={catalog.loading} onClick={catalog.refresh}>Обновить</button>}>
  <Feedback error={catalog.error}/>
  {catalog.loading?<p>Загрузка…</p>:catalog.data&&!catalog.data.dialogs.length&&<p>Нет доступных сценариев.</p>}
  <div className="permission-grid">{catalog.data?.dialogs.map((d,i)=><article className="settings-card" key={i}>
    <h3>{d.name}</h3>
    <div className="ai-tags">{d.tabs.map(label=><span key={label}>{label}</span>)}</div>
    {!!d.buttons.length&&<p>Кнопки · {d.buttons.join(', ')}</p>}
  </article>)}</div>
  {catalog.data&&<small>Ревизия {catalog.data.revision}</small>}
 </PanelCard>;
}
