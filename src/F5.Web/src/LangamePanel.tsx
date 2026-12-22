import {useEffect,useRef,useState,type FormEvent} from 'react';
import {ApiError,messageOf,writeAdmin,type Session} from './api';
import './langame.css';

interface Route {method:string;path:string;name:string;context:boolean;conditions:string[]}
interface Report {roles:string[];routes:Route[]}
const features=[
 ['Клубы','GET','/clubs/active'],['Станции','GET','/clients/devices/list'],
 ['Зал','GET','/clients/monitoring'],['Брони','GET','/booking/list'],
 ['Процессы','GET','/clients/{uuid}/processes'],['Команды ПК','POST','/pc/manage']
];
function summary(data:Report){
 return ['LANGAME · права API','Роли: '+(data.roles.join(', ')||'не указаны'),...data.routes.map(r=>
  r.method+' '+r.path+(r.context?' [проверка контекста]':'')+(r.conditions.length?' · '+r.conditions.join(', '):''))].join('\n');
}
export function LangamePanel({session,onExpire}:{session:Session;onExpire:()=>void}){
 const [report,setReport]=useState<Report|null>(null),[filter,setFilter]=useState('');
 const [busy,setBusy]=useState(false),[error,setError]=useState(''),[copied,setCopied]=useState(false);
 const request=useRef<AbortController|null>(null),output=useRef<HTMLTextAreaElement>(null);
 useEffect(()=>()=>request.current?.abort(),[]);
 async function submit(e:FormEvent<HTMLFormElement>){
  e.preventDefault();if(busy)return;
  const form=e.currentTarget,fields=new FormData(form);
  const controller=new AbortController();request.current=controller;
  setBusy(true);setError('');form.reset();
  try{
   const data=await writeAdmin<Report>('/langame/access',session,{login:fields.get('login'),password:fields.get('password')},controller.signal);
   if(!data.routes.some(r=>!r.path.startsWith('/auth/')))setError('Недостаточно прав. Войдите другой учётной записью LANGAME.');
   else setReport(data);
  }catch(e){if(!controller.signal.aborted){if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}}
  finally{setBusy(false);}
 }
 async function copy(){
  if(!report)return;
  try{await navigator.clipboard.writeText(summary(report));setCopied(true);}
  catch{const box=output.current;if(box){box.hidden=false;box.focus();box.select();}}
 }
 const visible=report?.routes.filter(r=>[r.method,r.path,r.name,...r.conditions].join(' ').toLowerCase().includes(filter.trim().toLowerCase()))||[];
 return <section className="panel lg-access">
  <div className="section-heading"><h2>LANGAME · доступ к API</h2>
   {report&&<button className="secondary" onClick={()=>{setReport(null);setCopied(false);setFilter('');}}>Сменить аккаунт</button>}
  </div>
  {!report?<form className="settings-form" onSubmit={submit}>
   <p>Проверка прав на cc.f5center.com. F5 не сохраняет пароль и токены. Сеанс администратора F5 останется прежним.</p>
   <div className="lg-fields">
    <label>Логин LANGAME<input name="login" autoComplete="off" maxLength={256} required disabled={busy}/></label>
    <label>Пароль LANGAME<input type="password" autoComplete="off" name="password" maxLength={1024} required disabled={busy}/></label>
    <button disabled={busy}>{busy?'Проверяем права…':'Войти и проверить права'}</button>
   </div>
   {error&&<p className="feedback error" role="alert">{error}</p>}
   <small>Нужно право «Получать токен для API». Отдельный API-ключ не требуется.</small>
  </form>:<>
   <p role="status">Вход выполнен · {report.roles.length?'Роли в токене: '+report.roles.join(', '):'LANGAME не передал названия ролей. Права определены по списку методов.'}</p>
   <div className="lg-capabilities">{features.map(([label,method,path])=>{
    const route=report.routes.find(r=>r.path===path&&r.method===method);
    return <div className="settings-card" key={path} title={method+' '+path}><strong>{label}</strong>
     <small className={route?'online':'muted'}>{!route?'Нет в списке':route.context||route.conditions.length?'С условиями':'Доступно'}</small></div>;
   })}</div>
   <small>LANGAME может дополнительно проверить клуб и выбранный ПК. Проверка не отправляет команды.</small>
   <div className="section-heading"><strong>Методы · {visible.length} из {report.routes.length}</strong>
    <button className="secondary" onClick={()=>void copy()}>{copied?'Отчёт скопирован':'Скопировать отчёт'}</button></div>
   <textarea hidden readOnly aria-label="Отчёт для копирования" ref={output} rows={6} value={summary(report)}/>
   <input type="search" aria-label="Поиск методов LANGAME" placeholder="Метод, путь или право" value={filter} onChange={e=>setFilter(e.target.value)}/>
   <div className="lg-methods">{visible.map((r,i)=><div key={i}>
    <strong>{r.method}</strong><div><code>{r.path}</code><small>{r.name}</small></div>
    <small>{[...r.conditions,...r.context?['Проверка контекста']:[]].join(' · ')||'Без дополнительных условий'}</small>
   </div>)}{!visible.length&&<p>Методы не найдены</p>}</div>
  </>}
 </section>;
}
