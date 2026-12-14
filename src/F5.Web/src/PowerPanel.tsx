import {useState} from 'react';
import {readAdmin,writeAdmin,ApiError,messageOf} from './api';
import {useResource,date} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
interface Operation {id:string;at:string;action:string;origin:string;actor:string;reason:string;state:string}
interface Power {automaticConsole?:boolean;consoleUrl?:string|null;firmwareReady?:boolean;amtConfigured?:boolean;amtState?:string;amtActions?:string[];dashConfigured?:boolean;dashState?:string;dashActions?:string[];redfishConfigured?:boolean;redfishState?:string;redfishActions?:string[];ipmiConfigured?:boolean;ipmiState?:string;ipmiActions?:string[];wolConfigured:boolean;wolReady:boolean;atxConfigured:boolean;atxState:string;windowsOnline:boolean;history:Operation[]}
const labels:Record<string,string>={wake:'Wake-on-LAN · включить','atx-on':'ATX · включить','atx-off-hard':'ATX · принудительно выключить','atx-reset':'ATX · аппаратный Reset','amt-on':'AMT · включить','amt-off':'AMT · аварийно выключить','amt-reset':'AMT · аппаратный Reset','dash-on':'DASH · включить','dash-off':'DASH · аварийно выключить','dash-reset':'DASH · аппаратный Reset','redfish-on':'Redfish · включить','redfish-off':'Redfish · аварийно выключить','redfish-reset':'Redfish · аппаратный Reset','ipmi-on':'IPMI · включить','ipmi-off':'IPMI · аварийно выключить','ipmi-reset':'IPMI · аппаратный Reset'};
const states:Record<string,string>={'packet-sent':'Пакет отправлен','controller-acknowledged':'Контроллер подтвердил команду',dispatching:'Отправка начата; итог неизвестен',uncertain:'Итог неизвестен'};
const atx:Record<string,string>={on:'Индикатор питания включён',off:'Индикатор питания выключен',busy:'Контроллер занят',unavailable:'Контроллер недоступен','not-configured':'Не настроен'};
const amt:Record<string,string>={'not-configured':'Не настроен',unavailable:'Нет подтверждённого ответа',busy:'Опрос занят',unknown:'Неизвестно',on:'Включён',sleep:'Сон',hibernate:'Гибернация','off-hard':'Off (hard)','off-soft':'Off (soft)'};
export function PowerPanel(props:PageProps&{stationId:string;stationName:string}){
 const path='/agents/'+encodeURIComponent(props.stationId)+'/power-control',r=useResource<Power>(path,props),s=r.data;
 const [reason,setReason]=useState(''),[busy,setBusy]=useState(false),[message,setMessage]=useState('');
 const [consoleWindow,setConsoleWindow]=useState<{url:string;tab:Window}|null>(null);
 function openConsole(){
  if(!s?.consoleUrl)return;
  const url=new URL(s.consoleUrl);
  if(url.protocol!=='https:'||url.username||url.password||url.pathname!=='/'||url.search||url.hash)return;
  const tab=window.open('about:blank','_blank');
  if(!tab){setMessage('Разрешите открытие консоли в новой вкладке.');return;}
  tab.opener=null;tab.location.replace(url.href);setConsoleWindow({url:s.consoleUrl,tab});setMessage('');
 }
 async function enterFirmware(){
  if(busy||!consoleWindow||consoleWindow.tab.closed){setMessage('Сначала откройте консоль PiKVM.');return;}
  if(!window.confirm(props.stationName+' · Вы видите экран этой станции в PiKVM и проверили клавиатуру? Запросить у гостя перезагрузку в BIOS / UEFI?'))return;
  setBusy(true);setMessage('');
  try{
   const fresh=await readAdmin<Power>(path,props.session);
   if(consoleWindow.tab.closed||fresh.consoleUrl!==consoleWindow.url||!fresh.firmwareReady||fresh.atxState!=='on')throw Error('Связь с консолью или готовность UEFI не подтверждена.');
   const [job]=await writeAdmin<{status:string}[]>('/jobs/batch',props.session,{agentIds:[props.stationId],kind:'restart-firmware',confirmRestart:true});
   setMessage(job?.status==='queued'?'Запрос передан в очередь. Следите за экраном в PiKVM.':'Запрос отклонён · '+(job?.status||'нет ответа'));
   setConsoleWindow(null);
  }catch(e){if(e instanceof ApiError&&e.status===401)props.onExpire();else setMessage(messageOf(e));}
  finally{setBusy(false);r.refresh();}
 }
 async function run(action:string){
  const why=reason.trim();if(busy||!why||why.length>200)return;
  if(!window.confirm(props.stationName+' · '+labels[action]+'? '+(['atx-off-hard','atx-reset','amt-off','amt-reset','dash-off','dash-reset','redfish-off','redfish-reset','ipmi-off','ipmi-reset'].includes(action)?'Аварийное действие прерывает гостевую сессию и может привести к потере данных. Не используйте вместо обычной перезагрузки.':'Выполнить один раз?')))return;
  setBusy(true);setMessage('');
  try{
   const requestId=Array.from(crypto.getRandomValues(new Uint8Array(16)),x=>x.toString(16).padStart(2,'0')).join('');
   const o=await writeAdmin<Operation>(path,props.session,{requestId,action,reason:why,confirmed:true});
   setMessage((states[o.state]||o.state)+'. Проверьте состояние питания и загрузку Windows; автоматически не повторяется.');r.refresh();
  }catch(e){if(e instanceof ApiError&&e.status===401)props.onExpire();else setMessage(messageOf(e)+' · проверьте журнал перед повтором.');r.refresh();}
  finally{setBusy(false);}
 }
 return <div><h3>Аппаратное управление питанием</h3><p>Команды выполняет сервер клуба независимо от агента. Нет связи с Windows ≠ ПК выключен.</p>
 {r.error&&<p role="alert">{r.error}</p>}{s&&<><section className="settings-card"><h3>Удалённый BIOS / UEFI</h3>
 {s.automaticConsole&&<p>Консоль PiKVM назначена по имени ПК. Для управления питанием ATX нужна привязка по ID.</p>}
 <p>{!s.atxConfigured?'Для доступа после перезагрузки подключите аппаратную консоль PiKVM и привяжите её к этой станции.':!s.consoleUrl?'Контроллер не отвечает. Проверьте подключение PiKVM.':!s.firmwareReady?'Консоль доступна. Служба пока не подтвердила возможность входа в UEFI.':'Откройте консоль и проверьте изображение и клавиатуру перед перезагрузкой.'}</p>
 <div className="toolbar"><button className="secondary" disabled={busy||!s.consoleUrl} onClick={openConsole}>Открыть PiKVM</button>
 <button disabled={busy||!s.firmwareReady||s.atxState!=='on'||!s.consoleUrl||consoleWindow?.url!==s.consoleUrl} onClick={()=>void enterFirmware()}>Перезагрузить в BIOS</button></div>
 </section><p>WoL: {s.wolReady?'Маршрут настроен (пробуждение не проверено)':s.wolConfigured?'Нет локального маршрута':'Не настроен'} · ATX: {atx[s.atxState]||s.atxState} · Windows: {s.windowsOnline?'На связи':'Нет связи'}</p>
 <p>Intel AMT: {amt[s.amtState||'not-configured']||'Неизвестно'} · Список доступных переходов определяется контроллером при запросе. Активные операции требуют отдельного разрешения на сервере.</p>
 <p>AMD DASH: {amt[s.dashState||'not-configured']||'Неизвестно'} · Экспериментальное управление, только явно разрешённые переходы.</p>
 <p>Redfish: {({'on':'Включён','off':'Выключен','powering-on':'Включается','powering-off':'Выключается'} as Record<string,string>)[s.redfishState||'']||amt[s.redfishState||'not-configured']||'Неизвестно'} · управление при явном разрешении контроллера.</p>
 <p>IPMI: {({'on':'Включён','off':'Выключен'} as Record<string,string>)[s.ipmiState||'']||amt[s.ipmiState||'not-configured']||'Неизвестно'} · экспериментальное управление (Linux или Windows с доверенным ipmitool; явное разрешение).</p>
 <label>Причина операции <input maxLength={200} value={reason} onChange={e=>setReason(e.target.value)}/></label>
 <div className="toolbar">{Object.entries(labels).map(([k,v])=><button key={k} className="secondary" disabled={busy||!reason.trim()||s.automaticConsole&&k.startsWith("atx-")||(k.startsWith('ipmi-')?!s.ipmiActions?.includes(k):k.startsWith('redfish-')?!s.redfishActions?.includes(k):k.startsWith('dash-')?!s.dashActions?.includes(k):k.startsWith('amt-')?!s.amtActions?.includes(k):k==='wake'?!s.wolReady:k==='atx-on'?s.atxState!=='off':s.atxState!=='on')} onClick={()=>void run(k)}>{v}</button>)}<button className="secondary" disabled={busy} onClick={r.refresh}>Проверить состояние</button></div>
 <p>Для обычной перезагрузки используйте существующую команду с подтверждением гостя. ATX — аварийное управление, не штатное завершение Windows.</p>
 <details><summary>Журнал питания ({s.history.length})</summary>{s.history.slice().reverse().map(o=><p key={o.id}>{date(o.at)} · {labels[o.action]||o.action} · {states[o.state]||o.state} · {o.origin} / {o.actor} · {o.reason}</p>)}</details></>}
 {message&&<p role="status">{message}</p>}</div>;
}
