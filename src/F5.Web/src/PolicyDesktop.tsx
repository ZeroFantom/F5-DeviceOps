import {useEffect,useEffectEvent,useRef,useState,type Dispatch,type SetStateAction} from 'react';
import {ImagePlus,Monitor,X} from 'lucide-react';
import {Picture,raster,type Grid} from './DesktopEditor';
import {date} from './TelemetryUi';
import {FeatureSwitch,SelectField} from './WorkspaceUi';
import './PolicyDesktop.css';

export type DesktopDraft={
 sourceId:string;capturedAt:string;content:boolean;image:string;file:string;
 screen:'desktop'|'lock'|'both';uploading:boolean;
};
export const emptyDesktop:DesktopDraft={
 sourceId:'',capturedAt:'',content:false,image:'',file:'',screen:'desktop',uploading:false
};
export type DesktopProfile={sourceId:string;sourceName:string;capturedAt:string;canCopy?:boolean;contentCount?:number;grid:Grid};
export type DesktopTask={id:string;agentId:string;kind:string;state:string;summary?:string|null;expiresAt:string};
export type DesktopData={profiles:DesktopProfile[];tasks:DesktopTask[]};

const screens=[
 {value:'desktop',label:'Рабочий стол'},
 {value:'lock',label:'Экран блокировки'},
 {value:'both',label:'Оба экрана'}
];

// The list endpoint includes cell positions, without the icon images from the full editor.
function ShortcutMap({grid}:{grid:Grid}){
 const columns=Math.max(1,Math.floor(grid.width/grid.stepX));
 const rows=Math.max(1,Math.floor(grid.height/grid.stepY));
 const cell=(n:number,step:number,count:number)=>Math.max(0,Math.min(count-1,Math.round(n/step)));
 return <svg className="policy-shortcut-map" viewBox={'0 0 '+columns+' '+rows} role="img"
  aria-label={'Сетка ярлыков · '+grid.width+' × '+grid.height}>
  {grid.icons.map(icon=><rect key={icon.key} width=".66" height=".66" rx=".15"
    x={cell(icon.x,grid.stepX,columns)+.17} y={cell(icon.y,grid.stepY,rows)+.17}>
   <title>{icon.key}</title>
  </rect>)}
 </svg>;
}

export function PolicyDesktop({data,value,onChange,disabled}:{
 data:DesktopData|null;value:DesktopDraft;onChange:Dispatch<SetStateAction<DesktopDraft>>;disabled:boolean;
}){
 const [error,setError]=useState('');
 const input=useRef<HTMLInputElement>(null),pending=useRef<File|null>(null);
 const profiles=data?.profiles||[];
 const profile=profiles.find(p=>p.sourceId===value.sourceId);
 const selected=!!value.sourceId;
 const current=profile&&profile.capturedAt===value.capturedAt&&(!value.content||profile.canCopy);
 function choose(id:string){
  const next=profiles.find(p=>p.sourceId===id);
  if(id&&!next)return;
  onChange(prev=>({...prev,sourceId:id,capturedAt:next?.capturedAt||'',content:!!next?.canCopy}));
 }
 function clear(){
  pending.current=null;setError('');
  onChange(prev=>({...prev,image:'',file:'',screen:'desktop',uploading:false}));
 }
 useEffect(()=>{
  if(!value.uploading)pending.current=null;
 },[value.uploading]);
 const cancelPending=useEffectEvent(()=>{
  if(pending.current){
   pending.current=null;
   onChange(prev=>prev.uploading?{...prev,image:'',file:'',uploading:false}:prev);
  }
 });
 useEffect(()=>()=>cancelPending(),[]);
 async function upload(file?:File){
  if(!file||disabled)return;
  pending.current=file;setError('');
  onChange(prev=>({...prev,uploading:true,image:'',file:file.name}));
  try{
   const image=await raster(file,true);
   if(pending.current!==file)return;
   onChange(prev=>prev.uploading&&prev.file===file.name?{...prev,image,uploading:false}:prev);
  }catch{
   if(pending.current!==file)return;
   setError('Не удалось открыть изображение. Выберите PNG, JPEG или WebP до 20 МиБ и 48 Мп.');
   onChange(prev=>prev.uploading&&prev.file===file.name?{...prev,file:'',image:'',uploading:false}:prev);
  }
 }
 return <section className="policy-block policy-desktop">
  <h3><Monitor size={18} aria-hidden="true"/>Рабочий стол</h3>
  <div className="policy-desktop-fields">
   <div>
    <SelectField label="Эталон рабочего стола" value={value.sourceId} disabled={disabled||!selected&&!profiles.length}
     options={[{value:'',label:'Не менять'},
      ...(selected&&!profile?[{value:value.sourceId,label:data?'Эталон недоступен':'Проверяем эталон…',disabled:true}]:[]),
      ...profiles.map(p=>({value:p.sourceId,label:p.sourceName,detail:date(p.capturedAt)+' · ярлыков '+p.grid.icons.length,disabled:!p.grid.icons.length}))]}
     onChange={choose}/>
    {!selected?<small>{!data?'Получаем эталоны…':profiles.length?'Положение и копирование ярлыков':'Нет сохранённых эталонов'}</small>:
     !data?<small role="status">Проверяем выбранную версию…</small>:
     !current?<div className="policy-desktop-alert" role="alert">
      {profile?'Эталон изменился.':'Эталон больше недоступен.'}
      <button type="button" className="secondary" disabled={disabled} onClick={()=>choose(profile?.grid.icons.length?profile.sourceId:'')}>
       {profile?.grid.icons.length?'Выбрать новую версию':'Сбросить выбор'}
      </button>
     </div>:
     <div className="policy-desktop-preview">
      <ShortcutMap grid={profile.grid}/>
      <div>
       <small><time dateTime={profile.capturedAt}>{date(profile.capturedAt)}</time> · ярлыков {profile.grid.icons.length}</small>
       {profile.canCopy?<div className="policy-desktop-mode">
        <FeatureSwitch label="Копировать ярлыки" checked={value.content} disabled={disabled}
         onChange={content=>onChange(prev=>({...prev,content}))}/>
        {value.content?'Сетка и ярлыки':'Только сетка'}
       </div>:<span>Только сетка</span>}
      </div>
     </div>}
   </div>
   <div>
    <div className="policy-desktop-file">
     <span className="ui-field-label">Обои</span>
     <input ref={input} hidden type="file" aria-label="Файл обоев" accept="image/png,image/webp,image/jpeg"
      disabled={disabled} onChange={e=>{void upload(e.currentTarget.files?.[0]);e.currentTarget.value='';}}/>
     <div>
      <button type="button" className="secondary" aria-label={value.file?'Заменить обои':'Выбрать обои'}
       onClick={()=>input.current?.click()} disabled={disabled} title={value.file||undefined}>
       <ImagePlus size={16} aria-hidden="true"/><span>{value.file||'Выбрать обои'}</span>
      </button>
      {(value.file||value.uploading)&&<button type="button" className="secondary" aria-label="Убрать обои" title="Убрать обои"
       disabled={disabled} onClick={clear}><X size={16} aria-hidden="true"/></button>}
     </div>
    </div>
    {error?<small className="policy-desktop-alert" role="alert">{error}</small>:
     value.uploading?<small role="status">Подготавливаем изображение…</small>:
     value.image?<div className="policy-desktop-preview">
      <Picture data={value.image} wallpaper/>
      <SelectField label="Куда применить обои" value={value.screen} disabled={disabled} options={screens}
       onChange={screen=>onChange(prev=>({...prev,screen:screen as DesktopDraft['screen']}))}/>
     </div>:<small>PNG, JPEG или WebP · до 20 МиБ</small>}
   </div>
  </div>
 </section>;
}
