import {ActionTabs,TaskDirectory} from './Navigation';
import {TargetScope} from './TargetScope';
import {useWorkspace} from './Workspace';
import {HallSurface,DutySurface,type SeatInfo} from './FleetSurfaces';
import {FleetSelection,SelectionMark} from './FleetSelection';
import {useFleetOrder} from './FleetOrder';
import {askConfirm,askText} from './ActionDialog';
import {SimpleStats} from './SimpleMode';
import {MissingDevices,PeripheralOverview,missingLabel,missingLinks,type PeripheralLinks} from './PeripheralLinks';
import {useSoftwareScan} from './SoftwareScan';
import {linuxGuestAi,linuxIssue,linuxLighting,linuxMode,openRgbSetup} from './LinuxStation';
import {StationConsole} from './SshConsole';
import {appReady,launcherStatus,appCommands,appGroup,appGroups,appHelp,mediaCommand,localLaunch,localLaunchIssue,gtaLaunch,gtaModes,gtaPlus} from './DesktopApps';
import {LightingDefaults,SdkStatus,WorkerStatus,workerReason} from './StationReadiness';
import type {LightingCheck,SdkReport} from './StationReadiness';
import {DataTable,ViewSwitch} from './DataTable';
import {Device} from './PolicyColors';
import './StationLighting.css';
import {StationModel} from './StationModel';
import {CircleAlert,ChevronRight,Layers,Terminal,Usb,Unplug,Palette,ChevronDown,RefreshCw,SlidersHorizontal,MonitorCheck,MonitorOff,MonitorCog,MonitorPlay,PanelsTopLeft,Activity,CircleStop,Server} from 'lucide-react';
import {WebsitePanel} from './WebsitePanel';
import {HardwarePanel} from './HardwarePanel';
import {TrafficPanel} from './TrafficPanel';
import {DeviceCarePanel} from './DeviceCarePanel';
import {FeatureSwitch,SelectField,choices,WorkspaceTabs,WorkspaceTabPanel} from './WorkspaceUi';
import {StationSoftware} from './StationSoftware';
import {GameLaunchStatus} from './GameLaunchStatus';
import {DesktopPanel} from './DesktopPanel';
import {PolicyPanel} from './PolicyPanel';
import {StationNotices,type NoticeKind} from './StationNotices';
import {NetworkBadges,NetworkFilters,networkDescription,networkMatch,type NetworkFilter,type NetworkReport} from './NetworkBadges';

import {PeripheralFindings} from './PeripheralFindings';
import {PowerPanel,restartIssue,restartModes,restartWarning} from './PowerPanel';
import {ClubCompatibilityPanel} from './ClubCompatibilityPanel';
import {StationOverview,StationFeatures,stationFromHash} from './StationWorkspace';
import {CommandPicker,CommandColorPicker,commandDescription} from './CommandPicker';
import {useState,useRef,useEffect,useLayoutEffect} from 'react';
import {BrowserSection,BrowserNavigation} from './BrowserSection';

import {GroupsPanel} from './GroupsPanel';
import type {Groups} from './GroupsPanel';
import {ProcessesPanel} from './ProcessesPanel';
import {DownloadRulesPanel} from './DownloadRulesPanel';
import {DownloadBadge,DownloadReview} from './DownloadAlerts';
import {writeAdmin,deleteAdmin} from './api';
import {useResource,date,number,StationSelect,stationAvailable} from './TelemetryUi';
import type {PageProps,Station} from './TelemetryUi';
import {useMutation,Feedback,StationPicker,Pagination} from './AdminUi';
interface Job {waitForDesktop?:boolean;mouseAfterGHub?:{jobId:string;color:string}|null;cancelRequested?:boolean;cancelledBy?:string|null;operatorNote?:string|null;id:string;kind:string;state:string;created:string;updated?:string;result?:string;progress?:string;origin?:string|null;actor?:string|null;restartConsent?:string|null;restartReason?:string|null;findings?:{key:string;state:string}[]}
interface Pc extends Station {peripheralLinks?:PeripheralLinks|null;updater?:{version?:string|null;state:string;target?:string|null}|null;serverHost?:boolean;networkBadges?:NetworkReport|null;zapretAllowed?:boolean;firmwareRestartReady?:boolean;apexNetworkReady?:boolean;warpFallbackReady?:boolean;networkIssues?:{zapret?:string|null;warp?:string|null}|null;remoteCommands?:boolean;desiredRgb?:{pc?:string;dram?:string;mouse?:string}|null;browserModes?:{key:string;state:string;override?:string|null;clubState?:string|null}[]; lastSeen:string|null;serviceLastSeen:string|null;serviceVersion:string|null;automationReady:boolean;adminPinConfigured:boolean;adminPinReady:boolean;health?:{score:number|null;coverage:number;state:string};snapshot?:{machine:string;os:string;agentVersion?:string;maintenanceAllowed?:boolean;elevated?:boolean;inventoryError?:string;devices:{class:string;name:string;status:string}[];rgb?:{at:string;setupAvailable?:boolean;pcLighting?:{mode:'msi'|'openrgb';package:'preparing'|'ready'|'reboot'|'driver'|'failed'};ghubSettings?:LightingCheck|null;sdks?:SdkReport[]|null;processes?:{key:string;state:string}[];openRgb?:{name:string;type:number;direct:boolean;target?:string|null}[]}};jobs:Job[]}
interface BatchResult {id:string;status:string;jobId:string|null}
const msiOptions=[
 {value:'rgb-pc',label:'MSI Center · доступные зоны'},
 {value:'rgb-msi-board',label:'Материнская плата · MB'},
 {value:'rgb-msi-dram',label:'Оперативная память · DRAM'},
 {value:'rgb-msi-both',label:'Плата и память'}
];
const lightingOptions=[...msiOptions,
 {value:'rgb-openrgb-pc',label:'OpenRGB · весь ПК'},{value:'rgb-openrgb-board',label:'OpenRGB · плата'},
 {value:'rgb-openrgb-dram',label:'OpenRGB · память'},{value:'rgb-openrgb-both',label:'OpenRGB · плата и память'}
];
const openRgbMemory=(kind:string)=>kind==='rgb-openrgb-dram'||kind==='rgb-openrgb-both';
function openRgbHelp(kind:string){
 const scope=kind==='rgb-openrgb-dram'?'Только оперативная память в режиме Direct. Остальные устройства сохранят свой цвет. ':
  kind==='rgb-openrgb-both'?'Только плата и память. Обе зоны должны поддерживать режим Direct. Остальные устройства сохранят свой цвет. ':'';
 return scope+'Агент попробует закрыть MSI Center, запустит OpenRGB в трее и проверит цвет. Мышь останется под управлением G HUB.';
}
const msiFallback='MSI Center запущен с правами администратора. Закройте его на ПК и выберите OpenRGB в списке «Контроллер и зона».';
const elevatedMsi=(job:Job)=>['failed','declined'].includes(job.state)&&/MSI Center[^.\n]*(?:правами администратора|повышенн|повышения прав)/i.test(job.result||'');
function lightingChoices(targets:Pc[]){
 return lightingOptions.map(o=>{
  const issue=openRgbMemory(o.value)&&targets.map(p=>msiIssue(p,o.value)).find(Boolean);
  return issue?{...o,disabled:true,detail:issue}:o;
 });
}
const packageLabel={preparing:'Подготовка OpenRGB',ready:'OpenRGB и PawnIO готовы',reboot:'PawnIO · нужна перезагрузка',driver:'PawnIO недоступен · память может не определиться',failed:'Ошибка установки OpenRGB'};
const mouseHelp='Агент проверит настройки G HUB до трёх раз. При расхождениях на свободном ПК он включит игровую подсветку и снимет постоянный профиль. На передачу цвета через Logitech LED SDK отводится ещё до трёх попыток.';
const mouseApproval='На свободных ПК Windows разрешить обновление уже установленного G HUB перед сменой цвета? F5 запустит его при подтверждении новой версии в каталоге Logitech и на станции. Окно G HUB может выйти на передний план. Если обновление не подтверждено, F5 сразу перейдёт к подсветке.';
const msiHelp='FlaUI откроет MSI Center. Если окно требует повышенных прав, агент 1.1.41 попробует OpenRGB для тех же зон. Цвет восстановится после перезагрузки.';
function msiIssue(p:Pc,key:string){
 const managed=p.snapshot?.rgb?.pcLighting;
 if(key.startsWith('rgb-openrgb-')){
  if(linuxMode(p)||!managed)return 'Обновите агент и службу Windows для управления OpenRGB.';
  if(openRgbMemory(key)&&(document.documentElement.dataset.release!=='1.1.41'||p.snapshot?.agentVersion!=='1.1.41'))
   return 'Для управления памятью через OpenRGB нужен агент Windows 1.1.41.';
  if(openRgbMemory(key)&&managed.package!=='ready')return managed.package==='driver'?'Для управления памятью нужен работающий PawnIO.':packageLabel[managed.package];
  if(managed.package==='preparing'||managed.package==='failed')return packageLabel[managed.package];
  return '';
 }
 if(!key.startsWith('rgb-msi-'))return '';
 if(linuxMode(p)||!p.snapshot?.rgb?.setupAvailable||!['1.1.26','1.1.27','1.1.28','1.1.29','1.1.30','1.1.31','1.1.32','1.1.33','1.1.34','1.1.35','1.1.36','1.1.37','1.1.38','1.1.39','1.1.40','1.1.41'].includes(p.snapshot?.agentVersion||''))return 'Обновите Agent Windows и дождитесь отчёта о подсветке.';
 if(!managed&&key!=='rgb-msi-board'&&liveLighting(p)&&p.snapshot.rgb.processes?.some(x=>x.key==='fury-ctrl'&&x.state==='observed'))return 'Для изменения цвета памяти закройте FURY CTRL.';
 return '';
}
const usbOptions=[
 {value:'usb-reconnect-headset',label:'Гарнитура'},
 {value:'usb-reconnect-mouse',label:'Мышь'},
 {value:'usb-reconnect-keyboard',label:'Клавиатура'}
] as const;
const usbKinds=new Set<string>(usbOptions.map(x=>x.value));
const usbTitle='Переподключить USB';
const usbScope='Служба по очереди переподключит все подходящие устройства выбранного типа на этом ПК (до трёх). Перед каждым следующим она проверит, что предыдущее снова доступно.';
const usbWarning='Windows удалит узел каждого устройства и заново обнаружит его. Пакеты драйверов сохранятся, ПК не перезагрузится.';
const commands=[
 ...appCommands,
 ['Проверить Chrome и Selenium','chrome-check'],['Проверить загрузку Steam','chrome-check-steam'],
 ['Проверить загрузку Discord','chrome-check-discord'],['Проверить загрузку YouTube','chrome-check-youtube'],
 ['Проверить SSH, BIOS и WoL','preparation-recheck'],
 ['Закрыть процесс','process-close'],
 ...usbOptions.map(({value,label})=>[usbTitle+' · '+label,value] as const),
 ['Обновить инвентаризацию','inventory'],['Проверка устройств через сайты','device-test'],['Локальная диагностика периферии','device-test-local'],['Открыть агент','agent-fullscreen'],['Диагностика Windows','fix-windows-diagnose'],['SMART','fix-storage-health'],['BCD / EFI / WinRE','fix-boot-diagnose'],['Диагностика Apex','fix-apex-diagnose'],['Диагностика сети игр','fix-game-network-diagnose'],['Подготовка проверенного пакета Zapret','fix-network-stage-zapret'],['Запустить Zapret','fix-apex-network'],['Перезапустить утверждённый профиль Zapret','fix-apex-network-restart'],['Zapret → WARP','fix-apex-warp'],
 ['CHKDSK · чтение','fix-windows-chkdsk-read'],['SFC · проверка','fix-windows-sfc-verify'],['DISM · быстрая проверка','fix-windows-dism-check'],['DISM · полная проверка','fix-windows-dism-scan'],['DISM · восстановление','fix-windows-dism-restore'],['SFC · восстановление','fix-windows-sfc-repair'],
 ['Остановить Zapret','network-stop-zapret'],['Отключить WARP','network-stop-warp'],['Отключить WARP и остановить Zapret','network-stop-both'],
 ['Восстановить FACEIT AC','fix-faceit-ac'],['Проверка ПО','update-software-scan'],['Проверка NVIDIA','update-nvidia-check'],['Обновление драйвера NVIDIA','update-nvidia-driver'],['Обновление NVIDIA App','update-nvidia-app'],['Обновление G HUB','update-ghub'],['Обслужить Steam','update-launcher-steam'],['Обслужить Epic Games Launcher','update-launcher-epic'],['Обслужить Riot Client','update-launcher-riot'],['Обслужить Battle.net','update-launcher-battlenet'],['Обслужить TLauncher','update-launcher-tlauncher'],['Обслужить EA app','update-launcher-ea-app'],['Обслужить Ubisoft Connect','update-launcher-ubisoft'],['Обслужить GOG GALAXY','update-launcher-gog'],
 ['Гостевая приватность','browser-overrides'],['Подсветка ПК','rgb-pc'],['Подсветка мыши','rgb-mouse'],['G HUB · настройки по умолчанию','rgb-setup-ghub'],['Перезагрузка','restart-pc'],['Перезагрузка в UEFI','restart-firmware']
] as const;
const servicing=new Set(['fix-windows-chkdsk-read','fix-windows-sfc-verify','fix-windows-dism-check','fix-windows-dism-scan','fix-windows-dism-restore','fix-windows-sfc-repair']);
const preparationNotice='Проверка подготовки назначена. Результат появится в карточке ПК на вкладке «История команд».';
const networkFix=new Set(['fix-apex-network','fix-apex-network-restart','fix-apex-warp']);
const vendorUpdates=new Set(['update-ghub','update-nvidia-app','update-nvidia-driver']);
const afterGameHelp='F5 подождёт свободного рабочего стола до 30 минут. Если ПК уже свободен, установка может начаться сразу. До запуска задание можно отменить в истории команд.';
function afterGameIssue(pc:Pc){
 const release=document.documentElement.dataset.release;
 if(linuxMode(pc)||!/Windows/i.test(pc.snapshot?.os||'')||!pc.online||!pc.serviceOnline)return 'Нужен ПК Windows с агентом и службой в сети.';
 if(!release||pc.serviceVersion!==release||pc.snapshot?.agentVersion!==release)return 'Обновите агент и службу Windows до версии панели.';
 return pc.automationStatus==='occupied'?null:workerReason(pc);
}
function useAfterGame(pc:Pc|undefined,kind:string,session:PageProps['session'],blocked:boolean){
 const [requested,setRequested]=useState(false);
 const reason=!pc?'Выберите один ПК.':blocked?'Дождитесь готовности станции.':afterGameIssue(pc);
 const target=pc&&vendorUpdates.has(kind)&&!reason?pc.id+':'+kind:null;
 const revision=useRef(0);
 useLayoutEffect(()=>{
  setRequested(false);
  return ()=>{revision.current++;};
 },[target,session]);
 const checked=!!target&&requested;
 return {checked,revision,clear:()=>setRequested(false),
  message:checked?'\n\nВыполнить после игры. '+afterGameHelp:'',
  control:<div className="after-game">
   <label><input type="checkbox" autoComplete="off" disabled={!target} checked={checked} onChange={e=>setRequested(e.target.checked)}/>Выполнить после игры</label>
   <small>{reason||afterGameHelp}</small>
  </div>};
}
const appData='NVIDIA получит сведения о конфигурации ПК, установленных играх и приложениях, настройках, производительности, регионе и использовании NVIDIA App.';
const appManual='Без разрешения в панели решение по лицензии и передаче данных принимают на ПК.';
function NvidiaAppTerms({name,checked,change}:{name?:string;checked:boolean;change:(value:boolean)=>void}){
 return <section className="nvidia-app-terms" aria-label="Условия NVIDIA App">
  <strong>NVIDIA App 11.0.9.603 · без драйвера</strong>
  <span>{appData}</span>
  <div>
   <a href="https://www.nvidia.com/en-us/software/nvidia-app/terms/" target="_blank" rel="noopener noreferrer">Лицензия NVIDIA App</a>
   <a href="https://www.nvidia.com/ru-ru/about-nvidia/privacy-policy/" target="_blank" rel="noopener noreferrer">Политика конфиденциальности</a>
  </div>
  <label><input type="checkbox" autoComplete="off" checked={checked} disabled={!name} onChange={e=>change(e.target.checked)}/>
   <span>Принимаю условия лицензии и разрешаю передачу данных NVIDIA для этой установки{name?' на '+name:''}.</span>
  </label>
  <small>{checked?'Worker подтвердит согласие в проверенном установщике один раз. Другие версии и условия подтвердите на ПК.':appManual}</small>
 </section>;
}
const nvidiaBundleScope='Если драйвер актуален, установка не запускается. При наличии актуальной NVIDIA App F5 проверит «Драйверы» и попробует обновить указанную версию Game Ready через приложение. После начала обновления второй установщик не запускается. Для проверенного пакета Game Ready 621.47 Worker выберет драйвер и NVIDIA App, прокрутит соглашение и примет условия. Другие версии и новые условия подтвердите на ПК. При первом запуске F5 выберет Game Ready, отключит автооптимизацию игр и пропустит вход. Старый Worker может запросить подтверждение на ПК.';
async function approveCommand(kind:string,message:string,windowsMouse=false):Promise<{confirmNvidiaBundle?:true;confirmGHubBeforeMouse?:true}|null>{
 if(openRgbMemory(kind))return await askConfirm(message+'\n\n'+openRgbHelp(kind))?{}:null;
 if(kind==='rgb-mouse'&&windowsMouse)return await askConfirm(message+'\n\n'+mouseApproval+'\n\n'+mouseHelp)?{confirmGHubBeforeMouse:true}:null;
 if(kind!=='update-nvidia-driver')return await askConfirm(message)?{}:null;
 const consent='Нажимая «Подтвердить» для Game Ready 621.47 и NVIDIA App, вы разрешаете установку на выбранных ПК, принимаете условия лицензии NVIDIA и соглашаетесь передавать NVIDIA данные о конфигурации ПК, приложениях, производительности, регионе и использовании NVIDIA App.';
 if(!(await askConfirm(consent+'\n\n'+message+'\n\n'+nvidiaBundleScope)))return null;
 return {confirmNvidiaBundle:true};
}
const representative=(key:string)=>usbKinds.has(key)?usbOptions[0].value:key.startsWith('rgb-msi-')||key.startsWith('rgb-openrgb-')?'rgb-pc':key.startsWith('network-stop-')?'network-stop-zapret':key.startsWith('app-')?appGroup(key):networkFix.has(key)?'fix-apex-network':key.startsWith('update-launcher-')?'app-refresh-steam':vendorUpdates.has(key)?'update-ghub':key==='restart-firmware'?'restart-pc':key;
const groupTitles:Record<string,string>={...appGroups,[usbOptions[0].value]:usbTitle,'network-stop-zapret':'Отключение Zapret и WARP','fix-apex-network':'Zapret и WARP','update-ghub':'G HUB и NVIDIA'};
const commandCards=commands.filter(([,key])=>key!=='fix-network-stage-zapret'&&representative(key)===key).map(([label,key])=>[groupTitles[key]||label,key] as const);
const groupSearch=Object.fromEntries(Object.keys(groupTitles).map(k=>[k,commands.filter(([,key])=>representative(key)===k).flat().join(' ')]));
const names=new Map<string,string>(commands.map(([label,kind])=>[kind,label]));
groupSearch['rgb-pc']='OpenRGB PawnIO MSI Center Mystic Light DRAM MB материнская плата оперативная память FlaUI';
for(const option of lightingOptions.slice(1))names.set(option.value,option.value.startsWith('rgb-openrgb-')?option.label:'MSI Center · '+option.label);
names.set('update-rgb-sdk','Библиотеки подсветки');
names.set('update-keyboard-check','Проверка клавиатуры и ПО Redragon');
names.set('update-keyboard-cache','Загрузка пакетов клавиатуры в кэш');
names.set('update-keyboard-install','Установка Redragon 2.0 для клавиатуры UCAL');
names.set('rgb-keyboard','Временный цвет клавиатуры');
names.set('rgb-keyboard-persist','Сохранение цвета клавиатуры в F5');
names.set('rgb-keyboard-restore','Возврат эффекта клавиатуры');
const browsers=[['all','Все браузеры'],['edge','Microsoft Edge'],['yandex','Яндекс Браузер'],['firefox','Firefox'],['chrome','Google Chrome']] as const;
for(const [key,label] of browsers){names.set('browser-'+key+'-force',label+' · принудительное инкогнито');names.set('browser-'+key+'-normal',label+' · обычный режим');}
const jobStates:Record<string,string>={'region-blocked':'Для внешнего IP не подтверждён регион Россия',queued:'В очереди',delivered:'Выполняется',unknown:'Задание отсутствует в истории',completed:'Завершено',failed:'Ошибка',declined:'Отклонено',expired:'Истекло',cancelled:'Отменено',busy:'Занят',offline:'Не в сети','service-offline':'Служба не в сети','old-service':'Требуется совместимая служба','old-agent':'Обновите агент','automation-not-ready':'FlaUI не готов','not-ready':'Обслуживание недоступно','firmware-unavailable':'Вход в UEFI не подтверждён','network-profile-not-ready':'Нет проверенного профиля Zapret на ПК или пакета клуба на сервере','warp-profile-not-ready':'Проверьте пакеты Zapret и WARP в network-profiles на сервере','not-found':'ПК не найден','admin-required':'Нужен администратор'};
type CancelJob=(pc:Pc,job:Job)=>Promise<void>;
function inProgress(job:Job):job is Job&{state:'queued'|'delivered'}{
 return job.state==='queued'||job.state==='delivered';
}
function currentJob(pc:Pc){
 return pc.jobs.find((j):j is Job&{state:'delivered'}=>j.state==='delivered')??pc.jobs.find(inProgress);
}
const activeState=(pc:Pc)=>currentJob(pc)?.state;
const jobStatus=(job:Job)=>inProgress(job)&&job.cancelRequested?'Отмена запрошена':
 job.state==='queued'&&job.waitForDesktop?'Ожидаем рабочий стол':jobStates[job.state]||job.state;
const jobTitle=(job:Job)=>job.mouseAfterGHub?'G HUB перед подсветкой мыши · '+job.mouseAfterGHub.color:names.get(job.kind)||job.kind;
const active=(pc:Pc)=>!!activeState(pc);
const observedUpdater=(p:Pc,fresh:boolean)=>fresh&&p.serviceOnline&&!linuxMode(p)?p.updater?.version:null;
const updaterMismatch=(p:Pc,fresh:boolean)=>{
 const version=observedUpdater(p,fresh);
 return !!version&&!!p.serviceVersion&&version!==p.serviceVersion;
};
const versionMismatch=(p:Pc,fresh:boolean)=>!linuxMode(p)&&!!p.serviceVersion&&
 ((!!p.snapshot?.agentVersion&&p.serviceVersion!==p.snapshot.agentVersion)||updaterMismatch(p,fresh));
const modeLabels:Record<string,string>={forced:'Инкогнито',normal:'Обычный',disabled:'Без инкогнито',inherit:'Вернуть политику клуба',unknown:'Нет данных'};
const modeOptions=[{label:'Не менять',value:'skip'},...['forced','normal','disabled','inherit'].map(value=>({value,label:modeLabels[value]}))];
function modeSummary(pc:Pc){
 return browsers.slice(1).flatMap(([key,label])=>{const mode=pc.browserModes?.find(x=>x.key===key)?.override;return mode?[label+' · '+modeLabels[mode]]:[];}).join(', ');
}
function browserReady(pc:Pc,scope:string){const modes=pc.browserModes;return !linuxMode(pc)&&pc.serviceOnline&&!active(pc)&&modes?.length===4&&browsers.slice(1).every(([key])=>modes.filter(b=>b.key===key).length===1)&&modes.filter(b=>scope==='all'||b.key===scope).every(b=>['normal','forced','disabled'].includes(b.state));}
const selectable=(p:Pc)=>stationAvailable(p)&&!active(p);
const connection=(p:Pc)=>linuxMode(p)?(p.online?'full':'offline'):p.online&&p.serviceOnline?'full':p.serviceOnline?'service':p.online?'agent':'offline';
const statIcons={all:PanelsTopLeft,full:MonitorCheck,"agent-offline":MonitorCog,"agent-only":MonitorPlay,offline:MonitorOff,busy:Activity,disconnected:Unplug};
const connectionLabels={full:'В сети',service:'Только служба',agent:'Только агент',offline:'Нет связи'} as const;
const orderNames=new Intl.Collator('ru',{numeric:true,sensitivity:'base'});
const links=(pc:Pc,fresh:boolean)=>fresh&&pc.serviceOnline&&!linuxMode(pc)?pc.peripheralLinks:null;
function inventoryRows(pc:Pc|undefined,fresh:boolean){
 const rows=pc?.snapshot?.devices??[];
 const report=pc&&links(pc,fresh);
 // The service sees unplug events between Agent inventory scans. Unknown is not a disconnect.
 if(!report)return rows;
 const mouse=report.devices.find(d=>d.kind==='mouse')?.connected;
 const keyboard=report.devices.find(d=>d.kind==='keyboard')?.connected;
 return rows.filter(d=>{
  const kind=d.class?.toLowerCase();
  return !(kind==='mouse'&&mouse===false||kind==='keyboard'&&keyboard===false);
 });
}
const validScore=(p:Pc)=>typeof p.health?.score==='number'&&Number.isFinite(p.health.score)?Math.max(0,Math.min(100,p.health.score)):null;
const serverRole='На этом ПК работает F5 Server';
function ServerBadge(){
 return <span className="station-server-badge" title={serverRole}><Server size={13} aria-hidden="true"/>Сервер</span>;
}
function StationTile({pc:p,opened,selected,disabled,fresh,onOpen,onSelect,cancel,simple,place}:{place:ReturnType<ReturnType<typeof useFleetOrder>['tile']>;pc:Pc;simple:boolean;cancel?:CancelJob;opened:boolean;selected:boolean;disabled:boolean;fresh:boolean;onOpen:()=>void;onSelect:()=>void}){
 const linux=linuxMode(p),state=connection(p),score=validScore(p),job=currentJob(p),network=fresh?p.networkBadges:null;
 const last=fresh?p.jobs.at(-1):undefined;
 const failed=last?.state==='failed'&&!job?<span className="seat-failed" title={'Ошибка · '+jobTitle(last)}><CircleAlert size={14}/>Ошибка задания</span>:null;
 const title=[p.serverHost&&serverRole,networkDescription(network),missingLabel(links(p,fresh))].filter(Boolean).join('\n');
 if(simple){
  const summary=linux?'Linux':p.snapshot?.agentVersion===p.serviceVersion&&p.serviceVersion?'v'+p.serviceVersion:null;
  const note=[title,p.club,summary,p.snapshot?.machine!==p.name&&p.snapshot?.machine,
   'Последняя связь с агентом · '+date(p.lastSeen),modeSummary(p)].filter(Boolean).join('\n');
  return <article {...place.attrs} data-pick-id={p.id} data-pickable={fresh&&selectable(p)} className="simple-seat" data-connection={fresh?state:'unknown'} data-selected={selected}>
   <button type="button" data-pick-open aria-keyshortcuts="Space" aria-pressed={selected} className="seat-open" disabled={disabled} onClick={onOpen} aria-label={p.name+' · открыть компьютер'} aria-description={note} title={note}>
    <span className="seat-name"><StationModel/><span><strong>{p.name}</strong>
     <small><i/>{fresh?state==='full'?'В сети':connectionLabels[state]:'Нет данных'}</small></span></span>
    <span className="seat-signals">{failed}
     {p.serverHost&&<ServerBadge/>}<DownloadBadge id={p.id}/><MissingDevices report={links(p,fresh)}/><NetworkBadges data={network}/>
     {modeSummary(p)&&<span className="policy-badge" title={modeSummary(p)}>Свой режим</span>}
    </span>
    <span className="seat-health">{fresh&&score!=null?<><progress max={100} value={score} aria-label={'Здоровье '+p.name}/><b>{score}%</b></>:<small>{state==='offline'?'Связь · '+date(p.lastSeen):''}</small>}</span>
    <span className="seat-version" data-warn={versionMismatch(p,fresh)}>{job&&fresh?<b>{jobStatus(job)} · {jobTitle(job)}</b>:versionMismatch(p,fresh)?'Разные версии':linux?'Linux':null}<ChevronRight size={14} aria-hidden/></span>
   </button>
   {selected&&<SelectionMark name={p.name} disabled={disabled} remove={onSelect}/>}
   {fresh&&job&&<CancelJobButton station={p} job={job} cancel={cancel} compact/>}
   {place.grip}
  </article>;
 }
 return <article {...place.attrs} data-pick-id={p.id} data-pickable={fresh&&selectable(p)} className={'fleet-tile '+(opened?'opened ':'')+(selected?'chosen':'')} data-connection={fresh?state:'unknown'}>
 <button type="button" data-pick-open aria-keyshortcuts="Space" aria-pressed={selected} className="fleet-tile-main" title={title} aria-description={title} disabled={disabled} onClick={onOpen} aria-label={p.name+' · открыть компьютер'} aria-current={opened?'true':undefined}>
 <div className="fleet-tile-heading"><span className="fleet-monitor"><StationModel/></span><div className="fleet-tile-name"><div className="station-title-line"><strong title={p.name}>{p.name}</strong>{p.serverHost&&<ServerBadge/>}</div><DownloadBadge id={p.id}/>{modeSummary(p)&&<span className="policy-badge" title={modeSummary(p)}>Свой режим</span>}{p.snapshot?.machine!==p.name&&<small title={p.snapshot?.machine||p.club}>{p.snapshot?.machine||p.club}</small>}</div><span className="fleet-state"><i/>{fresh?(linux&&p.online?'Агент Linux в сети':connectionLabels[state]):'Нет свежих данных'}</span><div className="station-flags"><NetworkBadges data={network}/><MissingDevices report={links(p,fresh)}/>{failed}</div></div>
 <div className="fleet-versions" data-mismatch={versionMismatch(p,fresh)}>
  <span title={fresh?(p.online?'Агент в сети':'Агент не в сети'):undefined}>Agent <b>{p.snapshot?.agentVersion||'—'}</b></span>{linux?<span>Linux <b>{linux==='headless'?'CLI':'GUI'}</b></span>:<span title={fresh?(p.serviceOnline?'Служба в сети':'Служба не в сети'):undefined}>Service <b>{p.serviceVersion||'—'}</b></span>}
  {observedUpdater(p,fresh)&&<span>Updater <b>{observedUpdater(p,fresh)}</b></span>}
  {versionMismatch(p,fresh)&&<small>{updaterMismatch(p,fresh)&&p.snapshot?.agentVersion===p.serviceVersion?'Версия Updater отличается':'Разные версии'}</small>}
 </div>
 <div className="fleet-health">{linux?<span>Устройства <b>{p.snapshot?.devices?.length??0}</b></span>:<><span><span className="score-label">Здоровье</span> <b>{number(score,'%')}</b></span>{score!=null?<progress max={100} value={score} aria-label={'Оценка здоровья '+p.name}/>:<small className="fleet-health-empty">Нет измерений</small>}</>}</div>
 <div className="fleet-tile-bottom">{job&&fresh?<div className="station-job-summary" data-pending={job.cancelRequested}>
   <strong>{jobStatus(job)}</strong><small title={jobTitle(job)}>{jobTitle(job)}</small>
   <Progress job={job}/>
  </div>:<small><span className="timestamp-label">Последний Agent · </span>{date(p.lastSeen)}</small>}<span aria-hidden="true">›</span></div>
 </button>
 {selected&&<SelectionMark name={p.name} disabled={disabled} remove={onSelect}/>}
 {fresh&&job&&<div className="fleet-tile-actions"><CancelJobButton station={p} job={job} cancel={cancel} compact/></div>}
 {place.grip}</article>;
}
function Progress({job}:{job:Job}){
 if(!['queued','delivered','completed'].includes(job.state))return null;
 const progress=job.state==='delivered'?job.progress:undefined;
 const step=progress?.match(/(?:^|[\s:·])шаг\s+(\d{1,3})\s*(?:\/|из)\s*(\d{1,3})(?!\d)/i);
 if(step){
  const current=Number(step[1]),total=Number(step[2]);
  if(current>0&&current<=total){
   const caption='Шаг сценария '+current+' из '+total;
   return <><small>{caption}</small><progress aria-label={jobStatus(job)} aria-valuetext={caption} max={total} value={current}/></>;
  }
 }
 const percent=progress?.match(/(?:^|\D)(\d{1,3})%/);
 const value=job.state==='completed'?100:job.state==='queued'?0:percent?Math.min(99,Number(percent[1])):undefined;
 return <progress aria-label={jobStatus(job)} max={100} value={value}/>;
}
function CancelJobButton({station,job,cancel,compact}:{station:Pc;job:Job;cancel?:CancelJob;compact?:boolean}){
 if(!inProgress(job)||job.cancelRequested)return null;
 return <button type="button" className="secondary station-job-cancel" disabled={!cancel}
  aria-label={compact?'Отменить задание на '+station.name:'Отменить задание'}
  title={'Отменить «'+jobTitle(job)+'» на '+station.name} onClick={()=>void cancel?.(station,job)}>
  <CircleStop size={15} aria-hidden="true"/>{compact?'Отменить':'Отменить задание'}
 </button>;
}
function gameLaunch(job:Job){return gtaLaunch(job.kind)&&inProgress(job);}
function CurrentJob({station,job,cancel,compact=false}:{station:Pc;job:Job;cancel?:CancelJob;compact?:boolean}){
 return <div className="station-job-current">
  {!compact&&gameLaunch(job)?<GameLaunchStatus job={job}/>:<div className="station-job-summary" data-pending={job.cancelRequested}>
   <strong role="status">{jobStatus(job)}</strong><small>{jobTitle(job)}</small>
   <Progress job={job}/>
  </div>}
  <CancelJobButton station={station} job={job} cancel={cancel} compact/>
 </div>;
}
const fleetTabs=[['fleet','Станции'],['commands','Команды'],['rollout','Политики'],['groups','Группы и зоны'],['policies','Браузеры'],['pin','PIN-доступ'],['desktop','Рабочий стол']] as const;
type FleetView=typeof fleetTabs[number][0]|'detail'|'devices'|'club';
const stationTabs=[['overview','Обзор и графики'],['software','Программы и игры'],['tools','Устройства'],['processes','Система'],['network','Сеть'],['jobs','История команд']] as const;
const deviceTabs=[['tools','Периферия'],['equipment','Оборудование'],['rgb','Подсветка']] as const;
const systemTabs=[['processes','Процессы'],['startup','Автозагрузка'],['power','Питание'],['desktop','Рабочий стол'],['features','Гостевой AI']] as const;
type DetailTab=typeof stationTabs[number][0]|typeof deviceTabs[number][0]|typeof systemTabs[number][0];
const simpleTabs=[['fleet','Станции',PanelsTopLeft],['commands','Команды',Terminal],['rollout','Политики',Layers],['devices','Устройства',Usb]] as const;
function fleetLocation(simple:boolean):FleetView {
 const query=new URLSearchParams(location.hash.split('?')[1]||'');
 const view=location.hash.split('?')[0]==='#webrules'?'policies':query.get('view');
 if(!simple&&location.hash.split('?')[0]==='#club')return 'club';
 if(simple&&view==='groups')return 'groups';
 if(simple)return simpleTabs.find(([id])=>id===view)?.[0]||(query.has('pc')?'devices':'fleet');
 if(fleetTabs.some(([key])=>key===view))return view as FleetView;
 return query.get('pc')?'detail':'fleet';
}
export function StationsPanel(props:PageProps & {simple?:boolean}){
 const simple=!!props.simple;
 function policyFromHash(){
  const [page,query]=location.hash.split('?');
  const sub=new URLSearchParams(query).get('policy');
  return page==='#webrules'||sub==='sites'?'sites':sub==='check'?'check':sub==='downloads'?'downloads':'mode';
 }
 const [policy,setPolicy]=useState(policyFromHash);
 const {layout,data:{cards},update}=useWorkspace();
 const changeView=(cards:boolean)=>update({cards});
 const overview=layout==='overview';
 const Surface=layout==='hall'?HallSurface:DutySurface;
 const fleet=useResource<Pc[]>('/agents',props,3000),m=useMutation(props),groups=useResource<Groups>('/station-groups',props,15000);
 const [selected,setSelected]=useState<string[]>([]),[detailId,setDetailId]=useState(stationFromHash),[view,setView]=useState<FleetView>(()=>fleetLocation(simple)),[requestedTab,setDetailTab]=useState<'overview'|'features'|'software'|'tools'|'processes'|'startup'|'jobs'|'network'|'equipment'|'power'|'desktop'|'rgb'>('overview'),[page,setPage]=useState(0),[size,setSize]=useState(12),[jobPage,setJobPage]=useState(0),[kind,setKind]=useState<string>('agent-fullscreen'),[color,setColor]=useState('#ff7867'),[filter,setFilter]=useState('all'),[result,setBatchResult]=useState<BatchResult[]>([]),[pinOpen,setPinOpen]=useState(false),[groupId,setGroupId]=useState(''),[search,setSearch]=useState('');
 const pin=useRef<HTMLInputElement>(null),rows=fleet.data||[],ids=selected.filter(id=>rows.some(p=>p.id===id)),pc=rows.find(p=>p.id===detailId);
 const arrangement=useFleetOrder(rows,overview&&cards&&view==='fleet'&&!m.busy&&!fleet.error);
 const {sort,change:setSort}=arrangement;
 const linux=linuxMode(pc);
 const linuxTabs=[
  ['tools','Устройства'],
  ...(pc&&linuxGuestAi(pc)?[['features','Гостевой AI']] as const:[]),
  ...(pc&&linuxLighting(pc)?[['rgb','Подсветка']] as const:[]),
  ['jobs','История команд']
 ] as const;
 const detailTab=linux&&!linuxTabs.some(([key])=>key===requestedTab)?'tools':requestedTab;
 const [notice,setNotice]=useState<NoticeKind|null>(null);
 useEffect(()=>{if(view!=='commands')setNotice(null);},[view]);
 const processClose=kind==='process-close';
 const usbReconnect=usbKinds.has(kind);
 const usbRisk=kind==='usb-reconnect-headset'?'Звук и микрофон временно отключатся. Windows может изменить громкость и устройство по умолчанию. Проверьте их после подключения.':'Ввод с переподключаемого устройства может ненадолго прерваться.';
 const nvidiaApp=kind==='update-nvidia-app';
 const targets=rows.filter(p=>ids.includes(p.id)),single=processClose||kind==='fix-faceit-ac'||usbReconnect||nvidiaApp||kind==='rgb-setup-ghub'||kind.startsWith('app-')||kind==='preparation-recheck'||servicing.has(kind)||kind==='restart-firmware'||kind==='device-test-local'||kind.startsWith('update-launcher-');
 const linuxOnly=targets.length>0&&targets.every(p=>linuxMode(p));
 const zapretCheck=kind==='fix-apex-network'||kind==='fix-apex-network-restart';
 const olderZapret=zapretCheck?targets.filter(p=>{
  const v=/^(\d+)\.(\d+)\.(\d+)$/.exec(p.serviceVersion||'');
  if(!v)return true;
  const [major,minor,patch]=v.slice(1).map(Number);
  return major<1||major===1&&(minor<1||minor===1&&patch<34);
 }):[];
 const zapretNotice=olderZapret.length
  ? (targets.length===1?'Служба '+(olderZapret[0].serviceVersion||'неизвестной версии')+'. ':'Обновление нужно на '+olderZapret.length+' из '+targets.length+' ПК. ')+
    'Старая служба может выбрать ALT только по Discord. Для проверки YouTube на том же ALT обновите службу до 1.1.34 или новее.'
  : 'Один ALT должен пройти проверку шлюза и обновлений Discord и главной страницы YouTube, если они разрешены в клубе.';
 const catalog=linuxOnly?commandCards.filter(([,key])=>targets.every(p=>!linuxIssue(p,key))):commandCards;
 const [filtersOpen,setFiltersOpen]=useState(false);
 const [networkFilter,setNetworkFilter]=useState<NetworkFilter[]>([]);
 const disconnected=rows.filter(p=>missingLinks(links(p,!fleet.error)).length>0);
 const visible=rows.filter(p=>networkMatch(fleet.error?null:p.networkBadges,networkFilter)&&(filter==='all'||filter==='partial'&&['agent','service'].includes(connection(p))||filter==='disconnected'&&disconnected.includes(p)||filter==='mismatch'&&versionMismatch(p,!fleet.error)||filter==='selected'&&ids.includes(p.id)||filter==='online'&&stationAvailable(p)||filter==='full'&&connection(p)==='full'||filter==='agent-only'&&connection(p)==='agent'||filter==='offline'&&connection(p)==='offline'||filter==='agent-offline'&&connection(p)==='service'||filter==='busy'&&active(p)||filter==='service-offline'&&!p.serviceOnline&&!linuxMode(p))&&(!groupId||(groupId==='ungrouped'?!groups.data?.groups.some(g=>g.agentIds.includes(p.id)):groups.data?.groups.some(g=>g.id===groupId&&g.agentIds.includes(p.id))))&&(!search||p.id===search)).sort((a,b)=>{if(sort==='health'){const av=validScore(a),bv=validScore(b);if(av!==bv)return av==null?1:bv==null?-1:av-bv;}if(sort==='connection'){const ranks={offline:0,service:1,agent:2,full:3};const d=ranks[connection(a)]-ranks[connection(b)];if(d)return d;}return arrangement.compare(a,b)||orderNames.compare(a.name,b.name)||a.id.localeCompare(b.id);});
 const current=Math.min(page,Math.max(0,Math.ceil(visible.length/size)-1)),pageRows=overview?visible.slice(current*size,(current+1)*size):visible;
 const [changes,setChanges]=useState<Record<string,string>>({});
 const browserChanges=browsers.slice(1).flatMap(([key])=>changes[key]&&changes[key]!=='skip'?[{key,state:changes[key]}]:[]);
 const privacy=kind==='browser-overrides';
 const group=representative(kind);
 const serviceCommand=usbReconnect||kind.startsWith('app-')||kind==='preparation-recheck'||/^(fix-|update-|restart-|browser-|network-stop-)/.test(kind);
 const desktopApp=kind.startsWith('app-')&&kind!=='app-stop-media';
 const clubLauncher=kind.startsWith('update-launcher-');
 const needsWorker=vendorUpdates.has(kind)||clubLauncher;
 const launcherSelection=kind.replace(/^(update-launcher-|app-refresh-)/,'');
 const launcherOrigin=clubLauncher?'club':'vendor';
 function networkIssue(p:Pc){
   if(!networkFix.has(kind))return null;
   function reason(name:'Zapret'|'WARP',code?:string|null){
     switch(code){
      case 'checking': return name+' · идёт проверка на ПК';
      case 'mismatch': return name==='WARP'?'WARP · версия клиента отличается от пакета клуба':'Zapret · путь или параметры службы отличаются от профиля клуба';
      case 'signature': return 'WARP · не подтверждена подпись или версия клиента Cloudflare';
      case 'package': return name+' · проверьте установщик и описание пакета на сервере';
      case 'local': return name+' · проверьте локальное утверждение и установленную версию на ПК';
      default:return name==='WARP'?'Нет подтверждённого WARP или пакета клуба':'Нет профиля Zapret или пакета клуба';
     }
   }
   if(!p.apexNetworkReady)return reason('Zapret',p.networkIssues?.zapret);
   if(kind==='fix-apex-warp'&&!p.warpFallbackReady)return reason('WARP',p.networkIssues?.warp);
   return null;
 }
 // A successful POST can complete before the next fleet update. Keep each
 // accepted job reserved until that exact ID appears, even across other batches.
 const [awaiting,setAwaiting]=useState<Record<string,string>>({});
 function setResult(next:BatchResult[]){
  const accepted=next.filter(r=>r.status==='queued');
  if(accepted.some(r=>typeof r.jobId!=='string'||!r.jobId)){
   fleet.refresh();
   throw Error('Нет номера задания. Проверьте историю команд перед повтором.');
  }
  if(accepted.length)setAwaiting(previous=>({...previous,...Object.fromEntries(accepted.map(r=>[r.id,r.jobId!]))}));
  setBatchResult(next);
 }
 useEffect(()=>{
  if(!fleet.data||!Object.keys(awaiting).length)return;
  const seen=fleet.data.filter(pc=>awaiting[pc.id]&&pc.jobs.some(j=>j.id===awaiting[pc.id]));
  if(seen.length)setAwaiting(previous=>{
   const next={...previous};
   for(const pc of seen)if(next[pc.id]===awaiting[pc.id])delete next[pc.id];
   return next;
  });
 },[fleet.data,awaiting]);
 function commandState(p:Pc){
  return activeState(p)??(awaiting[p.id]&&!p.jobs.some(j=>j.id===awaiting[p.id])?'queued':undefined);
 }
 const [restartMode,setRestartMode]=useState('ask');
 const fresh=!fleet.error&&fleet.data!=null;
 const waitPc=view==='commands'&&!notice&&vendorUpdates.has(kind)&&selected.length===1?targets[0]:undefined;
 const afterGame=useAfterGame(waitPc,kind,props.session,m.busy||!fresh||!!(waitPc&&commandState(waitPc)));
 function channelIssue(p:Pc,picking=false){
  if(kind==='rgb-setup-ghub'&&!p.snapshot?.rgb?.setupAvailable)return 'Обновите Agent Windows и дождитесь отчёта о подсветке.';
  const issue=msiIssue(p,kind);if(issue)return issue;
  if(!stationAvailable(p))return 'Нет связи';
  const unsupported=linuxIssue(p,kind);
  if(unsupported)return unsupported;
  if(serviceCommand&&!p.serviceOnline)return 'Служба не в сети';
  if(nvidiaApp){
   const release=document.documentElement.dataset.release;
   if(!p.online)return 'Агент не в сети';
   if(!release||p.serviceVersion!==release||p.snapshot?.agentVersion!==release)
    return 'Обновите агент и службу Windows до версии панели'+(release?' '+release:'');
  }
  if(usbReconnect&&(!p.serviceVersion||p.serviceVersion!==document.documentElement.dataset.release))return 'Обновите службу Windows до версии '+document.documentElement.dataset.release;
  if((!serviceCommand||desktopApp)&&!p.online)return 'Агент не в сети';
  if(kind.startsWith('chrome-check')){
   if(p.snapshot?.agentVersion!==document.documentElement.dataset.release)return 'Обновите агент Windows';
   if(!p.remoteCommands)return 'Агент не принимает удалённые команды';
  }
  if(kind.startsWith('restart-'))return restartIssue(p,kind==='restart-firmware',restartMode);
  if(kind.startsWith('app-')&&!appReady(p,kind)){
   if(localLaunch(kind))return localLaunchIssue(p);
   if(kind==='app-stop-media'&&p.appsStatus!=='paused')return 'Обновите службу Windows';
   if(kind.startsWith('app-refresh-')&&p.launcherOpenReady&&p.appsStatus==='shell')
    return 'Доступен только запуск через Проводник. Проверьте, что агент запущен без повышения прав.';
   return launcherStatus(p);
  }
  if((kind==='fix-faceit-ac'||kind.startsWith('network-stop-'))&&p.serviceVersion!==document.documentElement.dataset.release)return 'Обновите службу Windows';
  if((networkFix.has(kind)||kind==='app-youtube'||kind==='app-discord')&&!p.zapretAllowed)return 'Zapret доступен только в России. Проверьте страну внешнего IP в разделе «Трафик».';
  if(networkFix.has(kind))return networkIssue(p);
  if(clubLauncher&&!p.launcherWorkflowReady)return 'Нет доступа к профилю клуба';
  // A busy desktop may be selected, but dispatch still requires an explicit one-PC opt-in.
  if(vendorUpdates.has(kind)&&p.automationStatus==='occupied'&&!afterGameIssue(p)){
   return picking||afterGame.checked&&p.id===waitPc?.id?null:'Станция занята. Выберите «Выполнить после игры».';
  }
  if(needsWorker)return workerReason(p);
  if(privacy&&!p.browserModes?.some(b=>b.clubState))return 'Обновите службу';
  if(privacy&&!commandState(p)&&browserChanges.some(c=>!browserReady(p,c.key)))return 'Проверьте политику браузера';
  if(kind.startsWith('rgb-')&&!linuxMode(p)&&!p.remoteCommands&&p.snapshot?.maintenanceAllowed!==true)return 'Обновите Agent для удалённого RGB';
  return null;
 }
 const availableTargets=targets.filter(p=>!channelIssue(p));
 const idleTargets=availableTargets.filter(p=>!commandState(p));
 const busyTargets=targets.filter(p=>commandState(p));
 const blockedTargets=targets.filter(p=>!commandState(p)&&channelIssue(p));
 const allReady=idleTargets.length===selected.length&&selected.length>0;
 // An expired selection must never silently turn a batch into a different job.
 const missing=selected.length-ids.length;
 const resultRows=result.map(r=>{
  const station=rows.find(p=>p.id===r.id),first=r.jobId?station?.jobs.find(j=>j.id===r.jobId):undefined;
  const follow=first?.state==='completed'?first.mouseAfterGHub:null;
  const job=follow?station?.jobs.find(j=>j.id===follow.jobId&&j.kind==='rgb-mouse'):first;
  const state=job?.state||(r.status==='queued'&&!awaiting[r.id]?'unknown':r.status);
  return {r,station,job,state,first};
 });
 useEffect(()=>{setFiltersOpen(false);},[simple]);
 useEffect(()=>{setPage(0);},[filter,networkFilter,groupId,search,size]);
 useEffect(()=>{setJobPage(0);},[detailId]);
 useEffect(()=>{
  const update=()=>{
   if(!['#stations','#webrules','#club'].includes(location.hash.split('?')[0]))return;
   setPolicy(policyFromHash());setDetailId(stationFromHash());setView(fleetLocation(simple));
   const requested=new URLSearchParams(location.hash.split('?')[1]).get('tab');
   const requestedKey=requested==='ai'?'features':requested;
   setDetailTab([...stationTabs,...deviceTabs,...systemTabs].find(([id])=>id===requestedKey)?.[0]??'overview');
  };
  update();window.addEventListener('hashchange',update);
  return()=>window.removeEventListener('hashchange',update);
 },[simple]);
 function openView(next:FleetView,id=detailId,sub='mode'){
  setPolicy(sub==='sites'||sub==='check'||sub==='downloads'||sub==='overview'?sub:'mode');
  if(next==='detail'&&!id)next='fleet';
  if(next==='commands'&&view==='fleet'&&linuxOnly&&!catalog.some(([,key])=>key===group))chooseKind('inventory');
  setView(next);setDetailId(id);
  const query=new URLSearchParams();if(id)query.set('pc',id);
  if(next!=='detail'&&(next!=='fleet'||id))query.set('view',next);
  if(next==='policies'&&sub!=='mode')query.set('policy',sub);
  const hash='stations'+(query.size?'?'+query.toString():'');
  if(location.hash!=='#'+hash)location.hash=hash;
 }
 const openDetail=(id:string)=>openView(id?(simple?'devices':'detail'):'fleet',id);
 const actionView=view==='commands'||view==='rollout'||view==='desktop';
 const settingView=view==='pin'||view==='policies'||view==='groups';
 const system=!linux&&systemTabs.some(([key])=>key===detailTab),devices=!linux&&deviceTabs.some(([key])=>key===detailTab);
 const primary=system?'processes':devices?'tools':detailTab;
 function changeDetail(tab:DetailTab){
  setDetailTab(tab);
  const query=new URLSearchParams(location.hash.split('?')[1]);
  if(tab==='overview')query.delete('tab');else query.set('tab',tab==='features'?'ai':tab);
  history.replaceState(null,'','#stations?'+query.toString());
 }
 const toggleStation=(id:string)=>setSelected(old=>old.includes(id)?old.filter(x=>x!==id):fresh&&rows.some(p=>p.id===id&&selectable(p))&&old.length<100?[...old,id]:old);
 const hiddenCount=targets.filter(p=>!visible.some(row=>row.id===p.id)).length;
 const counts={full:rows.filter(p=>connection(p)==='full').length,service:rows.filter(p=>connection(p)==='service').length,agent:rows.filter(p=>connection(p)==='agent').length,offline:rows.filter(p=>connection(p)==='offline').length};
 const inventory=inventoryRows(pc,fresh);
 const emptyInventory=!!pc?.snapshot?.devices?.length&&!inventory.length;
 const appTarget=nvidiaApp&&view==='commands'&&!notice&&fresh&&allReady&&ids.length===1?ids[0]:null;
 const [termsFor,setTermsFor]=useState<string|null>(null);
 const appScope=useRef(0);
 // Lose the choice when leaving the action, even if we return to the same PC.
 // Invalidate an open dialog if the station disappears or loses readiness.
 useLayoutEffect(()=>{
  setTermsFor(null);
  return ()=>{appScope.current++;};
 },[appTarget,props.session,afterGame.checked]);
 const hiddenFilters=Number(!!search)+Number(!!groupId)+Number(sort!=='name'&&sort!=='custom')+networkFilter.length+Number(filter!=='all');
 const clearFilters=()=>{setFilter('all');setSearch('');setGroupId('');setSort('name');setNetworkFilter([]);};
 const summaries=[{key:'all',label:'Все станции',value:rows.length},{key:'full',label:'В сети',value:counts.full},{key:'agent-offline',label:'Только Service',value:counts.service},{key:'agent-only',label:'Только Agent',value:counts.agent},{key:'offline',label:'Офлайн',value:counts.offline},{key:'busy',label:'Задания',value:rows.filter(active).length},...(disconnected.length||filter==='disconnected'?[{key:'disconnected',label:'Отключения',value:disconnected.length}]:[])];
 function chooseKind(next:string){setKind(next);setRestartMode('ask');}
 async function batch(){
  if(processClose||notice)return; // Live process control and guest notices never enter the job queue.
  const urgent=kind.startsWith('restart-')&&restartMode==='urgent';
  const silent=kind.startsWith('restart-')&&restartMode==='silent';
  if(!fresh||!ids.length||ids.length>100||single&&ids.length!==1||!names.has(kind)||privacy&&!browserChanges.length||!allReady)return;
  if(kind==='preparation-recheck'){
   if(!(await askConfirm('Проверить SSH, BIOS и Wake-on-LAN на '+targets[0].name+'? Только чтение, без перезагрузки и изменения настроек.')))return;
   await m.run(async()=>{
    setResult([]);
    const response=await writeAdmin<BatchResult[]>('/agents/'+encodeURIComponent(ids[0])+'/hardware/preparation-recheck',props.session,{confirm:true});
    if(!Array.isArray(response)||response.length!==1||response[0]?.id!==ids[0]||typeof response[0].status!=="string")throw new Error('Нет подтверждения от сервера. Проверьте историю заданий перед повтором.');
    setResult(response);
    fleet.refresh();
    if(response[0].status==='queued')m.setNotice(preparationNotice);
    else m.setError('Проверка не поставлена в очередь. Проверьте состояние службы.');
   });
   return;
  }
  const special=usbReconnect?' '+usbScope+' '+usbWarning+' '+usbRisk:kind==='fix-faceit-ac'?' Закройте CS2 и FACEIT AC. Служба загрузит подписанный установщик FACEIT и повторит установку без автоматической перезагрузки.':kind.startsWith('app-')?' '+appHelp(kind):privacy?' '+browserChanges.map(c=>browsers.find(([key])=>key===c.key)?.[1]+' · '+modeLabels[c.state]).join(', ')+'. Режимы действуют до отмены.':kind.startsWith('update-launcher-')?' CLI, FlaUI до трёх попыток, затем утверждённая переустановка клиента. Только пилотный ПК.':kind==='device-test-local'?' На свободном ПК откроется только экран проверки устройств.':servicing.has(kind)?' Все пользователи должны выйти из Windows; не возвращайте ПК в работу до завершения обслуживания.':kind==='restart-firmware'?' Настройки откроются на экране ПК. Для выхода из UEFI нужна клавиатура на месте.':kind.startsWith('network-stop-')?' Соединение может прерваться. Настройки и установленные программы сохранятся.':kind==='fix-apex-network'||kind==='fix-apex-network-restart'?' '+zapretNotice+' Запуск клиента и воспроизведение видео не проверяются. Соединение может прерваться.':networkFix.has(kind)?' Сначала проверим профиль станции и пакеты клуба, затем встроенный пакет. Соединение может прерваться. При первом входе в WARP подтвердите условия Cloudflare на ПК.':kind==='fix-network-stage-zapret'?' Только подготовка и проверка пакета.':'';
  if((urgent||silent)&&(!kind.startsWith('restart-')||ids.length!==1))return;
  const reason=urgent||silent?(await askText('Причина срочной перезагрузки (до 200 символов). Не включайте личные данные гостя.',200))?.trim():null;
  if((urgent||silent)&&(!reason||reason.length>200))return;
  if(nvidiaApp&&!appTarget)return;
  const review=appScope.current,confirmNvidiaAppTerms=!!appTarget&&termsFor===appTarget;
  const waitReview=afterGame.revision.current;
  const appMessage=!nvidiaApp?'':confirmNvidiaAppTerms?
   '\n\nВы принимаете условия лицензии NVIDIA App 11.0.9.603 и разрешаете передачу данных NVIDIA. '+appData+' Worker подтвердит согласие только для этой установки на '+targets[0].name+'.':
   '\n\n'+appManual;
  if(nvidiaApp)setTermsFor(null);
  const approval=await approveCommand(kind,'Команда: '+names.get(kind)+'\nПК: '+targets.map(p=>p.name).join(', ')+(kind.startsWith('restart-')?'\n'+restartWarning(restartMode):needsWorker?'\nFlaUI запустится автоматически. Установщик может изменить ПО на выбранных ПК.':'\nСохраните изменения перед выполнением команды.')+afterGame.message+special+appMessage,targets.some(p=>!linuxMode(p)));
  if(afterGame.checked)afterGame.clear();
  if(!approval)return;
  if(nvidiaApp&&review!==appScope.current||afterGame.checked&&waitReview!==afterGame.revision.current){m.setError('Состояние ПК изменилось. Проверьте выбор и повторите подтверждение.');return;}
  await m.run(async()=>{setResult([]);const r=await writeAdmin<BatchResult[]>('/jobs/batch',props.session,
   afterGame.checked?{agentIds:ids,kind,waitForDesktop:true,confirmInstallation:true,...approval,...(nvidiaApp?{confirmNvidiaAppTerms}:{})}:
   nvidiaApp?{agentIds:ids,kind,confirmInstallation:true,confirmNvidiaAppTerms}:
   {agentIds:ids,kind,...approval,browserChanges:privacy?browserChanges:undefined,color:kind.startsWith('rgb-')&&kind!=='rgb-setup-ghub'?color:null,confirmRestart:kind.startsWith('restart-'),confirmInstallation:!!approval.confirmGHubBeforeMouse||kind==='fix-faceit-ac'||kind.startsWith('app-refresh-')||kind.startsWith('update-')||kind==='fix-network-stage-zapret',confirmNetwork:mediaCommand(kind)||networkFix.has(kind)||kind.startsWith('network-stop-'),confirmServicing:usbReconnect||servicing.has(kind),urgentRestart:urgent,silentRestart:silent,restartReason:reason});
   if(!Array.isArray(r)||r.length!==ids.length||new Set(r.map(x=>x?.id)).size!==ids.length||
      r.some(x=>!x||!ids.includes(x.id)||typeof x.status!=='string'))
    throw new Error('Ответ неполный. Проверьте историю заданий перед повтором.');
   setResult(r);fleet.refresh();if(!r.some(x=>x.status==='queued'))m.setError('Ни одна команда не поставлена в очередь. Причины указаны по каждому ПК.');});
 }
 async function browserMode(key:string,force:boolean){
  if(!fresh||missing||!targets.length||targets.some(p=>commandState(p)||!browserReady(p,key)))return;
  const command='browser-'+key+(force?'-force':'-normal');
  if(!(await askConfirm(names.get(command)+' · '+targets.map(p=>p.name).join(', ')+'? Браузеры не закрываются принудительно.')))return;
  await m.run(async()=>{const r=await writeAdmin<BatchResult[]>('/jobs/batch',props.session,{agentIds:ids,kind:command,color:null});setResult(r);fleet.refresh();m.setNotice('В очереди: '+r.filter(x=>x.status==='queued').length+' из '+r.length+'. Состояние обновится после чтения политики службой.');});
 }
 const cancel=fresh&&!m.busy&&!fleet.loading?requestCancel:undefined;
 const running=pc&&fresh?currentJob(pc):undefined;
 async function requestCancel(station:Pc,job:Job){
  if(!cancel||!inProgress(job)||job.cancelRequested)return;
  const delivered=job.state==='delivered';
  const prompt='Отменить «'+jobTitle(job)+'» на '+station.name+'?';
  if(!(await askConfirm(prompt+' '+(delivered
   ?'Команда уже передана. Станция может завершить её до отмены. Выполненные действия сохранятся.'
   :'Если станция уже получила команду, она продолжит работу.'))))return;
  await m.run(async()=>{
   try{
    const path='/agents/'+encodeURIComponent(station.id)+'/jobs/'+encodeURIComponent(job.id)+'/cancel';
    const ack=await writeAdmin<Job>(path+(delivered?'?active=true':''),props.session);
    if(!ack||ack.id!==job.id)throw Error('Нет подтверждения отмены. Проверьте историю команд.');
    if(ack.state==='cancelled')m.setNotice(station.name+' · отменено «'+jobTitle(job)+'».');
    else if(!delivered||ack.state!=='delivered'||ack.cancelRequested!==true)throw Error('Отмена не подтверждена. Проверьте историю команд.');
    // Only the next station snapshot can release the PC or update the final result.
   }finally{fleet.refresh();}
  });
 }

 function describeSeat(p:Pc):SeatInfo{
  const job=currentJob(p),last=p.jobs.at(-1),state=connection(p);
  return {id:p.id,name:p.name,server:p.serverHost,connection:fresh?state:'unknown',selected:ids.includes(p.id),
   selectable:fresh&&selectable(p)&&ids.length<100,score:fresh?validScore(p):null,missing:missingLabel(links(p,fresh)),
   status:!fresh?'Нет данных':state==='full'?'На связи':connectionLabels[state],
   group:groups.data?.groups.filter(g=>g.agentIds.includes(p.id)).map(g=>g.name).join(' · ')||'',
   job:fresh&&job?jobStatus(job)+' · '+jobTitle(job):'',
   failed:fresh&&last?.state==='failed'?'Ошибка · '+jobTitle(last):'',
   version:p.snapshot?.agentVersion||'—',lastSeen:date(p.lastSeen)};
 }
 const scope=(inList:boolean)=><TargetScope page={inList&&overview?pageRows:undefined} stations={rows} groups={groups.error?[]:groups.data?.groups||[]}
  visible={inList?visible:[...rows].sort((a,b)=>orderNames.compare(a.name,b.name))} allowed={selectable} disabled={!fresh||m.busy}
  change={setSelected} manage={()=>openView('groups')}/>;
 if(view==='club')return <TaskDirectory id="club"/>;
 const panelLabel=!simple&&!actionView?view==='detail'?'Карточка станции':fleetTabs.find(([key])=>key===view)?.[1]:'';
 return <div className="settings-stack fleet-workspace" data-view={view}>
 {(!simple&&settingView)&&<a className="task-back" href="#club">← Настройки клуба</a>}
 {(simple||actionView)&&<div className="fleet-workspace-toolbar">
  {simple?<WorkspaceTabs id="fleet" label="Рабочее пространство парка" tabs={view==='groups'?[...simpleTabs,['groups','Группы и зоны',Layers]]:simpleTabs} value={view} onChange={v=>openView(v)}/>:
   <ActionTabs view={view} change={key=>{if(key==='studio')location.hash=key;else openView(key as FleetView);}}/>}
  {view==='commands'&&!single&&scope(false)}

 </div>}
 <Feedback error={fleet.error||m.error} notice={m.notice===preparationNotice&&(view!=='commands'||kind!=='preparation-recheck')?undefined:m.notice}/>
 {fresh&&missing>0&&<div className="fleet-warning" role="status">Из списка станций удалено ПК · {missing}<button className="secondary" disabled={m.busy} onClick={()=>setSelected(ids)}>Снять их выбор</button></div>}
 <WorkspaceTabPanel id="fleet" value={view} label={panelLabel||undefined}>
 {view==='fleet'&&<section className="panel fleet-list" aria-label="Компьютеры">

 {overview&&!simple&&<div className="fleet-summary" role="group" aria-label="Быстрые фильтры парка">{summaries.map(s=>{const Icon=statIcons[s.key as keyof typeof statIcons];return <button type="button" className="fleet-summary-card" key={s.key} data-filter={s.key} data-empty={!fresh||s.value===0}
 aria-label={s.key==='disconnected'?'Отключены устройства · '+s.value+' ПК':undefined}
 title={s.key==='disconnected'?'Отключены устройства':undefined}
 aria-pressed={filter===s.key} onClick={()=>setFilter(filter===s.key?'all':s.key)}><Icon aria-hidden="true" size={16}/><span>{s.label}</span><strong>{fresh?s.value:'—'}</strong></button>})}</div>}
 {overview&&simple&&<SimpleStats total={rows.length} full={counts.full} partial={counts.agent+counts.service} offline={counts.offline}
  missing={disconnected.length} filter={filter} change={setFilter} fresh={fresh}/>}
 <div className="fleet-controls">
  <div className="fleet-tools">
   <h2>{visible.length}{visible.length!==rows.length?' из '+rows.length:''} ПК</h2>
   <button type="button" className="secondary toggle-filters" aria-expanded={filtersOpen} aria-controls={simple?"simple-filters":"fleet-filters"} onClick={()=>setFiltersOpen(old=>!old)}>
    <SlidersHorizontal size={15} aria-hidden/>Фильтры{hiddenFilters>0?' · '+hiddenFilters:''}</button>
   {scope(true)}
  </div>
  {ids.length>0?<div className="fleet-selected">
   <span role="status">Выбрано · {ids.length}</span>
   <button type="button" className="secondary" disabled={m.busy||!fresh} onClick={()=>openView('rollout')}>Назначить политику</button>
   <button type="button" disabled={m.busy||!fresh} onClick={()=>openView('commands')}>К командам · {ids.length}</button>
  </div>:<small className="pick-help">Зажмите ПК или проведите по нескольким</small>}
  {overview&&<div className="toolbar fleet-views">{arrangement.status}<ViewSwitch cards={cards} change={changeView} label="Вид парка"/></div>}
 </div>
 {groupId&&<button className="secondary active-group" type="button" title="Снять фильтр группы" onClick={()=>setGroupId('')}>{groups.data?.groups.find(g=>g.id===groupId)?.name||'Без группы'} ×</button>}
  <div className={simple?'simple-filter-panel':'fleet-filter-fields'} id={simple?'simple-filters':'fleet-filters'} hidden={!filtersOpen}>
  <div className="toolbar fleet-filters"><StationSelect stations={rows} label="Компьютер" empty="Все ПК" value={search} disabled={!fresh} onChange={setSearch}/><SelectField label="Группа" value={groupId} onChange={v=>{setGroupId(v);setSelected([]);}} options={[...choices([['','Все группы'],['ungrouped','Без группы']]),...(groups.data?.groups||[]).map(g=>({value:g.id,label:g.name}))]}/><SelectField label="Состояние" value={filter} onChange={setFilter} options={choices([['all','Все ПК'],['disconnected','Отключены устройства'],['mismatch','Разные версии'],['selected','Выбранные ПК'],['full','Полностью в сети'],['partial','Частично в сети'],['online','Хотя бы один в сети'],['offline','Полностью офлайн'],['agent-offline','Только служба'],['agent-only','Только агент'],['service-offline','Служба не в сети'],['busy','Заняты заданиями']])}/>{overview&&<SelectField label="Сортировка" value={sort} onChange={value=>{setPage(0);setSort(value);}} options={choices([...(arrangement.custom?[['custom','Свой порядок'] as const]:[]),['name','По имени'],['connection','Проблемы связи'],['health','Здоровье · низкое первым']])}/>}</div>
  <div className="simple-filter-actions"><NetworkFilters reports={fresh?rows.map(p=>p.networkBadges):[]} value={networkFilter} change={setNetworkFilter}/>
   <button type="button" className="secondary" onClick={clearFilters}>Сбросить фильтры</button></div></div>
 {hiddenCount>0&&<div className="fleet-warning" role="status">Вне фильтра выбрано {hiddenCount}. Они останутся в списке получателей.
  <button className="secondary" disabled={m.busy} onClick={()=>setSelected(ids.filter(id=>visible.some(p=>p.id===id)))}>Оставить по фильтру</button></div>}
 {overview&&!simple&&!cards&&visible.length>0&&<div className="fleet-columns" aria-hidden="true">
  <span>Станция</span><span>Версии</span><span>Здоровье</span><span>Связь с агентом</span>
 </div>}
 <FleetSelection selected={selected} change={setSelected} disabled={m.busy}>
 {fleet.loading&&!fleet.data?<p role="status">Загрузка…</p>:!visible.length?<div>Нет компьютеров по текущему фильтру. {simple&&<button className="secondary" type="button" onClick={clearFilters}>Сбросить</button>}</div>:!overview?<Surface {...props} simple={simple} seats={visible.map(describeSeat)} disabled={m.busy} open={openDetail} toggle={toggleStation}/>:<div ref={arrangement.grid} className={'fleet-card-grid'+(cards?'':' compact-fleet')}>{pageRows.map(p=><StationTile place={arrangement.tile(p,visible)} simple={simple} key={p.id} pc={p} opened={p.id===detailId} selected={ids.includes(p.id)} disabled={m.busy} fresh={fresh} onOpen={()=>openDetail(p.id)} onSelect={()=>toggleStation(p.id)} cancel={cancel}/>)}</div>}</FleetSelection>{overview&&visible.length>0&&<Pagination total={visible.length} page={current} size={size} onPage={setPage} onSize={setSize} label="Страницы парка ПК"/>}</section>}
 {view==='devices'&&pc&&!linux&&<DownloadReview {...props} id={pc.id}/>}
 {view==='devices'&&<section className="panel simple-devices"><div className="section-heading"><h2>Устройства станции</h2></div>
 {pc&&running&&<CurrentJob station={pc} job={running} cancel={cancel}/>}
 <StationSelect stations={rows} value={pc?.id||''} onChange={id=>openView('devices',id)} disabled={!fresh}/>
 {pc&&<>{pc.serverHost&&<ServerBadge/>}<NetworkBadges data={fresh?pc.networkBadges:null} details/>{!linux&&<PeripheralOverview report={links(pc,fresh)}/>}<p>{pc.online?linux?'Агент Linux в сети':'Agent в сети':'Последняя известная конфигурация'} · {date(pc.lastSeen)}</p>
 {pc.snapshot?.inventoryError&&<p role="alert">{pc.snapshot.inventoryError}</p>}
 {inventory.length?<DataTable columns={["Класс", "Устройство", "Состояние"]}>{inventory.map((d,i)=><tr key={i}><td>{d.class}</td><td>{d.name}</td><td>{d.status||'—'}</td></tr>)}</DataTable>:<p>{emptyInventory?'Подключённых устройств в этой описи нет.':'Agent ещё не передал список устройств.'}</p>}
 <button className="secondary" disabled={!fresh||!pc.online||active(pc)||m.busy} onClick={()=>{setSelected([pc.id]);chooseKind('inventory');openView('commands');}}>Запросить инвентаризацию</button></>}</section>}
 {view==='devices'&&!linux&&<DeviceCarePanel {...props} stationId={pc?.id}/>}
 {view==='groups'&&<GroupsPanel {...props} stations={rows} selected={ids} state={groups}
  canSelect={id=>fresh&&rows.some(p=>p.id===id&&selectable(p))}
  onShow={id=>{clearFilters();setGroupId(id);setSelected([]);openView('fleet');}}
  onSelect={(next,command)=>{
    setSelected(next);
    if(command==='commands'){chooseKind('inventory');setNotice(null);}
    openView(command);
  }}/>}
 {view==='commands'&&<div className="settings-stack"><section className="panel settings-form operations-panel">{!simple&&<div className="section-heading"><h2>Команды для выбранных ПК</h2></div>}<details className="compact-station-picker"><summary><span>Выбор ПК</span><small>{ids.length?ids.length+' выбрано':'Выберите станции'}</small></summary><StationPicker max={!notice&&(processClose||usbReconnect||nvidiaApp)?1:100} stations={rows} selected={ids} onChange={setSelected} disabled={!fresh||m.busy}
  available={p=>notice?p.online&&!linuxIssue(p,notice):!channelIssue(p,true)} busyState={notice?undefined:commandState}
  blockedReason={p=>notice?linuxIssue(p,notice)||'Агент не в сети':'Команда · '+channelIssue(p)}/></details>
 <StationNotices value={notice} change={next=>{m.setError('');m.setNotice('');setNotice(next);}} session={props.session}
  targets={targets} fresh={fresh} missing={missing} action={m}/>
 {!notice&&<><div className="operations-workbench">
<CommandPicker key={catalog.length} showAll={simple||linuxOnly} linuxOnly={linuxOnly} entries={catalog} search={groupSearch} value={group} onChange={chooseKind} disabled={m.busy}/><div className="operations-inspector"><div className="command-selection">{!simple&&<small>Выбранное действие</small>}<strong>{names.get(kind)||kind}</strong>{!simple&&<p>{commandDescription(kind)}</p>}</div>
{usbReconnect?<>
 <SelectField label="Тип устройства" value={kind} options={usbOptions} onChange={chooseKind} disabled={m.busy}/>
 <p className="command-help">{usbScope} {usbRisk}</p>
 <small>Пропускаются накопители, сетевые адаптеры и устройства с разными функциями на одном интерфейсе.</small>
</>:groupTitles[group]&&<SelectField label={kind.startsWith('network-stop-')?'Что отключить':networkFix.has(kind)?'Подключение':vendorUpdates.has(kind)?'Компонент':'Лаунчер'} value={kind===gtaPlus?gtaModes[0].value:kind} onChange={chooseKind} disabled={m.busy} options={commands.filter(([,key])=>key!==gtaPlus&&representative(key)===group&&clubLauncher===key.startsWith('update-launcher-')).map(([label,value])=>({label:value==='update-nvidia-driver'?'Драйвер NVIDIA':label.replace(/^(Открыть · |Сайт издателя · |Обновить у издателя · |Обслужить |Обновление )/,''),value}))}/>}
 {zapretCheck&&targets.length>0&&<p className="command-help" role="status">{zapretNotice}</p>}
 {simple&&localLaunch(kind)&&<small>{appHelp(kind)}</small>}
 {group==='app-refresh-steam'&&<SelectField label="Источник обновления" value={launcherOrigin} disabled={m.busy}
  options={[{label:'Издатель · автоматически',value:'vendor'},{label:'Профиль клуба · пилот',value:'club'}]}
  onChange={value=>chooseKind((value==='club'?'update-launcher-':'app-refresh-')+launcherSelection)}/>}
{kind==='update-ghub'&&<small>Для установленного G HUB агент откроет окно, проверит обновления и нажмёт «Загрузить» и «Установить сейчас», если они доступны.</small>}
{kind==='update-nvidia-driver'&&<small>GeForce Game Ready WHQL · первичная установка или обновление без автоматической перезагрузки. {nvidiaBundleScope} Перед отправкой подтвердите лицензию и передачу данных NVIDIA.</small>}
{vendorUpdates.has(kind)&&afterGame.control}
{nvidiaApp&&<NvidiaAppTerms name={appTarget&&!m.busy?targets[0].name:undefined} checked={!!appTarget&&termsFor===appTarget} change={checked=>setTermsFor(checked?appTarget:null)}/>}
{gtaLaunch(kind)&&<><SelectField label="Режим запуска GTA 6" value={kind} options={gtaModes} onChange={chooseKind} disabled={m.busy}/>
<small>При первом запуске F5 подготовит шейдеры на этом ПК. Подготовка может занять до 60 минут. При ошибке игра не запустится.</small></>}
{needsWorker&&targets.length===1&&<WorkerStatus pc={targets[0]}/>}
{privacy&&<div className="browser-exceptions">
 <p>Выберите режимы для нужных браузеров. Остальные настройки останутся прежними.</p>
 {browsers.slice(1).map(([key,label])=>{
   const modes=targets.map(p=>p.browserModes?.find(b=>b.key===key));
   const observed=[...new Set(modes.map(b=>modeLabels[b?.state||'unknown']))];
   const individual=modes.filter(b=>b?.override).length;
   return <div key={key}><SelectField label={label} value={changes[key]||'skip'} options={modeOptions} disabled={m.busy} onChange={value=>setChanges(prev=>({...prev,[key]:value}))}/>
    {!!targets.length&&<small>Сейчас · {observed.length===1?observed[0]:'Разные режимы'}{individual>0?' · исключения на '+individual+' ПК':''}</small>}</div>;
 })}
 <p>«Обычный» разрешает приватные окна. «Без инкогнито» запрещает их. После изменения перезапустите браузер.</p>
</div>}
{group==='rgb-pc'&&(!targets.some(p=>linuxMode(p))||kind!=='rgb-pc')&&<SelectField label="Контроллер и зона" options={lightingChoices(targets)} value={kind} onChange={chooseKind} disabled={m.busy}/>}
{kind==='rgb-setup-ghub'&&<p className="command-help">Агент откроет G HUB, включит игровую подсветку и выберет «Нет» для постоянного профиля. Окно может выйти на передний план.</p>}
{kind.startsWith('rgb-')&&kind!=='rgb-setup-ghub'&&<p className="command-help">{targets.some(p=>linuxMode(p))?openRgbSetup:kind.startsWith('rgb-openrgb-')?openRgbHelp(kind):group==='rgb-pc'?msiHelp:kind==='rgb-mouse'?mouseHelp:'Agent применит цвет через SDK.'}{!simple&&' Результат смотрите в истории команд.'}</p>}{kind.startsWith('rgb-')&&kind!=='rgb-setup-ghub'&&<CommandColorPicker value={color} onChange={setColor} disabled={m.busy}/>}{kind.startsWith('restart-')&&<div className="restart-options"><SelectField label="После перезагрузки" value={kind} onChange={chooseKind} options={choices([['restart-pc','Загрузить Windows'],['restart-firmware','Открыть настройки UEFI']])}/><SelectField label="Уведомление гостя" value={restartMode} onChange={setRestartMode} options={restartModes}/></div>}<div className="command-targets"><span className="eyebrow">ЦЕЛЕВЫЕ СТАНЦИИ</span><p>{targets.length?targets.map(p=>p.name).join(' · '):'Выберите компьютеры выше'}</p></div>{(single||kind.startsWith('restart-')&&restartMode!=='ask')&&ids.length!==1&&<p>Для этой операции нужен ровно один ПК.</p>}
{processClose&&selected.length!==1?<p className="command-help" role="status">В разделе «Выбор ПК» отметьте один компьютер.</p>:
 processClose&&fresh&&allReady&&targets.length===1?
  <ProcessesPanel key={targets[0].id} {...props} pcId={targets[0].id} pcName={targets[0].name} online={targets[0].online}/>:
 <section className="batch-preflight" aria-label="Предварительная проверка команды">
 {!simple&&<strong>Предварительная проверка</strong>}
 <p className="command-channel" data-ready={fresh&&allReady}>{afterGame.checked?'Можно поставить в очередь на 30 минут':simple&&fresh&&allReady?'Все выбранные ПК готовы':(desktopApp?'Агент и служба':serviceCommand?'Служба Windows':linuxOnly?'Агент Linux':'Агент')+' · '+(fresh?'канал доступен на '+availableTargets.length+' из '+targets.length+' ПК':'нет свежего состояния')}</p>
 {targets.length>0&&!(simple&&allReady&&fresh)&&<DataTable listOnly columns={['ПК','Канал и разрешение','Задание']}>{targets.map(p=>{
  const job=commandState(p),current=currentJob(p);
  return <tr key={p.id}><td>{p.name}</td>
   <td>{!fresh?'Неизвестно':channelIssue(p)||'Доступен по каналу'}</td>
   <td data-job={job}>{!fresh?'—':current?<CurrentJob station={p} job={current} cancel={cancel} compact/>:job?jobStates[job]:'Нет активных заданий'}</td>
  </tr>;
 })}</DataTable>}
 {fresh&&busyTargets.length>0&&<p className="command-wait" role="status">Следующая команда станет доступна после завершения или отмены задания.</p>}
 {fresh&&blockedTargets.length>0&&<div className="fleet-warning" role="status">Команда недоступна на {blockedTargets.length} ПК
  {(idleTargets.length>0||busyTargets.length>0)&&<button type="button" className="secondary" disabled={m.busy}
   onClick={()=>setSelected(selected.filter(id=>!blockedTargets.some(p=>p.id===id)))}>Убрать недоступные</button>}
 </div>}
 </section>}
{!processClose&&<div className="toolbar dispatch-action"><button disabled={m.busy||!fresh||!ids.length||!allReady||privacy&&!browserChanges.length||(single||kind.startsWith('restart-')&&restartMode!=='ask')&&ids.length!==1||ids.length>100} onClick={()=>void batch()}>Выполнить · {ids.length} ПК</button></div>}</div></div>

 {!processClose&&result.length>0&&<div className="settings-card batch-results">
  <h3>Результат отправки</h3>
  {resultRows.map(({r,station,job,state,first})=><article key={r.id} className="batch-result" data-state={state}>
   <p role="status" className={state==='completed'?'online':['queued','delivered','cancelled'].includes(state)?'':'feedback error'}>
    {station?.name||r.id} · {!fresh&&r.status==='queued'?'Нет свежих данных о выполнении':job?jobStatus(job):jobStates[state]||state}
   </p>
   {r.status==='queued'&&<>
    {fresh&&first?.mouseAfterGHub&&<small>{first.state==='completed'?
      'G HUB · '+(first.result||'Проверка завершена')+(job?' · Подсветка мыши '+first.mouseAfterGHub.color:' · Не удалось подтвердить задание подсветки'):
      inProgress(first)?'Проверка G HUB перед подсветкой мыши':'Подсветка мыши не запускалась'}</small>}
    {fresh&&state==='queued'&&!job&&<small>Ожидаем запись задания в истории</small>}
    {fresh&&job&&<>
     {gameLaunch(job)?<GameLaunchStatus job={job}/>:<>
      {inProgress(job)&&job.progress&&job.progress!==job.result&&<p className="job-result">{job.progress}</p>}
      <Progress job={job}/>
     </>}
     {job.result&&<p className="job-result">{job.result}</p>}
     {elevatedMsi(job)&&<p className="command-help">{msiFallback}</p>}
     {station&&<CancelJobButton station={station} job={job} cancel={cancel}/>}
    </>}
    {station&&<button type="button" className="secondary" disabled={m.busy} onClick={()=>openDetail(station.id)}>Открыть ПК · {station.name}</button>}
   </>}
  </article>)}
 </div>}</>}</section>
 </div>}
 {view==='rollout'&&<PolicyPanel {...props} stations={rows} initial={ids} fresh={fresh} groups={groups.data?.groups||[]}
   groupError={groups.error} refresh={fleet.refresh}/>}
 {view==='policies'&&<div className="browser-settings">
  <BrowserNavigation policy={policy} openPolicy={sub=>openView('policies',detailId,sub)}/>
  <BrowserSection name="mode" policy={policy} summary="">
   <div className="mode-workspace">
   <div className="mode-targets">
    <h3>Выбор ПК</h3>
    <StationPicker stations={rows} selected={ids} onChange={setSelected} disabled={!fresh||m.busy}
      available={p=>browserReady(p,'all')} blockedReason={p=>linuxIssue(p,'browser-overrides')} busyState={commandState}/>
   </div>
   <div className="browser-modes">
    <h3>Режим инкогнито</h3>
    <small>{ids.length?'Выбрано ПК · '+ids.length:'Выберите ПК, чтобы изменить режим запуска.'}</small>
    <div className="browser-mode-grid">{browsers.map(([key,label])=>{
     const selectedModes=targets.flatMap(p=>(p.browserModes||[]).filter(b=>key==='all'||b.key===key));
     const states=selectedModes.map(b=>b.clubState||b.state);
     const ready=fresh&&!missing&&targets.length>0&&targets.every(p=>!commandState(p)&&browserReady(p,key));
     const forced=states.length>0&&states.every(s=>s==='forced');
     const state=!targets.length?'Не выбраны ПК':targets.some(p=>commandState(p))?'Есть задания':!ready?'Проверьте выбор ПК':
       forced?'Инкогнито':states.every(s=>s==='normal')?'Обычный режим':states.every(s=>s==='disabled')?'Запрещено политикой':'Разные режимы';
     return <div key={key} className="browser-mode">
      <div><strong>{label}</strong>{targets.length>0&&<small>{state}{selectedModes.some(b=>b.override)?' · Есть исключения':''}</small>}</div>
      <FeatureSwitch label={(forced?'Выключить':'Включить')+' · '+label} checked={forced} disabled={!ready||m.busy} onChange={v=>void browserMode(key,v)}/>
     </div>;
    })}</div>
    <small>Выключено — обычный режим. Изменения вступят в силу после перезапуска браузера. Личные исключения сохранятся.</small>
   </div>
   </div>
  </BrowserSection>
  <WebsitePanel {...props} policy={policy} stations={rows} fleetError={fleet.error}/>
  <BrowserSection name="downloads" policy={policy} summary="Оповещения для всех ПК клуба">
   <DownloadRulesPanel {...props}/>
  </BrowserSection>
 </div>}
 {view==='pin'&&<section className="panel operations-policies"><div className="policy-access"><div><strong>Единый PIN клуба</strong><small>Для ручных команд на ПК. Веб-панель, Telegram и автоматические задания работают без PIN.</small></div><button type="button" className="secondary" disabled={m.busy} aria-expanded={pinOpen} onClick={()=>setPinOpen(x=>!x)}>{pinOpen?'Свернуть настройки PIN':'Настроить PIN'}</button></div> {pinOpen&&<form className="settings-card settings-form" onSubmit={async e=>{e.preventDefault();const value=pin.current?.value||'';if(!/^\d{6,10}$/.test(value)||!(await askConfirm('Установить единый PIN для всех текущих и будущих ПК? Все прежние локальные сеансы будут отозваны.')))return;if(pin.current)pin.current.value='';void m.run(async()=>{await writeAdmin('/club-admin-pin',props.session,{pin:value,confirm:true});setPinOpen(false);fleet.refresh();m.setNotice('Единый PIN клуба обновлён. Старые сеансы отозваны.');});}}><h3>Единый PIN администратора</h3><p>Для всех игровых ПК клуба, включая новые подключения. Выбор станций не влияет на действие настройки.</p><label>PIN (6–10 цифр)<input ref={pin} type="password" inputMode="numeric" pattern="[0-9]{6,10}" autoComplete="new-password" required/></label><button disabled={m.busy}>Сохранить PIN</button></form>}</section>}
 {view==='desktop'&&<DesktopPanel {...props} stations={rows} selected={ids} fresh={fresh&&!missing} disabled={m.busy} allowSourceSelection/>}
 {view==='detail'&&!pc&&<section className="panel"><h3>{fleet.loading?'Загрузка компьютера…':'Компьютер недоступен'}</h3><p>Проверьте регистрацию или выберите другую станцию.</p><button className="secondary" onClick={()=>openDetail('')}>К станциям</button></section>}
 {view==='detail'&&pc&&<section className="station-workspace">
 <div className="station-heading" data-connection={connection(pc)}>
 <div className="station-identity"><StationModel/><div><div className="station-title-line"><h2>{pc.name}</h2>{pc.serverHost&&<ServerBadge/>}</div><NetworkBadges data={fresh?pc.networkBadges:null} details/><MissingDevices report={links(pc,fresh)}/>{modeSummary(pc)&&<div className="policy-badge">Исключения · {modeSummary(pc)}</div>}<span>{[pc.club,pc.snapshot?.machine===pc.name?null:pc.snapshot?.machine,pc.snapshot?.os].filter(Boolean).join(' · ')}</span></div></div>
 <div className="station-states">
 <span className={pc.online?'online':'muted'} title={'Последняя связь '+date(pc.lastSeen)}>● Agent {pc.snapshot?.agentVersion}</span>
 {linux?<span>{linux==='headless'?'Терминал':'Графический режим'}</span>:<span className={pc.serviceOnline?'online':'muted'} title={'Последняя связь '+date(pc.serviceLastSeen)}>● Service {pc.serviceVersion}</span>}
 {observedUpdater(pc,fresh)&&<span title={'Последняя связь со службой '+date(pc.serviceLastSeen)}>Updater {observedUpdater(pc,fresh)}</span>}
 </div>
 <div className="toolbar"><button disabled={m.busy||!fresh||!selectable(pc)} onClick={()=>{setSelected([pc.id]);setNotice(null);if(linux)chooseKind('inventory');openView('commands');}}>Выполнить команду на этом ПК</button>
 <button className="secondary" disabled={m.busy||!fresh||!!linux&&!linuxLighting(pc)} onClick={()=>{setSelected([pc.id]);openView('rollout');}}>Назначить политику</button>
 {linux!=='headless'&&<button className="secondary" disabled={m.busy||!fresh||!pc.online} onClick={()=>{setSelected([pc.id]);setNotice('toast');openView('commands');}}>Отправить уведомление</button>}
 <button className="secondary" onClick={()=>openDetail('')}>Закрыть</button></div></div>
 {running&&detailTab!=='jobs'&&!(detailTab==='software'&&gameLaunch(running))&&<CurrentJob station={pc} job={running} cancel={cancel}/>}
 {!linux&&<DownloadReview {...props} id={pc.id}/>}
  <WorkspaceTabs<DetailTab> id="station-details" label="Разделы компьютера" tabs={linux?linuxTabs:stationTabs} value={primary} onChange={changeDetail}/>
  <WorkspaceTabPanel id="station-details" value={primary}>
  {(system||devices)&&<WorkspaceTabs<DetailTab> id="station-section" label={system?'Система':'Устройства'} tabs={system?systemTabs:deviceTabs} value={detailTab} onChange={changeDetail}/>}
  <WorkspaceTabPanel id="station-section" value={detailTab} label={!system&&!devices?'Данные компьютера':undefined}>
 {detailTab==='overview'&&<><StationConsole key={'ssh-'+pc.id} {...props} stationId={pc.id} machine={pc.snapshot?.machine}
  unavailable={!fresh?'Нет свежих данных':!pc.serviceOnline?'Служба не в сети':''}/><StationOverview key={pc.id} {...props} pc={pc}/></>}{detailTab==='power'&&<><PowerPanel key={'power-'+pc.id} {...props} pc={pc} fresh={fresh} refresh={fleet.refresh}/><ClubCompatibilityPanel key={'compat-'+pc.id} {...props} pcId={pc.id}/></>}
 {detailTab==='features'&&<StationFeatures key={pc.id} {...props} pc={pc}/>}
 {detailTab==='software'&&<StationSoftware key={pc.id} {...props} pc={pc} fleetFresh={fresh}
   gameStatus={running&&gameLaunch(running)&&<CurrentJob station={pc} job={running} cancel={cancel}/>}/>}
 {detailTab==='network'&&<TrafficPanel key={pc.id} {...props} stationId={pc.id}/>}
 {detailTab==='equipment'&&<HardwarePanel key={pc.id} {...props} stationId={pc.id}/>}
 {detailTab==='desktop'&&<DesktopPanel {...props} stations={rows} selected={[pc.id]} fresh={fresh} disabled={m.busy}/>}
 {detailTab==='rgb'&&<StationLighting key={pc.id} {...props} pc={pc} blocked={m.busy||!fresh||active(pc)} refresh={fleet.refresh}/>}
 {detailTab==='tools'&&<article className="settings-card inventory-card">
  {!linux&&<PeripheralOverview report={links(pc,fresh)}/>}
  <h3>Устройства · {inventory.length}</h3>
  {linux&&<p>{linux==='headless'?'Агент Linux работает без окна. Инвентаризацию можно обновить удалённо.':'Доступны инвентаризация, открытие окна агента и обычные уведомления.'}{linuxLighting(pc)&&' Для смены цвета откройте «Подсветка».'}</p>}
  {pc.snapshot?.inventoryError&&<p role="alert">{pc.snapshot.inventoryError}</p>}
  {inventory.length?<DataTable listOnly columns={['Устройство','Класс','Состояние']}>
   {inventory.map((d,i)=><tr key={i}><td>{d.name}</td><td>{d.class}</td><td>{d.status}</td></tr>)}
  </DataTable>:<p>{emptyInventory?'Подключённых устройств в этой описи нет.':'Нет данных об устройствах.'}</p>}
 </article>}
 {detailTab==='startup'&&<ProcessesPanel startup key={'startup-'+pc.id} {...props} pcId={pc.id} pcName={pc.name} online={fresh&&pc.online}/>}
 {detailTab==='processes'&&<ProcessesPanel key={pc.id} {...props} pcId={pc.id} pcName={pc.name} online={fresh&&pc.online}/>}
 {detailTab==='jobs'&&<><h3>Задания ПК</h3>{!pc.jobs.length&&<p>История команд пока пуста.</p>}{[...pc.jobs].reverse().slice(Math.min(jobPage,Math.max(0,Math.ceil(pc.jobs.length/12)-1))*12,(Math.min(jobPage,Math.max(0,Math.ceil(pc.jobs.length/12)-1))+1)*12).map(j=><article key={j.id} className="diagnostic-row"><strong>{jobTitle(j)} · {jobStatus(j)}</strong>
 {fresh&&gameLaunch(j)?<GameLaunchStatus job={j}/>:<><p>{date(j.updated||j.created)}{j.progress&&' · '+j.progress}</p><Progress job={j}/></>}
 {fresh&&<CancelJobButton station={pc} job={j} cancel={cancel}/>}
 {elevatedMsi(j)&&<p className="command-help">{msiFallback}</p>}
 {j.cancelledBy&&<p>{j.state==='cancelled'?'Отменил':'Запросил отмену'} · {j.cancelledBy}</p>}{j.restartConsent&&<p>{j.restartConsent==='silent'?'Без уведомления гостя':j.restartConsent==='urgent'?'Срочная перезагрузка':'Запрос согласия'} · {j.origin||'—'} · {j.actor||'—'}</p>}{j.restartReason&&<p>Причина: {j.restartReason}</p>}{j.result&&<p className="job-result">{j.result}</p>}{j.kind==='device-test-local'?<PeripheralFindings findings={j.findings} note={j.operatorNote}/>:j.findings?.map((f,i)=><p key={i}>{f.key} · {f.state}</p>)}</article>)}<Pagination total={pc.jobs.length} page={jobPage} size={12} onPage={setJobPage} label="Страницы истории команд"/>
 <button className="secondary" disabled={m.busy} onClick={async ()=>{if((await askConfirm('Удалить '+pc.name+', историю и отозвать токены?')))void m.run(async()=>{await deleteAdmin('/agents/'+encodeURIComponent(pc.id),props.session);openDetail('');setSelected(old=>old.filter(x=>x!==pc.id));fleet.refresh();});}}>Удалить регистрацию ПК</button></>}</WorkspaceTabPanel></WorkspaceTabPanel></section>}</WorkspaceTabPanel></div>;
}

// Compare readings against the server's receipt of this Agent heartbeat.
function liveLighting(pc:Pc){
 const age=Date.parse(pc.lastSeen||'')-Date.parse(pc.snapshot?.rgb?.at||'');
 return pc.online&&age>=-60000&&age<=90000;
}
const providers:Record<string,string>={ghub:'Logitech G HUB',msi:'MSI Center',openrgb:'OpenRGB',signalrgb:'SignalRGB','fury-ctrl':'Kingston FURY CTRL'};
function StationLighting({pc,blocked,refresh,...props}:PageProps&{pc:Pc;blocked:boolean;refresh:()=>void}){
 const software=useResource<{sample?:{at:string;scanJobId?:string|null;components:{key:string;state:string;version?:string}[]}}>(linuxMode(pc)?null:'/agents/'+pc.id+'/software',props,15000);
 const [color,setColor]=useState('#FF7867'),[selection,setPcLight]=useState('');
 const m=useMutation(props),watch=pc.snapshot?.rgb,inventory=software.data?.sample;
 const scan=useSoftwareScan(pc,inventory,software.refresh);
 const live=liveLighting(pc);
 const running=(key:string)=>live&&watch?.processes?.some(x=>x.key===key&&x.state==='observed');
 const installed=(key:string)=>inventory?.components.find(c=>c.key===key&&c.state==='installed');
 const present=Object.keys(providers).filter(key=>running(key)||installed(key));
 const busy=m.busy||blocked,locked=busy||!pc.online||!pc.remoteCommands&&!pc.snapshot?.maintenanceAllowed;
 const afterGame=useAfterGame(pc,'update-ghub',props.session,busy);
 const hubIssue=afterGame.checked?null:workerReason(pc);
 const managed=watch?.pcLighting;
 const pcLight=selection||(managed?.mode==='openrgb'?'rgb-openrgb-pc':'rgb-pc');
 const openChoice=pcLight.startsWith('rgb-openrgb-');
 const lastPcLight=pc.jobs.filter(j=>j.kind==='rgb-pc'||j.kind.startsWith('rgb-msi-')||j.kind.startsWith('rgb-openrgb-')||j.kind==='rgb-setup-msi').at(-1);
 const conflict=!managed&&(running('signalrgb')||running('openrgb'));
 const mouseConflict=running('signalrgb')||running('openrgb')&&managed?.mode!=='openrgb';
 const agent=pc.snapshot?.agentVersion||'';
 const legacyFury=running('fury-ctrl')&&!(/^1\.1\.\d+$/.test(agent)&&Number(agent.split('.')[2])>=16);
 async function send(kind:string,label:string,params?:object){
  if(busy||kind==='update-ghub'&&!!hubIssue||openRgbMemory(kind)&&(locked||!!msiIssue(pc,kind)))return;
  const waiting=kind==='update-ghub'&&afterGame.checked,review=afterGame.revision.current;
  const approval=await approveCommand(kind,label+' · '+pc.name+'?'+(waiting?afterGame.message:''),!linuxMode(pc));
  if(waiting)afterGame.clear();
  if(!approval)return;
  if(waiting&&review!==afterGame.revision.current){m.setError('Состояние ПК изменилось. Проверьте выбор и повторите подтверждение.');return;}
  await m.run(async()=>{
   if(params)await writeAdmin('/agents/'+pc.id+'/'+kind,props.session,{...params,confirm:true});
   else{
    const rows=await writeAdmin<BatchResult[]>('/jobs/batch',props.session,
     waiting?{agentIds:[pc.id],kind,waitForDesktop:true,confirmInstallation:true}:
     {agentIds:[pc.id],kind,...approval,color:kind.startsWith('rgb-')&&kind!=='rgb-setup-ghub'?color:null,confirmInstallation:!!approval.confirmGHubBeforeMouse||kind.startsWith('app-refresh-')||kind.startsWith('update-')});
    if(rows[0]?.status!=='queued')throw Error('Команда не поставлена в очередь · '+(jobStates[rows[0]?.status]||rows[0]?.status||'нет ответа'));
    if(kind==='update-software-scan'){
     if(!rows[0].jobId)throw Error('Сервер не вернул номер проверки.');
     scan.request(rows[0].jobId);refresh();return;
    }
   }
   m.setNotice('Задание отправлено. Результат появится в истории команд.');refresh();
  });
 }
 if(linuxMode(pc)){
  const disabled=busy||!pc.online||!linuxLighting(pc);
  return <section className="settings-card settings-form">
   <h3>Подсветка · OpenRGB</h3>
   <p>{openRgbSetup} Агент проверит подключение при отправке команды. После перезапуска цвет автоматически не восстанавливается.</p>
   <Feedback notice={m.notice} error={m.error}/>
   <CommandColorPicker value={color} onChange={setColor} disabled={disabled}/>
   <div className="toolbar">
    <button disabled={disabled} onClick={()=>void send('rgb-pc','Применить цвет '+color+' к плате MSI')}>ПК · MSI</button>
    <button disabled={disabled} onClick={()=>void send('rgb-mouse','Применить цвет '+color+' к мыши Logitech')}>Мышь · Logitech</button>
   </div>
  </section>;
 }
 const warning=!pc.online?'Агент не в сети':active(pc)?'ПК выполняет задание':
  !pc.remoteCommands&&!pc.snapshot?.maintenanceAllowed?'Обновите Agent для удалённого управления.':
  conflict?'Закройте OpenRGB и SignalRGB перед управлением через MSI Center и G HUB.':
  pc.appsStatus==='locked'?'Для работы с окнами разблокируйте рабочий стол на ПК.':null;
 const msiLabel=pcLight==='rgb-pc'?'ПК · MSI Center · Mystic Light':names.get(pcLight);
 const hub=present.includes('ghub'),msi=present.includes('msi');
 const sdk=live&&watch?.sdks?.find(s=>s.key==='ghub');
 const needsSdk=sdk&&(sdk.runtimeMissing||['damaged','setup-required','unavailable'].includes(sdk.state));
 return <section className="settings-card station-light">
  <header className="section-heading">
   <h3><Palette size={19}/>Подсветка</h3>
   <div className="light-report">
    <small data-live={live}>{live?'RGB · '+new Date(watch!.at).toLocaleTimeString('ru-RU'):!pc.online?'Нет связи':watch?'Последний отчёт RGB · '+date(watch.at):'Ожидаем отчёт RGB'}</small>
    <button className="secondary" disabled={busy||!pc.serviceOnline||scan.busy} onClick={()=>void send('update-software-scan','Обновить опись ПО и состояние подсветки')}><RefreshCw size={15}/>Проверить ПО</button>
   </div>
  </header>
  <Feedback notice={m.notice||(!m.error?scan.notice:undefined)} error={m.error||software.error||(!m.notice?scan.error:undefined)}/>
  {warning&&<small className="light-warning" role="status">{warning}</small>}
  <CommandColorPicker label="Цвет подсветки" value={color} onChange={setColor} disabled={m.busy}/>
  <div className="light-devices">
   <article>
    <Device unit="pc" color={color}/>
    <div><h4>Компьютер</h4><small>{managed?(managed.mode==='openrgb'?'Автозапуск · OpenRGB':'Автозапуск · MSI Center'):'MSI Center · Mystic Light'}</small></div>
    <SelectField label={managed?"Контроллер и зона":"Подсветка MSI Center"} options={managed?lightingChoices([pc]):msiOptions} value={pcLight} onChange={setPcLight} disabled={busy}/>
    {managed&&lastPcLight&&elevatedMsi(lastPcLight)&&<small className="light-warning">{msiFallback}</small>}
    <button aria-label={msiLabel} disabled={locked||conflict||legacyFury||!!msiIssue(pc,pcLight)} onClick={()=>void send(pcLight,(msiLabel||'Цвет ПК Mystic Light')+' '+color)}>Применить к ПК</button>
    <small className="light-note">{msiIssue(pc,pcLight)||(openChoice?openRgbHelp(pcLight):managed?msiHelp:running('fury-ctrl')?legacyFury?'Обновите Agent для работы с FURY CTRL.':'Память остаётся под управлением FURY CTRL.':'Агент откроет окно MSI Center. Оставьте мышь свободной.')}</small>
   </article>
   <article>
    <Device unit="mouse" color={color}/>
    <div><h4>Мышь</h4><small>Logitech G HUB{installed('ghub')?.version?' · '+installed('ghub')!.version:''}</small></div>
    <div className="light-mouse"><small>Контроллер</small><span>{running('ghub')?'G HUB запущен':hub?'G HUB установлен':live?'G HUB не обнаружен':'Проверка при запуске'}</span></div>
    <button aria-label="Мышь · G HUB" disabled={locked||mouseConflict} onClick={()=>void send('rgb-mouse','Цвет мыши G HUB '+color)}>Применить к мыши</button>
    <small className="light-note">{needsSdk?'Проверьте библиотеку Logitech LED в диагностике.':mouseHelp}</small>
   </article>
  </div>
  {managed&&<div className="light-remember"><strong>OpenRGB 1.1</strong><span>{packageLabel[managed.package]}</span>
    {running('openrgb')&&<span>{watch?.openRgb?'SDK · устройств '+watch.openRgb.length:'Ожидание SDK'}</span>}
  </div>}
  {pc.desiredRgb&&<div className="light-remember"><strong>После перезагрузки</strong>
    {([['Плата',pc.desiredRgb.pc],['Память',pc.desiredRgb.dram],['Мышь',pc.desiredRgb.mouse]] as const).map(([label,shade])=>shade&&/^#[a-f0-9]{6}$/i.test(shade)&&
     <span key={label}><svg width="12" height="12" aria-hidden="true"><circle cx="6" cy="6" r="5" fill={shade} stroke="currentColor" strokeOpacity=".3"/></svg>{label} · {shade.toUpperCase()}</span>)}
    <button className="secondary" disabled={busy} onClick={()=>void m.run(async()=>{await deleteAdmin('/agents/'+encodeURIComponent(pc.id)+'/rgb-targets',props.session);refresh();})}>Не восстанавливать цвет</button>
  </div>}
  {(conflict||running('openrgb'))&&<div className="toolbar">
 {running('signalrgb')&&['on','off'].map(mode=><button key={mode} disabled={locked||present.some(k=>k!=='signalrgb'&&running(k))} onClick={()=>void send('signal-rgb','Изменить SignalRGB',{mode})}>SignalRGB · {mode==='on'?'Включить':'Выключить'}</button>)}
 {running('openrgb')&&watch?.openRgb?.filter(x=>x.direct&&x.target&&(!managed||[0,1,2,3,4,14,15].includes(x.type))).map(x=><button key={x.target} disabled={locked||present.some(k=>k!=='openrgb'&&!(k==='ghub'&&managed?.mode==='openrgb')&&running(k))} onClick={()=>void send('open-rgb','Установить цвет '+x.name,{target:x.target,color})}>OpenRGB · {x.name}</button>)}
 {!managed&&running('openrgb')&&!watch?.openRgb?.some(x=>x.direct&&x.target)&&<p>Нет доступных устройств режима Direct. Проверьте SDK Server в OpenRGB.</p>}
 </div>
 }
  <div className="hub-actions">
   <strong>Logitech G HUB</strong>
   <button className="secondary" aria-label="G HUB · настройки по умолчанию" disabled={locked||mouseConflict||!watch?.setupAvailable} onClick={()=>void send('rgb-setup-ghub','Открыть G HUB, разрешить игровую подсветку и поставить постоянный профиль «Нет»')}>Настройки по умолчанию</button>
   <button disabled={busy||!!hubIssue} title={hubIssue||undefined} className="secondary" onClick={()=>void send('update-ghub',hub?'Проверить и установить обновление через Logitech G HUB':'Запустить официальный установщик Logitech G HUB')}>{hub?'Обновить G HUB':'Установить Logitech G HUB'}</button>
   {afterGame.control}
  </div>
  <details className="software-fold light-detail">
   <summary><SlidersHorizontal size={17}/>Диагностика подсветки{needsSdk&&<small className="light-warning">Проверьте SDK</small>}<ChevronDown size={16}/></summary>
   <div className="light-diagnostics">
    <small>Опись ПО · {date(inventory?.at)}　Процессы · {date(watch?.at)}　Связь с агентом · {date(pc.lastSeen)}</small>
    {!live&&pc.online&&<small>Опись ПО и отчёт RGB поступают отдельно. Перед изменением цвета агент проверит конфликты на ПК.</small>}
    <div className="lighting-state">{present.map(key=><span key={key} className={running(key)?'online':''}>{providers[key]} {installed(key)?.version} · {running(key)?'запущен':'установлен'}</span>)}</div>
    {!present.length&&<small>{inventory?'Контроллеры не обнаружены.':'Ожидаем опись ПО.'}</small>}
    {!msi&&live&&<small>MSI Center не обнаружен. Агент попробует открыть Mystic Light через меню «Пуск».</small>}
    {msi&&<small>Для вентиляторов включите синхронизацию с платой на контроллере.</small>}
    {hub&&<LightingDefaults live={live} check={watch?.ghubSettings} reference={Date.parse(pc.lastSeen||'')}/>}
    <SdkStatus sdks={watch?.sdks} live={live} busy={busy} serviceOnline={!!pc.serviceOnline}
     supported={/^1\.1\.\d+$/.test(pc.serviceVersion||'')&&Number(pc.serviceVersion?.split('.')[2])>=16}
     install={()=>void send('update-rgb-sdk','Загрузить SDK Logitech и при необходимости установить Microsoft Visual C++ 2013 x64 без перезагрузки')}/>
    <WorkerStatus pc={pc}/>
   </div>
  </details>
 </section>;
}
