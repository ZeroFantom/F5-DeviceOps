import {SelectField} from './WorkspaceUi';
import {useState} from 'react';
import {useResource,Metrics,date} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
interface Operation {id:string;kind:string;stage:string;percent:number|null;status:string;updated:string}
const statuses:Record<string,string>={running:'Выполняется',completed:'Завершено',failed:'Ошибка',unknown:'Исход неизвестен'};
const kinds:Record<string,string>={'remote-deployment':'Удалённое развёртывание','storage-init':'Настройка NAS','storage-browse':'Чтение каталога','storage-mkdir':'Создание папки','storage-upload':'Загрузка файла','storage-download':'Скачивание файла'};
export function OperationsPanel(props:PageProps){
 const [status,setStatus]=useState(''),[query,setQuery]=useState(''),[limit,setLimit]=useState(100);
 const data=useResource<Operation[]>('/operations?'+new URLSearchParams({limit:String(limit),...(status?{status}:{})}),props,5000);
 const rows=data.data||[],visible=rows.filter(x=>[x.kind,kinds[x.kind]||'',x.stage,x.id].some(v=>v.toLowerCase().includes(query.toLowerCase())));
 return <div className="settings-stack"><Metrics items={Object.entries(statuses).map(([k,label])=>({label,value:data.data?String(rows.filter(x=>x.status===k).length):'—',detail:'В текущей выборке'}))}/><section className="panel"><div className="section-heading"><div><h2>Операции сервера</h2><p>Журнал операций. Не является очередью повторного запуска.</p></div><button className="secondary" onClick={data.refresh}>Обновить</button></div><div className="toolbar"><input aria-label="Поиск операций" placeholder="Тип, этап или ID" value={query} onChange={e=>setQuery(e.target.value)}/><SelectField label="Статус" value={status} onChange={setStatus} options={[{value:'',label:'Все статусы'},...Object.entries(statuses).map(([value,label])=>({value,label}))]}/><SelectField label="Лимит" value={String(limit)} onChange={v=>setLimit(Number(v))} options={[50,100,200].map(n=>({value:String(n),label:String(n)}))}/></div>{data.error&&<p role="alert">{data.error}</p>}{data.loading?<p role="status">Загрузка…</p>:visible.length?visible.map(x=><article className="diagnostic-row" key={x.id}><div className="section-heading"><strong>{kinds[x.kind]||x.kind}</strong><span>{statuses[x.status]||x.status}</span></div><p>{x.stage} · {date(x.updated)}</p>{x.status==='running'&&<progress aria-label="Прогресс операции" max={100} value={x.percent??undefined}/>}<small className="cell-detail">{x.id}</small></article>):<p>Нет операций по фильтру.</p>}</section></div>;
}
