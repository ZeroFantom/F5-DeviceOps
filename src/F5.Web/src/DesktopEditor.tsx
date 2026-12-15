import {useEffect,useRef,useState} from 'react';
import {AppWindow,Globe,ImagePlus,Maximize2,Minimize2,Minus,Plus,RotateCcw,Save,Scan,Undo2} from 'lucide-react';
import {FeatureSwitch} from './WorkspaceUi';
import {ProgramPicker,type Program} from './DesktopTargets';
import {useDesktopZoom} from './DesktopZoom';

type Icon={key:string;x:number;y:number;newKey?:string;originalTarget?:string;target?:string;originalIconPng?:string;iconPng?:string;useTargetIcon?:boolean};

export async function raster(file:File,wallpaper:boolean){
 if(!['image/png','image/webp','image/jpeg'].includes(file.type)||file.size>20*1024*1024)throw Error();
 const bitmap=await createImageBitmap(file);
 try{
  if(bitmap.width*bitmap.height>48e6)throw Error();
  const canvas=document.createElement('canvas');
  const scale=Math.min(1,(wallpaper?3840:96)/bitmap.width,(wallpaper?2160:96)/bitmap.height);
  canvas.width=Math.max(1,Math.round(bitmap.width*scale));canvas.height=Math.max(1,Math.round(bitmap.height*scale));
  const ctx=canvas.getContext('2d');if(!ctx)throw Error();
  ctx.drawImage(bitmap,0,0,canvas.width,canvas.height);
  for(const q of [.9,.76,.62,.48]){
   const data=canvas.toDataURL(wallpaper?'image/jpeg':'image/png',q).split(',')[1];
   if(data&&atob(data).length<=(wallpaper?3*1024*1024:65536))return data;
  }
  throw Error();
 }finally{bitmap.close();}
}

// Use canvas instead of adding data: or blob: origins to the admin panel CSP.
export function Picture({data,wallpaper=false}:{data:string;wallpaper?:boolean}){
 const ref=useRef<HTMLCanvasElement>(null);
 useEffect(()=>{
  let mounted=true;
  async function draw(){
   const bytes=Uint8Array.from(atob(data),c=>c.charCodeAt(0));
   const image=await createImageBitmap(new Blob([bytes],{type:wallpaper?'image/jpeg':'image/png'}));
   try{
    if(!mounted||!ref.current)return;
    const c=ref.current;c.width=image.width;c.height=image.height;c.getContext('2d')?.drawImage(image,0,0);
   }finally{image.close();}
  }
  void draw().catch(()=>{});
  return ()=>{mounted=false;};
 },[data,wallpaper]);
 return <canvas aria-hidden ref={ref}/>;
}
export type Grid={width:number;height:number;stepX:number;stepY:number;icons:Icon[];programs?:Program[]|null};
const extension=(key:string)=>key.match(/\.(lnk|url)$/i)?.[0]||'';
const title=(i:Icon)=>(i.newKey??i.key).replace(/\.(lnk|url)$/i,'');
const cell=(p:number,step:number,count:number)=>Math.max(0,Math.min(count-1,Math.round(p/step)));

export function DesktopEditor({grid,programs,pc,excluded,toggle,save,cancel,busy}:{
 programs:Program[];pc:string;
 grid:Grid;excluded:string[];toggle:(key:string)=>void;save:(icons:Icon[])=>void;cancel:()=>void;busy:boolean;
}){
 const [icons,setIcons]=useState(grid.icons),[selected,select]=useState(0);
 const [expanded,expand]=useState(false),editor=useRef<HTMLElement>(null);
 useEffect(()=>{
  function sync(){expand(document.fullscreenElement===editor.current);}
  document.addEventListener('fullscreenchange',sync);
  return ()=>document.removeEventListener('fullscreenchange',sync);
 },[]);
 const [history,setHistory]=useState<Icon[][]>([]);
 const drag=useRef<{index:number;start:Icon[];id:number;left:number;top:number}|null>(null);
 const {board,viewport,scale,zoom,fit,min,max,fitted,mousePan,reveal}=useDesktopZoom(grid,selected);
 const cols=Math.max(1,Math.floor(grid.width/grid.stepX)),rows=Math.max(1,Math.floor(grid.height/grid.stepY));
 const width=Math.floor(grid.width*scale),height=Math.floor(grid.height*scale);
 const cellW=width/cols,cellH=height/rows;
 const showNames=cellW>=28&&cellH>=35;
 const size=Math.max(6,Math.floor(Math.min(56,cellW*.7,cellH*(showNames ? .48 : .76))));
 const x=(icon:Icon)=>cell(icon.x,grid.stepX,cols),y=(icon:Icon)=>cell(icon.y,grid.stepY,rows);
 const current=icons[selected],ext=extension(current.key);
 const [uploading,setUploading]=useState(false),[uploadError,setUploadError]=useState('');
 const names=icons.map(i=>(i.newKey??i.key).toLowerCase());
 const invalid=icons.find(i=>i.newKey!=null&&(!title(i).trim()||/[<>:"/\\|?*]|[. ]$/.test(title(i))||/^(con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$)/i.test(title(i))));
 const error=invalid?'Проверьте имя ярлыка '+invalid.key:new Set(names).size!==names.length?'Два значка с одинаковым именем.':'';
 function remember(before:Icon[]){setHistory(h=>[...h.slice(-49),before]);}
 async function setImage(file?:File){
  if(!file)return;
  setUploading(true);setUploadError('');
  try{
   const png=await raster(file,false);
   remember(icons);setIcons(old=>old.map((icon,n)=>n===selected?{...icon,iconPng:png,useTargetIcon:undefined}:icon));
  }catch{setUploadError('Выберите PNG, JPEG или WebP до 20 МиБ.');}
  finally{setUploading(false);}
 }
 function move(start:Icon[],index:number,column:number,row:number){
  const origin=start[index],cx=cell(column,1,cols),cy=cell(row,1,rows);
  if(cx===x(origin)&&cy===y(origin)){setIcons(start);return;}
  const other=start.findIndex((i,n)=>n!==index&&x(i)===cx&&y(i)===cy);
  setIcons(start.map((i,n)=>n===index?{...i,x:cx*grid.stepX,y:cy*grid.stepY}:n===other?{...i,x:origin.x,y:origin.y}:i));
 }
 function changeTarget(target:string){
  setIcons(old=>old.map((i,n)=>n===selected?{...i,target:target===i.originalTarget?undefined:target}:i));
 }
 const path=current.target??current.originalTarget??'',steam=ext.toLowerCase()==='.url';
 const activePng=current.iconPng||current.originalIconPng;
 const ScrollIcon=expanded?Minimize2:Maximize2;
 return <section className="desktop-editor" ref={editor} aria-label="Редактор сетки">
  <div className="desk-tools">
   <h3>Сетка рабочего стола <small>{cols} × {rows}</small></h3>
   <div role="group" aria-label="Масштаб сетки" className="desk-scale">
    <button className="secondary" title="Уменьшить" aria-label="Уменьшить" disabled={scale<=min} onClick={()=>zoom(scale/1.25)}><Minus size={16}/></button>
    <input aria-label="Масштаб" type="range" min={min} max={max} step="any" value={scale} aria-valuetext={Math.round(scale*100)+'%'} onChange={e=>zoom(e.currentTarget.valueAsNumber)}/>
    <button className="secondary" title="Увеличить" aria-label="Увеличить" disabled={scale>=max} onClick={()=>zoom(scale*1.25)}><Plus size={16}/></button>
    <button className="secondary" title="Исходный размер" aria-label="Масштаб 100%" onClick={()=>zoom(1)}>{Math.round(scale*100)}%</button>
    <button className="secondary" aria-pressed={fitted} title={'Вписать целиком · '+Math.round(fit*100)+'%'} onClick={()=>zoom(null)}><Scan size={16}/>Вписать</button>
    {document.fullscreenEnabled&&<button className="secondary" aria-label={expanded?'Свернуть редактор':'На весь экран'} title={expanded?'Свернуть редактор':'На весь экран'} onClick={()=>void (expanded?document.exitFullscreen():editor.current!.requestFullscreen()).catch(()=>setUploadError('Браузер заблокировал полноэкранный режим.'))}><ScrollIcon size={16}/></button>}
   </div>
   <button className="secondary" aria-label="Отменить шаг" title="Отменить шаг" disabled={busy||!history.length} onClick={()=>{setIcons(history.at(-1)!);setHistory(history.slice(0,-1));requestAnimationFrame(()=>reveal(selected));}}><Undo2 size={16}/></button>
  </div>
  <div className="desktop-editor-main">
   <div className="desktop-stage">
   <div className="desktop-scroll" ref={viewport} {...mousePan} tabIndex={0} role="region" aria-label="Поле ярлыков" data-pan={scale>fit}>
    <div className="desktop-board" ref={board} style={{width,height,backgroundSize:(100/cols)+'% '+(100/rows)+'%'}}>
     {icons.map((icon,n)=>{
      const Glyph=extension(icon.key).toLowerCase()==='.url'?Globe:AppWindow;
      const png=!icon.useTargetIcon&&(icon.iconPng||icon.originalIconPng);
      return <button type="button" className="desktop-icon" disabled={busy} key={icon.key} aria-label={icon.newKey??icon.key} aria-pressed={selected===n}
        data-excluded={excluded.includes(icon.key)} title={icon.newKey??icon.key}
        style={{left:x(icon)*100/cols+'%',top:y(icon)*100/rows+'%',width:100/cols+'%',height:100/rows+'%',fontSize:Math.min(13,Math.max(10,cellW*.16))}}
        onFocus={()=>select(n)} onClick={()=>select(n)}
        onPointerDown={e=>{
         if(e.button!==0||drag.current)return;
         const box=e.currentTarget.getBoundingClientRect();
         drag.current={index:n,start:icons,id:e.pointerId,left:e.clientX-box.left,top:e.clientY-box.top};
         e.currentTarget.setPointerCapture(e.pointerId);select(n);
        }}
        onPointerMove={e=>{
         const d=drag.current,r=board.current?.getBoundingClientRect();
         if(!d||d.id!==e.pointerId||!r)return;
         move(d.start,d.index,(e.clientX-r.left-d.left)*cols/r.width,(e.clientY-r.top-d.top)*rows/r.height);
        }}
        onLostPointerCapture={e=>{const d=drag.current;if(d?.id===e.pointerId){if(d.start!==icons)remember(d.start);drag.current=null;}}}
        onPointerCancel={()=>{if(drag.current)setIcons(drag.current.start);drag.current=null;}}
        onKeyDown={e=>{
         const delta:Record<string,number[]>={ArrowLeft:[-1,0],ArrowRight:[1,0],ArrowUp:[0,-1],ArrowDown:[0,1]};
         if(!delta[e.key])return;
         e.preventDefault();remember(icons);move(icons,n,x(icon)+delta[e.key][0],y(icon)+delta[e.key][1]);requestAnimationFrame(()=>reveal(n));
        }}><i style={{width:size,height:size}}>{png?<Picture data={png}/>:<Glyph size={size}/>}</i>{showNames&&<span data-compact={cellW<58||cellH<60}>{title(icon)}</span>}</button>;
     })}
    </div>
   </div>
   <div className="desk-stage-footer"><small>Перетащите ярлык или используйте стрелки</small><small>Ctrl + колесо · масштаб</small></div>
   </div>
   <aside>
    <div className="desk-current">
     {!current.useTargetIcon&&activePng?<Picture data={activePng}/>:<AppWindow size={30}/>}
     <div><strong>{current.key}</strong><small>Столбец {x(current)+1} · строка {y(current)+1}</small></div>
    </div>
    {ext?<label>Имя ярлыка<input maxLength={176} disabled={busy} value={title(current)} onFocus={()=>remember(icons)}
      onChange={e=>{const name=e.target.value+ext;setIcons(icons.map((i,n)=>n===selected?{...i,newKey:name===i.key?undefined:name}:i));}}/></label>:<p>Для этого объекта можно изменить только позицию.</p>}
    <div className="desk-target">
     <label>Цель ярлыка<input maxLength={260} value={path} disabled={busy} title={path} onBlur={e=>{if(!e.currentTarget.value)changeTarget(current.originalTarget||'');}}
      placeholder={steam?'steam://rungameid/730':'D:\\Games\\App\\App.exe'}
      onFocus={()=>remember(icons)} onChange={e=>changeTarget(e.target.value)}/></label>
     <ProgramPicker programs={programs} pc={pc} steam={steam} value={path} disabled={busy} choose={target=>{remember(icons);changeTarget(target);}}/>
     {current.target!==undefined&&<button type="button" className="secondary" disabled={busy} onClick={()=>{
      remember(icons);setIcons(icons.map((i,n)=>n===selected?{...i,target:undefined}:i));
     }}><RotateCcw size={14}/>Исходный путь</button>}
    </div>
    <div className="desk-icon-actions">
     <label className="desk-file"><ImagePlus size={15}/>Заменить значок<input type="file" accept="image/png,image/jpeg,image/webp" disabled={busy||uploading} onChange={e=>{void setImage(e.target.files?.[0]);e.target.value='';}}/></label>
     {(activePng||current.useTargetIcon)&&<button type="button" className="secondary" disabled={busy||uploading} onClick={()=>{
      remember(icons);setIcons(icons.map((i,n)=>n===selected?{...i,iconPng:undefined,useTargetIcon:!i.useTargetIcon||undefined}:i));
     }}>{current.useTargetIcon?'Исходный значок':'Значок приложения'}</button>}
    </div>
    {uploadError&&<small role="alert">{uploadError}</small>}
    <div className="desk-switch">Применить к ПК<FeatureSwitch label="Применить к ПК" disabled={busy} checked={!excluded.includes(current.key)} onChange={()=>toggle(current.key)}/></div>
    {error&&<p role="alert">{error}</p>}
    <button disabled={busy||uploading||!!error||icons===grid.icons} onClick={()=>save(icons)}><Save size={16}/> Сохранить сетку</button>
    <button className="secondary" disabled={uploading} onClick={cancel}>Закрыть без сохранения</button>
   </aside>
  </div>
 </section>;
}
