import {SelectField} from './WorkspaceUi';
import {useEffect,useRef,useState} from 'react';
import {writeAdmin} from './api';
import {useResource,date} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
import {useMutation,Feedback,BlockReason} from './AdminUi';
interface Host {ip:string;hostname:string|null;nameSource:string;reachable:boolean;deviceType:string;ports:string[];checkedAt:string}
interface Plan {id:string;ip:string;machine:string;club:string;channel:string;state:string;expiresAt:string;agentId?:string|null;detail?:string}
interface Remote {ready:boolean;networkOrigin?:string|null;version:string;sshReady:boolean;sshTrusted:string[];updaterFingerprint?:string|null;clubPolicy?:{club:string;agentUser:string;sshAdmin:string}|null}
interface Preflight {ip:string;hostname:string;checkedAt:string;winRm:string;ssh:string;wmi:string;smb:string;deviceType:string}
interface Result {id:string;state:string;detail:string}
interface Club {name:string|null;conflict:boolean}
interface Operation {id:string;stage:string;status:string;percent:number|null}
const localAdmin=['localhost','127.0.0.1','[::1]'].includes(location.hostname);
export function RemoteDeploymentPanel(props:PageProps){
 const lan=useResource<{hosts:Host[];approvals:Plan[];enabled:boolean;state:string;lastCycle:string|null}>('/lan',props,2000),remote=useResource<Remote>('/deployment/remote',props,15000),m=useMutation(props),club=useResource<Club>('/server-club',props),operations=useResource<Operation[]>('/operations?limit=100',props,3000);
 const [selected,setSelected]=useState(''),[preflight,setPreflight]=useState<Preflight|null>(null),[policy,setPolicy]=useState(true),[updater,setUpdater]=useState(false),[agentUser,setAgentUser]=useState(''),[ip,setIp]=useState(()=>new URLSearchParams(location.hash.split('?')[1]||'').get('pc')||''),[transport,setTransport]=useState('');
 const user=useRef<HTMLInputElement>(null),password=useRef<HTMLInputElement>(null);
 const secure=location.protocol==='https:'&&!localAdmin||localAdmin&&!!remote.data?.networkOrigin;
 const plans=lan.data?.approvals||[],plan=plans.find(p=>p.id===selected)||plans.find(p=>p.ip===ip&&['running','review'].includes(p.state)),host=lan.data?.hosts.find(h=>h.ip===(plan?.ip||ip)),r=remote.data;
 const candidates=(lan.data?.hosts||[]).filter(h=>h.reachable&&['windows-workstation','windows-candidate'].includes(h.deviceType));
 const available=!!lan.data?.enabled&&!lan.error&&!!host?.reachable&&!!host.hostname&&['windows-workstation','windows-candidate'].includes(host.deviceType);
 const fresh=available&&!!host&&(host.nameSource==='dns'||(plan?.channel||transport)==='SSH'&&host.nameSource==='netbios');
 useEffect(()=>{if(host&&!transport&&!selected)setTransport(host.nameSource==='dns'&&host.ports.includes('WinRM HTTPS')?'WinRM HTTPS':host.ports.includes('SSH')?'SSH':'');},[host,transport,selected]);
 const existing=host&&plans.find(p=>p.ip===host.ip&&(p.state==='running'||p.state==='review'||p.state==='approved'&&Date.parse(p.expiresAt)>Date.now()));
 const op=operations.data?.find(x=>x.id===plan?.id);
 const activeChannel=plan?.channel||transport,ssh=activeChannel==='SSH',eligible=!!plan&&plan.state==='approved'&&Date.parse(plan.expiresAt)>Date.now()&&fresh&&!!host?.hostname&&host.hostname.split('.')[0].toLowerCase()===plan.machine.toLowerCase()&&host.ports.includes(plan.channel)&&['SSH','WinRM HTTPS'].includes(plan.channel);
 const trusted=!!r?.ready&&(!ssh||r.sshReady&&!!host&&r.sshTrusted.includes(host.ip)&&!!r.clubPolicy);
 const direct=!!host&&fresh&&!plan&&!existing&&!!club.data?.name&&!club.data.conflict&&['SSH','WinRM HTTPS'].includes(transport)&&host.ports.includes(transport);
 const valid=secure&&(eligible||direct)&&trusted&&!lan.error&&!remote.error&&preflight?.deviceType!=='windows-server';
 const deployReason=m.busy?'Выполняется запрос.':!secure?'Требуется доверенный HTTPS.':lan.error||remote.error?'Нет актуальных данных LAN или сервера.':!fresh?'Не подтверждено имя или доступность станции.':preflight?.deviceType==='windows-server'?'Установка на Windows Server запрещена.':!activeChannel?'Выберите канал подключения.':!trusted?(!r?.ready?'Сервер не подтвердил готовность удалённой установки.':'Не подтверждены политика и SSH-ключ станции.'):!eligible&&!direct?'План просрочен, уже выполняется или не подтверждён клуб/канал.':null;
 function choose(h:Host){const p=plans.find(p=>p.ip===h.ip&&(p.state==='running'||p.state==='review'||p.state==='approved'&&Date.parse(p.expiresAt)>Date.now()));select(p?.id||'');setIp(h.ip);setTransport(p?.channel||(h.nameSource==='dns'&&h.ports.includes('WinRM HTTPS')?'WinRM HTTPS':h.ports.includes('SSH')?'SSH':''));}
 function select(id:string){if(user.current)user.current.value='';if(password.current)password.current.value='';setSelected(id);setPreflight(null);setPolicy(true);setUpdater(false);setAgentUser('');}
 async function check(){if(!host?.hostname||!fresh||!secure||!window.confirm('Проверить каналы управления '+host.hostname+' · '+host.ip+' без установки?'))return;
  await m.run(async()=>{setPreflight(await writeAdmin<Preflight>('/deployment/preflight',props.session,{ip:host.ip,hostname:host.hostname,confirmed:true}));lan.refresh();});
 }
 async function execute(){if(!valid||!host?.hostname)return;
  const username=ssh?'':user.current?.value.trim()||'',secret=ssh?'':password.current?.value||'',useClubPolicy=ssh||policy&&!!r?.clubPolicy,account=useClubPolicy?'':agentUser.trim(),fingerprint=!ssh&&updater?r?.updaterFingerprint:null;
  if(Boolean(username)!==Boolean(secret)){m.setError(username?'Введите пароль Windows либо оставьте оба поля пустыми для Kerberos.':'Введите пользователя Windows либо оставьте оба поля пустыми для Kerberos.');(username?password.current:user.current)?.focus();return;}
  if(!useClubPolicy&&!/^[A-Za-z0-9][A-Za-z0-9_.-]{0,19}$/.test(account)){m.setError('Пользователь агента: 1–20 символов, латинские буквы, цифры, точка, дефис или подчёркивание; первый символ — буква или цифра.');return;}
  const machine=host.hostname.split('.')[0];if(!/^[A-Za-z0-9][A-Za-z0-9-]{0,14}$/.test(machine)){m.setError('Некорректное имя Windows.');return;}
  if(!window.confirm('Установить F5 на '+machine+' ('+host.ip+') по '+activeChannel+'? Убедитесь, что ПК свободен.'))return;
  if(fingerprint&&!window.confirm('Подтвердите доверенный отпечаток ключа: '+fingerprint))return;
  if(user.current)user.current.value='';if(password.current)password.current.value='';
  await m.run(async()=>{try{const request={hostname:host.hostname,username,password:secret,confirmed:true,agentUser:account||null,updaterFingerprint:fingerprint||null,useClubPolicy};const result=plan?await writeAdmin<Result>('/lan/approvals/'+encodeURIComponent(plan.id)+'/execute',props.session,request):await writeAdmin<Result>('/deployment/remote/execute',props.session,{ip:host.ip,club:club.data!.name,channel:activeChannel,request});setSelected(result.id);if(result.state==='completed')m.setNotice(result.detail);else m.setError(result.detail);}finally{lan.refresh();}});
 }
 return <section className="panel settings-form"><div className="section-heading"><div><h2>Удалённая установка</h2><p>Установка Agent и Service без регистрационных файлов через доверенный WinRM HTTPS или SSH. Выберите обнаруженный ПК.</p></div><span className={lan.data?.enabled?'online':'muted'} role="status">{lan.data?.enabled?'● Автообнаружение':'LAN отключено'}</span></div>
 <Feedback error={lan.error||remote.error||club.error||m.error} notice={m.notice}/>{!secure&&<p role="alert">Откройте панель по доверенному сетевому HTTPS. Публичный IP не нужен.</p>}
 <div className="wizard-next"><span className="eyebrow">01 / ВЫБОР ПК</span><h3>Выберите компьютер</h3><div className="toolbar">
 <SelectField label="ПК для установки" value={host?.ip||''} disabled={m.busy||!!lan.error||!lan.data?.enabled} onChange={value=>{
  const candidate=candidates.find(h=>h.ip===value);
  if(candidate)choose(candidate);else{select('');setIp('');setTransport('');}
 }} options={[{value:'',label:'Выберите ПК'},...candidates.map(h=>({
   value:h.ip,label:(h.hostname?h.hostname+' · ':'')+h.ip,
   detail:h.ports.filter(c=>c==='SSH'||c==='WinRM HTTPS').join(' / ')||'Нет канала установки',
   disabled:!h.hostname||!(h.nameSource==='dns'&&h.ports.includes('WinRM HTTPS')||['dns','netbios'].includes(h.nameSource)&&h.ports.includes('SSH'))
 }))]}/>
 <small>{lan.data?.state||'Поиск устройств…'} · {date(lan.data?.lastCycle)}</small></div>
 {!candidates.length&&<p>Нет доступных Windows-ПК. Список обновляется автоматически.</p>}
 <details><summary>История установок</summary><label>План<select value={selected} disabled={m.busy} onChange={e=>{select(e.target.value);setIp('');}}><option value="">Выберите установку</option>{plans.map(p=><option key={p.id} value={p.id}>{p.machine} · {p.channel} · {p.state}</option>)}</select></label></details></div>
 {host&&!plan&&<div className="settings-card settings-form"><span className="eyebrow">02 / ПРОВЕРКА КАНАЛА</span><h3>{host.hostname||'Неизвестный ПК'} · {host.ip}</h3>{!fresh&&<p className="feedback error">Для WinRM требуется DNS-имя; для SSH — имя Windows и доверенный ключ ПК. Сервер перепроверяет станцию перед установкой.</p>}<label>Канал подключения<select value={transport} disabled={m.busy} onChange={e=>{setTransport(e.target.value);setPreflight(null);}}><option value="">Выберите канал</option>{['WinRM HTTPS','SSH'].filter(c=>host.ports.includes(c)&&(c==='SSH'||host.nameSource==='dns')).map(c=><option key={c}>{c}</option>)}</select></label>{!host.ports.some(c=>c==='SSH'||c==='WinRM HTTPS')&&<p>На ПК нет готового канала управления. Используйте «Первое подключение» через Updater.</p>}{transport==='SSH'&&(!r?.sshReady||!r.sshTrusted.includes(host.ip))&&<p className="feedback">SSH ещё не готов: нужна политика клуба, ключ сервера и проверенный Ed25519 host key этого ПК в known_hosts. Открытый порт 22 недостаточен.</p>}<button className="secondary" disabled={m.busy||!secure||!fresh} onClick={()=>void check()}>Проверить канал без установки</button>{preflight&&<p>{preflight.deviceType} · WinRM {preflight.winRm} · SSH {preflight.ssh} · {date(preflight.checkedAt)}</p>}{activeChannel==='WinRM HTTPS'&&<><label>Пользователь Windows (пусто — Kerberos)<input ref={user} autoComplete="off" disabled={m.busy}/></label><label>Пароль<input ref={password} type="password" autoComplete="new-password" disabled={m.busy}/></label>{!r?.clubPolicy&&<label>Пользователь агента<input value={agentUser} onChange={e=>setAgentUser(e.target.value)} disabled={m.busy}/></label>}</>}<BlockReason reason={deployReason}/><button disabled={m.busy||!valid} onClick={()=>void execute()}>Развернуть ПК</button></div>}
 {plan&&<div className="settings-card settings-form"><span className="eyebrow">УСТАНОВКА И ПРИЁМКА</span><h3>{plan.machine} · {plan.ip}</h3><p>{plan.club} · {plan.channel} · {plan.state} · до {date(plan.expiresAt)}</p><p>{plan.detail}</p>{op&&<div className="diagnostic-row"><strong>{op.stage} · {op.status}</strong>{op.percent!=null&&<progress value={op.percent} max={100}/>}</div>}{!valid&&plan.state==='approved'&&<p className="feedback">{!secure?'Нужен сетевой HTTPS.':!eligible?'Выбранный канал или имя больше недоступны; список обновляется автоматически.':!trusted?'Комплект или доверие SSH ещё не готовы.':'Сервер автоматически перепроверяет состояние.'}</p>}<p>DNS: {host?.hostname||'нет свежих данных'} · комплект {r?.version||'—'}</p>
 <button className="secondary" disabled={m.busy||!secure||!host?.reachable||!fresh||!host.hostname} onClick={()=>void check()}>Предварительная проверка</button>
 {preflight&&<p>{preflight.deviceType} · WinRM {preflight.winRm} · SSH {preflight.ssh} · WMI {preflight.wmi} · SMB {preflight.smb} · {date(preflight.checkedAt)}</p>}
 {plan.state==='approved'&&<><label className="check-label"><input type="checkbox" checked={!!ssh||policy&&!!r?.clubPolicy} disabled={m.busy||!!ssh||!r?.clubPolicy} onChange={e=>setPolicy(e.target.checked)}/>Использовать общую политику клуба</label>
 {ssh?<p>SSH: пароль не принимается. Необходимы настроенная политика, ключ администратора и подтверждённый ключ станции.</p>:<><label>Пользователь Windows (пусто для Kerberos)<input ref={user} autoComplete="off" disabled={m.busy}/></label><label>Пароль<input ref={password} type="password" autoComplete="new-password" disabled={m.busy}/></label><label>Пользователь агента<input value={agentUser} onChange={e=>setAgentUser(e.target.value)} disabled={m.busy||policy&&!!r?.clubPolicy}/></label><label className="check-label"><input type="checkbox" checked={updater} disabled={m.busy||!r?.updaterFingerprint} onChange={e=>setUpdater(e.target.checked)}/>Настроить доверенный updater</label>{updater&&<code className="break-code">{r?.updaterFingerprint}</code>}</>}
 <BlockReason reason={deployReason}/><button disabled={m.busy||!valid||preflight?.deviceType==='windows-server'} onClick={()=>void execute()}>Запустить установку</button></>}
 {plan.state==='review'&&<button className="secondary" disabled={m.busy} onClick={()=>{if(window.confirm('Подтвердить ручную проверку результата '+plan.machine+'?'))void m.run(async()=>{await writeAdmin('/lan/approvals/'+encodeURIComponent(plan.id)+'/reviewed',props.session);lan.refresh();});}}>Проверено вручную</button>}
 {['completed','reviewed'].includes(plan.state)&&plan.agentId&&<p className="feedback">Agent подключается через подготовленную учётную запись Windows. Проверьте его отдельный heartbeat после входа пользователя.</p>}</div>}
 </section>;
}
