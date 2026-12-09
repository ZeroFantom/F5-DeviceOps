import {BootstrapPanel} from './BootstrapPanel';
import {RemoteDeploymentPanel} from './RemoteDeploymentPanel';
import {useEffect,useRef,useState} from 'react';
import {writeAdmin} from './api';
import {useResource,StationSelect,date} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
import {useMutation,Feedback} from './AdminUi';
interface Club {name:string|null;conflict:boolean;existingClubs?:string[]}
interface Remote {ready:boolean;version:string;sshReady:boolean;updaterFingerprint?:string|null;updaterKeyError?:string|null;clubPolicy?:{club:string;agentUser:string;sshAdmin:string}|null}
interface Acceptance {id:string;name:string;club:string;expectedVersion:string;checkedAt:string;state:string;checks:{key:string;state:string;detail:string}[]}
interface Enrollment {machine:string;name:string;club:string;id:string;token:string;serviceToken:string}
const local=['localhost','127.0.0.1','[::1]'].includes(location.hostname);
export function DeploymentPanel(props:PageProps){
 const club=useResource<Club>('/server-club',props,5000),remote=useResource<Remote>('/deployment/remote',props,5000),fleet=useResource<Station[]>('/agents',props),m=useMutation(props);
 const [mode,setMode]=useState<'bootstrap'|'remote'|'manual'|'acceptance'>('remote');
 const [name,setName]=useState(''),[machines,setMachines]=useState(''),[lab,setLab]=useState(false),[id,setId]=useState(''),[results,setResults]=useState<Enrollment[]>([]);
 const generation=useRef(0),credentials=useRef<Enrollment[]>([]);
 useEffect(()=>()=>{generation.current++;credentials.current=[];},[]);
 const acceptance=useResource<Acceptance>(id?'/deployment/acceptance/'+encodeURIComponent(id):null,props);
 const allowed=location.protocol==='https:'||(local&&lab);
 function clear(){if(results.length&&!window.confirm('Очистить выданные файлы? Токены больше нельзя будет получить из этой формы.'))return;generation.current++;credentials.current=[];setResults([]);}
 async function enroll(){if(!club.data?.name||club.data.conflict||!allowed||results.length)return;
  const rows=machines.split(/\r?\n/).map(x=>x.trim()).filter(Boolean).map(x=>{const [machine,name]=x.split(';');return {machine:machine.trim(),name:(name||machine).trim(),club:club.data!.name};});
  if(!rows.length||rows.length>100||rows.some(r=>!/^[A-Za-z0-9][A-Za-z0-9-]{0,14}$/.test(r.machine)||!r.name||r.name.length>80)||new Set(rows.map(r=>r.machine.toLowerCase())).size!==rows.length){m.setError('Проверьте уникальные имена Windows и названия ПК (1–100).');return;}
  if(!window.confirm('Зарегистрировать '+rows.length+' ПК в клубе '+club.data.name+'?'))return;
  const request=++generation.current;
  await m.run(async()=>{const created=await writeAdmin<Enrollment[]>('/deployment/enroll',props.session,rows);if(request!==generation.current)return;credentials.current=created;setResults(created.map(x=>({...x,token:'',serviceToken:''})));m.setNotice('Регистрация завершена. Сохраните оба файла для каждого ПК.');fleet.refresh();});
 }
 function download(machine:string,role:'agent'|'service'){
  if(!allowed)return;const r=credentials.current.find(x=>x.machine===machine);if(!r)return;
  const file={schema:1,role,machine:r.machine,server:location.origin,id:r.id,token:role==='agent'?r.token:r.serviceToken,allowInsecureLab:location.protocol!=='https:'&&lab};
  const url=URL.createObjectURL(new Blob([JSON.stringify(file,null,2)],{type:'application/json'}));const a=document.createElement('a');a.href=url;a.download=r.machine+'.'+role+'.enrollment.json';a.click();window.setTimeout(()=>URL.revokeObjectURL(url),1000);
 }
 return <div className="settings-stack"><section className="panel"><div className="section-heading"><div><h2>Развёртывание F5</h2><p>Клуб: {club.data?.name||'не выбран'}</p></div><span className="muted">Автоматическое обновление состояния</span></div><Feedback error={club.error||remote.error||fleet.error||m.error} notice={m.notice}/>
 {club.data?.conflict&&<p role="alert">Конфликт настроек клуба. Проверьте зарегистрированные станции и название клуба.</p>}
 {club.data&&!club.data.name&&!club.data.conflict&&<form className="settings-form" onSubmit={e=>{e.preventDefault();if(!name.trim()||!window.confirm('Закрепить сервер за клубом '+name.trim()+'?'))return;void m.run(async()=>{await writeAdmin('/server-club',props.session,{name:name.trim(),confirm:true});club.refresh();});}}><label>Название клуба<input required maxLength={80} value={name} onChange={e=>setName(e.target.value)} disabled={m.busy}/></label><button disabled={m.busy}>Подтвердить клуб</button></form>}
 <div className="settings-columns"><article className="settings-card"><h3>Серверный комплект</h3><span className={remote.data?.ready?'online':'muted'}>{remote.data?.ready?'Готов':'Не готов'}</span><p>Версия: {remote.data?.version||'—'}</p><p>WinRM HTTPS · {remote.data?.sshReady?'SSH готов':'SSH не готов'}</p></article><article className="settings-card"><h3>Доверие обновлений</h3><code className="break-code">{remote.data?.updaterFingerprint||'Ключ не настроен'}</code>{remote.data?.updaterKeyError&&<p role="alert">{remote.data.updaterKeyError}</p>}<p>Политика клуба: {remote.data?.clubPolicy?.club||'не настроена'}</p><button className="secondary" onClick={()=>setMode('bootstrap')}>Настроить политику</button></article></div></section>
 <div className="deployment-modes" aria-label="Способ установки">{([["bootstrap","Первое подключение","Для ПК без готового канала управления"],["remote","Удалённая установка","WinRM / SSH · уже настроенный канал"],["manual","Ручная регистрация","Индивидуальные файлы агента и службы"],["acceptance","Приёмка","Проверить подключение и версию"]] as const).map(([key,title,detail],i)=><button type="button" className="mode-card" key={key} aria-pressed={mode===key} onClick={()=>setMode(key)}><span className="mode-index">{String(i+1).padStart(2,'0')}</span><strong>{title}</strong><small>{detail}</small></button>)}</div>{mode==='bootstrap'&&<BootstrapPanel {...props} club={club.data?.name&&!club.data.conflict?club.data.name:''}/>}<div hidden={mode!=='manual'}><section className="panel settings-form"><h3>Ручная регистрация рабочих станций</h3><p>Одна строка на ПК: имя Windows;отображаемое имя. Сохраните два файла, передайте их защищённым способом на соответствующий ПК, установите службу через F5 Agent → Обслуживание и импортируйте файл агента в обычном сеансе. Файлы содержат секретные токены.</p>{local&&location.protocol!=='https:'&&<label className="check-label"><input type="checkbox" checked={lab} disabled={m.busy||!!results.length} onChange={e=>setLab(e.target.checked)}/>Изолированный localhost-стенд</label>}
 {!allowed&&<p role="alert">Для выдачи файлов регистрации требуется доверенный HTTPS. Публичный IP не нужен.</p>}<label>Список ПК<textarea rows={6} placeholder={'PC-01;Игровой 01\nPC-02;Игровой 02'} value={machines} onChange={e=>setMachines(e.target.value)} disabled={m.busy||!!results.length}/></label><button disabled={m.busy||!allowed||!club.data?.name||club.data.conflict||!!results.length} onClick={()=>void enroll()}>Зарегистрировать ПК</button>
 {!!results.length&&<div className="settings-card"><p>Сохраните файлы в защищённом месте. После очистки списка токены не будут доступны.</p>{results.map(r=><div className="diagnostic-row" key={r.id}><strong>{r.machine} · {r.name}</strong><div className="toolbar"><button className="secondary" onClick={()=>download(r.machine,'agent')}>Файл агента</button><button className="secondary" onClick={()=>download(r.machine,'service')}>Файл службы</button></div></div>)}<button className="secondary" onClick={clear}>Очистить выданные файлы</button></div>}</section>
 </div>{mode==='remote'&&<RemoteDeploymentPanel {...props}/>}<section hidden={mode!=='acceptance'} className="panel"><h3>Приёмка установки</h3><div className="toolbar"><StationSelect stations={fleet.data||[]} value={id} onChange={setId}/><button className="secondary" disabled={!id} onClick={acceptance.refresh}>Проверить</button></div><Feedback error={acceptance.error}/>{acceptance.data&&<><p>{acceptance.data.name} · ожидается v{acceptance.data.expectedVersion} · {acceptance.data.state} · {date(acceptance.data.checkedAt)}</p>{acceptance.data.checks.map((c,i)=><div key={i} className="diagnostic-row"><strong>{c.key} · {c.state}</strong><p>{c.detail}</p></div>)}</>}<a href="#network">Обнаружение LAN</a></section></div>;
}
