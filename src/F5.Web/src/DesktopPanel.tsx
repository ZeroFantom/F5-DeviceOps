import {DesktopEditor,type Grid} from './DesktopEditor';
import {DataTable} from './DataTable';
import {useState,useEffect,useRef} from 'react';
import {writeAdmin} from './api';
import {useResource,date} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
import {useMutation,Feedback,BlockReason} from './AdminUi';
type Profile={sourceId:string;sourceName:string;capturedAt:string;contentCount?:number;preview?:string;grid:Grid};
type Job={id:string;agentId:string;kind:string;state:string;summary?:string|null;expiresAt:string};
type Pc=Station&{remoteCommands?:boolean;adminPinConfigured?:boolean;adminPinReady?:boolean;stationToolsReady?:boolean;snapshot?:{agentVersion?:string}|null};
export function DesktopPanel({stations,selected,fresh,disabled,allowSourceSelection=false,...props}:PageProps&{allowSourceSelection?:boolean;stations:Pc[];selected:string[];fresh:boolean;disabled:boolean}){
 const [source,setSource]=useState(''),[content,setContent]=useState(true);
 const [captureSource,setCaptureSource]=useState<string|null>(null),[captureFiles,setCaptureFiles]=useState(true);
 const [editing,setEditing]=useState<Profile|null>(null);
 const [excluded,setExcluded]=useState<string[]>([]);
 const data=useResource<{profiles:Profile[];tasks:Job[]}>('/desktop/layouts',props,5000),m=useMutation(props);
 const profiles=data.data?.profiles||[],jobs=data.data?.tasks||[],profile=profiles.find(p=>p.sourceId===source),sourcePc=stations.find(s=>s.id===source);
 const preview=useResource<{profiles:Profile[]}>(profile?'/desktop/layouts?preview='+encodeURIComponent(source)+'&version='+encodeURIComponent(profile.capturedAt):null,props);
 const image=preview.data?.profiles.find(p=>p.sourceId===source&&p.capturedAt===profile?.capturedAt)?.preview;
 useEffect(()=>setExcluded([]),[source]);
 async function save(icons:Grid['icons']){
  if(!editing||editing.capturedAt!==profile?.capturedAt)return;
  await m.run(async()=>{
   await writeAdmin('/desktop/edit',props.session,{sourceId:source,capturedAt:editing.capturedAt,icons});
   setExcluded(old=>icons.filter(i=>old.includes(i.key)).map(i=>i.newKey??i.key));
   setEditing(null);data.refresh();m.setNotice('Сетка сохранена. Проверьте получателей перед отправкой.');
  });
 }
 const chosen=stations.filter(s=>selected.includes(s.id));
 const captureId=captureSource??(selected.length===1?selected[0]:'');
 const reference=stations.find(s=>s.id===captureId);
 const blocked=disabled||m.busy?'Выполняется запрос.':!fresh||data.error||!data.data?'Нет актуальных данных станций или эталонов.':null;
 const check=(s:Pc)=>!s.online?'Agent вне сети.':!s.stationToolsReady?'Обновите Agent для работы с рабочим столом.':
   !s.remoteCommands&&(!s.adminPinConfigured||!s.adminPinReady)?'Проверьте PIN и разрешения Agent.':
   jobs.some(j=>j.agentId===s.id&&['queued','delivered'].includes(j.state))?'На ПК уже есть задача рабочего стола.':null;
 const common=blocked||(!selected.length?'Выберите целевые ПК на вкладке «Станции».':selected.length>100?'Максимум 100 целевых ПК.':
  chosen.length!==selected.length?'Часть ПК больше недоступна.':chosen.map(s=>{const reason=check(s);return reason?s.name+' · '+reason:null;}).find(Boolean)||null);
 const latestCapture=reference?jobs.filter(j=>j.agentId===reference.id&&['capture','capture-content'].includes(j.kind))
  .sort((a,b)=>Date.parse(b.expiresAt)-Date.parse(a.expiresAt))[0]:undefined;
 const captureReason=blocked||(!reference?'Выберите эталонный ПК.':check(reference));
 const applyReason=common||(!profile||!sourcePc?'Выберите сохранённый эталон.':selected.includes(source)?'Исключите эталон из целевых ПК.':chosen.some(s=>s.club!==sourcePc.club)?'Перенос разрешён внутри одного клуба.':!content&&excluded.length>=profile.grid.icons.length?'Выберите хотя бы один значок.':content&&!profile.contentCount?'У эталона нет сохранённого содержимого. Сохраните его заново или выберите «Только сетка».':null);
 async function send(kind:string,body:object,confirmText:string){if(!window.confirm(confirmText))return;await m.run(async()=>{await writeAdmin('/desktop/'+kind,props.session,body);data.refresh();m.setNotice('Задание назначено. Выполнение подтверждается отдельно.');});}
 const eligible=stations.filter(s=>s.id!==source&&sourcePc&&s.club===sourcePc.club&&s.online&&(s.remoteCommands||s.adminPinConfigured&&s.adminPinReady)&&s.stationToolsReady&&
  !jobs.some(j=>j.agentId===s.id&&['queued','delivered'].includes(j.state)));
 const sendToClub=async()=>{
  if(!profile||!eligible.length||!fresh||data.error||editing||content&&!profile.contentCount||!content&&excluded.length>=profile.grid.icons.length)return;
  const skipped=stations.filter(s=>s.id!==source&&s.club===sourcePc?.club&&!eligible.includes(s));
  if(!window.confirm('Применить «'+profile.sourceName+'» на '+eligible.length+' ПК? Будут изменены позиции и имена ярлыков.\n'+eligible.map(s=>s.name).join(', ')+(skipped.length?'\nНедоступны · '+skipped.map(s=>s.name).join(', '):'')))return;
  await m.run(async()=>{
   let sent=0;
   for(let i=0;i<eligible.length;i+=100){
    const agentIds=eligible.slice(i,i+100).map(s=>s.id);
    await writeAdmin('/desktop/apply',props.session,{sourceId:source,agentIds,confirm:true,includeContent:content,excludeIcons:excluded,capturedAt:profile.capturedAt});
    sent+=agentIds.length;m.setNotice('Назначено заданий · '+sent+' из '+eligible.length);data.refresh();
   }
  });
 };
 const kinds:Record<string,string>={'apply-edited':'Сетка и имена','apply-content-edited':'Содержимое, сетка и имена',capture:'Снять сетку','capture-content':'Снять полный эталон',apply:'Применить сетку','apply-content':'Синхронизировать рабочий стол',repair:'Исправить и убрать ненайденные ярлыки','repair-only':'Исправить ярлыки без перемещения'};
 const states:Record<string,string>={queued:'В очереди',delivered:'Передано',completed:'Завершено',failed:'Не подтверждено',expired:'Истекло'};
 return <section className="panel settings-form"><div className="section-heading"><div><h2>Рабочий стол</h2><p>Сохраните эталон и проверьте его перед применением. Для групповой отправки отметьте получателей на вкладке «Станции».</p></div><button type="button" className="secondary" disabled={m.busy} onClick={data.refresh}>Обновить статус</button></div>
 <Feedback error={data.error||m.error} notice={m.notice}/>
 <div className="capture-panel">
 <div className="capture-title"><h3>Снять эталон</h3><span>{reference?.name||'Исходный ПК'}</span></div>
 {allowSourceSelection&&<label>Эталонный ПК<select disabled={m.busy||!!editing||!fresh} value={reference?.id||''} onChange={e=>setCaptureSource(e.target.value)}>
  <option value="">Выберите компьютер</option>{stations.map(s=><option key={s.id} value={s.id}>{s.name} · {s.club}{s.online?'':' · вне сети'}</option>)}
 </select></label>}
 <div role="group" aria-label="Состав эталона" className="capture-switch">
  <button type="button" aria-pressed={!captureFiles} disabled={m.busy||!!editing} onClick={()=>setCaptureFiles(false)}>Только сетка</button>
  <button type="button" aria-pressed={captureFiles} disabled={m.busy||!!editing} onClick={()=>setCaptureFiles(true)}>Содержимое и сетка</button>
 </div>
 <p>{captureFiles?'Снимок, позиции значков и разрешённые файлы с личного и общего рабочего стола. До 2 МиБ на файл и 4 МиБ суммарно. Существующие файлы сохранятся.':'Снимок и расположение значков в Проводнике. Файлы с рабочего стола не копируются.'}</p>
 {captureFiles&&<small>Выберите подготовленный ПК без личных файлов. Системные и исполняемые файлы, ярлыки с аргументами и неоднозначные цели пропускаются.</small>}
 {latestCapture?.state==='failed'&&<div className="capture-error" role="status"><strong>Последняя попытка · {reference?.name}</strong>
 <p>{latestCapture.summary||'Не удалось сохранить эталон.'}</p>
 {latestCapture.summary?.includes('IOException')&&<small>Обновите Agent на эталонном ПК для подробной диагностики. Проверьте открытые файлы и повторите снятие в режиме «Только сетка».</small>}</div>}
 <BlockReason reason={captureReason}/><button type="button" className="secondary" disabled={!!captureReason||!!editing} onClick={()=>void send('capture',{sourceId:captureId,includeContent:captureFiles,confirm:true},(reference?.name||'')+' · '+(captureFiles?'Передать снимок, сетку, файлы и папки личного и общего рабочего стола на Server? На эталоне не должно быть личных файлов.':'Сохранить схему и снимок области значков Explorer?'))}>Сохранить эталон</button>
 <small>Задание действует 20 минут. Agent ждёт 120 секунд бездействия и проверяет, что игра не запущена.</small>
 </div>
 <h3>Применить эталон</h3>
 <label>Эталон<select value={source} onChange={e=>{setSource(e.target.value);setContent(!!profiles.find(p=>p.sourceId===e.target.value)?.contentCount);}} disabled={m.busy||!!editing}><option value="">Выберите эталон</option>{profiles.map(p=><option key={p.sourceId} value={p.sourceId}>{p.sourceName} · {p.grid.icons.length} значков · {p.contentCount||0} объектов · {date(p.capturedAt)}</option>)}</select></label>
 {editing&&<>
 {editing.capturedAt!==profile?.capturedAt&&<p role="alert">Эталон изменился. Закройте редактор и откройте актуальную версию.</p>}
 <DesktopEditor grid={editing.grid} excluded={excluded} toggle={key=>setExcluded(old=>old.includes(key)?old.filter(x=>x!==key):[...old,key])} save={icons=>void save(icons)} cancel={()=>setEditing(null)} busy={m.busy}/>
 {image&&<details className="desktop-preview"><summary>Исходный снимок</summary><DesktopImage image={image}/></details>}
 </>}
 {profile&&!editing&&<>
 {!!profile.contentCount&&<label className="check-label"><input type="checkbox" checked={content} disabled={m.busy} onChange={e=>setContent(e.target.checked)}/> Копировать недостающие файлы и папки · {profile.contentCount} объектов</label>}
 <div className="toolbar">
 <button disabled={m.busy||!profile.grid.icons.length} onClick={()=>setEditing(profile)}>Редактировать сетку</button>
 <button className="secondary" disabled={disabled||m.busy||!eligible.length||!fresh||!!data.error||content&&!profile.contentCount||!content&&excluded.length>=profile.grid.icons.length} onClick={()=>void sendToClub()}>На все доступные ПК клуба · {eligible.length}</button>
 </div><div className="desktop-preview">
 <div><h3>{profile.sourceName} · {profile.grid.width} × {profile.grid.height}</h3>
 <small>Исходный снимок до редактирования</small>{image?<DesktopImage key={profile.capturedAt} image={image}/>:preview.loading?<p>Загружаем снимок…</p>:<p>Снимок недоступен. Показана схема значков.</p>}
 <svg className="icon-map" role="img" aria-label="Сетка рабочего стола" viewBox={'0 0 '+profile.grid.width+' '+profile.grid.height}>
 {profile.grid.icons.map(icon=><rect key={icon.key} x={icon.x} y={icon.y} width={profile.grid.width/80} height={profile.grid.width/80} rx={4} fill={excluded.includes(icon.key)?'#53576b':'#bca8ff'}><title>{icon.key}</title></rect>)}</svg></div>
 <div><h3>Переместить по сетке · {profile.grid.icons.length-excluded.length}</h3><p>Снимите отметку, чтобы сохранить позицию на целевом ПК. Копирование файлов настраивается отдельно.</p>
 <div className="toolbar"><button type="button" className="secondary" onClick={()=>setExcluded([])}>Все</button><button type="button" className="secondary" onClick={()=>setExcluded(profile.grid.icons.map(i=>i.key))}>Исключить все</button></div>
 <div className="device-list">{profile.grid.icons.map(({key})=><label className="check-label" key={key}><input type="checkbox" checked={!excluded.includes(key)} onChange={e=>setExcluded(e.target.checked?excluded.filter(x=>x!==key):[...excluded,key])}/>{key}</label>)}</div></div></div></>}
 {profile&&!editing&&<><BlockReason reason={applyReason}/><button type="button" disabled={!!applyReason||!!editing} onClick={()=>void send('apply',{sourceId:source,agentIds:selected,confirm:true,includeContent:content,excludeIcons:excluded,capturedAt:profile?.capturedAt},'Применить эталон на '+selected.length+' ПК? Будут применены позиции и переименования ярлыков. Существующие файлы не перезаписываются.')}>Применить к выбранным ПК</button></>}
 <div className="toolbar"><button type="button" className="secondary" disabled={!!common||!!editing} onClick={()=>void send('repair',{agentIds:selected,confirm:true,quarantineMissing:false},'Исправить ярлыки на выбранных ПК? Ненайденные и неоднозначные цели останутся на месте.')}>Исправить ярлыки</button>
 <button type="button" className="secondary" disabled={!!common||!!editing} onClick={()=>void send('repair',{agentIds:selected,confirm:true,quarantineMissing:true},'Исправить ярлыки и переместить только подтверждённо отсутствующие цели в локальную резервную папку? Неоднозначные цели остаются на месте.')}>Исправить и убрать ненайденные ярлыки</button></div>
 {!profile&&<BlockReason reason={common}/>}
 {jobs.length>0&&<DataTable columns={["ПК", "Операция", "Статус", "Результат"]}>{jobs.slice(-30).reverse().map(j=><tr key={j.id}><td>{stations.find(s=>s.id===j.agentId)?.name||j.agentId}</td><td>{kinds[j.kind]||j.kind}</td><td>{states[j.state]||j.state}</td><td>{j.summary||'—'}</td></tr>)}</DataTable>}</section>;
}

function DesktopImage({image}:{image:string}){
 const ref=useRef<HTMLCanvasElement>(null);
 const [failed,setFailed]=useState(false);
 useEffect(()=>{
  let active=true;
  async function draw(){
   try{
    const bytes=Uint8Array.from(atob(image),c=>c.charCodeAt(0));
    const picture=await createImageBitmap(new Blob([bytes],{type:'image/jpeg'}));
    try{
     if(!active||!ref.current)return;
     if(picture.width>1440||picture.height>1440)throw Error();
     ref.current.width=picture.width;ref.current.height=picture.height;
     ref.current.getContext('2d')?.drawImage(picture,0,0);
     setFailed(false);
    }finally{picture.close();}
   }catch{if(active)setFailed(true);}
  }
  void draw();
  return ()=>{active=false;};
 },[image]);
 return <>{failed&&<p>Снимок повреждён.</p>}<canvas ref={ref} hidden={failed} aria-label="Снимок рабочего стола эталона"/></>;
}
