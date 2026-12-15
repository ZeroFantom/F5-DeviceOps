import {EventTime,EventType,JobAttribution,type RestartDetail} from './RestartDetails';
import {DataTable} from './DataTable';
import {ArrowLeft,ChevronRight,Cpu,GitCompareArrows} from 'lucide-react';
import {Pagination} from './Pagination';
import {StationModel} from './StationModel';
import './monitor.css';
import {ActionLink} from './PanelCard';
import {ChartDeck,Sections} from './Timeline';
import {DeviceCarePanel} from './DeviceCarePanel';
import {SelectField} from './WorkspaceUi';
import {stationFromHash} from './StationWorkspace';
import {useEffect,useState} from 'react';
import {writeAdmin,ApiError,messageOf} from './api';
import {PeripheralAssetsPanel} from './PeripheralAssetsPanel';
import {PeripheralPresencePanel} from './PeripheralPresencePanel';
import {AudioStatusPanel} from './AudioStatusPanel';

import {useResource,Metrics,Trend,number,bytes,date} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
interface Gpu {name:string;driver:string;temperature:number|null;load:number|null;usedMiB:number|null;totalMiB:number|null}
interface Disk {name:string;health:string;temperature:number|null;wear:number|null;powerOnHours?:number|null}
interface Parts {processors?:{model:string;cores:number|null;threads:number|null}[]|null;memory?:{slot:string|null;manufacturer:string|null;partNumber:string|null;capacity:number|null;configuredSpeed:number|null}[]|null;storage?:{model:string;bus:string|null;media:string|null;capacity:number|null}[]|null;network?:{model:string}[]|null}
interface Preparation {schema:number;stationId:string;at:string;sshPolicy:string;sshService:string;board:string|null;bios:string|null;firmwareProfile:string;wakeOnLan:string;windowsWakeAction?:string|null;windowsWakeAdapters?:{name:string;description:string;magicPacket:string;wakePattern:string}[]|null}
interface Sample {preparation?:Preparation|null;preparationRecheck?:Preparation|null;preparationSupported?:boolean|null;manageability?:{meiDetected:boolean|null;lmsState:'unknown'|'not-detected'|'running'|'stopped'|'other'}|null;wiredAdapters?:{name:string;mac:string}[]|null;configuration?:{powerScheme:string|null;powerSchemeName:string|null;displayDrivers:{model:string;version:string}[]|null}|null;uptimeSeconds?:number|null;parts?:Parts|null;detailedAt?:string|null;freshDetail?:boolean|null;cpu:string|null;cpuLoad:number|null;cpuTemperature:number|null;ramTotal:number|null;ramFree:number|null;board:string|null;bios:string|null;windows:string|null;gpus:Gpu[];disks:Disk[];volumes:{name:string;total:number;free:number}[];warnings:string[];software?:{name:string;version:string|null}[];processes?:{name:string;count:number}[];monitors?:{model:string;code:string}[];eventHealth?:{at:string;groups:{key:string;count24h:number|null;count7d:number|null;latest:string|null;capped:boolean}[];restartEvents?:unknown[]|null;restartEventsCapped?:boolean|null}}
interface Point {at:string;cpuLoad:number|null;cpuTemperature:number|null;ramLoad:number|null;gpuLoad:number|null;gpuTemperature:number|null;healthScore:number|null;healthCoverage:number|null;healthRevision:number|null}
interface Model {class:string;name:string}
interface EquipmentUsage {firstAt:string;lastAt:string;observedSeconds:number;cpuMeasuredSeconds:number;cpuHighSeconds:number;gpuMeasuredSeconds:number;gpuHighSeconds:number;cpuPeakTemperature:number|null;gpuPeakTemperature:number|null;lastUptimeSeconds:number|null;observations:number}
interface MaintenanceDay {at:string;cpuTemperature:number|null;cpuSamples:number;gpuTemperature:number|null;gpuSamples:number}
interface MaintenanceReport {evaluatedAt:string;days:MaintenanceDay[];signals:{code:string;severity:string;evidence:string;action:string;at:string}[]}
interface Hardware {restartHistory?:RestartDetail[];maintenance?:MaintenanceReport|null;usage?:EquipmentUsage|null;latest:{at:string;sample:Sample}|null;history:Point[];health?:{score:number|null;coverage:number;state:string;factors:{key:string;label:string;score:number|null;coverage:number;detail:string}[]};inventory?:{at:string|null;online:boolean;error:string|null;devices:{class:string;name:string;status?:string}[];displays:{name:string;width:number;height:number;hertz:number|null;primary:boolean}[]};peripheralBaseline?:{state:string;expected:Model[];missing:Model[];added:Model[]};componentBaseline?:{state:string;categories:{key:string;state:string;expected:string[];current:string[]}[]};equipmentHistory?:{at:string;scope:string;kind:string;details:string[]}[]}
const msiManuals:Record<string,string>={
 'msi-b450-tomahawk':'https://download-2.msi.com/archive/mnu_exe/mb/E7C02v1.4.pdf#page=45',
 'msi-b450m-bazooka-v2':'https://download.msi.com/manual/mb/B450MBAZOOKAV2.pdf#page=44',
 'msi-mpg-x570-gaming-pro-carbon-wifi':'https://download.msi.com/archive/mnu_exe/mb/E7B93v1.4.pdf#page=54',
 'msi-mag-x570-tomahawk-wifi':'https://download-2.msi.com/archive/mnu_exe/mb/E7C84v1.1.pdf#page=53',
 'msi-mag-b550-tomahawk':'https://www.msi.com/Motherboard/MAG-B550-TOMAHAWK/support',
 'msi-mag-b650-tomahawk-wifi':'https://download.msi.com/archive/mnu_exe/mb/AMDAM5BIOS.pdf#page=15',
 'msi-mag-b760-tomahawk-wifi':'https://download.msi.com/archive/mnu_exe/mb/Intel700BIOS.pdf#page=23',
 'msi-mag-b760-tomahawk-wifi-ddr4':'https://download.msi.com/archive/mnu_exe/mb/Intel700BIOS.pdf#page=23',
 'msi-mag-x670e-tomahawk-wifi':'https://download.msi.com/archive/mnu_exe/mb/AMDAM5BIOS.pdf#page=15',
 'msi-mag-x870-tomahawk-wifi':'https://download.msi.com/archive/mnu_exe/mb/AMDAM5800BIOS_English.pdf#page=32',
 'msi-pro-z790-p-wifi':'https://download-2.msi.com/archive/mnu_exe/mb/Intel700BIOS.pdf#page=25',
 'msi-z790-gaming-plus-wifi':'https://download-2.msi.com/archive/mnu_exe/mb/Intel700BIOS.pdf#page=25',
 'msi-pro-z690-a-ddr4':'https://download-2.msi.com/archive/mnu_exe/mb/Intel600BIOS.pdf#page=23',
 'msi-pro-z690-a-wifi-ddr4':'https://download-2.msi.com/archive/mnu_exe/mb/Intel600BIOS.pdf#page=23',
 'msi-pro-z690-p-ddr4':'https://download-2.msi.com/archive/mnu_exe/mb/Intel600BIOS.pdf#page=23',
 'msi-pro-z690-p-wifi':'https://download-2.msi.com/archive/mnu_exe/mb/Intel600BIOS.pdf#page=23'
};
const clubIntelBoards:Record<string,string>={
 'msi-pro-z790-p-wifi':'https://www.msi.com/Motherboard/PRO-Z790-P-WIFI/support',
 'msi-z790-gaming-plus-wifi':'https://www.msi.com/Motherboard/Z790-GAMING-PLUS-WIFI/support',
 'msi-pro-z690-a-ddr4':'https://www.msi.com/Motherboard/PRO-Z690-A-DDR4/support',
 'msi-pro-z690-a-wifi-ddr4':'https://www.msi.com/Motherboard/PRO-Z690-A-WIFI-DDR4/support',
 'msi-pro-z690-p-ddr4':'https://www.msi.com/Motherboard/PRO-Z690-P-DDR4/support',
 'msi-pro-z690-p-wifi':'https://www.msi.com/Motherboard/PRO-Z690-P-WIFI/support'
};
function MsiPreparation({report:r}:{report:Preparation}){
 const manual=Object.prototype.hasOwnProperty.call(msiManuals,r.firmwareProfile)?msiManuals[r.firmwareProfile]:null;
 if(r.wakeOnLan!=='manual-review'||!manual)return null;
 const clubIntel=Object.prototype.hasOwnProperty.call(clubIntelBoards,r.firmwareProfile)?clubIntelBoards[r.firmwareProfile]:null;
 return <details><summary>MSI · проверка настроек в окно обслуживания</summary><p>Модель найдена в документации. Текущие значения UEFI не прочитаны. Настройки изменяйте только при необходимости и наличии соответствующего пункта.</p><ol>{clubIntel&&<li>В окно обслуживания войдите в BIOS клавишей Delete, перейдите в Advanced Mode (F7).</li>}<li>Advanced (в некоторых версиях Settings → Advanced) → Power Management Setup → ErP Ready = Disabled.</li><li>Wake Up Event Setup → Wake Up Event By = BIOS, если требуется для доступа к параметрам.</li><li>Resume By PCI-E / PCI / Networking Device = Enabled для используемого Ethernet-контроллера (название зависит от BIOS). Если пункт отсутствует, пропустите его; не изменяйте остальные настройки.</li>{clubIntel&&<li>Если есть отдельный Resume By Intel Onboard LAN, проверьте Enabled для встроенного проводного Intel LAN. Не включайте отдельное пробуждение Wi-Fi, USB или RTC ради WoL.</li>}<li>Сохраните изменения только если они нужны; проверьте Wake-on-LAN на свободном ПК.</li></ol><p><ActionLink href={manual} target="_blank" rel="noopener noreferrer">Руководство MSI для модели или серии</ActionLink>{clubIntel&&<> · <ActionLink href={clubIntel} target="_blank" rel="noopener noreferrer">Поддержка конкретной модели</ActionLink></>} · <ActionLink href="https://ru.msi.com/support/technical_details/MB_Wake_On_LAN" target="_blank" rel="noopener noreferrer">Инструкция MSI по WoL и Windows</ActionLink></p><p>Повторный опрос из Windows не доказывает применение параметров UEFI.</p></details>;
}
function WindowsWakePreparation({report:r}:{report:Preparation}){
 const label=(v:string)=>({enabled:'Включено',disabled:'Отключено',unsupported:'Не поддерживается драйвером',unknown:'Не определено'} as Record<string,string>)[v]||'Не определено';
 const rows=r.windowsWakeAdapters;
 return <details><summary>Windows · Wake-on-LAN сетевых адаптеров</summary>{r.windowsWakeAction&&<p>Подготовка при установке: {({'already-enabled':'Уже включено','configured-pending':'Значение драйвера включено; без перезапуска, требуется проверка','skipped':'Автоматическая запись пропущена','uncertain':'Результат не подтверждён; автоматического повтора нет'} as Record<string,string>)[r.windowsWakeAction]||'Неизвестно'}.</p>}{rows==null?<p>Нет подтверждённых данных драйвера.</p>:rows.length===0?<p>Не обнаружены адаптеры с явно указанным физическим Ethernet (802.3). Это не доказательство отсутствия WoL.</p>:rows.map(n=><div key={n.name}><strong>{n.name} · {n.description}</strong><p>Magic Packet: {label(n.magicPacket)} · Wake Pattern: {label(n.wakePattern)}.</p>{n.magicPacket==='disabled'&&<p>Для используемого проводного адаптера проверьте Wake on Magic Packet в свойствах драйвера в окно обслуживания. Перепроверка только читает параметры; автоматическая запись возможна лишь при первичной установке.</p>}</div>)}<p>Это состояние драйвера на дату снимка, а не значения BIOS или доказательство пробуждения из S5. Wi-Fi и виртуальные интерфейсы не опрашиваются. Wake Pattern не требуется включать для Magic Packet.</p></details>;
}
const maximum=(values:(number|null)[])=>{const n=values.filter((x):x is number=>x!=null&&Number.isFinite(x));return n.length?Math.max(...n):null;};
interface CatalogStation {id:string;name:string;quantity:number;fresh:boolean;at:string|null}
interface CatalogRow {category:string;model:string;manufacturer:string|null;capacityBytes:number|null;unit:string;freshCount:number;lastKnownCount:number;stations:number;distribution:CatalogStation[]}
interface CatalogPage {at:string;stationCount:number;freshHardwareStations:number;freshPeripheralStations:number;totalModels:number;pageIndex:number;pageSize:number;rows:CatalogRow[]}
const categoryLabels:Record<string,string>={cpu:'Процессоры',gpu:'Видеокарты',ram:'Оперативная память',board:'Материнские платы',disk:'Накопители',monitor:'Мониторы',network:'Сетевые адаптеры',peripheral:'Периферия'};
interface MaintenanceIssue {code:string;category:string;severity:string;evidence:string;action:string;observedAt:string|null}
interface MaintenanceRow {id:string;name:string;status:string;agentOnline:boolean;serviceOnline:boolean;measuredAt:string|null;score:number|null;coverage:number;errors:number;warnings:number;infos:number;issues:MaintenanceIssue[]}
interface MaintenancePage {evaluatedAt:string;stations:number;urgent:number;attention:number;insufficient:number;noSignals:number;total:number;pageIndex:number;pageSize:number;rows:MaintenanceRow[]}
const maintenanceLabels:Record<string,string>={urgent:'Срочная проверка',attention:'Требует внимания',insufficient:'Недостаточно данных', 'no-signals':'В норме'};
interface ConfigField {key:string;label:string;state:string;current:string|null;reference:string|null;knownPeers:number;support:number;eligiblePeers:number}
interface ConfigRow {id:string;name:string;status:string;measuredAt:string|null;cohortPeers:number;fields:ConfigField[]}
interface ConfigPage {evaluatedAt:string;stations:number;different:number;matches:number;insufficient:number;total:number;pageIndex:number;pageSize:number;rows:ConfigRow[]}
const configLabels:Record<string,string>={different:'Есть отличия',match:'Совпадение по всем параметрам',insufficient:'Недостаточно данных'};
const fieldLabels:Record<string,string>={different:'Отличается',match:'Совпадает',unknown:'Не определено','no-consensus':'Нет большинства'};
function Configuration({id,...props}:PageProps&{id:string}){
 const result=useResource<ConfigPage>('/hardware/configuration?stationId='+encodeURIComponent(id),props,30000);
 const row=result.data?.rows.find(r=>r.id===id);
 return <section className="panel monitor-stack">
  <div className="section-heading"><h3>Сравнение с однотипными ПК</h3>{row&&<small>{configLabels[row.status]} · других ПК {row.cohortPeers}</small>}</div>
  {result.error&&<p role="alert">{result.error}</p>}
  {row?<><DataTable listOnly columns={['Параметр','На этом ПК','У большинства','Результат']}>
   {row.fields.map(f=><tr key={f.key}><td>{f.label}</td><td>{f.current||'—'}</td>
    <td>{f.reference||'—'}{f.reference&&<small>{f.support} из {f.knownPeers} ПК</small>}</td>
    <td>{fieldLabels[f.state]||'—'}</td></tr>)}
  </DataTable><small>Для сравнения нужны данные минимум трёх других ПК с похожей комплектацией.</small></>:!result.error&&<p>{result.loading?'Загрузка…':'Нет данных по станции.'}</p>}
 </section>;
}
function SshCandidatePanel(props:PageProps&{stationId:string}){
 const path='/agents/'+encodeURIComponent(props.stationId)+'/ssh-candidate';
 const result=useResource<{state:string;ip:string|null;machine:string|null;fingerprint:string|null;at:string|null;probeState:string|null;lastProbe:string|null;autoPending?:boolean;probeOrigin?:string|null;lastEvidenceAt?:string|null;recoveryAttempt?:string|null;recoveryOutcome?:string|null;conflictObservation?:{ip:string;machine:string;fingerprint:string;at:string}|null}>(path,props,15000),r=result.data;
 const [busy,setBusy]=useState(false),[error,setError]=useState('');
 const [diagnostic,setDiagnostic]=useState<{checkedAt:string;interactiveLogons?:string;service:string;agentFiles:string;serviceFiles:string;agentSha256?:string|null;serviceSha256?:string|null;updaterSha256?:string|null;agentReferenceVersion?:string|null;serviceReferenceVersion?:string|null;updaterReferenceVersion?:string|null;updaterObservedVersion?:string|null;agentIntegrity?:string;serviceIntegrity?:string;updaterIntegrity?:string;fingerprint:string;ip:string|null}|null>(null);
 const fresh=(at:string|null|undefined)=>!!at&&Number.isFinite(Date.parse(at))&&Date.now()-Date.parse(at)<=600000&&Date.parse(at)<=Date.now()+120000;
 const canCheck=r?.state==='candidate'&&r.probeState!=='unconfirmed'&&fresh(r.at);
 const canRecover=r?.state==='conflict'&&!!r.conflictObservation&&fresh(r.conflictObservation.at)&&(!r.lastEvidenceAt||Date.parse(r.lastEvidenceAt)<=Date.parse(r.conflictObservation.at));
 const canDiagnose=r?.state==='candidate'&&r.probeState==='verified'&&!!r.fingerprint&&fresh(r.at)&&fresh(r.lastProbe);
 async function diagnose(){
  if(busy||!canDiagnose||!r?.fingerprint||!window.confirm('Выполнить SSH-диагностику выбранной станции? Только чтение, без восстановления и изменений.'))return;
  setBusy(true);setError('');setDiagnostic(null);
  try{const response=await writeAdmin(path+'/diagnose',props.session,{confirm:true,fingerprint:r.fingerprint});setDiagnostic({...response as {checkedAt:string;interactiveLogons?:string;service:string;agentFiles:string;serviceFiles:string;agentSha256?:string|null;serviceSha256?:string|null;updaterSha256?:string|null},fingerprint:r.fingerprint,ip:r.ip});}
  catch(e){if(e instanceof ApiError&&e.status===401)props.onExpire();else setError(messageOf(e));}
  finally{setBusy(false);result.refresh();}
 }
 async function check(){
  if(busy||!canCheck||!window.confirm('Проверить SSH-вход на выбранный ПК? Только чтение имени, GUID и прав, без установки или изменения SSH.'))return;
  setBusy(true);setError('');try{await writeAdmin(path+'/check',props.session,{confirm:true});result.refresh();}catch(e){if(e instanceof ApiError&&e.status===401)props.onExpire();else setError(messageOf(e));}finally{setBusy(false);}
 }
 async function recover(){
  const observed=r?.conflictObservation;if(busy||!canRecover||!observed||!r?.fingerprint)return;
  if(!window.confirm('Подтвердите сверенные на станции отпечатки: '+r.fingerprint+' → '+observed.fingerprint+' . Замена только после проверки имени, GUID и прав.'))return;
  setBusy(true);setError('');try{await writeAdmin(path+'/recover',props.session,{confirm:true,previousFingerprint:r.fingerprint,newFingerprint:observed.fingerprint,observedAt:observed.at});}catch(e){if(e instanceof ApiError&&e.status===401)props.onExpire();else setError(messageOf(e));}finally{result.refresh();setBusy(false);}
 }
 const status=(v:string|null)=>({'checking':'Проверяется','verified':'Вход, GUID и права администратора подтверждены','read-only':'Вход без прав администратора','windows-server':'Это Windows Server, не игровая станция','trust-review':'Требуется проверка существующего доверия','unsupported':'SSH-клиент или ключ недоступен','denied':'Вход или идентичность не подтверждены','invalidated':'Результат отклонён: изменились условия проверки','unconfirmed':'Свежий отчёт не подтверждает SSH; требуется перепроверка станции'} as Record<string,string>)[v||'']||'Не проверено';
 return <section className="panel"><h3>SSH · привязка ключа станции</h3>{result.error?<p>{result.error}</p>:!r?<p>Загрузка…</p>:r.state==='not-observed'?<p>Нет подтверждённого отчёта управляемого OpenSSH через локальный HTTPS. Для существующей установки используйте перепроверку.</p>:<><p>{r.state==='conflict'?'Конфликт ключа или адреса. Исходная привязка сохранена; требуется проверка администратором.':'Кандидат получен через службу F5.'}</p><p>{r.machine} · {r.ip} · {r.at?date(r.at):'—'}</p><p>Отпечаток сохранённой привязки: <code>{r.fingerprint}</code></p>{r.conflictObservation&&<div><p>Последнее конфликтное наблюдение: {r.conflictObservation.machine} · {r.conflictObservation.ip} · {date(r.conflictObservation.at)}</p><p>Наблюдаемый отпечаток: <code>{r.conflictObservation.fingerprint}</code></p><p>Это наблюдение, не подтверждение нового доверия. Развёртывание по нему недоступно.</p><button className="secondary" disabled={busy||!canRecover} onClick={()=>void recover()}>Подтвердить и проверить замену привязки</button>{r.recoveryOutcome&&<p>Последняя попытка восстановления: {status(r.recoveryOutcome)}{r.recoveryAttempt?' · '+date(r.recoveryAttempt):''}</p>}</div>}<p>Последняя проверка входа: {r.probeState==='checking'&&r.lastProbe&&Date.now()-Date.parse(r.lastProbe)>60000?'Результат не получен; автоматический повтор запрещён':status(r.probeState)}{r.lastProbe?' · '+date(r.lastProbe):''}{r.probeOrigin==='initial'?' · при установке':r.probeOrigin==='manual'?' · вручную':''}. Исторический результат не гарантирует текущую доступность.</p>{r.probeState==='unconfirmed'&&<p role="status">Прежний ключ сохранён, но вход и восстановление по нему заблокированы до нового подтверждённого отчёта подготовки.</p>}{r.autoPending&&<p>Ожидается однократная автоматическая проверка после установки при доступной службе и политике SSH.</p>}<button className="secondary" disabled={busy||!canCheck} onClick={()=>void check()}>{busy?'Проверка…':'Проверить SSH-подключение'}</button><button className="secondary" disabled={busy||!canDiagnose} onClick={()=>void diagnose()}>SSH-диагностика компонентов</button>{!canDiagnose&&<p>Для диагностики необходима свежая подтверждённая привязка SSH.</p>}{diagnostic&&canDiagnose&&r.fingerprint===diagnostic.fingerprint&&r.ip===diagnostic.ip&&<div><p>Снимок диагностики · {date(diagnostic.checkedAt)}</p><p>Интерактивные входы Windows: {({present:'Обнаружены', 'not-observed':'Не обнаружены',unknown:'Не удалось определить'} as Record<string,string>)[diagnostic.interactiveLogons||'unknown']||'Не удалось определить'}. Отсутствие наблюдений не доказывает простой ПК и не разрешает восстановление.</p><p>Служба F5: {({running:'Работает',stopped:'Остановлена',missing:'Не найдена',other:'Переходное или другое состояние'} as Record<string,string>)[diagnostic.service]||'Не определено'}</p><p>Каталог Agent: {({present:'Найден',missing:'Не найден',unsafe:'Небезопасный путь'} as Record<string,string>)[diagnostic.agentFiles]||'Не определено'}</p><p>Каталог Service: {({present:'Найден',missing:'Не найден',unsafe:'Небезопасный путь'} as Record<string,string>)[diagnostic.serviceFiles]||'Не определено'}</p><details><summary>SHA-256 исполняемых файлов</summary>{([['Agent',diagnostic.agentSha256],['Service',diagnostic.serviceSha256],['Updater',diagnostic.updaterSha256]] as const).map(([name,value])=><p key={name}>{name}: <code style={{overflowWrap:'anywhere'}}>{value==='missing'?'Файл отсутствует':value==='unsafe'?'Небезопасный путь или размер':value==='unavailable'?'Не удалось прочитать':value||'Нет данных'}</code></p>)}<p>Сверка с подписанным выпуском (только EXE):</p>{([['Agent',diagnostic.agentIntegrity,diagnostic.agentReferenceVersion],['Service',diagnostic.serviceIntegrity,diagnostic.serviceReferenceVersion],['Updater',diagnostic.updaterIntegrity,diagnostic.updaterReferenceVersion]] as const).map(([name,value,version])=><p key={name}>{name}{version?' · '+version:''}: {({match:'Хеш совпадает',mismatch:'Хеш отличается',unknown:'Нет подтверждённого эталона',missing:'Файл отсутствует',unsafe:'Небезопасный путь',unavailable:'Не удалось прочитать'} as Record<string,string>)[value||'unknown']||'Не определено'}</p>)}<p>Версии Agent и Service берутся из актуальной телеметрии; совпадение EXE не подтверждает целостность остальных файлов. Версия Updater читается из метаданных DLL; отдельный подписанный эталон EXE обязателен. Наблюдаемая версия: {diagnostic.updaterObservedVersion||'не определена'}.</p></details><p>Наличие каталога не подтверждает целостность файлов. Это исторический снимок, не разрешение на восстановление.</p></div>}{error&&<p role="alert">{error}</p>}</>}<p>Не используется для развёртывания; known_hosts не изменяется.</p></section>;
}
type InitialHardware='Комплектующие'|'Диски';
function StationHardware({stationId:id,initial,...props}:PageProps&{stationId:string;initial?:InitialHardware}){
 const [section,setSection]=useState<string>(initial||'Показатели');
 const monitoring=['Показатели','Диагностика','Комплектующие','Диски','Периферия','Подготовка','События'];
 const fleet=useResource<Station[]>('/agents',props,15000),[busy,setBusy]=useState(false),[error,setError]=useState('');
 const stations=fleet.data||[];
 const detail=useResource<Hardware>(id?'/agents/'+encodeURIComponent(id)+'/hardware':null,props,15000),d=detail.data,s=d?.latest?.sample,h=d?.health,inv=d?.inventory;
 const [preparationNotice,setPreparationNotice]=useState('');
 useEffect(()=>{setPreparationNotice('');},[id]);
 const canRecheck=!busy&&!fleet.error&&!detail.error&&stations.some(x=>x.id===id&&x.serviceOnline)&&s?.preparationSupported&&d?.latest&&Date.now()-Date.parse(d.latest.at)<=180000;
 async function recheckPreparation(){
  if(!canRecheck||!window.confirm('Перепроверить SSH и BIOS выбранной станции? Только чтение, без перезагрузки.'))return;
  setBusy(true);setError('');setPreparationNotice('');
  try{const r=await writeAdmin<{status:string;jobId:string|null}[]>('/agents/'+encodeURIComponent(id)+'/hardware/preparation-recheck',props.session,{confirm:true});
   setPreparationNotice(r[0]?.status==='queued'?'Задание поставлено в очередь. Новый снимок появится после выполнения и доставки телеметрии.':'Задание не поставлено: '+(r[0]?.status||'нет ответа'));detail.refresh();
  }catch(e){if(e instanceof ApiError&&e.status===401)props.onExpire();else setError(messageOf(e));}finally{setBusy(false);}
 }
 const ram=s&&s.ramTotal&&s.ramFree!=null?100*(s.ramTotal-s.ramFree)/s.ramTotal:null;
 return <div className="monitor-stack">
 <Sections label="Оборудование ПК" items={monitoring} value={section} onChange={setSection}/>
 {fleet.error&&<p role="alert">{fleet.error}</p>}{detail.error&&<p role="alert">{detail.error}</p>}{error&&<p role="alert">{error}</p>}
 {detail.loading&&!d?<p role="status">Загрузка мониторинга…</p>:d&&<small>{d.latest?((Date.now()-Date.parse(d.latest.at)>180000?'Устаревшие данные · ':'Последнее измерение · ')+date(d.latest.at)):'Нет телеметрии службы.'}</small>}
 {d&&<>{section==='Показатели'&&<Metrics items={[{label:'Состояние',value:number(h?.score,'%'),detail:'Полнота '+number(h?.coverage,'%')},{label:'CPU',value:number(s?.cpuLoad,'%'),detail:number(s?.cpuTemperature,' °C')},{label:'RAM',value:number(ram,'%'),detail:bytes(s?.ramTotal)},{label:'GPU',value:number(maximum(s?.gpus.map(g=>g.load)||[]),'%'),detail:number(maximum(s?.gpus.map(g=>g.temperature)||[]),' °C')}]}/>}
 {section==='Показатели'&&<> <ChartDeck key={id}><Trend title="Загрузка CPU / RAM / GPU" points={d.history} max={100} series={[{label:'CPU',read:p=>p.cpuLoad},{label:'RAM',read:p=>p.ramLoad},{label:'GPU',read:p=>p.gpuLoad}]}/><Trend title="Температуры, °C" points={d.history} series={[{label:'CPU',read:p=>p.cpuTemperature},{label:'GPU',read:p=>p.gpuTemperature}]}/>
 <Trend title="Состояние и полнота диагностики" points={d.history.filter(p=>p.healthRevision===2)} max={100} series={[{label:'Состояние',read:p=>p.healthScore},{label:'Полнота',read:p=>p.healthCoverage}]}/></ChartDeck></>}
 {section==='Диагностика'&&<> <section className="panel"><h3>Наработка и нагрузка оборудования</h3><p>Накопление с первого принятого замера. Время без измерений исключено.</p>{d.usage?<><p>Период наблюдений: {date(d.usage.firstAt)} — {date(d.usage.lastAt)} · замеров: {number(d.usage.observations)}</p><Metrics items={[{label:'Наблюдаемая работа ПК',value:number(d.usage.observedSeconds/3600,' ч')},{label:'Uptime Windows (последний)',value:number(d.usage.lastUptimeSeconds==null?null:d.usage.lastUptimeSeconds/3600,' ч')},{label:'CPU ≥80%',value:number(d.usage.cpuHighSeconds/3600,' ч'),detail:'Из '+number(d.usage.cpuMeasuredSeconds/3600,' ч с данными')},{label:'GPU ≥80%',value:number(d.usage.gpuHighSeconds/3600,' ч'),detail:'Из '+number(d.usage.gpuMeasuredSeconds/3600,' ч с данными')},{label:'Пик CPU',value:number(d.usage.cpuPeakTemperature,' °C')},{label:'Пик GPU',value:number(d.usage.gpuPeakTemperature,' °C')}]}/><p>Для видеокарты показан максимум среди доступных GPU.</p></>:<p>Пока нет накопленных данных.</p>}</section>
 <section className="panel"><h3>Профилактическая диагностика</h3><p>Сравниваем температуры похожих моделей при нагрузке от 80%.</p>{d.maintenance?<><p>Оценка: {date(d.maintenance.evaluatedAt)} · дней с сохранёнными наблюдениями: {d.maintenance.days.length}</p>{d.maintenance.signals.map(x=><div key={x.code+':'+x.evidence} className="diagnostic-row"><strong>{x.severity==='error'?'Требует срочной проверки':x.severity==='warning'?'Требует внимания':'Недостаточно данных'}</strong><p>{x.evidence}</p><p>{x.action}</p><small>{date(x.at)}</small></div>)}{d.maintenance.signals.length===0&&<p>По имеющимся измерениям признаки не выявлены. Это не подтверждает полную исправность.</p>}<Trend title="Температура при высокой нагрузке, среднее за день" points={d.maintenance.days} gapMs={86400001} series={[{label:'CPU',read:x=>x.cpuTemperature},{label:'GPU',read:x=>x.gpuTemperature}]}/><details><summary>Количество наблюдений по дням (UTC)</summary><DataTable listOnly columns={["Дата UTC", "CPU °C / замеры", "GPU °C / замеры"]}>{d.maintenance.days.map(x=><tr key={x.at}><td>{x.at.slice(0,10)}</td><td>{number(x.cpuTemperature)} / {x.cpuSamples}</td><td>{number(x.gpuTemperature)} / {x.gpuSamples}</td></tr>)}</DataTable></details></>:<p>Нет данных нового формата.</p>}</section>
 <section className="panel"><h3>Факторы состояния</h3>{h?.factors.map(f=><div className="diagnostic-row" key={f.key}><strong>{f.label}</strong><span>{number(f.score,'%')} · полнота {f.coverage}%</span><p>{f.detail}</p></div>)}{!h?.factors.length&&<p>Нет диагностических данных.</p>}</section></>}
 {section==='Комплектующие'&&s&&<section className="panel"><h3>Автоматический паспорт ПК</h3><p>Подробный снимок: {date(s.detailedAt)}. Устаревшие сведения не подтверждают текущую комплектацию.</p><p>{s.cpu||'CPU не определён'}</p><p>{s.board||'Плата не определена'} · BIOS {s.bios||'—'}</p><p>{s.windows||'ОС не определена'}</p><p>План электропитания: {s.configuration?.powerSchemeName||s.configuration?.powerScheme||'Не определён'}</p>{s.gpus.map((g,i)=><p key={i}>{g.name} · драйвер {g.driver} · VRAM {number(g.usedMiB)} / {number(g.totalMiB)} МиБ</p>)}<h4>Процессоры</h4>{s.parts?.processors?.map((x,i)=><p key={i}>{x.model} · ядер {number(x.cores)} · потоков {number(x.threads)}</p>)}{!s.parts?.processors?.length&&<p>Нет подробных сведений.</p>}
 <h4>Модули оперативной памяти</h4>{s.parts?.memory?.map((x,i)=><p key={i}>{x.slot||'Слот неизвестен'} · {x.manufacturer||'—'} {x.partNumber||'—'} · {bytes(x.capacity)} · {number(x.configuredSpeed,' MT/s')}</p>)}{!s.parts?.memory?.length&&<p>Модули не определены.</p>}
 <details><summary>Ethernet · кандидаты для Wake-on-LAN</summary><p>Инвентаризация: {date(s.detailedAt)}. Сверьте физический сетевой адаптер и настройки UEFI; MAC сам по себе не подтверждает WoL или AMT.</p>{s.wiredAdapters?.length?s.wiredAdapters.map((nic,i)=><p key={i}>{nic.name} · {nic.mac}</p>):<p>Нет подтверждённых сведений о физических Ethernet-адаптерах.</p>}</details><details><summary>Intel AMT / vPro · признаки совместимости</summary><p>Инвентаризация: {date(s.detailedAt)}. {s.detailedAt&&Date.now()-Date.parse(s.detailedAt)>900000?'Исторические данные. ':''}Поддержка и активация AMT не подтверждены.</p><p>Intel MEI (по имени устройства): {s.manageability?.meiDetected===true?'Обнаружен':s.manageability?.meiDetected===false?'Не обнаружен':'Неизвестно'}</p><p>Служба LMS: {({'running':'Запущена','stopped':'Остановлена','not-detected':'Не обнаружена','other':'Другое состояние','unknown':'Неизвестно'} as Record<string,string>)[s.manageability?.lmsState||'unknown']||'Неизвестно'}</p><p>Отсутствие признаков не исключает AMT. Сверьте модель ПК, прошивку и состояние provisioning по документации производителя. Управление AMT пока недоступно.</p></details><h4>Сетевые адаптеры</h4>{s.parts?.network?.map((x,i)=><p key={i}>{x.model}</p>)}{!s.parts?.network?.length&&<p>Нет подробных сведений.</p>}
 </section>}
 {section==='Диски'&&s&&<section className="panel"><h3>Накопители</h3>{s.parts?.storage?.map((x,i)=><p key={"part"+i}>{x.model} · {x.bus||"—"} · {x.media||"—"} · {bytes(x.capacity)}</p>)}{s.disks.map((x,i)=><p key={i}>{x.name} · {x.health} · {number(x.temperature,' °C')} · износ {number(x.wear,'%')} · наработка диска {number(x.powerOnHours,' ч')}</p>)}{s.volumes.map((x,i)=><div className="rank-row" key={i}><div><strong>{x.name}</strong><span>{bytes(x.free)} свободно из {bytes(x.total)}</span></div>{x.total>0&&<progress value={Math.max(0,Math.min(x.total,x.total-x.free))} max={x.total}/>}</div>)}{s.warnings.map((w,i)=><p role="status" key={i}>{w}</p>)}</section>}
 {section==='Периферия'&&<> <div className="settings-columns"><section className="panel"><h3>Мониторы и периферия</h3><p>Инвентаризация: {date(inv?.at)} · {inv?.online?'агент онлайн':'нет свежей связи'}</p>{inv?.error&&<p role="alert">{inv.error}</p>}{inv?.displays.map((x,i)=><p key={i}>{x.name} · {x.width}×{x.height} · {number(x.hertz,' Гц')}{x.primary?' · основной':''}</p>)}{s?.monitors?.map((x,i)=><p key={i}>EDID · {x.model} · {x.code}</p>)}{inv?.devices.length?<DataTable listOnly columns={['Модель','Тип','Состояние']}>{inv.devices.map((x,i)=><tr key={i}><td>{x.name}</td><td>{x.class}</td><td>{x.status||'—'}</td></tr>)}</DataTable>:null}</section><section className="panel"><h3>Автоматический эталон комплектации</h3><p>Первый доступный полный снимок сохраняется автоматически. Изменения не перезаписывают эталон. Данные прежнего эталона сохраняются.</p><p>Компоненты: {d.componentBaseline?.state||'—'}</p>{d.componentBaseline?.categories.map(x=><div className="diagnostic-row" key={x.key}><strong>{x.key} · {x.state}</strong><p>Эталон: {x.expected.join(', ')||'—'}</p><p>Сейчас: {x.current.join(', ')||'—'}</p></div>)}<p>Периферия: {d.peripheralBaseline?.state==='unknown'?'Нет подтверждения / ожидается повторная проверка':d.peripheralBaseline?.state==='changed'?'Подтверждённое отличие от эталона':d.peripheralBaseline?.state==='match'?'Соответствует эталону':'Ожидается первичная инвентаризация'}</p><p>Отличия подтверждаются двумя отдельными успешными снимками. Это изменение видимых Windows моделей, а не доказательство физического снятия устройства.</p>{d.peripheralBaseline?.missing.map((x,i)=><p key={'m'+i}>Отсутствует: {x.name}</p>)}{d.peripheralBaseline?.added.map((x,i)=><p key={'a'+i}>Добавлено: {x.name}</p>)}</section></div></>}
 {section==='Подготовка'&&<> <section className="panel"><h3>Первичная подготовка станции</h3>{s?.preparation&&s.preparation.stationId===id?<p>Первичная проверка: {date(s.preparation.at)} · исходный отчёт сохранён.</p>:<p>Нет отчёта первоначальной установки. Не требуется переустановка.</p>}
 {([s?.preparation,s?.preparationRecheck] as (Preparation|null|undefined)[]).map((r,i)=>r&&r.stationId===id&&<div className="diagnostic-row" key={i}><strong>{i===0?'При установке':'Ручная перепроверка'} · {date(r.at)}</strong><p>Политика SSH (при установке): {({'configured':'Применена','failed':'Ошибка подготовки','not-requested':'Не передана / существующий канал'} as Record<string,string>)[r.sshPolicy]||'Неизвестно'} · служба: {({'running':'Работала','stopped':'Остановлена','not-detected':'Не обнаружена','other':'Другое состояние'} as Record<string,string>)[r.sshService]||'Неизвестно'}. Доверие к host key и реальный вход SSH отдельно не подтверждены.</p><p>Плата: {r.board||'—'} · BIOS {r.bios||'—'}</p><p>Wake-on-LAN: {r.wakeOnLan==='enabled'?'Включён в BIOS (физическое пробуждение не проверено)':r.wakeOnLan==='manual-required'?(i===0&&s?.preparationRecheck?.stationId===id?'При установке был отключён; сверяйтесь с последней перепроверкой.':(r.firmwareProfile==='dell-optiplex-wol'?'Требуется вручную: Dell OptiPlex → Power / Power Management → Wake on LAN; LAN Only, если доступно. Только в окно обслуживания, без PXE Boot.':'Требуется вручную: Lenovo ThinkCentre → Power → Automatic Power On → Wake on LAN = Enabled. Только в окно обслуживания.')):r.wakeOnLan==='manual-review'?'Документированная модель MSI, текущие значения не подтверждены.':'Поддержка или значение не определены; обязательных действий нет.'}</p>{!(i===0&&s?.preparationRecheck?.stationId===id)&&<MsiPreparation report={r}/>}{r.firmwareProfile==='dell-optiplex-wol'&&<p>Источник: установленный Dell Command | Monitor. <ActionLink href="https://www.dell.com/support/kbdoc/en-us/000175490/dell-command-powershell-provider-wakeon-lan-wlan" target="_blank" rel="noopener noreferrer">Документация Dell</ActionLink>. Физическое пробуждение не проверено.</p>}<WindowsWakePreparation report={r}/></div>)}
 <button className="secondary" disabled={!canRecheck} onClick={()=>void recheckPreparation()}>Перепроверить конфигурацию</button>{preparationNotice&&<p role="status">{preparationNotice}</p>}<p>Только чтение. Автоматические изменения BIOS не выполняются. Исторический снимок не заменяет свежую проверку.</p></section>
 {id&&<SshCandidatePanel key={id} {...props} stationId={id}/>}</>}
 {section==='Периферия'&&<> <AudioStatusPanel {...props} stationId={id}/>
 <PeripheralPresencePanel {...props} stationId={id}/>
 <PeripheralAssetsPanel {...props} stationId={id} stations={stations}/></>}
 {section==='События'&&<> <section className="panel incident-results">
  <div className="section-heading"><h3>Перезагрузки и завершение Windows</h3>
   <a className="incident-pc" href={'#incidents?pc='+encodeURIComponent(id)}>Все инциденты ПК</a></div>
  <p>{s?.eventHealth?.restartEvents==null?'Отчёт Windows отсутствует.':('Отчёт Windows от '+date(s.eventHealth.at)+(s.eventHealth.restartEventsCapped?' · достигнут лимит выборки':''))}</p>
  <p>События за 7 дней. Время запуска относится к записи, несколько записей могут описывать одну перезагрузку.</p>
  {!d.restartHistory?.length?<p>Нет сохранённых событий.</p>:<DataTable listOnly columns={['Время записи','Событие','Процесс','Задание F5']}>
   {d.restartHistory.map(x=><tr key={x.evidence.provider+':'+x.evidence.recordId+':'+x.evidence.at}>
    <td><EventTime event={x.evidence}/></td><td><EventType event={x.evidence}/></td>
    <td>{x.evidence.process||'—'}</td><td><JobAttribution detail={x}/></td>
   </tr>)}
  </DataTable>}</section>
 <section className="panel"><h3>События Windows и оборудования</h3>{s?.eventHealth?.groups.map(x=><p key={x.key}>{x.key} · 24 ч: {number(x.count24h)} · 7 дн.: {number(x.count7d)}{x.capped?' · лимит выборки':''} · {date(x.latest)}</p>)}{d.equipmentHistory?.map((x,i)=><p key={i}>{date(x.at)} · {x.scope} · {x.kind} · {x.details.join(', ')}</p>)}</section></>}</>}
 </div>;
}

function Presence({online,label}:{online:boolean;label?:string}){
 return <span className="monitor-status" data-tone={online?'ok':'idle'}>{label&&label+' · '}{online?'В сети':'Нет связи'}</span>;
}
function ComputerName({name,open}:{name:string;open:()=>void}){
 return <button className="monitor-name" onClick={open}><StationModel/><b>{name}</b><ChevronRight size={15}/></button>;
}

function MaintenanceCard({id,back,compare,fromModel,...props}:PageProps&{id:string;back:()=>void;compare?:()=>void;fromModel:boolean}){
 const [view,setView]=useState('Обслуживание');
 const report=useResource<MaintenancePage>('/diagnostics/maintenance?stationId='+encodeURIComponent(id),props,15000);
 const hardware=useResource<Hardware>(view==='Обслуживание'?'/agents/'+encodeURIComponent(id)+'/hardware':null,props,15000);
 const pc=report.data?.rows.find(x=>x.id===id);
 const factors=hardware.data?.health?.factors||[];
 const goBack=<button className="secondary" onClick={back}><ArrowLeft size={16}/>{fromModel?'К модели':'К списку'}</button>;
 if(!pc)return <section className="panel">{goBack}<p>{report.error||(report.loading?'Загрузка…':'Станция не найдена')}</p></section>;
 return <div className="monitor-stack">
  <header className="station-heading">
   <div className="station-identity"><StationModel/><div><h2>{pc.name}</h2><span className="monitor-status" data-tone={pc.status}>{maintenanceLabels[pc.status]}</span></div></div>
   <div className="station-states"><Presence label="Агент" online={pc.agentOnline}/><Presence label="Служба" online={pc.serviceOnline}/></div>
   <div className="toolbar">{goBack}{compare&&<button onClick={compare}><GitCompareArrows size={16}/>Сравнить ПК</button>}</div>
  </header>
  {report.error&&<p role="alert">{report.error}</p>}
  <Sections label="Карточка обслуживания" items={['Обслуживание','Оборудование и графики','Проверки за сутки','Конфигурация']} value={view} onChange={setView}/>
  {view==='Обслуживание'&&<>
   <Metrics items={[{label:'Оценка',value:number(pc.score,'%')},{label:'Покрытие',value:number(pc.coverage,'%')},
    {label:'Ошибки',value:number(pc.errors)},{label:'Предупреждения',value:number(pc.warnings)}]}/>
   <div className="monitor-columns">
    <section className="panel monitor-stack">
     <div className="section-heading"><h3>Что проверить</h3><small>{date(pc.measuredAt)}</small></div>
     {pc.issues.length?<DataTable listOnly columns={['Причина и рекомендация']}>{pc.issues.map((issue,i)=>
      <tr key={issue.code+i}><td><div className="monitor-reason">
       <span className="monitor-status" data-tone={issue.severity==='error'?'urgent':issue.severity==='warning'?'attention':'idle'}>
        {issue.severity==='error'?'Срочно':issue.severity==='warning'?'Внимание':'Сведения'}
       </span>{issue.observedAt&&<small>{date(issue.observedAt)}</small>}
       <strong>{issue.evidence}</strong><span>{issue.action}</span>
      </div></td></tr>)}</DataTable>:<p>По доступным данным замечаний нет.</p>}
    </section>
    <section className="panel monitor-stack">
     <h3>Покрытие диагностики</h3>
     {hardware.error?<p role="alert">{hardware.error}</p>:!factors.length?<p>{hardware.loading?'Загрузка…':'Нет измерений'}</p>:
      <><small>Последний снимок · {date(hardware.data?.latest?.at)}</small>
      <DataTable listOnly columns={['Проверка','Оценка','Покрытие']}>{factors.map(f=><tr key={f.key}>
       <td>{f.detail?<details><summary>{f.label}</summary><small>{f.detail}</small></details>:f.label}</td>
       <td>{number(f.score,'%')}</td><td>{number(f.coverage,'%')}</td>
      </tr>)}</DataTable></>}
    </section>
   </div>
  </>}
  {view==='Оборудование и графики'&&<StationHardware {...props} stationId={id}/>}
  {view==='Проверки за сутки'&&<DeviceCarePanel {...props} stationId={id}/>}
  {view==='Конфигурация'&&<Configuration {...props} id={id}/>}
 </div>;
}

type FpsRow={id:string;fps:number|null;low1Fps:number|null;samples:number};
function compareResult(a:FpsRow|undefined,b:FpsRow|undefined,names:string[],min:number){
 if(!a?.fps||!b?.fps||Math.min(a.samples,b.samples)<min)return 'Для сравнения FPS нужно хотя бы '+min+' замеров в одной игре на каждом ПК.';
 const lead=a.fps>b.fps?0:1,fast=lead?b:a,slow=lead?a:b;
 const gap=Math.abs(a.fps-b.fps)*100/Math.min(a.fps,b.fps);
 if(gap<5)return 'Средняя частота кадров отличается менее чем на 5 %. Явного лидера нет.';
 return names[lead]+' быстрее в этой игре на '+number(gap,' %')+' по среднему FPS.'+
  (fast.low1Fps&&slow.low1Fps?(fast.low1Fps>slow.low1Fps?' При просадках частота кадров тоже выше.':fast.low1Fps<slow.low1Fps?' При просадках лучше '+names[1-lead]+'.':''):'')+
  ' Разрешение и настройки игры могут отличаться.';
}
function capacityNotes(samples:(Sample|null|undefined)[],names:string[]){
 const [a,b]=samples;
 if(!a||!b)return '';
 const more=(x:number|null|undefined,y:number|null|undefined,label:string)=>{
  if(!x||!y||Math.abs(x-y)<Math.min(x,y)*.1)return '';
  return 'У '+names[x>y?0:1]+' больше '+label+' ('+bytes(Math.max(x,y))+' против '+bytes(Math.min(x,y))+').';
 };
 const video=(sample:Sample)=>sample.gpus?.length===1?(sample.gpus[0].totalMiB||0)*1024**2:0;
 return [more(video(a),video(b),'видеопамяти'),more(a.ramTotal,b.ramTotal,'оперативной памяти')].filter(Boolean).join(' ');
}
function CompareStations({initial,stations,back,...props}:PageProps&{initial:string;stations:Station[];back:()=>void}){
 const [left,setLeft]=useState(initial||stations[0]?.id||''),[right,setRight]=useState(stations.find(x=>x.id!==left)?.id||''),[game,setGame]=useState('');
 const ids=[left,right].map(id=>stations.some(s=>s.id===id)?id:'');
 const a=useResource<Hardware>(ids[0]?'/agents/'+encodeURIComponent(left)+'/hardware':null,props,15000);
 const b=useResource<Hardware>(ids[1]?'/agents/'+encodeURIComponent(right)+'/hardware':null,props,15000);
 const catalog=useResource<{games:{name:string}[]}>('/analytics?days=7',props,60000),games=catalog.data?.games||[];
 const subject=games.some(g=>g.name===game)?game:games[0]?.name||'';
 const fps=useResource<{minimumSamples:number;stations:FpsRow[]}>(subject?'/analytics/performance?'+new URLSearchParams({name:subject,hours:'168'}):null,props,30000);
 const names=ids.map(id=>stations.find(pc=>pc.id===id)?.name||'—');
 const stats=ids.map(id=>fps.data?.stations.find(x=>x.id===id));
 const samples=[a.data?.latest?.sample,b.data?.latest?.sample];
 const issue=a.error||b.error||catalog.error||fps.error;
 const rows=[
  ['Средний FPS',...stats.map(x=>number(x?.fps))],['FPS при просадках',...stats.map(x=>number(x?.low1Fps))],['Замеры',...stats.map(x=>number(x?.samples))],
  ['Процессор',...samples.map(s=>s?.cpu)],['Ядра',...samples.map(s=>number(s?.parts?.processors?.[0]?.cores))],
  ['Видеокарты',...samples.map(s=>s?.gpus?.map(g=>g.name).join(', '))],
  ['Видеопамять',...samples.map(s=>s?.gpus?.map(g=>number(g.totalMiB,' МиБ')).join(', '))],['Оперативная память',...samples.map(s=>bytes(s?.ramTotal))],
  ['Материнская плата',...samples.map(s=>s?.board)],['Накопители',...samples.map(s=>s?.parts?.storage?.map(d=>d.model).join(', '))],
  ['Состояние',...[a,b].map(x=>number(x.data?.health?.score,'%'))],['Последний снимок',...[a,b].map(x=>date(x.data?.latest?.at))]
 ];
 return <section className="panel monitor-stack">
  <div className="section-heading"><h2>Сравнение ПК</h2><button className="secondary" onClick={back}><ArrowLeft size={16}/>Назад</button></div>
  <div className="monitor-match">
   {ids.map((id,i)=><div key={i} className="monitor-match-pc"><StationModel/>
    <SelectField label={i?'Второй ПК':'Первый ПК'} value={id} onChange={i?setRight:setLeft}
     options={stations.map(s=>({label:s.name,value:s.id,disabled:ids[1-i]===s.id,detail:s.serviceOnline?'Есть связь':'Последний снимок'}))}/>
   </div>)}
  </div>
  {issue&&<p role="alert">{issue}</p>}
  <div className="monitor-verdict">
   {games.length>0&&<SelectField label="Игра за 7 дней" value={subject} onChange={setGame} options={games.map(g=>({label:g.name,value:g.name}))}/>}
   <div><h3>Игровая производительность</h3>
    <p>{!ids.every(Boolean)?'Выберите две станции.':catalog.loading||fps.loading?'Загрузка…':!subject?'За 7 дней нет данных об играх.':
      fps.error?'Нет свежих данных.':compareResult(stats[0],stats[1],names,fps.data?.minimumSamples||5)}</p>
    <small>{capacityNotes(samples,names)}</small>
   </div>
  </div>
  <div className="monitor-vs">
   <table><thead><tr><th scope="col">{names[0]}</th><th scope="col">Параметры</th><th scope="col">{names[1]}</th></tr></thead>
    <tbody>{rows.map(([label,x,y])=><tr key={label}><td>{x||'—'}</td><th scope="row">{label}</th><td>{y||'—'}</td></tr>)}</tbody>
   </table>
  </div>
 </section>;
}

function ModelCard({model,open,back,...props}:PageProps&{model:CatalogRow;open:(id:string)=>void;back:()=>void}){
 // A search by station narrows the distribution. Look up the actual model before listing its peers.
 const filter=new URLSearchParams({category:model.category,query:model.model.slice(0,128),size:'100',...(model.manufacturer?{manufacturer:model.manufacturer}:{})});
 const detail=useResource<CatalogPage>('/hardware/catalog?'+filter,props,15000);
 const current=detail.data?.rows.find(x=>x.model===model.model&&x.manufacturer===model.manufacturer&&x.capacityBytes===model.capacityBytes&&x.unit===model.unit);
 const item=current||model;
 const units=item.unit==='component'?'Компонентов':item.unit==='station'?'Станций':'Записей Windows';
 return <div className="monitor-stack">
  <header className="station-heading">
   <div className="station-identity"><Cpu size={24}/><div><h2>{item.model}</h2><small>{categoryLabels[item.category]}</small></div></div>
   <button className="secondary" onClick={back}><ArrowLeft size={16}/>К комплектующим</button>
  </header>
  <Metrics items={[{label:'Производитель',value:item.manufacturer||'—'},...(item.capacityBytes!=null?[{label:'Ёмкость',value:bytes(item.capacityBytes)}]:[]),
   {label:'Станций',value:number(item.stations)},{label:units+' по свежим данным',value:number(item.freshCount)},{label:'По старым снимкам',value:number(item.lastKnownCount)}]}/>
  <section className="panel monitor-stack">
   <h3>Где установлена эта модель</h3>
   {detail.error&&<p role="alert">{detail.error}</p>}
   {!current&&<small>{detail.loading?'Ищем все станции…':'Показаны только данные из последней выборки.'}</small>}
   <DataTable listOnly columns={['Станция',units,'Данные','Последний снимок']}>
    {item.distribution.map(s=><tr key={s.id}><td><ComputerName name={s.name} open={()=>open(s.id)}/></td><td>{s.quantity}</td>
     <td><span className="monitor-status" data-tone={s.fresh?'ok':'idle'}>{s.fresh?'Актуальны':'Устарели'}</span></td>
     <td>{date(s.at)}</td></tr>)}
   </DataTable>
  </section>
 </div>;
}

function Monitoring(props:PageProps){
 const [tab,setTab]=useState('ПК на обслуживание'),[query,setQuery]=useState(''),[filter,setFilter]=useState(''),[page,setPage]=useState(0),[size,setSize]=useState(25);
 const [id,setId]=useState(stationFromHash),[model,setModel]=useState<CatalogRow|null>(null),[compare,setCompare]=useState(false),[fresh,setFresh]=useState(false);
 const fleet=useResource<Station[]>('/agents',props,15000);
 const stations=[...fleet.data??[]].sort((a,b)=>a.name.localeCompare(b.name,'ru',{numeric:true}));
 const parts=tab==='Комплектующие',listing=!id&&!compare&&!model;
 const params=new URLSearchParams({page:String(page),size:String(size),...(query.trim()?{query:query.trim()}:{}),
  ...(filter?{[parts?'category':'status']:filter}:{}),...(parts&&fresh?{freshOnly:'true'}:{})});
 const service=useResource<MaintenancePage>(listing&&!parts?'/diagnostics/maintenance?'+params:null,props,15000);
 const catalog=useResource<CatalogPage>(listing&&parts?'/hardware/catalog?'+params:null,props,15000);
 const care=useResource<{id:string;alerts:{priority:string}[]}[]>(listing&&!parts?'/device-care':null,props,30000);
 const byStation=new Map(care.data?.map(s=>[s.id,s.alerts]));
 const total=(parts?catalog.data?.totalModels:service.data?.total)??0;
 const labels=parts?categoryLabels:maintenanceLabels;
 const resource=parts?catalog:service;
 useEffect(()=>{
  if(resource.data&&resource.data.pageIndex!==page)setPage(resource.data.pageIndex);
 },[resource.data,page]);
 useEffect(()=>{
  function sync(){
   if(location.hash.split('?')[0]!=='#hardware')return;
   setId(stationFromHash());setCompare(false);
  }
  window.addEventListener('hashchange',sync);return()=>window.removeEventListener('hashchange',sync);
 },[]);
 function open(station:string){
  setId(station);
  location.hash=station?'hardware?pc='+encodeURIComponent(station):'hardware';
 }
 if(compare)return <CompareStations {...props} initial={id} stations={stations} back={()=>setCompare(false)}/>;
 const canCompare=stations.length>=2&&!fleet.error;
 if(id)return <MaintenanceCard key={id} {...props} id={id} back={()=>open('')} fromModel={!!model} compare={canCompare?()=>setCompare(true):undefined}/>;
 if(model)return <ModelCard {...props} model={model} open={open} back={()=>setModel(null)}/>;
 return <div className="monitor-stack">
  <div className="section-heading">
   <Sections label="Мониторинг" items={['ПК на обслуживание','Комплектующие']} value={tab} onChange={v=>{setPage(0);setQuery('');setFilter('');setTab(v);}}/>
   <button className="secondary" disabled={!canCompare} onClick={()=>setCompare(true)}><GitCompareArrows size={16}/>Сравнить ПК</button>
  </div>
  <section className="panel monitor-stack">
   <div className="toolbar monitor-filters">
    <input type="search" aria-label="Поиск" placeholder={parts?'Модель или производитель':'ПК или причина проверки'} value={query} maxLength={128} onChange={e=>{setQuery(e.target.value);setPage(0);}}/>
    <SelectField label={parts?'Категория':'Приоритет'} value={filter} onChange={v=>{setFilter(v);setPage(0);}} options={[{value:'',label:'Все'},...Object.entries(labels).map(([value,label])=>({value,label}))]}/>
    {parts&&<label><input type="checkbox" checked={fresh} onChange={e=>{setFresh(e.target.checked);setPage(0);}}/> Только актуальные</label>}
   </div>
   {resource.error&&<p role="alert">{resource.error}</p>}
   {fleet.error&&<p role="alert">{fleet.error}</p>}
   {!parts&&care.error&&<p role="alert">Проверки за сутки недоступны. {care.error}</p>}
   {parts?<DataTable listOnly paged summary={'Моделей · '+total} columns={['Комплектующее','Категория','Ёмкость','Станций','Актуально']}>
    {catalog.data?.rows.map((p,i)=><tr key={i}><td><button className="monitor-name" onClick={()=>setModel(p)}><Cpu size={19}/><span>{p.model}<small>{p.manufacturer}</small></span><ChevronRight size={15}/></button></td>
     <td>{labels[p.category]||p.category}</td><td>{bytes(p.capacityBytes)}</td><td>{p.stations}</td><td>{p.distribution.filter(x=>x.fresh).length} из {p.stations}</td></tr>)}
   </DataTable>:<DataTable listOnly paged summary={'Станций · '+total} columns={['Станция','Приоритет','Агент','Служба','Оценка','Покрытие','Устройства за сутки']}>
    {service.data?.rows.map(pc=>{
     const alerts=byStation.get(pc.id);
     return <tr key={pc.id}>
      <td><ComputerName name={pc.name} open={()=>open(pc.id)}/></td>
      <td><span className="monitor-status" data-tone={pc.status}>{labels[pc.status]}</span></td><td><Presence online={pc.agentOnline}/></td><td><Presence online={pc.serviceOnline}/></td>
      <td>{number(pc.score,'%')}</td><td>{number(pc.coverage,'%')}</td>
      <td>{alerts?.length?<span className="monitor-status" data-tone={alerts.some(a=>a.priority==='urgent')?'urgent':'attention'}>Проверить · {alerts.length}</span>:'—'}</td>
     </tr>;
    })}
   </DataTable>}
   {!total&&!resource.error&&<small>{resource.loading?'Загрузка…':'Нет совпадений'}</small>}
   <Pagination total={total} page={page} size={size} sizes={[25,50,100]} onPage={setPage} onSize={v=>{setPage(0);setSize(v);}}/>
  </section>
 </div>;
}
export function HardwarePanel({stationId,initial,...props}:PageProps&{stationId?:string;initial?:InitialHardware}){
 return stationId?<StationHardware key={stationId} {...props} stationId={stationId} initial={initial}/>:<Monitoring {...props}/>;
}
