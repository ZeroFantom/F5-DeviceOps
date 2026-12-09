import {useEffect,useState,useRef} from 'react';
import type {FormEvent} from 'react';
import {readAdmin,writeAdmin,deleteAdmin,ApiError,messageOf} from './api';
import type {Session} from './api';
import type {Bot} from './TelegramPanel';
interface Account {id:string;login:string;name:string;enabled:boolean;telegramId?:number|null;role:string}
interface Profile {personal:boolean;id?:string;name?:string;login?:string;telegramId?:number|null}
interface Audit {at:string;code:string}
interface Props {session:Session;onExpire:()=>void}
type Dialog={kind:'reset'|'bind';account:Account}|null;
export function StaffPanel({session,onExpire}:Props){
 const [accounts,setAccounts]=useState<Account[]>([]),[bots,setBots]=useState<Bot[]>([]),[me,setMe]=useState<Profile|null>(null),[events,setEvents]=useState<Audit[]|null>(null);
 const [busy,setBusy]=useState(false),[loading,setLoading]=useState(true),[error,setError]=useState(''),[notice,setNotice]=useState(''),[dialog,setDialog]=useState<Dialog>(null),[id,setId]=useState('');
 const [name,setName]=useState(''),[login,setLogin]=useState('');const secret=useRef<HTMLInputElement>(null),newSecret=useRef<HTMLInputElement>(null),current=useRef<HTMLInputElement>(null),next=useRef<HTMLInputElement>(null);
 const bot=bots.length===1?bots[0]:null;
 async function refresh(signal?:AbortSignal){const [a,b,p]=await Promise.all([readAdmin<Account[]>('/accounts',session,signal),readAdmin<Bot[]>('/telegram',session,signal),readAdmin<Profile>('/accounts/me',session,signal)]);if(!signal?.aborted){setAccounts(a);setBots(b);setMe(p);}}
 useEffect(()=>{const c=new AbortController();void refresh(c.signal).catch(e=>{if(!c.signal.aborted){if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}}).finally(()=>{if(!c.signal.aborted)setLoading(false);});return()=>c.abort();},[session,onExpire]);
 async function run(action:()=>Promise<void>){if(busy)return;setBusy(true);setError('');setNotice('');try{await action();}catch(e){if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}finally{setBusy(false);}}
 const path=(a:Account)=>'/accounts/'+encodeURIComponent(a.id);
 async function create(e:FormEvent<HTMLFormElement>){e.preventDefault();await run(async()=>{const password=secret.current?.value||'';if(secret.current)secret.current.value='';await writeAdmin('/accounts',session,{name:name.trim(),login:login.trim(),password});setName('');setLogin('');await refresh();setNotice('Аккаунт создан.');});}
 async function submitDialog(e:FormEvent<HTMLFormElement>){e.preventDefault();if(!dialog)return;
  const d=dialog;if(!window.confirm(d.kind==='reset'?'Сбросить пароль и завершить сессии аккаунта?':'Подтвердите владельца Telegram ID и его привязку к аккаунту.'))return;
  await run(async()=>{if(d.kind==='reset'){const newPassword=newSecret.current?.value||'';if(newSecret.current)newSecret.current.value='';await writeAdmin(path(d.account)+'/reset-password',session,{newPassword,confirm:true});}
   else{const telegramId=Number(id);if(!bot||!bot.employees.some(x=>x.userId===telegramId))throw Error('Выберите приглашённого администратора.');await writeAdmin('/telegram/'+encodeURIComponent(bot.id)+'/accounts/'+encodeURIComponent(d.account.id)+'/bind',session,{telegramId,confirm:true});}
   setDialog(null);setId('');await refresh();setNotice('Изменения сохранены.');
  });
 }
 return <div className="settings-stack"><section className="panel"><div className="section-heading"><div><h2>Администраторы клуба</h2><p>Личные аккаунты, доступ и Telegram-привязка.</p></div><button className="secondary" disabled={busy} onClick={()=>void run(()=>refresh())}>Обновить</button></div>
 {loading?<p role="status">Загрузка…</p>:accounts.length===0?<p>Аккаунтов нет.</p>:<div className="account-list">{accounts.map(a=><article className="settings-card" key={a.id}><div className="section-heading"><div><strong>{a.name}</strong><p>{a.login} · {a.telegramId?'Telegram '+a.telegramId:'Telegram не привязан'}</p></div><span className={a.enabled?'online':'muted'}>{a.enabled?'Активен':'Заблокирован'}</span></div><div className="toolbar">
 <button className="secondary" disabled={busy} onClick={()=>{if(window.confirm(a.enabled?'Заблокировать аккаунт и завершить его сессии?':'Восстановить доступ?'))void run(async()=>{if(a.enabled)await deleteAdmin(path(a),session);else await writeAdmin(path(a)+'/enable',session);await refresh();});}}>{a.enabled?'Заблокировать':'Восстановить'}</button>
 <button className="secondary" disabled={busy} onClick={()=>setDialog({kind:'reset',account:a})}>Сбросить пароль</button>
 {a.enabled&&(a.telegramId?<button className="secondary" disabled={busy} onClick={()=>{if(window.confirm('Отвязать Telegram? Старый ID должен быть удалён из приглашений.'))void run(async()=>{await writeAdmin(path(a)+'/unlink-telegram',session);await refresh();});}}>Отвязать Telegram</button>:<button className="secondary" disabled={busy||!bot} onClick={()=>{setId('');setDialog({kind:'bind',account:a});}}>Привязать Telegram</button>)}
 </div></article>)}</div>}
 {dialog&&<form className="settings-card settings-form" onSubmit={submitDialog}><h3>{dialog.kind==='reset'?'Сброс пароля':'Привязка Telegram'} · {dialog.account.login}</h3>{dialog.kind==='reset'?<label>Новый пароль<input ref={newSecret} type="password" autoComplete="new-password" required disabled={busy}/></label>:<label>Приглашённый Telegram ID<select value={id} onChange={e=>setId(e.target.value)} required disabled={busy}><option value="">Выберите администратора</option>{bot?.employees.filter(x=>!accounts.some(a=>a.telegramId===x.userId)).map(e=><option key={e.userId} value={e.userId}>{e.name||'Администратор'} · {e.userId}</option>)}</select></label>}<div className="toolbar"><button disabled={busy}>Подтвердить</button><button type="button" className="secondary" disabled={busy} onClick={()=>setDialog(null)}>Отмена</button></div></form>}
 {error&&<p role="alert">{error}</p>}{notice&&<p role="status" className="online">{notice}</p>}</section>
 <div className="settings-columns"><form className="settings-card settings-form" onSubmit={create}><h3>Новый аккаунт</h3><label>Имя<input required value={name} onChange={e=>setName(e.target.value)} disabled={busy}/></label><label>Логин<input required value={login} onChange={e=>setLogin(e.target.value)} autoComplete="off" disabled={busy}/></label><label>Пароль<input ref={secret} type="password" required autoComplete="new-password" disabled={busy}/></label><button disabled={busy}>Создать</button></form>
 {me?.personal&&<form className="settings-card settings-form" onSubmit={e=>{e.preventDefault();if(!window.confirm('Изменить пароль и завершить свои сессии?'))return;void run(async()=>{const currentPassword=current.current?.value||'',newPassword=next.current?.value||'';if(current.current)current.current.value='';if(next.current)next.current.value='';await writeAdmin('/accounts/me/password',session,{currentPassword,newPassword});onExpire();});}}><h3>Мой профиль</h3><p>{me.name} · {me.login}</p><label>Текущий пароль<input ref={current} type="password" required autoComplete="current-password" disabled={busy}/></label><label>Новый пароль<input ref={next} type="password" required autoComplete="new-password" disabled={busy}/></label><button disabled={busy}>Сменить пароль</button><button className="secondary" type="button" disabled={busy} onClick={()=>void run(async()=>setEvents(await readAdmin<Audit[]>('/accounts/me/events',session)))}>Мои события</button>{events&&<div className="audit-list">{events.length?events.map((x,i)=><p key={i}>{new Date(x.at).toLocaleString('ru-RU')} · {x.code}</p>):<p>Нет событий.</p>}</div>}</form>}</div>
 </div>;
}
