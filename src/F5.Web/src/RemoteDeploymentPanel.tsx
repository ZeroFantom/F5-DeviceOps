import {useRef,useState} from 'react';
import {writeAdmin} from './api';
import {useResource,date} from './TelemetryUi';
import type {PageProps} from './TelemetryUi';
import {useMutation,Feedback} from './AdminUi';
interface Host {ip:string;hostname:string|null;nameSource:string;reachable:boolean;deviceType:string;ports:string[]}
interface Plan {id:string;ip:string;machine:string;club:string;channel:string;state:string;expiresAt:string;agentId?:string|null;detail?:string}
interface Remote {ready:boolean;version:string;sshReady:boolean;sshTrusted:string[];updaterFingerprint?:string|null;clubPolicy?:{club:string;agentUser:string;sshAdmin:string}|null}
interface Preflight {ip:string;hostname:string;checkedAt:string;winRm:string;ssh:string;wmi:string;smb:string;deviceType:string}
interface Result {state:string;detail:string}
const secure=location.protocol==='https:'&&!['localhost','127.0.0.1','[::1]'].includes(location.hostname);
export function RemoteDeploymentPanel(props:PageProps){
 const lan=useResource<{hosts:Host[];approvals:Plan[]}>('/lan',props,5000),remote=useResource<Remote>('/deployment/remote',props,15000),m=useMutation(props);
 const [selected,setSelected]=useState(''),[preflight,setPreflight]=useState<Preflight|null>(null),[policy,setPolicy]=useState(true),[updater,setUpdater]=useState(false),[agentUser,setAgentUser]=useState('');
 const user=useRef<HTMLInputElement>(null),password=useRef<HTMLInputElement>(null);
 const plans=lan.data?.approvals||[],plan=plans.find(p=>p.id===selected),host=lan.data?.hosts.find(h=>h.ip===plan?.ip),r=remote.data;
 const ssh=plan?.channel==='SSH',eligible=!!plan&&plan.state==='approved'&&Date.parse(plan.expiresAt)>Date.now()&&!!host?.reachable&&!!host.hostname&&host.nameSource==='dns'&&['windows-workstation','windows-candidate'].includes(host.deviceType)&&host.ports.includes(plan.channel)&&['SSH','WinRM HTTPS'].includes(plan.channel);
 const trusted=!!r?.ready&&(!ssh||r.sshReady&&r.sshTrusted.includes(plan!.ip)&&!!r.clubPolicy);
 const valid=secure&&eligible&&trusted;
 function select(id:string){if(user.current)user.current.value='';if(password.current)password.current.value='';setSelected(id);setPreflight(null);setPolicy(true);setUpdater(false);setAgentUser('');}
 async function check(){if(!plan||!host?.hostname||!secure||!window.confirm('Проверить каналы управления '+host.hostname+' · '+host.ip+' без установки?'))return;
  await m.run(async()=>{setPreflight(await writeAdmin<Preflight>('/deployment/preflight',props.session,{ip:host.ip,hostname:host.hostname,confirmed:true}));lan.refresh();});
 }
 async function execute(){if(!valid||!plan||!host?.hostname)return;
  const username=ssh?'':user.current?.value.trim()||'',secret=ssh?'':password.current?.value||'',useClubPolicy=ssh||policy&&!!r?.clubPolicy,account=useClubPolicy?'':agentUser.trim(),fingerprint=!ssh&&updater?r?.updaterFingerprint:null;
  if(Boolean(username)!==Boolean(secret)||account&&!/^[A-Za-z0-9][A-Za-z0-9_.-]{0,19}$/.test(account)){m.setError('Проверьте реквизиты Windows и имя локального пользователя.');return;}
  if(!window.confirm('Установить F5 на '+plan.machine+' ('+plan.ip+') по '+plan.channel+'? Подтвердите свободный ПК и окно обслуживания.'))return;
  if(fingerprint&&!window.confirm('Подтвердите доверенный отпечаток ключа: '+fingerprint))return;
  if(user.current)user.current.value='';if(password.current)password.current.value='';
  await m.run(async()=>{try{const result=await writeAdmin<Result>('/lan/approvals/'+encodeURIComponent(plan.id)+'/execute',props.session,{hostname:host.hostname,username,password:secret,confirmed:true,agentUser:account||null,updaterFingerprint:fingerprint||null,useClubPolicy});m.setNotice(result.detail);}finally{lan.refresh();}});
 }
 async function enrollment(p:Plan){if(!secure||!window.confirm('Выдать новый токен первого подключения '+p.machine+'? Предыдущий неиспользованный токен будет отозван.'))return;
  await m.run(async()=>{const result=await writeAdmin<unknown>('/lan/approvals/'+encodeURIComponent(p.id)+'/agent-enrollment',props.session);const url=URL.createObjectURL(new Blob([JSON.stringify(result,null,2)],{type:'application/json'}));const a=document.createElement('a');a.href=url;a.download=p.machine+'.agent.enrollment.json';a.click();window.setTimeout(()=>URL.revokeObjectURL(url),1000);});
 }
 return <section className="panel settings-form"><div className="section-heading"><div><h2>Удалённая установка</h2><p>WinRM HTTPS или SSH с проверенным ключом ПК. Только локальные одобренные станции.</p></div><button className="secondary" disabled={m.busy} onClick={()=>{lan.refresh();remote.refresh();}}>Обновить</button></div>
 <Feedback error={lan.error||remote.error||m.error} notice={m.notice}/>{!secure&&<p role="alert">Откройте панель по доверенному сетевому HTTPS. Публичный IP не нужен.</p>}
 <label>Одобрение<select value={selected} disabled={m.busy} onChange={e=>select(e.target.value)}><option value="">Выберите план</option>{plans.map(p=><option key={p.id} value={p.id}>{p.machine} · {p.channel} · {p.state}</option>)}</select></label><a href="#network">Обнаружить и одобрить ПК</a>
 {plan&&<div className="settings-card"><h3>{plan.machine} · {plan.ip}</h3><p>{plan.club} · {plan.channel} · {plan.state} · до {date(plan.expiresAt)}</p><p>{plan.detail}</p><p>DNS: {host?.hostname||'нет свежих данных'} · комплект {r?.version||'—'}</p>
 <button className="secondary" disabled={m.busy||!secure||!host?.reachable||host.nameSource!=='dns'||!host.hostname} onClick={()=>void check()}>Предварительная проверка</button>
 {preflight&&<p>{preflight.deviceType} · WinRM {preflight.winRm} · SSH {preflight.ssh} · WMI {preflight.wmi} · SMB {preflight.smb} · {date(preflight.checkedAt)}</p>}
 {plan.state==='approved'&&<><label className="check-label"><input type="checkbox" checked={!!ssh||policy&&!!r?.clubPolicy} disabled={m.busy||!!ssh||!r?.clubPolicy} onChange={e=>setPolicy(e.target.checked)}/>Использовать общую политику клуба</label>
 {ssh?<p>SSH: пароль не принимается. Необходимы настроенная политика, ключ администратора и подтверждённый ключ станции.</p>:<><label>Пользователь Windows (пусто для Kerberos)<input ref={user} autoComplete="off" disabled={m.busy}/></label><label>Пароль<input ref={password} type="password" autoComplete="new-password" disabled={m.busy}/></label><label>Пользователь агента<input value={agentUser} onChange={e=>setAgentUser(e.target.value)} disabled={m.busy||policy&&!!r?.clubPolicy}/></label><label className="check-label"><input type="checkbox" checked={updater} disabled={m.busy||!r?.updaterFingerprint} onChange={e=>setUpdater(e.target.checked)}/>Настроить доверенный updater</label>{updater&&<code className="break-code">{r?.updaterFingerprint}</code>}</>}
 <button disabled={m.busy||!valid||preflight?.deviceType==='windows-server'} onClick={()=>void execute()}>Запустить установку</button></>}
 {plan.state==='review'&&<button className="secondary" disabled={m.busy} onClick={()=>{if(window.confirm('Подтвердить ручную проверку результата '+plan.machine+'?'))void m.run(async()=>{await writeAdmin('/lan/approvals/'+encodeURIComponent(plan.id)+'/reviewed',props.session);lan.refresh();});}}>Проверено вручную</button>}
 {['completed','reviewed'].includes(plan.state)&&plan.agentId&&<button className="secondary" disabled={m.busy||!secure} onClick={()=>void enrollment(plan)}>Файл восстановления агента</button>}</div>}
 <p>Пакетная установка и управление доверенными ключами пока доступны в основной панели.</p><a href="/#network">Расширенные настройки развёртывания</a></section>;
}
