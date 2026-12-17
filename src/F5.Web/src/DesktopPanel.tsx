import {useEffect,useState} from 'react';
import {AppWindow,ArrowLeft,ArrowRight,ChevronsRight,History,ImageIcon,Layers,Send} from 'lucide-react';
import {DesktopEditor,Picture,raster,type Grid} from './DesktopEditor';
import {desktopTargets,type Inventory} from './DesktopTargets';
import {DataTable} from './DataTable';
import {writeAdmin} from './api';
import {useResource,date,type PageProps,type Station} from './TelemetryUi';
import {useMutation,Feedback,BlockReason,StationPicker} from './AdminUi';
import {FeatureSwitch} from './WorkspaceUi';
import {linuxMode} from './LinuxStation';
import './Desktop.css';

type Profile={sourceId:string;sourceName:string;capturedAt:string;canCopy?:boolean;grid:Grid};
type Job={id:string;agentId:string;kind:string;state:string;summary?:string|null;expiresAt:string};
type Pc=Station&{remoteCommands?:boolean;adminPinConfigured?:boolean;adminPinReady?:boolean;stationToolsReady?:boolean;snapshot?:{agentVersion?:string}|null};
const modes=[['links','Ярлыки',AppWindow],['picture','Обои',ImageIcon],['both','Вместе',Layers]] as const;
const kinds:Record<string,string>={'apply-edited':'Расстановка и имена','apply-content-edited':'Ярлыки и имена',capture:'Снять сетку','capture-content':'Снять эталон',apply:'Расстановка','apply-content':'Ярлыки и сетка',repair:'Ремонт с карантином','repair-only':'Ремонт','wallpaper-desktop':'Обои','wallpaper-lock':'Экран блокировки','wallpaper-both':'Оба экрана'};
const states:Record<string,string>={queued:'В очереди',delivered:'Передано',completed:'Завершено',failed:'Ошибка',expired:'Истекло',cancelled:'Отменено'};
const screenNames={desktop:'Рабочий стол',lock:'Экран блокировки',both:'Оба экрана'};

function Preview({grid,excluded}:{grid:Grid;excluded:string[]}){
 const cols=Math.max(1,Math.floor(grid.width/grid.stepX)),rows=Math.max(1,Math.floor(grid.height/grid.stepY));
 return <div className="desk-mini" aria-label="Расположение ярлыков" style={{aspectRatio:grid.width+'/'+grid.height}}>
  {grid.icons.map(icon=><span key={icon.key} data-skip={excluded.includes(icon.key)} title={icon.key}
    style={{left:Math.min(cols-1,Math.max(0,Math.round(icon.x/grid.stepX)))*100/cols+'%',
      top:Math.min(rows-1,Math.max(0,Math.round(icon.y/grid.stepY)))*100/rows+'%',width:100/cols+'%',height:100/rows+'%'}}>
    {!icon.useTargetIcon&&(icon.iconPng||icon.originalIconPng)?<Picture data={icon.iconPng||icon.originalIconPng!}/>:<AppWindow/>}
  </span>)}
 </div>;
}

export function DesktopPanel({stations,selected,fresh,disabled,allowSourceSelection=false,...props}:PageProps&{allowSourceSelection?:boolean;stations:Pc[];selected:string[];fresh:boolean;disabled:boolean}){
 const [step,setStep]=useState(0),[mode,setMode]=useState<typeof modes[number][0]>('links');
 const [fix,setFix]=useState(false),[gridOn,setGrid]=useState(true),[content,setContent]=useState(true);
 const [quarantine,setQuarantine]=useState(false);
 const [sourceId,setSource]=useState(''),[editing,setEditing]=useState<Profile|null>(null);
 const [targets,setTargets]=useState(selected),[area,setArea]=useState(''),[excluded,setExcluded]=useState<string[]>([]);
 const [file,setFile]=useState(''),[image,setImage]=useState(''),[uploading,setUploading]=useState(false);
 const [screen,setScreen]=useState<keyof typeof screenNames>('desktop');
 const data=useResource<{profiles:Profile[];tasks:Job[]}>('/desktop/layouts',props,5000),m=useMutation(props);
 const busy=disabled||uploading||m.busy;
 async function cancelQueued(job:Job){
  const name=stations.find(s=>s.id===job.agentId)?.name||job.agentId;
  if(job.state!=='queued'||busy||!window.confirm('Отменить задание «'+(kinds[job.kind]||job.kind)+'» на '+name+'?'))return;
  await m.run(async()=>{
   await writeAdmin('/desktop/tasks/'+job.id+'/cancel',props.session,{agentId:job.agentId,confirm:true});
   data.refresh();m.setNotice('Задание отменено на '+name+'.');
  });
 }
 const profiles=data.data?.profiles||[],jobs=data.data?.tasks||[];
 const layout=mode!=='picture'&&gridOn,repair=mode!=='picture'&&fix,picture=mode!=='links';
 const stationList=stations.filter(s=>!linuxMode(s)).sort((a,b)=>a.name.localeCompare(b.name,'ru',{numeric:true}));
 const current=(s:Pc)=>!!s.snapshot?.agentVersion&&s.snapshot.agentVersion===document.documentElement.dataset.release;
 const available=(s:Pc)=>!!(s.online&&current(s)&&s.stationToolsReady&&(s.remoteCommands||s.adminPinConfigured&&s.adminPinReady))&&
   !jobs.some(j=>j.agentId===s.id&&['queued','delivered'].includes(j.state));
 const saved=(s:Pc)=>profiles.some(p=>p.sourceId===s.id);
 const options=stationList.filter(s=>allowSourceSelection||selected.includes(s.id)||saved(s));
 const source=sourceId||(selected.length===1&&options.some(s=>s.id===selected[0]&&(saved(s)||available(s)))?selected[0]:options.find(saved)?.id||options.find(available)?.id||'');
 const pc=stationList.find(s=>s.id===source),brief=profiles.find(p=>p.sourceId===source);
 const detail=useResource<{profiles:Profile[]}>(layout&&brief?'/desktop/layouts?detail='+source+'&version='+encodeURIComponent(brief.capturedAt):null,props,0);
 const profile=detail.data?.profiles.find(p=>p.sourceId===source&&p.capturedAt===brief?.capturedAt);
 const inventory=useResource<Inventory>(editing?'/agents/'+encodeURIComponent(editing.sourceId)+'/software':null,props,30000);
 const clubs=[...new Set(stationList.map(s=>s.club))];
 const club=layout?pc?.club:area||stationList.find(s=>selected.includes(s.id))?.club||clubs[0];
 const pool=stationList.filter(s=>s.club===club&&(!layout||s.id!==source));
 const ready=pool.filter(available),chosen=ready.filter(s=>targets.includes(s.id));
 const blocked=busy?'Выполняется запрос.':!fresh||data.error||!data.data?'Проверьте связь с сервером.':null;
 const captureReason=blocked||(!pc?'Выберите ПК.':!pc.online?'Для нового снимка нужен ПК в сети.':
  !current(pc)?'Для получения только ярлыков нужен Agent '+document.documentElement.dataset.release+'.':!available(pc)?'Agent занят или недоступен.':null);
 const reason=blocked||(!layout&&!repair&&!picture?'Включите ремонт или перенос сетки.':
  layout&&(!pc||!profile)?(brief?'Загружаем эталон…':'Сначала снимите эталон.'):
  layout&&profile&&excluded.length>=profile.grid.icons.length?'Выберите хотя бы один ярлык.':
  picture&&!image?'Выберите изображение для обоев.':null);
 const actions=[repair&&(quarantine?'Ремонт с карантином':'Ремонт'),layout&&('Сетка '+pc?.name+(content&&profile?.canCopy?' и ярлыки':'')),
   picture&&('Обои · '+screenNames[screen])].filter(Boolean).join(' → ');
 useEffect(()=>{setExcluded([]);setEditing(null);},[source]);
 async function capture(metadata=false){
  if(captureReason||metadata&&!profile)return;
  const question=metadata?'Обновить значки и пути с '+pc?.name+'? Расстановка и ваши правки сохранятся.':(brief?'Заменить сохранённый эталон и правки':'Сохранить ярлыки')+' с '+pc?.name+'?';
  if(!window.confirm(question))return;
  await m.run(async()=>{
   await writeAdmin('/desktop/capture',props.session,{sourceId:source,confirm:true,includeContent:true,...(metadata?{refreshMetadata:true,capturedAt:profile!.capturedAt}:{})});
   setSource(source);if(!metadata)setExcluded([]);data.refresh();m.setNotice((metadata?'Запрошены значки и пути с ':'Запрошены ярлыки с ')+pc?.name+'. Статус доступен в заданиях.');
  });
 }
 async function save(icons:Grid['icons']){
  if(!editing||editing.capturedAt!==profile?.capturedAt)return;
  await m.run(async()=>{
   const edits=icons.map(({key,x,y,newKey,target,iconPng,useTargetIcon})=>({key,x,y,newKey,target:target||undefined,iconPng,useTargetIcon}));
   await writeAdmin('/desktop/edit',props.session,{sourceId:source,capturedAt:editing.capturedAt,icons:edits});
   setExcluded(old=>icons.filter(i=>old.includes(i.key)).map(i=>i.newKey??i.key));
   setEditing(null);data.refresh();m.setNotice('Сетка сохранена. Проверьте получателей перед отправкой.');
  });
 }
 async function send(rows:Pc[],applySource=false){
  if(reason||!rows.length||!window.confirm(actions+' · '+rows.length+' ПК\n'+rows.map(s=>s.name).join(', ')+'\nОтправить задания?'))return;
  await m.run(async()=>{
   for(let i=0;i<rows.length;i+=100){
    await writeAdmin('/desktop/rollout',props.session,{agentIds:rows.slice(i,i+100).map(s=>s.id),confirm:true,repair,quarantineMissing:repair&&quarantine,
     ...(layout?{sourceId:source,capturedAt:profile!.capturedAt,includeContent:content&&!!profile?.canCopy,excludeIcons:excluded,applySource}:{}),
     ...(picture?{background:{jpeg:image,target:screen}}:{})});
    m.setNotice('Назначено на '+Math.min(rows.length,i+100)+' из '+rows.length+' ПК.');data.refresh();
   }
   setStep(2);
  });
 }
 async function upload(f?:File){
  if(!f)return;
  setUploading(true);m.setError('');setImage('');setFile('');
  try{setImage(await raster(f,true));setFile(f.name);}
  catch{m.setError('Нужен PNG, WebP или JPEG до 20 МиБ.');}
  finally{setUploading(false);}
 }
 return <section className="panel desk-panel">
  <div className="section-heading"><h2>Рабочий стол</h2><small>После 2 мин бездействия вне игры · очередь на 20 мин</small></div>
  <div className="desk-progress">{['Настройка','Получатели','Результаты'].map((title,i)=><span key={title} aria-current={i===step?'step':undefined}><b>{i+1}</b>{title}</span>)}
   {!editing&&<button className="secondary" disabled={busy} onClick={()=>{setStep(step===2?0:2);m.setNotice('');}}>{step===2?<><ArrowLeft size={15}/>Новое задание</>:<><History size={15}/>Задания</>}</button>}
  </div>
  <Feedback error={data.error||m.error||(layout&&detail.error||'')} notice={m.notice}/>
  {step===0&&<>
   {!editing&&<>
    <div className="desk-modes">{modes.map(([key,label,Icon])=><button key={key} disabled={busy} aria-pressed={key===mode} onClick={()=>{setMode(key);m.setError('');m.setNotice('');}}><Icon size={18}/>{label}</button>)}</div>
    {mode!=='picture'&&<div className="toolbar">
     <div className="desk-switch"><FeatureSwitch label="Ремонт" checked={fix} onChange={setFix}/>Исправить пути</div>
     <div className="desk-switch"><FeatureSwitch label="Сетка" checked={gridOn} onChange={setGrid}/>Перенести сетку</div>
     {repair&&<div className="desk-switch"><FeatureSwitch label="Карантин" checked={quarantine} onChange={setQuarantine}/>В карантин, если цель не найдена</div>}
    </div>}
   </>}
   {layout&&<>
    <div className="desk-source" hidden={!!editing}>
     <label>Эталон<select value={source} onChange={e=>setSource(e.target.value)} disabled={busy||!!editing}>
      <option value="" disabled>Выберите станцию</option>
      {options.map(s=><option key={s.id} value={s.id} disabled={!saved(s)&&!available(s)}>{s.name} · {s.club}{saved(s)?' · сохранён':''}{!s.online?' · офлайн':!current(s)?' · нужен новый Agent':!available(s)?' · занят':''}</option>)}
     </select></label>
     {!editing&&<>
      <button disabled={!!captureReason} title={captureReason||''} className="secondary" onClick={()=>void capture()}>Снять эталон</button>
      {profile&&<button disabled={busy||!profile.grid.icons.length} onClick={()=>setEditing(profile)}>Редактировать сетку</button>}
     </>}
    </div>
    {!profile&&!editing&&<small>{captureReason||'Сохраняются только ярлыки, их иконки и положение.'}</small>}
    {editing?<>{editing.capturedAt!==profile?.capturedAt&&<p role="alert">Эталон изменился. Откройте свежую версию.</p>}
     <DesktopEditor pc={editing.sourceName} programs={desktopTargets(editing.grid,inventory.data?.sample)} grid={editing.grid} excluded={excluded} toggle={key=>setExcluded(old=>old.includes(key)?old.filter(x=>x!==key):[...old,key])} save={icons=>void save(icons)} cancel={()=>setEditing(null)} busy={busy||editing.capturedAt!==profile?.capturedAt}/>
    </>:profile&&<div className="desk-overview">
     <Preview grid={profile.grid} excluded={excluded}/>
     <div>
      <h3>{pc?.name} · {profile.grid.icons.length-excluded.length} из {profile.grid.icons.length} ярлыков</h3>
      <small>{profile.grid.width} × {profile.grid.height} · {date(profile.capturedAt)}</small>
      {profile.canCopy&&<div className="desk-switch"><FeatureSwitch label="Копирование" checked={content} onChange={setContent}/>Копировать недостающие ярлыки</div>}
      <div className="desk-metadata">
       <button className="secondary" disabled={!!captureReason} title={captureReason||'Получить значки и пути без изменения расстановки'} onClick={()=>void capture(true)}>Обновить значки и пути</button>
       <small>{captureReason||(!profile.canCopy?'Для этого эталона нужны данные с ПК.':'Расстановка сохранится')}</small>
      </div>
     </div>
    </div>}
   </>}
   {picture&&!editing&&<div className="desk-overview">
    {image?<Picture data={image} wallpaper/>:<div className="desk-placeholder"><ImageIcon size={36}/>JPEG, PNG или WebP · до 20 МиБ</div>}
    <div><label>Изображение<input type="file" accept="image/png,image/webp,image/jpeg" disabled={busy} onChange={e=>{void upload(e.target.files?.[0]);e.target.value='';}}/></label>
     {file&&<small>{file}</small>}
     <label>Куда установить<select value={screen} onChange={e=>setScreen(e.target.value as keyof typeof screenNames)}>{Object.entries(screenNames).map(([v,n])=><option key={v} value={v}>{n}</option>)}</select></label>
    </div>
   </div>}
   {!editing&&<div className="desk-next"><BlockReason reason={reason}/><button disabled={!!reason} onClick={()=>{m.setNotice('');setStep(1);}}>К получателям<ArrowRight size={16}/></button></div>}
  </>}
  {step===1&&<>
   <div className="toolbar"><button className="secondary" disabled={busy} onClick={()=>setStep(0)}><ArrowLeft size={15}/>Настройка</button><ChevronsRight size={15}/><b>{actions}</b></div>
   <div className="section-heading"><h3>Получатели · {chosen.length} из {ready.length}</h3>
    {!layout&&clubs.length>1&&<label>Клуб<select value={club} onChange={e=>{setArea(e.target.value);setTargets([]);}}>{clubs.map(c=><option key={c}>{c}</option>)}</select></label>}
   </div>
   {stationList.length<stations.length&&<small>Рабочий стол и обои доступны только на ПК с Windows.</small>}
   <StationPicker stations={pool} available={available} selected={chosen.map(s=>s.id)} onChange={setTargets} disabled={busy}/>
   <BlockReason reason={reason||(!ready.length&&(!layout||!pc||!available(pc))?'Нет доступных ПК с Agent '+document.documentElement.dataset.release+'.':'')}/>
   <div className="toolbar">
    <button disabled={!!reason||!chosen.length} onClick={()=>void send(chosen)}><Send size={16}/>Отправить выбранным · {chosen.length}</button>
    <button className="secondary" disabled={!!reason||!ready.length} onClick={()=>void send(ready)}>Все доступные ПК · {ready.length}</button>
    {layout&&pc&&<button className="secondary" disabled={!!reason||!available(pc)} onClick={()=>void send([pc],true)}>Только на эталон · {pc.name}</button>}
   </div>
  </>}
  {step===2&&(jobs.length?<DataTable listOnly columns={['ПК','Операция','Статус','Результат','Срок задания']}>
   {[...jobs].reverse().map(j=><tr key={j.id}><td>{stations.find(s=>s.id===j.agentId)?.name||'—'}</td><td>{kinds[j.kind]||j.kind}</td><td>{states[j.state]||j.state} {j.state==='queued'&&<button type="button" className="secondary" disabled={busy} onClick={()=>void cancelQueued(j)}>Отменить</button>}</td><td>{j.summary||'—'}</td><td>{date(j.expiresAt)}</td></tr>)}
  </DataTable>:<p>Заданий пока нет.</p>)}
 </section>;
}
