import {useEffect,useRef,useState} from 'react';
import {readAdmin,writeAdmin,ApiError,messageOf} from './api';
import type {Session} from './api';

interface Settings {revision:number;enabled:boolean;configured:boolean;canChange:boolean;provider:'local'}
export function AiSettingsPanel({session,onExpire}:{session:Session;onExpire:()=>void}){
 const [state,setState]=useState<Settings|null>(null),[busy,setBusy]=useState(false),[error,setError]=useState(''),[notice,setNotice]=useState('');
 const pending=useRef(false);
 useEffect(()=>{const c=new AbortController();let reading=false;
  async function load(){if(reading||pending.current)return;reading=true;try{const next=await readAdmin<Settings>('/diagnostics/ai-settings',session,c.signal);if(!c.signal.aborted&&!pending.current){setState(next);setError('');}}catch(e){if(!c.signal.aborted){setState(null);if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}}finally{reading=false;}}
  void load();const timer=window.setInterval(load,5000);return()=>{c.abort();clearInterval(timer);};
 },[session,onExpire]);
 async function change(){if(!state?.canChange||pending.current)return;
  const enabled=!state.enabled;
  if(!window.confirm(enabled?'Включить локальный Admin AI для администраторов клуба? Запросы будут обрабатываться моделью на сервере.':'Выключить Admin AI и отменить активный запрос?'))return;
  pending.current=true;setBusy(true);setError('');setNotice('');
  try{const next=await writeAdmin<Settings>('/diagnostics/ai-settings',session,{revision:state.revision,enabled,confirm:true});setState(next);setNotice(next.enabled?'Режим разрешён.':'Admin AI отключён.');}
  catch(e){setState(null);if(e instanceof ApiError&&e.status===401)onExpire();else setError(messageOf(e));}
  finally{pending.current=false;setBusy(false);}
 }
 return <div className="settings-stack"><section className="panel"><div className="section-heading"><div><h2>Admin AI</h2><p>Локальный диагностический помощник. По умолчанию отключён.</p></div></div>
 {state?<><article className="feature-card"><div className="feature-text"><strong>Разрешить Admin AI</strong><p>{state.canChange?'Включение и выключение доступно старшему администратору.':'Изменить режим может только старший администратор.'}</p></div><button type="button" className="feature-switch" role="switch" aria-label="Разрешить Admin AI" aria-checked={state.enabled} disabled={busy||!state.canChange} onClick={()=>void change()}><span/></button></article>
 <p role="status">{!state.enabled?'Отключён':state.configured?'Разрешён · модель указана, доступность не проверена':'Разрешён · требуется настройка модели на сервере'}</p></>:<p role="status">Настройки пока недоступны.</p>}
 <p>LM Studio устанавливается и настраивается вручную только на сервере клуба. Включение режима не устанавливает программы ни на сервер, ни на ПК администратора. Облачные AI-провайдеры не поддерживаются.</p>
 {error&&<p role="alert" className="feedback error">{error}</p>}{notice&&<p role="status">{notice}</p>}</section>
 <section className="panel"><h2>AI-поддержка на гостевых ПК</h2><p>Каждый администратор может отдельно включить или выключить AI-чат и виджет на выбранной станции. Новые станции получают выключенный режим. Подготовка локальной модели и LM Studio на Agent разрешена только после включения поддержки и входа гостя. Выключение отменяет подготовку, но не удаляет уже установленные компоненты.</p><a href="#stations">Перейти к рабочим станциям → Возможности → AI-чат и виджет</a></section></div>;
}
