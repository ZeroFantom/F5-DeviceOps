import {useState,useEffect,useRef} from 'react';
import {writeAdmin} from './api';
import {useResource,date} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
import {useMutation,Feedback,BlockReason} from './AdminUi';
type Profile={sourceId:string;sourceName:string;capturedAt:string;contentCount?:number;preview?:string;grid:{width:number;height:number;icons:{key:string;x:number;y:number}[]}};
type Job={id:string;agentId:string;kind:string;state:string;summary?:string|null;expiresAt:string};
type Pc=Station&{adminPinConfigured?:boolean;adminPinReady?:boolean;stationToolsReady?:boolean;snapshot?:{agentVersion?:string}|null};
export function DesktopPanel({stations,selected,fresh,disabled,...props}:PageProps&{stations:Pc[];selected:string[];fresh:boolean;disabled:boolean}){
 const [source,setSource]=useState(''),[content,setContent]=useState(true);
 const [excluded,setExcluded]=useState<string[]>([]);
 const data=useResource<{profiles:Profile[];tasks:Job[]}>('/desktop/layouts',props,5000),m=useMutation(props);
 const profiles=data.data?.profiles||[],jobs=data.data?.tasks||[],profile=profiles.find(p=>p.sourceId===source),sourcePc=stations.find(s=>s.id===source);
 const preview=useResource<{profiles:Profile[]}>(profile?'/desktop/layouts?preview='+encodeURIComponent(source)+'&version='+encodeURIComponent(profile.capturedAt):null,props);
 const image=preview.data?.profiles.find(p=>p.sourceId===source&&p.capturedAt===profile?.capturedAt)?.preview;
 useEffect(()=>setExcluded([]),[source,profile?.capturedAt]);
 const chosen=stations.filter(s=>selected.includes(s.id));
 const common=disabled||m.busy?'Выполняется запрос.':!fresh||data.error||!data.data?'Нет актуальных данных станций или эталонов.':!selected.length?'Выберите ПК в списке выше.':selected.length>100?'Максимум 100 целевых ПК.':chosen.length!==selected.length?'Часть ПК больше недоступна.':chosen.some(s=>!s.online||!s.adminPinConfigured||!s.adminPinReady||!s.stationToolsReady)?'Требуются Agent в сети, настроенный PIN и поддержка инструментов станции.':chosen.some(s=>jobs.some(j=>j.agentId===s.id&&['queued','delivered'].includes(j.state)))?'На выбранном ПК уже есть задача рабочего стола.':null;
 const captureReason=common||(chosen.length!==1?'Выберите ровно один эталонный ПК.':null);
 const applyReason=common||(!profile||!sourcePc?'Выберите сохранённый эталон.':selected.includes(source)?'Исключите эталон из целевых ПК.':chosen.some(s=>s.club!==sourcePc.club)?'Перенос разрешён внутри одного клуба.':!content&&excluded.length>=profile.grid.icons.length?'Выберите хотя бы один значок.':content&&!profile.contentCount?'У эталона нет сохранённого содержимого. Сохраните его заново или отключите копирование.':null);
 async function send(kind:string,body:object,confirmText:string){if(!window.confirm(confirmText))return;await m.run(async()=>{await writeAdmin('/desktop/'+kind,props.session,body);data.refresh();m.setNotice('Задание назначено. Выполнение подтверждается отдельно.');});}
 const kinds:Record<string,string>={capture:'Снять сетку','capture-content':'Снять полный эталон',apply:'Применить сетку','apply-content':'Синхронизировать рабочий стол',repair:'Исправить и убрать ненайденные ярлыки','repair-only':'Исправить ярлыки без перемещения'};
 const states:Record<string,string>={queued:'В очереди',delivered:'Передано',completed:'Завершено',failed:'Не подтверждено',expired:'Истекло'};
 return <section className="panel settings-form"><div className="section-heading"><div><h2>Рабочий стол</h2><p>Эталон, недостающие файлы и папки, локальные пути приложений, расположение значков. Выберите ПК в общем списке.</p></div><button type="button" className="secondary" disabled={m.busy} onClick={data.refresh}>Обновить статус</button></div>
 <Feedback error={data.error||m.error} notice={m.notice}/>
 <p>Выбрано ПК: {selected.length}. Выполнение после 120 секунд бездействия, без обнаруженной игры; задания действуют 20 минут.</p>
 <label className="check-label"><input type="checkbox" checked={content} disabled={m.busy} onChange={e=>setContent(e.target.checked)}/> Содержимое и сетка (до 4 МиБ на эталон, 2 МиБ на файл; без перезаписи)</label>
 <p>Используйте только подготовленный клубный эталон без личных файлов. Системные/исполняемые файлы и ярлыки с аргументами не копируются. Неоднозначные цели пропускаются.</p>
 <BlockReason reason={captureReason}/><button type="button" className="secondary" disabled={!!captureReason} onClick={()=>void send('capture',{sourceId:selected[0],includeContent:content,confirm:true},content?'Передать снимок, сетку, файлы и папки личного и общего рабочего стола на Server? На эталоне не должно быть личных файлов.':'Сохранить схему и снимок области значков Explorer?')}>Сохранить эталон</button>
 <label>Эталон<select value={source} onChange={e=>setSource(e.target.value)} disabled={m.busy}><option value="">Выберите эталон</option>{profiles.map(p=><option key={p.sourceId} value={p.sourceId}>{p.sourceName} · {p.grid.icons.length} значков · {p.contentCount||0} объектов · {date(p.capturedAt)}</option>)}</select></label>
 {profile&&<div className="desktop-preview">
 <div><h3>{profile.sourceName} · {profile.grid.width} × {profile.grid.height}</h3>
 {image?<DesktopImage key={profile.capturedAt} image={image}/>:preview.loading?<p>Загружаем снимок…</p>:<p>Снимок недоступен. Показана схема значков.</p>}
 <svg className="icon-map" role="img" aria-label="Сетка рабочего стола" viewBox={'0 0 '+profile.grid.width+' '+profile.grid.height}>
 {profile.grid.icons.map(icon=><rect key={icon.key} x={icon.x} y={icon.y} width={profile.grid.width/80} height={profile.grid.width/80} rx={4} fill={excluded.includes(icon.key)?'#53576b':'#bca8ff'}><title>{icon.key}</title></rect>)}</svg></div>
 <div><h3>Переместить по сетке · {profile.grid.icons.length-excluded.length}</h3><p>Снимите отметку, чтобы сохранить позицию на целевом ПК. Копирование файлов настраивается отдельно.</p>
 <div className="toolbar"><button type="button" className="secondary" onClick={()=>setExcluded([])}>Все</button><button type="button" className="secondary" onClick={()=>setExcluded(profile.grid.icons.map(i=>i.key))}>Исключить все</button></div>
 <div className="device-list">{profile.grid.icons.map(({key})=><label className="check-label" key={key}><input type="checkbox" checked={!excluded.includes(key)} onChange={e=>setExcluded(e.target.checked?excluded.filter(x=>x!==key):[...excluded,key])}/>{key}</label>)}</div></div></div>}
 <BlockReason reason={applyReason}/><button type="button" disabled={!!applyReason} onClick={()=>void send('apply',{sourceId:source,agentIds:selected,confirm:true,includeContent:content,excludeIcons:excluded,capturedAt:profile?.capturedAt},'Применить эталон на '+selected.length+' ПК? Существующие файлы сохраняются; ярлыки исправляются при синхронизации.')}>Применить к выбранным ПК</button>
 <BlockReason reason={common}/><button type="button" className="secondary" disabled={!!common} onClick={()=>void send('repair',{agentIds:selected,confirm:true,quarantineMissing:false},'Исправить ярлыки на выбранных ПК? Ненайденные и неоднозначные цели останутся на месте.')}>Исправить ярлыки</button>
 <button type="button" className="secondary" disabled={!!common} onClick={()=>void send('repair',{agentIds:selected,confirm:true,quarantineMissing:true},'Исправить ярлыки и переместить только подтверждённо отсутствующие цели в локальную резервную папку? Неоднозначные цели остаются на месте.')}>Исправить и убрать ненайденные ярлыки</button>
 <div className="table-scroll"><table><thead><tr><th>ПК</th><th>Операция</th><th>Статус</th><th>Результат</th></tr></thead><tbody>{jobs.slice(-30).reverse().map(j=><tr key={j.id}><td>{stations.find(s=>s.id===j.agentId)?.name||j.agentId}</td><td>{kinds[j.kind]||j.kind}</td><td>{states[j.state]||j.state}</td><td>{j.summary||'—'}</td></tr>)}</tbody></table></div></section>;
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
