import {useResource,date} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
interface Observation {observedAt:string;serviceScanComplete:boolean;products:{product:string;running:boolean}[];uwfCurrent:boolean|null;uwfNext:boolean|null}
interface Compatibility {id:string;name:string;serviceOnline:boolean;protection:string;guestSession:string;observation:Observation|null}
const names:Record<string,string>={langame:'LANGAME',gizmo:'Gizmo',ccboot:'CCBOOT'};
const protection:Record<string,string>={'uwf-enabled':'UWF включён','uwf-disabled-other-unknown':'UWF выключен; другие фильтры не проверены',unknown:'Неизвестно'};
const state=(v:boolean|null|undefined)=>v===true?'Включён':v===false?'Выключен':'Неизвестно';
export function ClubCompatibilityPanel(props:PageProps&{pcId:string}){
 const resource=useResource<Compatibility[]>('/station-compatibility',props,15000);
 const row=resource.error?null:resource.data?.find(x=>x.id===props.pcId),obs=row?.observation;
 return <section className="settings-card"><div className="section-heading"><div><h3>Совместимость с клубным ПО</h3><p>Наблюдения F5 Service, без изменения конфигурации.</p></div><button className="secondary" onClick={resource.refresh} disabled={resource.loading}>Обновить</button></div>
 {resource.error?<p role="alert">Не удалось получить свежие данные: {resource.error}</p>:resource.loading&&!row?<p role="status">Получаем наблюдения…</p>:null}
 <dl><dt>Защита диска</dt><dd>{protection[row?.protection||'unknown']||'Неизвестно'}</dd><dt>Клубный сеанс</dt><dd>Не подтверждён</dd><dt>UWF сейчас</dt><dd>{state(obs?.uwfCurrent)}</dd><dt>UWF после перезагрузки</dt><dd>{state(obs?.uwfNext)}</dd><dt>Последнее наблюдение</dt><dd>{date(obs?.observedAt)}</dd></dl>
 <h4>Признаки клубного ПО</h4>{obs?.products.length?<div className="account-list">{obs.products.map(p=><article key={p.product} className="diagnostic-row"><strong>{names[p.product]||p.product}</strong><p>{p.running?'Обнаружена работающая служба':'Найдена служба, работа не подтверждена'}</p></article>)}</div>:<p>{obs?.serviceScanComplete?'Службы с распознаваемыми именами не найдены.':'Нет полного свежего наблюдения служб.'}</p>}
 <p>Наличие службы не подтверждает технический режим, платную сессию или отсутствие другого фильтра заморозки.</p></section>;
}
