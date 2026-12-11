import {useState} from 'react';
import {useResource,date} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
interface Probe {state:string;at:string;stations?:{externalId:string;hostName:string|null;displayName:string|null}[]}
export function IntegrationsPanel(props:PageProps){
 const [enabled,setEnabled]=useState(false);
 const result=useResource<Probe>(enabled?'/integrations/smartshell':null,props);
 const p=result.data;
 return <div className="settings-stack"><section className="panel"><h2>Интеграции клубного ПО</h2><p>Интеграции только для чтения. Занятость и команды стороннего биллинга пока не определяются.</p><h3>SmartShell · инвентаризация</h3><p>URL API и токен настраиваются локально на сервере через переменные окружения. Токен не передаётся веб-панели.</p><button className="secondary" disabled={enabled&&result.loading} onClick={()=>enabled?result.refresh():setEnabled(true)}>Проверить подключение</button>{enabled&&result.loading&&<p role="status">Проверка…</p>}{result.error&&<p role="alert">{result.error}</p>}{p&&<p>{p.state==='read-ok'?'Список получен':p.state==='not-configured'?'Не настроено':'API недоступен'} · {date(p.at)}</p>}{p?.stations&&<div className="table-scroll"><table><thead><tr><th>Внешний ID</th><th>Название</th></tr></thead><tbody>{p.stations.map(s=><tr key={s.externalId}><td>{s.externalId}</td><td>{s.displayName||'—'}</td></tr>)}</tbody></table>{p.stations.length===0&&<p>API вернул пустой список.</p>}</div>}</section><section className="panel"><h3>Другие поставщики</h3>{['LANGAME','Gizmo','SENET','ggLeap','iCafeCloud','Smartlaunch','Geto','PICA'].map(name=><p key={name}>{name} · адаптер не реализован</p>)}</section></div>;
}
