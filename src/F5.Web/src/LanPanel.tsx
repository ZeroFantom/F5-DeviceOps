import {useState} from 'react';
import {writeAdmin,ApiError,messageOf} from './api';
import {useResource,Metrics,date} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
interface Host {ip:string;hostname:string|null;reachable:boolean;ports:string[];deviceType:string;deviceModel?:string|null;nameSource:string;lastSeen:string}
interface Approval {id:string;ip:string;machine:string;channel:string;state:string;expiresAt:string;detail?:string}
interface Lan {enabled:boolean;state:string;networks:string[];lastCycle:string|null;hosts:Host[];approvals:Approval[]}
interface Club {name:string|null;conflict:boolean}
const pc=(h:Host)=>h.deviceType==='windows-candidate'||h.deviceType==='windows-workstation';
export function LanPanel(props:PageProps){
 const lan=useResource<Lan>('/lan',props,10000),club=useResource<Club>('/server-club',props),[filter,setFilter]=useState(''),[scope,setScope]=useState('all'),[busy,setBusy]=useState(false),[error,setError]=useState(''),[notice,setNotice]=useState('');
 const hosts=lan.data?.hosts||[];
 const rows=hosts.filter(h=>(scope==='all'||(scope==='pc'?pc(h):!pc(h)))&&[h.ip,h.hostname,h.deviceType,h.deviceModel,...h.ports].some(v=>v?.toLowerCase().includes(filter.toLowerCase())));
 async function run(action:()=>Promise<void>){if(busy)return;setBusy(true);setError('');setNotice('');try{await action();}catch(e){if(e instanceof ApiError&&e.status===401)props.onExpire();else setError(messageOf(e));}finally{setBusy(false);}}
 return <div className="settings-stack"><section className="panel"><div className="section-heading"><div><h2>Обнаружение LAN</h2><p>{lan.data?.state||'Нет данных'} · {date(lan.data?.lastCycle)}</p><p>Диапазоны: {lan.data?.networks.join(' · ')||'—'}</p></div><div className="toolbar"><button className="secondary" disabled={busy} onClick={lan.refresh}>Обновить</button><button disabled={busy||!lan.data?.enabled} onClick={()=>void run(async()=>{await writeAdmin('/lan/scan',props.session);setNotice('Запрос сканирования принят сервером.');lan.refresh();})}>Сканировать LAN</button></div></div>{lan.error&&<p role="alert">{lan.error}</p>}{club.error&&<p role="alert">{club.error}</p>}{error&&<p role="alert">{error}</p>}{notice&&<p role="status">{notice}</p>}</section>
 <Metrics items={[{label:'Устройства',value:String(hosts.length)},{label:'Отвечают',value:String(hosts.filter(h=>h.reachable).length)},{label:'Кандидаты Windows',value:String(hosts.filter(pc).length)},{label:'Другие устройства',value:String(hosts.filter(h=>!pc(h)).length)}]}/>
 <section className="panel"><div className="toolbar"><input aria-label="Поиск устройств" placeholder="IP, имя, порт…" value={filter} onChange={e=>setFilter(e.target.value)}/><select aria-label="Тип устройства" value={scope} onChange={e=>setScope(e.target.value)}><option value="all">Все устройства</option><option value="pc">Кандидаты Windows</option><option value="other">Другие устройства</option></select></div>
 {lan.loading?<p role="status">Загрузка…</p>:<div className="table-scroll"><table><thead><tr><th>IP / имя</th><th>Тип</th><th>Связь</th><th>Порты</th><th>Последний ответ</th><th>Действие</th></tr></thead><tbody>{rows.map(h=><tr key={h.ip}><td>{h.ip}<small className="cell-detail">{h.hostname||'Без имени'} · {h.nameSource}</small></td><td>{h.deviceType}<small className="cell-detail">{h.deviceModel}</small></td><td className={h.reachable?'online':'muted'}>{h.reachable?'Отвечает':'Нет свежего ответа'}</td><td>{h.ports.join(', ')||'—'}</td><td>{date(h.lastSeen)}</td><td>{pc(h)&&h.reachable&&<a className="action" href={'#deployment?pc='+encodeURIComponent(h.ip)}>Развернуть</a>}</td></tr>)}</tbody></table>{!rows.length&&<p>Устройства не найдены.</p>}</div>}
</section>
</div>;
}
