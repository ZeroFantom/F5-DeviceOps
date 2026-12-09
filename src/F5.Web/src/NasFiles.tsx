import {useEffect,useRef,useState} from 'react';
import {readAdmin,writeAdmin,ApiError,messageOf} from './api';
import type {Session} from './api';

interface Entry {name:string;directory:boolean;bytes:number|null;modified:string}
interface Folder {path:string;entries:Entry[];truncated:boolean}
interface Props {club:string;session:Session;onExpire:()=>void}
type Action='rename'|'move'|'copy'|'delete';
interface TrashEntry {id:string;path:string;directory:boolean;bytes:number|null;deletedAt:string}
interface Trash {entries:TrashEntry[];truncated:boolean;skipped:number}
const actionLabels:Record<Action,string>={rename:'Переименовать',move:'Переместить',copy:'Копировать',delete:'Удалить'};
const protectedPath=(p:string)=>p.split('/')[0]?.toLowerCase()==='f5-deviceops';
const join=(path:string,name:string)=>path?path+'/'+name:name;
const query=(values:Record<string,string>)=>new URLSearchParams(values).toString();
function size(value:number|null){if(value===null)return '—';if(value<1024)return value+' Б';if(value<1024**2)return (value/1024).toFixed(1)+' КиБ';return (value/1024**2).toFixed(1)+' МиБ';}

export function NasFiles({club,session,onExpire}:Props){
 const [path,setPath]=useState(''),[folder,setFolder]=useState<Folder|null>(null),[filter,setFilter]=useState(''),[name,setName]=useState(''),[epoch,setEpoch]=useState(0);
 const [operation,setOperation]=useState<{entry:Entry;action:Action;destination:string}|null>(null),[sort,setSort]=useState('name'),[trashOpen,setTrashOpen]=useState(false),[trash,setTrash]=useState<Trash|null>(null);
 const [busy,setBusy]=useState(false),[loading,setLoading]=useState(true),[error,setError]=useState(''),[notice,setNotice]=useState('');
 const upload=useRef<HTMLInputElement>(null),active=useRef<AbortController|null>(null);
 useEffect(()=>()=>active.current?.abort(),[]);
 useEffect(()=>{
  const c=new AbortController();setFolder(null);setOperation(null);setLoading(true);setError('');setFilter('');
  readAdmin<Folder>('/storage/files?'+query({club,path}),session,c.signal).then(result=>{if(!c.signal.aborted)setFolder(result);})
   .catch(e=>{if(!c.signal.aborted){if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}})
   .finally(()=>{if(!c.signal.aborted)setLoading(false);});
  return()=>c.abort();
 },[club,path,session,epoch,onExpire]);
 async function run(action:(signal:AbortSignal)=>Promise<void>){if(active.current)return;const c=new AbortController();active.current=c;setBusy(true);setError('');setNotice('');
  try{await action(c.signal);}catch(e){if(!c.signal.aborted){if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}}
  finally{if(active.current===c)active.current=null;if(!c.signal.aborted)setBusy(false);}
 }
 async function fileRequest(url:string,options:RequestInit){
  const res=await fetch('/api/v1/admin'+url,{...options,credentials:'same-origin',cache:'no-store',headers:{Authorization:'Bearer '+session.token,...options.headers}});
  if(!res.ok){let detail='Ошибка HTTP '+res.status;try{const body=await res.json();if(typeof body.error==='string')detail=body.error;}catch{}throw new ApiError(res.status,detail);}
  return res;
 }
 function uploadFile(){const f=upload.current?.files?.[0];if(!f)return;if(upload.current)upload.current.value='';
  if(f.size>2*1024**3){setError('Лимит загрузки — 2 ГиБ.');return;}
  void run(async signal=>{await fileRequest('/storage/upload?'+query({club,path,name:f.name}),{method:'POST',body:f,signal,headers:{'Content-Type':'application/octet-stream'}});if(!signal.aborted){setNotice('Файл загружен.');setEpoch(v=>v+1);}});
 }
 function download(e:Entry){if(e.directory)return;if(e.bytes!==null&&e.bytes>512*1024**2){setError('Лимит скачивания — 512 МиБ.');return;}
  void run(async signal=>{const response=await fileRequest('/storage/download?'+query({club,path:join(path,e.name)}),{signal});const data=await response.blob();if(signal.aborted)return;
   const url=URL.createObjectURL(data);const link=document.createElement('a');link.href=url;link.download=e.name;document.body.append(link);link.click();link.remove();window.setTimeout(()=>URL.revokeObjectURL(url),30000);setNotice('Файл передан браузеру для сохранения.');
  });
 }
 function begin(e:Entry,action:Action){
  if(protectedPath(join(path,e.name)))return;
  setOperation({entry:e,action,destination:action==='rename'?e.name:action==='copy'?join(path,'Копия '+e.name):join(path,e.name)});
 }
 async function readTrash(signal:AbortSignal){const result=await readAdmin<Trash>('/storage/trash?'+query({club}),session,signal);if(!signal.aborted)setTrash(result);}
 function openTrash(){setTrashOpen(true);setTrash(null);void run(readTrash);}
 function changeTrash(entry:TrashEntry,action:'restore'|'purge'){
  if(!window.confirm((action==='restore'?'Восстановить в исходный путь «':'Окончательно удалить без возможности восстановления «')+entry.path+'»?'))return;
  void run(async signal=>{await writeAdmin('/storage/trash-action?'+query({club}),session,{id:entry.id,action,confirmed:true},signal);if(signal.aborted)return;setNotice(action==='restore'?'Объект восстановлен.':'Объект окончательно удалён.');setTrash(null);setEpoch(v=>v+1);await readTrash(signal);});
 }
 function modify(){
  if(!operation||!folder)return;const {entry,action,destination}=operation,source=join(path,entry.name);
  const target=action==='delete'?null:action==='rename'?join(path,destination.trim()):destination.trim();
  if(protectedPath(source)||target!==null&&(!target||protectedPath(target)))return;
  if(!window.confirm(actionLabels[action]+' «'+source+'»'+(target?' → «'+target+'»':'? Объект будет перемещён в корзину.')+'?'))return;
  void run(async signal=>{await writeAdmin('/storage/file-action?'+query({club}),session,{path:source,action,destination:target,expectedModified:entry.modified,directory:entry.directory,confirmed:true},signal);if(!signal.aborted){setOperation(null);setNotice(action==='delete'?'Объект перемещён в корзину.':'Операция завершена.');setEpoch(v=>v+1);if(trashOpen){setTrash(null);await readTrash(signal);}}});
 }
 const parts=path?path.split('/'):[],rows=(folder?.entries||[]).filter(e=>e.name.toLowerCase().includes(filter.toLowerCase())).sort((a,b)=>Number(b.directory)-Number(a.directory)||(sort==='modified'?Date.parse(b.modified)-Date.parse(a.modified):sort==='size'?(b.bytes??0)-(a.bytes??0):a.name.localeCompare(b.name,'ru',{numeric:true})));
 return <section className="panel"><div className="section-heading"><div><h2>Файлы NAS</h2><p>Доступ через F5 Server. Учётные данные SMB остаются на сервере.</p></div><div className="toolbar"><button type="button" className="secondary" disabled={busy} onClick={()=>trashOpen?setTrashOpen(false):openTrash()}>{trashOpen?'Закрыть корзину':'Корзина'}</button><button className="secondary" disabled={busy||loading} onClick={()=>{setEpoch(x=>x+1);if(trashOpen){setTrash(null);void run(readTrash);}}}>Обновить</button></div></div>
 {trashOpen&&<section className="settings-card nas-trash"><div className="section-heading"><div><h3>Корзина SMB</h3><p>Объекты остаются на NAS до восстановления или окончательного удаления.</p></div><button className="secondary" disabled={busy} onClick={()=>{setTrash(null);void run(readTrash);}}>Обновить корзину</button></div>{trash?(<>{(trash.truncated||trash.skipped>0)&&<p className="feedback">Неполный список: пропущено {trash.skipped} записей. Проверьте служебный каталог NAS.</p>}{trash.entries.length===0?<p>Корзина пуста.</p>:trash.entries.map(e=><article key={e.id} className="nas-trash-row"><div><strong>{e.path}</strong><small>{e.directory?'Папка':size(e.bytes)} · {new Date(e.deletedAt).toLocaleString('ru-RU')}</small></div><div className="toolbar"><button type="button" className="secondary" disabled={busy} aria-label={'Восстановить '+e.path} onClick={()=>changeTrash(e,'restore')}>Восстановить</button><button type="button" className="secondary" disabled={busy} aria-label={'Окончательно удалить '+e.path} onClick={()=>changeTrash(e,'purge')}>Окончательно удалить</button></div></article>)}</>):<p>{busy?'Читаем корзину…':'Корзина недоступна. Повторите проверку.'}</p>}</section>}
 <div className="nas-breadcrumbs" aria-label="Путь к папке"><button className="secondary" disabled={busy} onClick={()=>setPath('')}>Корень</button>{parts.map((p,i)=><button key={i} className="secondary" disabled={busy} onClick={()=>setPath(parts.slice(0,i+1).join('/'))}>{p}</button>)}</div>
 <div className="toolbar"><label>Сортировка<select value={sort} onChange={e=>setSort(e.target.value)}><option value="name">По имени</option><option value="modified">По дате</option><option value="size">По размеру</option></select></label><input placeholder="Поиск по названию" aria-label="Поиск файлов" value={filter} onChange={e=>setFilter(e.target.value)}/><label className="file-pick">Выбрать файл<input ref={upload} type="file" disabled={busy||loading}/></label><button disabled={busy||loading||!folder} onClick={uploadFile}>Загрузить</button></div>
 <form className="toolbar" onSubmit={e=>{e.preventDefault();if(!name.trim()||!folder)return;void run(async signal=>{await writeAdmin('/storage/folder?'+query({club}),session,{path,name:name.trim()},signal);if(!signal.aborted){setName('');setEpoch(v=>v+1);setNotice('Папка создана.');}});}}><input aria-label="Имя новой папки" placeholder="Имя новой папки" value={name} onChange={e=>setName(e.target.value)} required disabled={busy}/><button className="secondary" disabled={busy||loading||!folder}>Создать папку</button></form>
 {operation&&<form className="settings-card nas-operation" onSubmit={e=>{e.preventDefault();modify();}}><h3>{actionLabels[operation.action]} · {operation.entry.name}</h3>{operation.action==='delete'?<p>Объект будет перемещён в корзину NAS. Папка должна быть пустой.</p>:<label>{operation.action==='rename'?'Новое имя':'Путь назначения от корня SMB'}<input required maxLength={1000} value={operation.destination} disabled={busy} onChange={e=>setOperation({...operation,destination:e.target.value})}/></label>}<div className="toolbar"><button disabled={busy}>{actionLabels[operation.action]}</button><button type="button" className="secondary" disabled={busy} onClick={()=>setOperation(null)}>Отмена</button></div></form>}
 {busy&&<p role="status">Операция выполняется…</p>}{error&&<p role="alert">{error}</p>}{notice&&<p role="status" className="online">{notice}</p>}
 {loading?<p role="status">Читаем каталог…</p>:folder&&<>{folder.truncated&&<p>Показаны первые 2000 записей.</p>}{rows.length===0?<p>Нет файлов по текущему фильтру.</p>:<div className="table-scroll"><table><thead><tr><th>Название</th><th>Размер</th><th>Изменён</th><th>Действие</th></tr></thead><tbody>{rows.map(e=><tr key={e.name}><td>{e.directory?'📁 ':''}{e.name}</td><td>{e.directory?'—':size(e.bytes)}</td><td>{new Date(e.modified).toLocaleString('ru-RU')}</td><td><button className="secondary" disabled={busy} onClick={()=>e.directory?setPath(join(path,e.name)):download(e)}>{e.directory?'Открыть':'Скачать'}</button>{!protectedPath(join(path,e.name))?<div className="nas-row-actions">{(['rename','move','copy','delete'] as const).filter(a=>!e.directory||a!=='copy').map(a=><button type="button" className="secondary" key={a} disabled={busy} aria-label={actionLabels[a]+' '+e.name} onClick={()=>begin(e,a)}>{actionLabels[a]}</button>)}</div>:<small>Служебный каталог</small>}</td></tr>)}</tbody></table></div>}</>}
 </section>;
}
