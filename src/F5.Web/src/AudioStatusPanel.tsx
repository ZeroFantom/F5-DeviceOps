import {useState} from 'react';
import {writeAdmin,ApiError,messageOf} from './api';
import {useResource,date} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
interface Endpoint {muted:boolean;volume:number}
interface Status {enabled:boolean;state:string;at:string|null;output:Endpoint|null;microphone:Endpoint|null}
export function AudioStatusPanel(props:PageProps&{stationId:string}){
 const r=useResource<Status>(props.stationId?'/agents/'+encodeURIComponent(props.stationId)+'/audio-status':null,props,20000),s=r.data;
 const [busy,setBusy]=useState(false),[error,setError]=useState('');
 async function change(enabled:boolean){
  if(busy||!props.stationId||!window.confirm(enabled?'Включить передачу программного Mute и громкости? Уведомите гостей клуба. Звук и уровень сигнала не собираются.':'Отключить передачу и удалить последний снимок?'))return;
  setBusy(true);setError('');try{await writeAdmin('/agents/'+encodeURIComponent(props.stationId)+'/audio-status',props.session,{enabled,confirmed:true});r.refresh();}catch(e){if(e instanceof ApiError&&e.status===401)props.onExpire();else setError(messageOf(e));}finally{setBusy(false);}
 }
 function endpoint(title:string,e:Endpoint|null|undefined){return <div className="diagnostic-row"><strong>{title}</strong><p>{e==null?'Неизвестно / нет свежих данных':(e.muted?'Mute включён':'Mute выключен')+' · '+e.volume+'%'}</p></div>}
 return <section className="panel"><h3>Состояние гарнитуры</h3><p>Программный Mute стандартного выхода и микрофона связи. Физический переключатель без сообщения драйвера не определяется. Не собирает звук или уровень сигнала.</p>
 {r.error&&<p role="alert">{r.error}</p>}{error&&<p role="alert">{error}</p>}
 {s&&<><p>{!s.enabled?'Мониторинг выключен':s.state==='observed'?'Последний отчёт · '+date(s.at):'Нет свежего отчёта'}</p>{s.enabled&&<>{endpoint('Выход по умолчанию',s.output)}{endpoint('Микрофон связи по умолчанию',s.microphone)}</>}
 <button className="secondary" disabled={busy} onClick={()=>void change(!s.enabled)}>{s.enabled?'Отключить мониторинг':'Включить мониторинг Mute'}</button></>}
 </section>;
}
