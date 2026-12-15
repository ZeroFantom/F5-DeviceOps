import {useEffect,useState,useRef} from 'react';
import type {FormEvent} from 'react';
import {readAdmin,writeAdmin,ApiError,messageOf} from './api';
import type {Session} from './api';
import {HardDrive,Settings2} from 'lucide-react';
import {NasFiles} from './NasFiles';
import {uncRootError,smbUserError,fieldError,clearCustomErrors} from './FormValidation';

interface NasProfile { root:string;user:string;serverPasswordAvailable:boolean }
interface NasConfig { club:string;root:string;user:string;updated:string }
interface Club { name:string|null;conflict:boolean }
interface Discovery { address:string|null;candidates:string[] }
type SearchState = {kind:'idle'|'searching'}|{kind:'found';address:string}|{kind:'candidates';addresses:string[]}|{kind:'missing'}|{kind:'error';message:string};
interface Props {session:Session;onExpire:()=>void}

export function NasStoragePanel({session,onExpire}:Props){
  const [expanded,setExpanded]=useState(false);
  const [profile,setProfile]=useState<NasProfile|null>(null),[club,setClub]=useState<Club|null>(null),[saved,setSaved]=useState<NasConfig|null>(null);
  const [root,setRoot]=useState(''),[user,setUser]=useState(''),[search,setSearch]=useState<SearchState>({kind:'idle'});
  const [error,setError]=useState(''),[notice,setNotice]=useState(''),[busy,setBusy]=useState(false),[loading,setLoading]=useState(true),[retry,setRetry]=useState(0);
  const password=useRef<HTMLInputElement>(null),request=useRef<AbortController|null>(null);
  useEffect(()=>{
    if(!notice)return;
    const id=window.setTimeout(()=>setNotice(''),4500);
    return()=>window.clearTimeout(id);
  },[notice]);
  function handleError(e:unknown){if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}
  useEffect(()=>{
    const c=new AbortController();
    Promise.all([readAdmin<NasProfile>('/storage/defaults',session,c.signal),readAdmin<NasConfig[]>('/storage',session,c.signal),readAdmin<Club>('/server-club',session,c.signal)])
    .then(([p,rows,identity])=>{if(c.signal.aborted)return;const config=rows.find(x=>x.club===identity.name)||null;setProfile(p);setClub(identity);setSaved(config);setRoot(config?.root||p.root);setUser(config?.user||p.user);})
    .catch(e=>{if(!c.signal.aborted){if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}})
    .finally(()=>{if(!c.signal.aborted)setLoading(false);});
    return()=>c.abort();
  },[session,onExpire]);
  useEffect(()=>{
    request.current?.abort();
    if((saved&&!expanded)||uncRootError(root)){setSearch({kind:'idle'});return;}
    const c=new AbortController();request.current=c;
    setSearch({kind:'searching'});
    const timer=window.setTimeout(async()=>{
      try{
        const result=await readAdmin<Discovery>('/storage/discovery?'+new URLSearchParams({root:root.trim()}),session,c.signal);
        if(c.signal.aborted)return;
        setSearch(result.address?{kind:'found',address:result.address}:result.candidates.length?{kind:'candidates',addresses:result.candidates}:{kind:'missing'});
      }catch(e){if(!c.signal.aborted){if(e instanceof ApiError&&e.status===401)onExpire();else setSearch({kind:'error',message:messageOf(e)});}}
    },300);
    return()=>{window.clearTimeout(timer);c.abort();};
  },[root,retry,session,onExpire,saved,expanded]);
  function choose(address:string){
    if(search.kind!=='candidates'||!search.addresses.includes(address)||!window.confirm('Подтвердите, что '+address+' принадлежит NAS вашего клуба.'))return;
    const [, , host, share]=root.trim().split('\\');if(!host||!share)return;
    if(!user.includes('\\')&&!user.includes('@'))setUser(host+'\\'+user);
    setRoot('\\\\'+address+'\\'+share);
  }
  async function save(e:FormEvent<HTMLFormElement>){e.preventDefault();if(busy||!club?.name||club.conflict)return;
    if(fieldError(e.currentTarget,'root',uncRootError(root))||fieldError(e.currentTarget,'user',smbUserError(user)))return;
    const secret=password.current?.value||'';if(password.current)password.current.value='';
    setBusy(true);setError('');setNotice('');
    try{await writeAdmin<null>('/storage',session,{club:club.name,root:root.trim(),user:user.trim(),password:secret});
      const rows=await readAdmin<NasConfig[]>('/storage',session);setSaved(rows.find(x=>x.club===club.name)||null);setExpanded(false);setNotice('Подключение и права записи подтверждены. Настройки сохранены.');
    }catch(e){handleError(e);}finally{setBusy(false);}
  }
  async function useDefault(){if(busy||!club?.name||club.conflict||saved||!profile?.serverPasswordAvailable||root!==profile.root||user!==profile.user)return;
    setBusy(true);setError('');setNotice('');
    try{await writeAdmin<null>('/storage/default',session);const rows=await readAdmin<NasConfig[]>('/storage',session);setSaved(rows.find(x=>x.club===club.name)||null);setNotice('NAS подключён с защищённым серверным паролем.');}
    catch(e){handleError(e);}finally{setBusy(false);}
  }
  return <div className="settings-stack"><section className="panel nas-panel nas-connection">
    <div className="nas-head">
     <h2><HardDrive size={19}/> {saved?saved.root:'Сетевое хранилище'}</h2>
     {saved&&<button className="secondary" disabled={busy} aria-expanded={expanded} onClick={()=>setExpanded(!expanded)}><Settings2 size={16}/>Подключение</button>}
    </div>
    {loading?<p role="status">Загрузка настроек…</p>:(!saved||expanded)&&<form onSubmit={save} onInput={e=>clearCustomErrors(e.currentTarget)} onChange={e=>clearCustomErrors(e.currentTarget)} className="nas-form">
      <p>Клуб: {club?.name||'не выбран'} · {saved?'Настройки сохранены':'Первичное подключение'}</p>
      <label>Сетевая папка<input name="root" maxLength={260} value={root} onChange={e=>setRoot(e.target.value)} placeholder="\\truenas\SMBAdmin" required disabled={busy}/></label>
      <div className="nas-detection" aria-live="polite">
        {search.kind==='searching'&&<p role="status">Определяем адрес NAS через LAN…</p>}
        {search.kind==='found'&&<p className="online">Найден локальный IP: {search.address}. TCP 445 доступен.</p>}
        {search.kind==='candidates'&&<><p>Найдены устройства с нужным именем. Подтвердите свой NAS:</p>{search.addresses.map(ip=><button type="button" className="secondary" key={ip} disabled={busy} onClick={()=>choose(ip)}>{ip}</button>)}</>}
        {search.kind==='missing'&&<p>Адрес автоматически не найден. Повторите поиск или используйте исходное имя.</p>}
        {search.kind==='error'&&<p role="alert">{search.message}</p>}
        <button type="button" className="secondary" disabled={busy||search.kind==='searching'} onClick={()=>setRetry(x=>x+1)}>Найти NAS</button>
      </div>
      <label>Пользователь SMB<input name="user" maxLength={256} value={user} onChange={e=>setUser(e.target.value)} required disabled={busy}/></label>
      <label>Пароль<input ref={password} type="password" autoComplete="new-password" required disabled={busy}/></label>
      <div className="toolbar"><button disabled={busy||!club?.name||club.conflict}>{busy?'Подключение…':'Проверить и сохранить'}</button>
      {!saved&&profile?.serverPasswordAvailable&&root===profile.root&&user===profile.user&&<button type="button" className="secondary" onClick={useDefault} disabled={busy||!club?.name||club.conflict}>Использовать серверный пароль</button>}
      </div>
    </form>}{notice&&<p role="status" className="online">{notice}</p>}{error&&<p role="alert">{error}</p>}</section>{saved&&club?.name&&!club.conflict&&<NasFiles key={saved.updated} club={club.name} session={session} onExpire={onExpire}/>}</div>;
}
