import {useResource,date} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
interface Device {instance:string;kind:string;name:string;errorCode:number|null}
interface Presence {at:string|null;state:string;devices:Device[];changes:{at:string;kind:string;device:Device}[]}
const kinds:Record<string,string>={mouse:'Мышь',keyboard:'Клавиатура','audio-endpoint':'Аудиоустройство Windows'};
const changes:Record<string,string>={'newly-observed':'Появилось в инвентаризации','no-longer-observed':'Больше не наблюдается','present-after-gap':'Появилось после перерыва наблюдений','absent-after-gap':'Отсутствует после перерыва наблюдений','metadata-changed':'Изменились сведения'};
export function PeripheralPresencePanel(props:PageProps&{stationId:string}){
 const r=useResource<Presence>(props.stationId?'/agents/'+encodeURIComponent(props.stationId)+'/peripheral-presence':null,props,30000),p=r.data;
 return <section className="panel"><h3>Автоматическое наблюдение периферии</h3><p>Экземпляры PnP Windows, включая виртуальные устройства. Не являются физическими паспортами и не подтверждают уникальность между ПК. Время — момент получения наблюдения, не точное время подключения.</p>
 {r.error&&<p role="alert">{r.error}</p>}{r.loading?<p>Загрузка…</p>:!p||p.state==='unknown'?<p>Нет подтверждённого наблюдения от службы.</p>:<><p>{p.state==='stale'?'Данные устарели · текущее подключение неизвестно':'Последнее наблюдение'} · {date(p.at)}</p>
 {p.devices.map(d=><div className="diagnostic-row" key={d.instance}><strong>{kinds[d.kind]||d.kind} · {d.name}</strong><p>Экземпляр {d.instance.slice(0,12)} · {d.errorCode===null?'Код состояния неизвестен':d.errorCode===0?'PnP не сообщает ошибку':'Код ошибки PnP: '+d.errorCode}</p></div>)}{p.devices.length===0&&<p>В последнем снимке нет устройств указанных классов; это не доказывает физическое отсутствие всей периферии.</p>}
 <details><summary>Изменения наблюдений ({p.changes.length})</summary>{p.changes.slice().reverse().map((x,i)=><p key={i}>{date(x.at)} · {changes[x.kind]||x.kind} · {x.device.name} · {x.device.instance.slice(0,12)}</p>)}</details></>}
 </section>;
}
