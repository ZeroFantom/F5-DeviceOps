import {useState} from 'react';
import {Pencil,Plus,RefreshCw,Trash2} from 'lucide-react';
import {Feedback,useMutation} from './AdminUi';
import {choices,FeatureSwitch,SelectField} from './WorkspaceUi';
import {date,useResource,type PageProps} from './TelemetryUi';
import {writeAdmin} from './api';

type Entry={game:string;name:string};
type Feed={game:string;names:string[];updated:string|null;failed:boolean};
type Policy={revision:number;useGitHub:boolean;manual:Entry[];feeds:Feed[]};
const games=choices([['cs2','CS2'],['dota2','Dota 2']]);
const title=(game:string)=>game==='cs2'?'CS2':'Dota 2';
const url='/download-rules';

export function DownloadRulesPanel(props:PageProps){
 const rules=useResource<Policy>(url,props,60000),m=useMutation(props);
 const [game,setGame]=useState('cs2'),[text,setText]=useState(''),[search,setSearch]=useState('');
 const [edit,setEdit]=useState<{index:number;revision:number}|null>(null);
 const policy=rules.data;
 if(!policy)return <p role="status">{rules.error||'Получаем списки…'}</p>;
 const {revision,manual,feeds,useGitHub}=policy;
 const locked=m.busy||rules.loading||!!rules.error;
 const matches=(name:string)=>name.toLowerCase().includes(search.trim().toLowerCase());
 function reset(){setText('');setEdit(null);}
 function save(names:Entry[],enabled:boolean,notice:string,clear=false){
  void m.run(async()=>{
   await writeAdmin<Policy>(url,props.session,{manual:names,useGitHub:enabled,revision:edit?.revision??revision});
   if(clear)reset();
   m.setNotice(notice);rules.refresh();
  });
 }
 function refresh(){
  void m.run(async()=>{
   const result=await writeAdmin<Policy>(url+'/refresh',props.session);
   m.setNotice(result.feeds.some(f=>f.failed)?'Не все источники доступны. Проверьте статус списков.':'Списки GitHub обновлены.');
   rules.refresh();
  });
 }
 const rows=manual.map((entry,index)=>({entry,index})).filter(x=>matches(x.entry.name));
 return <section className="panel download-policy">
  <div className="section-heading"><div><h2>Проверка загрузок на читы</h2>
   <p>Все ПК клуба · Agent обновляет правила раз в минуту. Совпадение имени вызывает уведомление без блокировки гостя.</p></div>
   <button className="secondary" disabled={m.busy||rules.loading} onClick={rules.refresh}>Обновить данные</button></div>
  <Feedback error={rules.error||m.error} notice={m.notice}/>
  <div className="download-policy-grid">
   <div className="settings-card">
    <div className="section-heading"><h3>Свои названия · {manual.length} / 200</h3></div>
    <form className="download-edit" onSubmit={e=>{
     e.preventDefault();
     if(locked||!text.trim())return;
     const item={name:text.trim(),game};
     save(edit?manual.map((n,i)=>i===edit.index?item:n):[...manual,item],useGitHub,edit?'Название изменено.':'Название добавлено.',true);
    }}>
     <SelectField label="Игра для проверки" value={game} options={games} onChange={setGame} disabled={locked}/>
     <input aria-label="Название чита" placeholder="Например, ClubTest.exe" value={text} onChange={e=>setText(e.target.value)} maxLength={72} required disabled={locked}/>
     <button disabled={locked||!text.trim()||(!edit&&manual.length>=200)}>{edit?'Сохранить':<><Plus size={15}/>Добавить</>}</button>
     {edit&&<button type="button" className="secondary" onClick={reset}>Отмена</button>}
    </form>
    <p>От 4 до 64 символов. Можно указать имя с расширением. Регистр и разделители не учитываются.</p>
    <input type="search" aria-label="Поиск по названиям читов" placeholder="Найти в обоих списках" value={search} onChange={e=>setSearch(e.target.value)}/>
    <div className="download-names">{rows.map(({entry,index})=><div key={index}>
     <span>{title(entry.game)}</span><strong>{entry.name}</strong>
     <button className="secondary" aria-label={'Изменить '+entry.name} disabled={locked||!!edit} onClick={()=>{
      setGame(entry.game);setText(entry.name);setEdit({index,revision});
     }}><Pencil size={15}/></button>
     <button className="secondary" aria-label={'Удалить '+entry.name} disabled={locked||!!edit} onClick={()=>{
      if(confirm('Удалить «'+entry.name+'» из своих названий?'))save(manual.filter((_,i)=>i!==index),useGitHub,'Название удалено.');
     }}><Trash2 size={15}/></button>
    </div>)}</div>
    {!rows.length&&<p>{manual.length?'Совпадений нет.':'Добавьте название для всех станций клуба.'}</p>}
   </div>
   <div className="settings-card">
    <div className="section-heading"><h3>Списки GitHub</h3>
     <FeatureSwitch label="Использовать списки GitHub" checked={useGitHub} disabled={locked||!!edit} onChange={enabled=>save(manual,enabled,enabled?'GitHub включён.':'GitHub отключён.')}/></div>
    <p>{useGitHub?'Проверка раз в сутки. При сбое повтор через 30 минут.':'Загрузка и применение списков GitHub приостановлены.'} Встроенные правила и свои названия действуют всегда.</p>
    {feeds.map(f=><div key={f.game} className="download-source">
     <strong>{title(f.game)} · {f.game==='cs2'?'MYTHIC-CHECKER':'ScumCheckerV2'}</strong>
     <small>{f.updated?'Получено '+date(f.updated):'Сохранённого списка пока нет'}</small>
     {f.failed&&<p role="status">{f.updated?'Ошибка обновления. Сохранена предыдущая версия.':'Не удалось получить список.'}</p>}
     <details open={search.trim()?true:undefined}><summary>Названия · {f.names.length}</summary>
      <div className="download-tags">{f.names.filter(matches).map(name=><span key={name}>{name}</span>)}</div>
     </details>
    </div>)}
    <button className="secondary" disabled={locked||!useGitHub} onClick={refresh}><RefreshCw size={15}/>{m.busy?'Выполняется…':'Обновить из GitHub'}</button>
   </div>
  </div>
 </section>;
}
