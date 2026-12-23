import {Usb} from 'lucide-react';
import {DataTable} from './DataTable';
import {useResource,date} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
interface Device {instance:string;kind:string;name:string;errorCode:number|null}
interface Presence {at:string|null;state:string;devices:Device[];changes:{at:string;kind:string;device:Device}[]}
const kinds:Record<string,string>={monitor:'Монитор',mouse:'Мышь',keyboard:'Клавиатура','audio-endpoint':'Аудиоустройство'};
const changes:Record<string,string>={'newly-observed':'Обнаружено','no-longer-observed':'Больше не видно','present-after-gap':'Появилось после перерыва','absent-after-gap':'Отсутствует после перерыва','metadata-changed':'Изменились сведения'};
export function PeripheralPresencePanel(props:PageProps&{stationId:string}){
 const r=useResource<Presence>(props.stationId?'/agents/'+encodeURIComponent(props.stationId)+'/peripheral-presence':null,props,30000),p=r.data;
 return <section className="panel hw-panel hw-presence">
  <header className="hw-heading"><h3><Usb size={18} aria-hidden/>Наблюдения Windows</h3>
   {p?.at&&<small>{p.state==='stale'?'Данные устарели · ':''}{date(p.at)}</small>}
  </header>
  {r.error&&<p role="alert">{r.error}</p>}
  {r.loading?<small>Загрузка…</small>:!p||p.state==='unknown'?<small>Ожидаем отчёт службы</small>:<>
   {r.error||p.state!=='observed'?<small>Ожидаем свежий список устройств</small>:p.devices.length?<DataTable listOnly columns={['Устройство','Экземпляр','Статус PnP']}>
    {p.devices.map(d=><tr key={d.instance}>
     <td>{kinds[d.kind]||d.kind} · {d.name}</td><td><code>{d.instance.slice(0,12)}</code></td>
     <td><span className="monitor-status" data-tone={d.errorCode==null?undefined:d.errorCode===0?'ok':'urgent'}>
      {d.errorCode==null?'Неизвестно':d.errorCode===0?'В норме':'Ошибка '+d.errorCode}
     </span></td>
    </tr>)}
   </DataTable>:<small>На последнем снимке устройств нет</small>}
   {p.changes.length>0&&<details className="hw-expand"><summary>История наблюдений · {p.changes.length}</summary>
    <DataTable listOnly columns={['Устройство','Изменение','Время']}>
     {p.changes.slice().reverse().map((x,i)=><tr key={i}>
      <td>{x.device.name}<small>{x.device.instance.slice(0,12)}</small></td>
      <td>{changes[x.kind]||x.kind}</td><td>{date(x.at)}</td>
     </tr>)}
    </DataTable>
   </details>}
  </>}
 </section>;
}
