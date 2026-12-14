import {ActionLink} from './PanelCard';
import {SelectField} from './WorkspaceUi';
import {useState} from 'react';
import {useResource,Metrics,date} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
interface Host {ip:string;hostname:string|null;reachable:boolean;ports:string[];deviceType:string;deviceModel?:string|null;nameSource:string;lastSeen:string}
interface Approval {id:string;ip:string;machine:string;channel:string;state:string;expiresAt:string;detail?:string}
interface Lan {enabled:boolean;state:string;networks:string[];lastCycle:string|null;hosts:Host[];approvals:Approval[]}
const pc=(h:Host)=>h.deviceType==='windows-candidate'||h.deviceType==='windows-workstation';
export function LanPanel(props:PageProps){
 const lan=useResource<Lan>('/lan',props,2000),[filter,setFilter]=useState(''),[scope,setScope]=useState('all');
 const hosts=lan.data?.hosts||[];
 const rows=hosts.filter(h=>(scope==='all'||(scope==='pc'?pc(h):!pc(h)))&&(!filter||h.ip===filter));
 return <div className="settings-stack"><section className="panel"><div className="section-heading"><div><h2>Обнаружение LAN</h2><p>{lan.data?.state||'Нет данных'} · {date(lan.data?.lastCycle)}</p><p>Диапазоны: {lan.data?.networks.join(' · ')||'—'}</p></div><span className={lan.data?.enabled?'online':'muted'} role="status">{lan.data?.enabled?'● Автоматическое наблюдение':'Обнаружение отключено'}</span></div>{lan.error&&<p role="alert">{lan.error}</p>}</section>
 <Metrics items={[{label:'Устройства',value:String(hosts.length)},{label:'Отвечают',value:String(hosts.filter(h=>h.reachable).length)},{label:'Кандидаты Windows',value:String(hosts.filter(pc).length)},{label:'Другие устройства',value:String(hosts.filter(h=>!pc(h)).length)}]}/>
 <section className="panel"><div className="toolbar"><SelectField label="Устройство" value={filter} disabled={!!lan.error} onChange={setFilter} options={[{value:'',label:'Все адреса'},...hosts.map(h=>({value:h.ip,label:(h.hostname?h.hostname+' · ':'')+h.ip,detail:h.reachable?h.ports.join(' / '):'Нет связи',disabled:!h.reachable}))]}/><select aria-label="Тип устройства" value={scope} onChange={e=>setScope(e.target.value)}><option value="all">Все устройства</option><option value="pc">Кандидаты Windows</option><option value="other">Другие устройства</option></select></div>
 {lan.loading?<p role="status">Загрузка…</p>:<div className="table-scroll"><table><thead><tr><th>IP / имя</th><th>Тип</th><th>Связь</th><th>Порты</th><th>Последний ответ</th><th>Действие</th></tr></thead><tbody>{rows.map(h=><tr key={h.ip}><td>{h.ip}<small className="cell-detail">{h.hostname||'Без имени'} · {h.nameSource}</small></td><td>{h.deviceType}<small className="cell-detail">{h.deviceModel}</small></td><td className={h.reachable?'online':'muted'}>{h.reachable?'Отвечает':'Нет свежего ответа'}</td><td>{h.ports.join(', ')||'—'}</td><td>{date(h.lastSeen)}</td><td>{pc(h)&&h.reachable&&!!h.hostname&&!lan.error&&lan.data?.enabled&&<ActionLink href={'#deployment?pc='+encodeURIComponent(h.ip)}>Развернуть</ActionLink>}</td></tr>)}</tbody></table>{!rows.length&&<p>Устройства не найдены.</p>}</div>}
</section>
</div>;
}
