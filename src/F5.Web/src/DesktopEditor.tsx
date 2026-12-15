import {useEffect,useRef,useState} from 'react';
import {AppWindow,Folder,Globe,Link2,RotateCcw,Save} from 'lucide-react';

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
export type Grid={width:number;height:number;stepX:number;stepY:number;icons:Icon[]};
const extension=(key:string)=>key.match(/\.(lnk|url)$/i)?.[0]||'';
const title=(i:Icon)=>(i.newKey??i.key).replace(/\.(lnk|url)$/i,'');
const cell=(p:number,step:number,count:number)=>Math.max(0,Math.min(count-1,Math.round(p/step)));

export function DesktopEditor({grid,excluded,toggle,save,cancel,busy}:{
 grid:Grid;excluded:string[];toggle:(key:string)=>void;save:(icons:Icon[])=>void;cancel:()=>void;busy:boolean;
}){
 const [icons,setIcons]=useState(grid.icons),[selected,select]=useState(0),[zoom,setZoom]=useState(1);
 const [history,setHistory]=useState<Icon[][]>([]);
 const drag=useRef<{index:number;start:Icon[];id:number;left:number;top:number}|null>(null);
 const board=useRef<HTMLDivElement>(null);
 const cols=Math.max(1,Math.floor(grid.width/grid.stepX)),rows=Math.max(1,Math.floor(grid.height/grid.stepY));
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
 return <section className="desktop-editor" aria-label="Редактор сетки">
  <div className="section-heading"><div><h3>Сетка рабочего стола</h3><small>{cols} × {rows} ячеек · перетаскивайте мышью или используйте стрелки. Занятые позиции меняются местами.</small></div>
   <div className="toolbar">
    <button className="secondary" disabled={busy||!history.length} onClick={()=>{setIcons(history.at(-1)!);setHistory(history.slice(0,-1));}}><RotateCcw size={15}/> Отменить шаг</button>
    <button className="secondary" disabled={busy} onClick={()=>setZoom(zoom===1?1.5:1)}>{zoom===1?'Увеличить':'Уменьшить'}</button>
   </div>
  </div>
  <div className="desktop-editor-main">
   <div className="desktop-scroll">
    <div className="desktop-board" ref={board} style={{width:zoom*100+'%',minWidth:Math.min(cols,100)*62*zoom,aspectRatio:grid.width+'/'+grid.height,minHeight:Math.min(rows,100)*58*zoom,backgroundSize:(100/cols)+'% '+(100/rows)+'%'}}>
     {icons.map((icon,n)=>{
      const suffix=extension(icon.key).toLowerCase(),Glyph=suffix==='.lnk'?Link2:suffix==='.url'?Globe:icon.key.includes('.')?AppWindow:Folder;
      return <button type="button" className="desktop-icon" disabled={busy} key={icon.key} aria-label={icon.newKey??icon.key} aria-pressed={selected===n}
        data-excluded={excluded.includes(icon.key)} title={icon.newKey??icon.key}
        style={{left:x(icon)*100/cols+'%',top:y(icon)*100/rows+'%',width:100/cols+'%',height:100/rows+'%'}}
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
         e.preventDefault();remember(icons);move(icons,n,x(icon)+delta[e.key][0],y(icon)+delta[e.key][1]);
        }}>{!icon.useTargetIcon&&(icon.iconPng||icon.originalIconPng)?<Picture data={icon.iconPng||icon.originalIconPng!}/>:<Glyph size={23}/>}<span>{title(icon)}</span></button>;
     })}
    </div>
   </div>
   <aside>
    <small>Столбец {x(current)+1} · строка {y(current)+1}</small>
    <strong>{current.key}</strong>
    {ext?<label>Имя ярлыка<input maxLength={176} disabled={busy} value={title(current)} onFocus={()=>remember(icons)}
      onChange={e=>{const name=e.target.value+ext;setIcons(icons.map((i,n)=>n===selected?{...i,newKey:name===i.key?undefined:name}:i));}}/></label>:<p>Для этого объекта можно изменить только позицию.</p>}
    <label>Цель ярлыка<input maxLength={260} value={current.target??current.originalTarget??''} disabled={busy}
     placeholder={ext.toLowerCase()==='.url'?'steam://rungameid/730':'D:\\Games\\App\\App.exe'}
     onFocus={()=>remember(icons)} onChange={e=>{const target=e.target.value;setIcons(icons.map((i,n)=>n===selected?{...i,target:target===i.originalTarget?undefined:target}:i));}}/></label>
    <small>{ext.toLowerCase()==='.url'?'Поддерживаются ссылки на игры Steam.':'Локальный EXE в Program Files или игровой папке, без аргументов.'}</small>
    <label>Заменить значок<input type="file" accept="image/png,image/jpeg,image/webp" disabled={busy||uploading} onChange={e=>{void setImage(e.target.files?.[0]);e.target.value='';}}/></label>
    {uploadError&&<small role="alert">{uploadError}</small>}
    {(current.iconPng||current.originalIconPng)&&<button type="button" className="secondary" disabled={busy||uploading} onClick={()=>{
     remember(icons);setIcons(icons.map((i,n)=>n===selected?{...i,iconPng:undefined,useTargetIcon:!i.useTargetIcon||undefined}:i));
    }}>{current.useTargetIcon?'Исходный значок':'Значок приложения'}</button>}
    {current.target!==undefined&&<button type="button" className="secondary" disabled={busy} onClick={()=>{
     remember(icons);setIcons(icons.map((i,n)=>n===selected?{...i,target:undefined}:i));
    }}>Исходный путь</button>}
    <label className="check-label"><input type="checkbox" disabled={busy} checked={!excluded.includes(current.key)} onChange={()=>toggle(current.key)}/>Применить к ПК</label>
    <small>Исключения действуют для текущей отправки.</small>
    {error&&<p role="alert">{error}</p>}
    <button disabled={busy||uploading||!!error||icons===grid.icons} onClick={()=>save(icons)}><Save size={16}/> Сохранить сетку</button>
    <button className="secondary" disabled={uploading} onClick={cancel}>Закрыть без сохранения</button>
   </aside>
  </div>
 </section>;
}
