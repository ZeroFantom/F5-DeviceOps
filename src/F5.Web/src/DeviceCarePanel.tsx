import {useState} from 'react';
import {writeAdmin,ApiError,messageOf} from './api';
import {useResource,number,type Station,type PageProps} from './TelemetryUi';
import {peripheralLabels} from './PeripheralFindings';

type Alert={control:string;priority:'urgent'|'planned';reason:string;evidence:number};
type Metric={control:string;observations:number;down:number;affectedMinutes:number};
interface StationUse {id:string;name:string;enabled:boolean;samples:number;controls:Metric[];alerts:Alert[]}
const labels:Record<string,string>={...peripheralLabels,'mouse-left':'Левая кнопка мыши','mouse-right':'Правая кнопка мыши','mouse-middle':'Средняя кнопка мыши','mouse-side1':'Боковая кнопка 1','mouse-side2':'Боковая кнопка 2','key-space':'Пробел','key-shift':'Shift','key-ctrl':'Ctrl','key-esc':'Esc','key-tab':'Tab',mic:'Микрофон',microphone:'Микрофон',peripheral:'Периферия'};
function label(control:string){
 const key=control.replace(/^test-/,'');
 return labels[key]??(key.startsWith('pnp-')?'Устройство Windows':key);
}
export function DeviceCarePanel(props:PageProps&{stationId?:string}){
 const fleet=useResource<Station[]>('/agents',props,10000);
 const available=(id:string)=>!fleet.error&&fleet.data?.some(s=>s.id===id&&s.online);
 const report=useResource<StationUse[]>('/device-care',props,60000);
 const [selected,setSelected]=useState(''),[busy,setBusy]=useState(false),[error,setError]=useState('');
 const stations=report.data??[],id=props.stationId||selected;
 const pc=stations.find(s=>s.id===id);
 const alerts=(props.stationId?stations.filter(s=>s.id===props.stationId):stations).flatMap(s=>s.alerts.map(a=>({...a,station:s})))
  .sort((a,b)=>Number(b.priority==='urgent')-Number(a.priority==='urgent')||b.evidence-a.evidence);
 async function change(path:string,body:unknown){
  if(busy)return;setBusy(true);setError('');
  try{await writeAdmin(path,props.session,body);report.refresh();}
  catch(e){if(e instanceof ApiError&&e.status===401)props.onExpire();else setError(e instanceof ApiError&&e.status===409?'Поступили новые данные. Проверьте обновлённое предупреждение.':messageOf(e));report.refresh();}
  finally{setBusy(false);}
 }
 return <section className="panel"><div className="section-heading"><div><h2>Проверка устройств за 24 часа</h2><p>Общая очередь по станциям за скользящие сутки. У каждой записи есть причина и время последнего признака.</p></div><button type="button" className="secondary" onClick={report.refresh}>Обновить очередь</button></div>
 {report.error||error?<p role="alert">{error||report.error}</p>:null}
 {report.data&&(!alerts.length?<p>Предупреждений за сутки нет.</p>:<div className="table-scroll"><table><thead><tr><th>Приоритет</th><th>Станция</th><th>Что проверить</th><th>Последний признак</th><th></th></tr></thead><tbody>
 {alerts.map(a=><tr key={a.station.id+a.control}><td><strong>{a.priority==='urgent'?'Срочно':'Планово'}</strong></td><td>{a.station.name}</td><td><strong>{label(a.control)}</strong><p>{a.reason}</p></td><td>{new Date(a.evidence).toLocaleString('ru-RU')}</td><td><button type="button" className="secondary" disabled={busy} onClick={()=>void change('/agents/'+a.station.id+'/device-care/dismiss',{control:a.control,evidence:a.evidence})}>Снять предупреждение</button></td></tr>)}</tbody></table></div>)}
 <details><summary>Наблюдения и настройки по ПК</summary>
 {!props.stationId&&<label>Станция наблюдения<select value={id} onChange={e=>setSelected(e.target.value)}><option value="">Выберите ПК</option>{stations.map(s=><option key={s.id} value={s.id} disabled={!available(s.id)}>{s.name}</option>)}</select></label>}
 {pc&&<><p>{pc.name} · игровое время с наблюдениями ≈ {number(pc.samples/12)} мин.</p>
 <label><input type="checkbox" checked={pc.enabled} disabled={busy||report.loading||!available(pc.id)||!!report.error} onChange={e=>void change('/agents/'+pc.id+'/device-use',{enabled:e.target.checked})}/> Считать использование в играх на этой станции</label>
 <p>Раз в пять секунд Agent проверяет фиксированные кнопки мыши и служебные клавиши в поддерживаемых играх. Для микрофона проверяется доступность входа. На сервер поступают только минутные суммы. Отключение удаляет собранные показатели станции.</p>
 {pc.controls.length>0&&<div className="table-scroll"><table><thead><tr><th>Устройство или клавиша</th><th>Что наблюдалось</th></tr></thead><tbody>{pc.controls.map(m=><tr key={m.control}><td>{label(m.control)}</td><td>{m.control==='microphone'?'Вход недоступен в '+m.down+' из '+m.observations+' проверенных минут':'Нажато в '+m.down+' из '+m.observations+' замеров'}</td></tr>)}</tbody></table></div>}</>}
 </details></section>;
}
