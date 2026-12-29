'use strict';
const currentRelease=document.documentElement.dataset.release;const picked=new Set();let visible=[],batchRunning=false;const $=id=>document.getElementById(id);let key='',agents=[],selected=null,refreshing=false,authenticated=false;let sessionExpiry=0,sessionTimer=0,authAttempt=0;let serverClub={name:null,conflict:false,existingClubs:[]};let groupState={revision:0,groups:[]},groupReady=false,groupEpoch=0,groupDraft=null,groupWriting=false;const states={queued:'В очереди',delivered:'Передано',completed:'Завершено',failed:'Ошибка',declined:'Отклонено',expired:'Истекло',cancelled:'Отменено'};const kinds={'fix-apex-warp':'Apex Legends · резервный WARP','fix-network-stage-zapret':'Zapret · подготовить проверенный пакет','network-stop-zapret':'Остановить Zapret','network-stop-warp':'Отключить WARP','network-stop-both':'Отключить WARP и остановить Zapret','fix-apex-network':'Zapret · Discord / YouTube / Apex','fix-apex-network-restart':'Zapret · перезапуск утверждённого профиля','fix-browser-privacy':'Chrome / Edge · гостевая приватность','fix-browser-privacy-rollback':'Chrome / Edge · откат приватности','fix-storage-health':'SMART / счётчики накопителей','fix-windows-chkdsk-read':'CHKDSK · только чтение','fix-windows-sfc-verify':'SFC · проверка файлов','fix-windows-dism-check':'DISM · быстрая проверка','fix-windows-dism-scan':'DISM · глубокая проверка','fix-windows-dism-restore':'DISM · восстановление','fix-windows-sfc-repair':'SFC · восстановление','fix-boot-diagnose':'BCD / EFI / WinRE · диагностика','fix-windows-diagnose':'Диагностика Windows (без изменений)','fix-apex-diagnose':'Apex Legends · диагностика запуска','fix-game-network-diagnose':'Диагностика сети игр и сервисов','rgb-openrgb-device':'OpenRGB · цвет устройства','rgb-signal-on':'SignalRGB · включить всё','rgb-signal-off':'SignalRGB · выключить всё','rgb-signal-brightness':'SignalRGB · общая яркость','update-steam':'Steam · обновление по сценарию','software-review-msi':'MSI Center · открыть источник','software-review-warp':'WARP · открыть источник','software-review-fixnet':'Fixnet · открыть источник','update-software-scan':'Проверка ПО и игр','restart-pc':'Перезагрузка ПК','restart-firmware':'Перезагрузка в UEFI / BIOS',inventory:'Инвентаризация','agent-fullscreen':'Открыть агент на весь экран','device-test':'Открытие ручной проверки','rgb-pc':'Подсветка ПК','rgb-openrgb-pc':'OpenRGB · весь ПК','rgb-openrgb-board':'OpenRGB · плата','rgb-openrgb-dram':'OpenRGB · память','rgb-openrgb-both':'OpenRGB · плата и память','rgb-mouse':'Подсветка мыши','browser-normal':'Обычный режим','browser-private':'Только инкогнито','browser-no-private':'Запрет инкогнито','update-ghub':'Обновление G HUB','update-nvidia-app':'Обновление NVIDIA App','update-nvidia-driver':'Обновление NVIDIA Game Ready','update-nvidia-check':'Проверка обновления NVIDIA','launcher-review-steam':'Steam · открыть источник','launcher-review-epic':'Epic · открыть источник','launcher-review-riot':'Riot · открыть источник','launcher-review-battlenet':'Battle.net · открыть источник','launcher-review-tlauncher':'TLauncher · открыть источник'};const format=t=>t?new Date(t).toLocaleString('ru-RU'):'—';const el=(tag,text,cls)=>{const x=document.createElement(tag);if(text!=null)x.textContent=text;if(cls)x.className=cls;return x};
async function api(path,method='GET',body){const auth=key;const r=await fetch('/api/v1/admin'+path,{method,headers:{Authorization:'Bearer '+key,...(body?{'Content-Type':'application/json'}:{})},body:body?JSON.stringify(body):undefined});if(!r.ok){if(r.status===401&&auth===key&&auth.startsWith('f5-session:'))expireAdminSession();let msg='HTTP '+r.status;try{msg=(await r.json()).error||msg}catch{}throw Error(msg)}return r.status===204?null:r.json()}
const active=a=>a.jobs.some(j=>['queued','delivered'].includes(j.state));const issues=a=>!a.online||!a.snapshot||!!a.snapshot.inventoryError||a.snapshot.devices.some(d=>d.status!=='OK')||a.jobs.some(j=>j.kind==='device-test'&&j===a.jobs.filter(x=>x.kind==='device-test').at(-1)&&j.result?.includes('Неисправно'));
function render(){const c=$('club').value; $('club').replaceChildren(new Option('Все клубы',''));for(const x of [...new Set(agents.map(a=>a.club))].sort())$('club').append(new Option(x,x));$('club').value=agents.some(a=>a.club===serverClub.name)?serverClub.name:'';syncGroupFilter();const q=$('search').value.toLowerCase(),gf=$('groupFilter').value;const rows=orderHealth(agents.filter(a=>(!$('club').value||a.club===$('club').value)&&(!gf||(gf==='ungrouped'?!stationGroup(a.id):stationGroup(a.id)?.id===gf))&&[a.name,a.snapshot?.machine||''].join(' ').toLowerCase().includes(q)&&stationStatusMatches(a,$('stationStatus').value)),$('healthSort').value);visible=rows;$('fleetHealthSummary').textContent=healthFleetSummary(agents.filter(a=>!$('club').value||a.club===$('club').value));renderFleetEquipment(agents.filter(a=>!$('club').value||a.club===$('club').value));for(const id of picked)if(!agents.some(a=>a.id===id))picked.delete(id);selection();$('total').textContent=agents.length;$('deployConnected').textContent=agents.filter(a=>a.online&&a.serviceOnline).length;$('deployCurrent').textContent=agents.filter(a=>a.online&&a.serviceOnline&&a.snapshot?.agentVersion===currentRelease&&a.serviceVersion===currentRelease).length;$('deployWorker').textContent=agents.filter(a=>a.serviceOnline&&a.automationReady).length;$('deployMissing').textContent=agents.filter(a=>!a.serviceOnline).length;$('online').textContent=agents.filter(a=>a.online).length;$('issues').textContent=agents.filter(issues).length;$('jobs').textContent=agents.filter(active).length;$('rows').replaceChildren();$('empty').hidden=rows.length!==0;$('empty').textContent=agents.length?'Нет компьютеров по текущему фильтру.':'Пока нет агентов. Добавьте первый компьютер.';
for(const a of rows){const tr=el('tr');const dev=a.snapshot?.devices||[];const j=a.jobs.at(-1);const cell=el('td');const cb=document.createElement('input');cb.type='checkbox';cb.dataset.pc=a.id;cb.checked=picked.has(a.id);cb.setAttribute('aria-label','Выбрать '+a.name);cb.onchange=()=>{cb.checked?picked.add(a.id):picked.delete(a.id);selection()};cell.append(cb);tr.append(cell);tr.append(el('td',a.name));const locationCell=el('td',a.club);const group=stationGroup(a.id);if(group)locationCell.append(el('small',group.name));tr.append(locationCell);const st=el('td');st.append(el('span',a.online?'В сети':'Не в сети','state'+(a.online?' on':'')));st.append(el('small',a.serviceOnline?'Служба: в сети':'Служба: нет связи',a.serviceOnline?'':'bad'));st.append(el('small',!a.online?'PIN: защита не подтверждена (офлайн)':!a.adminPinReady?'PIN: обновите агент':a.adminPinConfigured?'PIN: защита включена':'PIN: не назначен',a.adminPinReady&&a.adminPinConfigured?'':'bad'));if(a.online)st.append(el('small',a.stationToolsReady?'Рабочий стол / обмен: готов':'Рабочий стол / обмен: требуется обновление',a.stationToolsReady?'':'bad'));if(a.serviceOnline)st.append(el('small',a.automationReady?'FlaUI: готов':'FlaUI: не готов',a.automationReady?'':'bad'));tr.append(st);tr.append(el('td',a.snapshot?.inventoryError?'Ошибка':a.snapshot?`${dev.length} · ${dev.filter(d=>d.status!=='OK').length} не OK`:'—'));const health=el('td',healthLabel(a.health),a.health?.state==='poor'||a.health?.state==='attention'?'bad':'');health.append(el('small',a.health?'Полнота '+a.health.coverage+'%':'Нет оценки'));tr.append(health);const task=el('td',j?states[j.state]||j.state:'—');if(j?.progress)task.append(el('small',j.progress));if(j)task.append(jobProgress(j));tr.append(task);tr.append(el('td',format(a.lastSeen)));const action=el('td');const b=el('button','Открыть','secondary');b.onclick=()=>{selected=a.id;detail()};action.append(b);tr.append(action);$('rows').append(tr)}renderGroups();renderMap(rows);renderFleetVisuals(rows);detail();syncClubChoices();}
const stableVersions=new Set(['1.0.0', '1.1.0', '1.1.1', '1.1.2', '1.1.3', '1.1.4', '1.1.5', '1.1.6', '1.1.7', '1.1.8', '1.1.9', '1.1.10', '1.1.11', '1.1.12', '1.1.13', '1.1.14', '1.1.15', '1.1.16', '1.1.17', '1.1.18', '1.1.19', '1.1.20', '1.1.21', '1.1.22', '1.1.23', '1.1.24', '1.1.25', '1.1.26', '1.1.27', '1.1.28', '1.1.29', '1.1.30', '1.1.31', '1.1.32', '1.1.33', '1.1.34', '1.1.35', '1.1.36', '1.1.37', '1.1.38', '1.1.39', '1.1.40', '1.1.41', '1.1.42', '1.1.43', '1.2.1', '1.2.2', '1.2.3', '1.2.4', '1.2.5', '1.3.0', '1.3.1', '1.4.0', '1.4.1', '1.4.2', '1.4.3', '1.4.4', '1.4.5', '1.4.6', '1.4.7', '1.4.8', '1.4.9', '1.4.10']);
const supportsDeviceTest=v=>(stableVersions.has(v))||v==='0.3.1'||/^0\.[56789]\.\d+$/.test(v||'');
function detail(){const a=agents.find(x=>x.id===selected);$('detail').hidden=!a;if(!a)return;window.guestSelection?.(a.id);$('agentName').textContent=a.name;$('agentInfo').textContent=`${a.club} / ${a.snapshot?.machine||'Не подключён'} / ${a.snapshot?.os||'—'} / Агент ${a.snapshot?.agentVersion||'старый'} / ${a.snapshot?.maintenanceAllowed?'обслуживание разрешено':'обслуживание выключено'} / Служба ${a.serviceOnline?'в сети':'не в сети'} · ${format(a.serviceLastSeen)} · v${a.serviceVersion||'—'}`;$('restartPc').disabled=active(a)||!a.serviceOnline||!supportsRestart(a.serviceVersion);$('restartFirmware').disabled=active(a)||!a.serviceOnline||!a.firmwareRestartReady;$('restartFirmware').title=a.firmwareRestartReady?'Потребуется физический доступ для выхода из UEFI':'Совместимость UEFI не подтверждена службой';$('inventory').disabled=active(a)||!a.online;$('fullscreenAgent').disabled=active(a)||!a.online||!((a.snapshot?.agentVersion==='1.0.0'||a.snapshot?.agentVersion==='1.1.0')||/^0\.9\.(?:[2-9]|[1-9]\d+)$/.test(a.snapshot?.agentVersion||''));$('test').disabled=active(a)||!a.online||!supportsDeviceTest(a.snapshot?.agentVersion);$('test').title=!supportsDeviceTest(a.snapshot?.agentVersion)?'Для автооткрытия тестов требуется совместимый агент 0.3.1 / 0.5.x / 0.6.x':'';$('devices').replaceChildren();if(a.snapshot?.inventoryError)$('devices').append(el('p',a.snapshot.inventoryError,'bad'));for(const d of a.snapshot?.devices||[]){const n=el('div',null,'item');n.append(el('strong',d.name||'Без названия'),el('small',`${d.class} · ${d.status}`,d.status==='OK'?'':'bad'));$('devices').append(n)}if(!a.snapshot?.devices.length)$('devices').append(el('p','Нет данных об устройствах'));$('history').replaceChildren();for(const j of [...a.jobs].reverse().slice(0,30)){const n=el('div',null,'item');n.append(el('strong',`${kinds[j.kind]||j.kind} · ${states[j.state]||j.state}`),el('small',format(j.updated||j.created)),el('p',[j.color,j.progress,j.result].filter(Boolean).join(' · ')));n.append(jobProgress(j));if(j.cancelledBy)n.append(el('small','Отменил: '+j.cancelledBy));if(j.state==='queued'){const cancel=el('button','Отменить задание','secondary');cancel.onclick=async()=>{if(selected!==a.id||!confirm('Отменить недоставленное задание на '+a.name+'?'))return;cancel.disabled=true;try{await api('/agents/'+encodeURIComponent(a.id)+'/jobs/'+encodeURIComponent(j.id)+'/cancel','POST');await refresh();$('notice').textContent='Задание отменено до доставки.';}catch(e){await refresh();$('notice').textContent=e.message;cancel.disabled=false;}};n.append(cancel);}const lastBrowser=[...a.jobs].reverse().find(x=>x.kind==='fix-browser-privacy'||x.kind==='fix-browser-privacy-rollback'||x.kind.startsWith('browser-'));if(j.id===lastBrowser?.id&&j.kind==='fix-browser-privacy'&&j.state==='completed'){const rollback=el('button','Восстановить прежние политики','secondary');rollback.disabled=active(a)||!a.serviceOnline||!a.browserRollbackReady;rollback.onclick=async()=>{if(selected!==a.id||!confirm('Восстановить прежние политики Chrome/Edge на '+a.name+'? Все пользователи должны выйти из Windows. Подтвердите окно обслуживания.'))return;rollback.disabled=true;try{await api('/agents/'+encodeURIComponent(a.id)+'/browser-privacy/rollback','POST',{backupId:j.id,confirm:true});await refresh();$('notice').textContent='Откат поставлен в очередь.';}catch(e){$('notice').textContent=e.message;rollback.disabled=false;}};n.append(rollback);}$('history').append(n)}if(!a.jobs.length)$('history').append(el('p','Заданий пока нет'))}
let realtime=null,liveReady=false,liveTimer=0,liveDirty=false,lastFull=0,lastEvents=0;
function stopRealtime(){clearTimeout(liveTimer);liveTimer=0;liveDirty=false;realtime?.stop();realtime=null;liveReady=false;}
function scheduleFleet(){liveDirty=true;if(liveTimer)return;liveTimer=setTimeout(()=>{liveTimer=0;if(!liveDirty||!key)return;if(refreshing){scheduleFleet();return;}liveDirty=false;refresh(true);},1000);}
function eventsVisible(){const r=$('eventsPanel').getBoundingClientRect();return !document.hidden&&r.top<innerHeight&&r.bottom>0;}
function startRealtime(){if(realtime||typeof F5Realtime==='undefined'||!key)return;const session=key;
 realtime=new F5Realtime(session,target=>{if(key!==session)return;if(target==='FleetChanged')scheduleFleet();else if(target==='EventsChanged'&&eventsVisible()&&Date.now()-lastEvents>=2000){lastEvents=Date.now();showEvents();}},ready=>{if(key!==session)return;liveReady=ready;$('liveTransport').textContent=ready?'SignalR · в сети':'HTTP · резервный режим';});
}
async function refresh(fleetOnly=false){if(!key||refreshing)return;const session=key;refreshing=true;try{const data=await api('/agents');if(key!==session)return;agents=data;const wasAuthenticated=authenticated;const identity=await api('/server-club');if(key!==session)return;serverClub=identity;syncServerClub();if(!authenticated)refreshAssets();const full=fleetOnly!==true||!authenticated;if(full){lastFull=Date.now();refreshReleases();await refreshGroups(false);if(key!==session)return;}authenticated=true;render();if(full){refreshDesktop();refreshBootstrap();}syncSoftwareJob();syncEventPc();syncHardware();if(full){refreshHardware();refreshLan();}startRealtime();$('updated').textContent='Обновлено: '+new Date().toLocaleTimeString('ru-RU');showPage($('fleet').dataset.page||'stations',{load:!wasAuthenticated,scroll:false});$('add').disabled=!serverClub.name||serverClub.conflict;$('notice').textContent=''}catch(e){if(key!==session)return;if(!authenticated){$('error').textContent=e.message;key='';}else $('notice').textContent=e.message;}finally{refreshing=false}}
$('connect').onclick=loginAdminSession;$('adminKey').onkeydown=e=>{if(e.key==='Enter')$('connect').click()};$('refresh').onclick=refresh;$('club').onchange=()=>{picked.clear();$('groupFilter').value='';render()};$('groupFilter').onchange=()=>{picked.clear();render()};$('search').oninput=render;$('healthSort').onchange=render;$('stationStatus').onchange=render;$('equipmentFilter').onchange=render;$('logout').onclick=()=>{stopRealtime();resetStorage();$('eventRows').replaceChildren();$('eventPc').replaceChildren(new Option('Сервер',''));$('eventNotice').textContent='Выберите источник.';stopProcesses();if($('inspectionDialog').open)$('inspectionDialog').close();key='';authenticated=false;agents=[];selected=null;picked.clear();$('batchResult').textContent='';resetAssets();clearHardware();$('fleetEquipmentSummary').textContent='';$('fleetEquipmentRows').replaceChildren();clearEnrollment();clearLan();$('releaseTargets').replaceChildren();$('releaseNotice').textContent='';$('fleet').hidden=true;$('login').hidden=false;$('add').disabled=true};$('add').disabled=true;if($('adminPinDialog').open)$('adminPinDialog').close();
$('add').onclick=()=>{if(serverClub.name&&!serverClub.conflict)navigatePage('deployment');};
async function job(kind){try{if(!selected)return;await api(`/agents/${selected}/jobs/${kind}`,'POST');await refresh();$('notice').textContent='Задание поставлено в очередь.'}catch(e){$('notice').textContent=e.message}}$('inventory').onclick=()=>job('inventory');$('fullscreenAgent').onclick=()=>{if(confirm('Открыть агент на весь экран выбранного ПК? Убедитесь, что ПК свободен.'))job('agent-fullscreen')};$('test').onclick=()=>{if(confirm('Открыть четыре теста CheckDevice на выбранном ПК? Убедитесь, что ПК свободен.'))job('device-test')};$('remove').onclick=async()=>{if(!selected||!confirm('Удалить агент, историю и отозвать токен?'))return;try{await api('/agents/'+selected,'DELETE');selected=null;await refresh()}catch(e){$('notice').textContent=e.message}};
fetch('/api/openapi.json').then(r=>r.json()).then(s=>{for(const [path,methods] of Object.entries(s.paths))for(const [verb,m] of Object.entries(methods)){if(!['get','post','delete'].includes(verb))continue;const n=el('div',null,'item');n.dataset.verb=verb.toUpperCase();const title=el('div',null,'api-route');title.append(el('span',verb.toUpperCase(),'method method-'+verb),el('code',path));n.append(title,el('span',m.summary));const extra=el('details');extra.append(el('summary','Параметры и ответы'),el('pre',JSON.stringify({parameters:m.parameters||[],requestBody:m.requestBody||null,responses:m.responses||{}},null,2)));n.append(extra);$('endpoints').append(n);filterApi()}}).catch(()=>{$('endpoints').textContent='Документация недоступна'});setInterval(()=>{if(!key)return;if(!liveReady||Date.now()-lastFull>=30000)refresh();else refreshLan();},10000);

function supportsSince(v,build){return (stableVersions.has(v))||/^0\.[89]\.\d+$/.test(v||'')||(/^0\.7\.\d+$/.test(v||'')&&Number(v.split('.')[2])>=build);}
function supportsRestart(v){return supportsSince(v,6);}
$('restartFirmware').onclick=async()=>{const a=agents.find(x=>x.id===selected);if(!a||!a.serviceOnline||!a.firmwareRestartReady||active(a)||!confirm('Перезагрузить '+a.club+' / '+a.name+' в UEFI / BIOS? Только свободный ПК. Сохраните работу. После входа потребуется физический доступ для возврата в Windows.'))return;try{const r=await api('/jobs/batch','POST',{agentIds:[a.id],kind:'restart-firmware',confirmRestart:true});$('notice').textContent=r[0]?.status==='queued'?'Запрос входа в UEFI поставлен в очередь. ПК может быть недоступен до ручного выхода.':(r[0]?.status||'Неизвестный ответ');await refresh();}catch(e){$('notice').textContent=e.message;}};
$('restartPc').onclick=async()=>{const a=agents.find(x=>x.id===selected);if(!a||!a.serviceOnline||!supportsRestart(a.serviceVersion)||active(a)||!confirm('Перезагрузить '+a.club+' / '+a.name+'? Убедитесь, что ПК свободен и работа сохранена. Принудительного закрытия нет.'))return;try{const r=await api('/jobs/batch','POST',{agentIds:[a.id],kind:'restart-pc',confirmRestart:true});$('notice').textContent=r[0]?.status==='queued'?'Перезагрузка поставлена в очередь. Ожидание нового запуска Windows.':(r[0]?.status||'Неизвестный ответ');await refresh();}catch(e){$('notice').textContent=e.message;}};
function selection(){$('picked').textContent=picked.size+' ПК';$('releasePicked').textContent='Выбрано станций: '+picked.size;syncReleaseAssignment();$('runBatch').disabled=batchRunning||!picked.size||picked.size>100;$('setAdminPin').disabled=!picked.size||picked.size>100;document.querySelectorAll('#pcMap [data-pc],#fleetTopology [data-pc]').forEach(n=>n.classList.toggle('picked',picked.has(n.dataset.pc)));document.querySelectorAll('#rows input[data-pc]').forEach(n=>n.checked=picked.has(n.dataset.pc));}
$('selectVisible').onclick=()=>{visible.forEach(a=>picked.add(a.id));render()};
$('clearSelection').onclick=()=>{picked.clear();render()};
$('selectRange').onclick=()=>{try{if(!$('club').value)throw Error('Сначала выберите конкретный клуб.');const input=$('range').value.trim();if(!input||!/^\d+(?:\s*-\s*\d+)?(?:\s*,\s*\d+(?:\s*-\s*\d+)?)*$/.test(input))throw Error('Формат: 1-10, 15, 20-25');const intervals=input.split(',').map(p=>{const [a,b]=p.split('-').map(Number);if(a<1||(b??a)<a||!Number.isSafeInteger(b??a))throw Error('Некорректный диапазон');return [a,b??a]});const match=agents.filter(a=>{const n=a.name.match(/(\d+)$/);return a.club===$('club').value&&n&&intervals.some(([lo,hi])=>+n[1]>=lo&&+n[1]<=hi)});picked.clear();match.forEach(a=>picked.add(a.id));render();$('batchResult').textContent=match.length?'Выбрано: '+match.map(a=>a.name).join(', '):'Нет совпадений.'}catch(e){$('batchResult').textContent=e.message}};
for(const option of $('operation').options)kinds[option.value]=option.textContent;
$('operation').onchange=()=>{$('colorWrap').hidden=!$('operation').value.startsWith('rgb-')};
$('operation').onchange();
$('runBatch').onclick=async()=>{const targets=agents.filter(a=>picked.has(a.id));const kind=$('operation').value;const color=kind.startsWith('rgb-')?$('rgb').value:null;const servicing=["fix-windows-chkdsk-read","fix-windows-sfc-verify","fix-windows-dism-check","fix-windows-dism-scan","fix-windows-dism-restore","fix-windows-sfc-repair"].includes(kind);const single=servicing||kind==='restart-firmware'||kind==='device-test-local'||kind.startsWith('update-launcher-');if(single&&targets.length!==1){$('batchResult').textContent='Для этой операции выберите ровно один свободный ПК.';return;}const networkFix=kind==='fix-apex-network'||kind==='fix-apex-network-restart'||kind==='fix-apex-warp';
if(networkFix&&targets.some(a=>!a.zapretAllowed)){$('batchResult').textContent='Zapret доступен только в России. Проверьте страну внешнего IP выбранных ПК.';return;}
const networkCommand=networkFix||kind.startsWith('network-stop-');
if(targets.length>100){$('batchResult').textContent='Максимум 100 ПК за один запрос.';return;}if(!targets.length||!confirm('Команда: '+kinds[kind]+(color?' '+color:'')+'\nПК: '+targets.map(a=>a.club+' / '+a.name).join(', ')+'\nПодтвердите окно обслуживания.'+(kind==='restart-pc'||kind==='update-steam'||kind==='fix-browser-privacy'||networkCommand?' Убедитесь, что ПК свободны и работа сохранена.':'')+(servicing?' Все пользователи должны выйти из Windows. Не включайте ПК в работу до завершения системного обслуживания. Автоматической перезагрузки нет.':'')+(networkCommand?' Сетевое соединение может временно измениться.':'')+(kind==='fix-network-stage-zapret'?' Только загрузка и проверка пакета; служба не изменится.':'')+(kind==='restart-firmware'?' Для выхода из UEFI потребуется физический доступ.':'')+(kind.startsWith('update-launcher-')?' Только пилотный ПК с утверждённым локальным профилем.':'')+(kind==='device-test-local'?' Требуется активный PIN-сеанс администратора.':'')))return;try{batchRunning=true;selection();const r=await api('/jobs/batch','POST',{agentIds:targets.map(a=>a.id),kind,color,confirmRestart:kind.startsWith('restart-'),confirmInstallation:kind.startsWith('update-')||kind==='fix-network-stage-zapret',confirmNetwork:networkCommand,confirmServicing:servicing});const labels={'region-blocked':'Не подтверждён регион Россия',queued:'В очереди',busy:'Занят',offline:'Не в сети','not-found':'Не найден','old-agent':'Обновите агент','not-ready':'Обслуживание выключено','admin-required':'Нужен администратор','service-offline':'Служба не в сети','old-service':'Требуется совместимая версия службы','automation-not-ready':'Запустите FlaUI Worker','network-profile-not-ready':'Не утверждён сетевой профиль Zapret','warp-profile-not-ready':'Резервный WARP не утверждён'};$('batchResult').textContent=r.map(x=>(targets.find(a=>a.id===x.id)?.name||x.id)+': '+(labels[x.status]||x.status)).join(' · ');await refresh()}catch(e){$('batchResult').textContent=e.message}finally{batchRunning=false;selection()}};

let scenarioDraft=null;
let scenarioReadEpoch=0;
function resetAssets(){scenarioReadEpoch++;scenarioDraft=null;$('scenarioFile').value='';$('scenarioFileName').textContent='Выбрать JSON сценария';$('publishScenario').disabled=true;$('scenarioPreview').hidden=true;$('scenarioPreview').textContent='';$('scenarioList').replaceChildren();$('guestScenarioList').replaceChildren();$('assetNotice').textContent='';for(const id of ['cacheCount','cacheSize','cacheTtl','scenarioCount'])$(id).textContent='—';}
function showScenario(s){return `${s.kind} · SHA-256 ${s.sha256}\n`+s.steps.map((x,i)=>`${i+1}. [${x.window}] ${x.name} (ID: ${x.automationId})`).join('\n')}
async function refreshAssets(){if(!key)return;const sessionKey=key;try{const [stats,list,catalog]=await Promise.all([api('/assets'),api('/scenarios'),api('/guest-scenarios')]);if(key!==sessionKey)return;$('cacheCount').textContent=stats.packages;$('cacheSize').textContent=`${(stats.bytes/1073741824).toFixed(2)} / ${(stats.quota/1073741824).toFixed(0)} ГБ`;$('cacheTtl').textContent=stats.ttlHours+' ч';$('scenarioCount').textContent=stats.scenarios;$('nasCacheStats').textContent=`Хранилище клуба · копий ${stats.nasWrites??0} · восстановлений ${stats.nasRestores??0} · ошибок ${stats.nasFailures??0}`;$('scenarioList').replaceChildren();for(const s of list){const entry=el('div',null,'item');const head=el('div',null,'toolbar');const title=el('strong',kinds[s.kind]||s.kind);const del=el('button','Отозвать','secondary');del.onclick=async()=>{if(!confirm('Отозвать центральный сценарий? Уже начатые задания и локальные копии не изменятся.'))return;try{await api('/scenarios/'+encodeURIComponent(s.kind)+'/'+encodeURIComponent(s.sha256),'DELETE');await refreshAssets();$('assetNotice').textContent='Сценарий отозван.'}catch(e){$('assetNotice').textContent=e.message}};head.append(title,del);const details=el('details');details.append(el('summary',s.steps.length+' шагов · '+s.sha256.slice(0,12)+'…'),el('pre',showScenario(s)));entry.append(head,details);$('scenarioList').append(entry)}if(!list.length)$('scenarioList').append(el('p','Нет опубликованных сценариев.'));const guest=$('guestScenarioList');guest.replaceChildren();if(catalog?.source==='built-in'){guest.append(el('p','Встроенный каталог · ревизия '+catalog.revision+' · до '+catalog.maxSteps+' шагов, каждое действие требует согласия гостя.'));for(const d of catalog.dialogs){const details=el('details');details.append(el('summary',d.name),el('p','Вкладки: '+d.tabs.join(', ')),el('p','Кнопки: '+(d.buttons.join(', ')||'нет')),el('small','Требуется разрешение исследования окон на ПК.'));guest.append(details);}}else guest.append(el('p','Каталог недоступен.'));}catch(e){if(key===sessionKey)$('assetNotice').textContent=e.message}}
$('refreshAssets').onclick=refreshAssets;
$('scenarioFile').onchange=async()=>{const epoch=++scenarioReadEpoch;scenarioDraft=null;$('assetNotice').textContent='';$('scenarioFileName').textContent=$('scenarioFile').files[0]?.name||'Выбрать JSON сценария';$('publishScenario').disabled=true;$('scenarioPreview').hidden=true;try{const f=$('scenarioFile').files[0];if(!f)return;if(f.size>65536)throw Error('Максимальный размер сценария 64 КиБ.');const raw=JSON.parse(await f.text());if(epoch!==scenarioReadEpoch)return;const get=(x,k)=>x[k]??x[k[0].toUpperCase()+k.slice(1)];const s={schema:get(raw,'schema'),kind:get(raw,'kind'),sha256:get(raw,'sha256'),steps:get(raw,'steps')};if(s.schema!==1||!['update-ghub','update-nvidia-app','update-nvidia-driver','update-steam'].includes(s.kind)||typeof s.sha256!=='string'||!/^[0-9a-f]{64}$/i.test(s.sha256)||!Array.isArray(s.steps)||s.steps.length<1||s.steps.length>40)throw Error('Неверная структура сценария.');s.steps=s.steps.map(x=>({window:get(x,'window'),name:get(x,'name'),automationId:get(x,'automationId')}));if(s.steps.some(x=>typeof x.window!=='string'||typeof x.name!=='string'||typeof x.automationId!=='string'))throw Error('Неверный селектор.');scenarioDraft=s;$('scenarioPreview').textContent=showScenario(s);$('scenarioPreview').hidden=false;$('publishScenario').disabled=false;$('assetNotice').textContent='Проверьте все шаги перед публикацией.'}catch(e){if(epoch===scenarioReadEpoch)$('assetNotice').textContent=e.message}};
$('publishScenario').onclick=async()=>{if(!scenarioDraft||!confirm('Утвердить показанные действия для этого SHA-256? Сценарий доступен всем ПК сервера с локальным разрешением.'))return;try{$('publishScenario').disabled=true;await api('/scenarios','POST',scenarioDraft);scenarioReadEpoch++;scenarioDraft=null;$('scenarioFile').value='';$('scenarioFileName').textContent='Выбрать JSON сценария';$('scenarioPreview').hidden=true;await refreshAssets();$('assetNotice').textContent='Сценарий опубликован.'}catch(e){$('assetNotice').textContent=e.message;$('publishScenario').disabled=false}};

const releaseStates={queued:'Назначено',waiting:'Ожидание свободного ПК',downloading:'Загрузка',applying:'Установка',completed:'Установлено',failed:'Ошибка', 'rolled-back':'Выполнен откат'};
function syncReleaseAssignment(){const count=agents.filter(a=>picked.has(a.id)).length;$('assignRelease').disabled=!$('releaseVersion').value||count<1||count>100;}
$('releaseVersion').onchange=syncReleaseAssignment;
async function refreshReleases(){if(!key)return;const sessionKey=key;try{const data=await api('/releases');if(key!==sessionKey)return;const select=$('releaseVersion'),old=select.value;select.replaceChildren(new Option('Выберите релиз',''));for(const v of data.versions)select.append(new Option('v'+v,v));if(data.versions.includes(old))select.value=old;else if(data.versions.length)select.value=data.versions[0];select.disabled=!data.versions.length;syncReleaseAssignment();F5Visuals.donut('releaseStateChart','Состояние назначений',[{label:'Завершено',value:data.targets.filter(t=>t.state==='completed').length,color:'#68d4ad'},{label:'В очереди',value:data.targets.filter(t=>['queued','waiting'].includes(t.state)).length,color:'#eab66e'},{label:'Выполняется',value:data.targets.filter(t=>['applying','downloading'].includes(t.state)).length,color:'#65bce8'},{label:'Другие состояния',value:data.targets.filter(t=>!['completed','queued','waiting','applying','downloading'].includes(t.state)).length,color:'#7d8aa2'}]);$('releaseTargets').replaceChildren();for(const t of data.targets){const a=agents.find(x=>x.id===t.id),entry=el('div',null,'item'),head=el('div',null,'toolbar');head.append(el('strong',(a?a.club+' / '+a.name:t.id)+' · v'+t.version),el('span',releaseStates[t.state]||t.state));if(t.state!=='applying'){const b=el('button','Снять назначение','secondary');b.onclick=async()=>{if(!confirm('Снять назначение? Уже начатая установка не прерывается.'))return;try{await api('/releases/targets/'+encodeURIComponent(t.id),'DELETE');await refreshReleases()}catch(e){$('releaseNotice').textContent=e.message}};head.append(b)}entry.append(head,el('small',format(t.updated)),el('p',t.detail||''),jobProgress({state:t.state==='completed'?'completed':t.state==='queued'||t.state==='waiting'?'queued':t.state==='applying'||t.state==='downloading'?'delivered':'failed',progress:t.detail}));$('releaseTargets').append(entry)}if(!data.targets.length)$('releaseTargets').append(el('p','Нет назначенных обновлений.'));}catch(e){if(key===sessionKey)$('releaseNotice').textContent=e.message}}
$('refreshReleases').onclick=refreshReleases;
$('assignRelease').onclick=async()=>{const v=$('releaseVersion').value,targets=agents.filter(a=>picked.has(a.id));if(!v||!targets.length||targets.length>100){$('releaseNotice').textContent='Выберите релиз и 1–100 ПК.';return}if(!confirm('Назначить v'+v+' на '+targets.map(a=>a.club+' / '+a.name).join(', ')+'? Начните с тестовой станции.'))return;try{await api('/releases/assign','POST',{version:v,agentIds:targets.map(a=>a.id)});$('releaseNotice').textContent='Релиз назначен.';await refreshReleases()}catch(e){$('releaseNotice').textContent=e.message}};

// Hardware telemetry: no HTML injection; absent readings are gaps, never zero.
let hardwareRequest=0;
const hwValue=(v,unit='')=>typeof v==='number'&&Number.isFinite(v)?Math.round(v)+unit:'—';
const hwGiB=v=>typeof v==='number'?(v/1073741824).toFixed(1)+' ГиБ':'—';
const hwMax=values=>{const numbers=values.filter(v=>typeof v==='number'&&Number.isFinite(v));return numbers.length?Math.max(...numbers):null;};
function clearHardware(){hardwareRequest++;$('hardwarePc').replaceChildren();$('hardwareContent').hidden=true;$('hardwareNotice').textContent='Выберите компьютер.';for(const id of ['hwLoadChart','hwTempChart','hwInventory','hwStorage','hwFactors','hwDisplays','hwPeripherals','hwHealthChart','hwAdvice','hwBaselineRows','hwComponentRows','hwEquipmentHistory'])$(id).replaceChildren();$('hwBaselineCapture').disabled=true;$('hwBaselineCapture').onclick=null;$('hwBaselineState').textContent='Нет данных';$('hwComponentCapture').disabled=true;$('hwComponentCapture').onclick=null;$('hwComponentState').textContent='Нет данных';}
function syncHardware(){const select=$('hardwarePc'),old=select.value;select.replaceChildren(new Option('Выберите ПК',''));for(const a of agents)select.append(new Option(a.club+' / '+a.name,a.id));if(agents.some(a=>a.id===old))select.value=old;else if(agents.length)select.value=agents[0].id;}
function hwRow(parent,title,detail){const row=el('div',null,'item');row.append(el('strong',title||'—'),el('small',detail||'—'));$(parent).append(row);}
function chart(id,history,series,max,hours=24,gap=180000){
 const host=$(id);host.replaceChildren();
 const end=Date.now(),span=hours*3600000,start=end-span;
 const grouped=series.map(s=>({s,groups:F5Visuals.segments(history,s.key,start,end,gap)}));
 if(!grouped.some(x=>x.groups.length)){host.append(el('p','Нет измерений','hwempty'));return;}
 const ns='http://www.w3.org/2000/svg',svg=document.createElementNS(ns,'svg');svg.setAttribute('viewBox','0 0 640 174');svg.setAttribute('role','img');svg.setAttribute('aria-label',id==='trafficHistory'?'История трафика, Мбит/с':id==='hwLoadChart'?'История нагрузки':id==='hwHealthChart'?'История состояния':'История температуры');
 const add=(tag,attrs,text,parent=svg)=>{const n=document.createElementNS(ns,tag);for(const [k,v] of Object.entries(attrs))n.setAttribute(k,String(v));if(text!=null)n.textContent=text;parent.append(n);return n;};
 const x=t=>40+(t-start)/span*580,y=v=>138-Math.max(0,Math.min(1,v/max))*120;
 for(const v of [0,max/4,max/2,max*3/4,max]){add('line',{x1:40,y1:y(v),x2:620,y2:y(v),class:'hwgrid'});add('text',{x:5,y:y(v)+4,class:'hwaxis'},String(v));}
 for(let i=0;i<=4;i++)add('text',{x:40+i*145,y:162,'text-anchor':i===0?'start':i===4?'end':'middle',class:'hwaxis'},i===4?'Сейчас':'−'+(hours-i*hours/4)+' ч');
 const defs=add('defs',{});
 for(const [i,{s,groups}] of grouped.entries()){
   const grad=id+'-fill-'+i,g=add('linearGradient',{id:grad,x1:'0%',y1:'0%',x2:'0%',y2:'100%'},null,defs);
   add('stop',{offset:'0%','stop-color':s.color,'stop-opacity':.20},null,g);add('stop',{offset:'100%','stop-color':s.color,'stop-opacity':0},null,g);
   for(const samples of groups){const points=samples.map(p=>({x:x(p.t),y:y(p.value),...p})),d=F5Visuals.smoothPath(points);if(points.length>1){add('path',{d:d+' L '+points.at(-1).x+' 138 L '+points[0].x+' 138 Z',fill:'url(#'+grad+')'});add('path',{d,stroke:s.color,'stroke-width':2.2,'stroke-linecap':'round','stroke-linejoin':'round',fill:'none'});}
    for(const [index,p] of points.entries())if(points.length<=100||index===0||index===points.length-1){const dot=add('circle',{cx:p.x,cy:p.y,r:points.length===1?3:2,fill:s.color});add('title',{},s.label+': '+p.value+' · '+format(new Date(p.t).toISOString()),dot);}
   }
 }
 host.append(svg);const legend=el('div',null,'hwlegend');for(const s of series)legend.append(el('span',s.label,s.cls));host.append(legend,el('small','Разрывы — нет измерений; период '+hours+' ч.'));
}
async function refreshHardware(){const id=$('hardwarePc').value,session=key,request=++hardwareRequest;if(!id||!session){$('hardwareContent').hidden=true;return;}try{const data=await api('/agents/'+encodeURIComponent(id)+'/hardware');if(request!==hardwareRequest||key!==session)return;const latest=data.latest;renderStationHealth(data);if(!latest){$('hardwareContent').hidden=false;$('hardwareNotice').textContent='Нет телеметрии службы. Доступна только инвентаризация агента, если она получена.';for(const id of ['hwCpu','hwCpuTemp','hwRam','hwRamSize','hwGpu','hwGpuTemp','hwDisk','hwDiskInfo'])$(id).textContent='—';for(const id of ['hwLoadChart','hwTempChart','hwInventory','hwStorage'])$(id).replaceChildren();return;}const s=latest.sample,stale=Date.now()-Date.parse(latest.at)>180000;const warn=[];if(s.cpuTemperature>=90)warn.push('Высокая температура CPU');if(s.gpus.some(g=>g.temperature>=85))warn.push('Высокая температура GPU');if(s.volumes.some(v=>v.total>0&&v.free/v.total<.1))warn.push('Мало свободного места');if(s.disks.some(d=>d.health&&d.health.toLowerCase()!=='healthy'&&d.health.toLowerCase()!=='unknown'))warn.push('Проверьте состояние накопителя');$('hardwareNotice').textContent=(stale?'Устаревшие данные · ':'Последнее измерение · ')+format(latest.at)+(warn.length?' · '+warn.join(' / '):'');$('hardwareNotice').classList.toggle('bad',stale||warn.length>0);$('hardwareContent').hidden=false;
 $('hwCpu').textContent=hwValue(s.cpuLoad,'%');$('hwCpuTemp').textContent='Температура: '+hwValue(s.cpuTemperature,' °C')+(s.detailedAt&&s.cpuTemperature!=null?' · '+format(s.detailedAt):'');$('hwRam').textContent=hwValue(s.ramTotal>0&&s.ramFree!=null?100*(s.ramTotal-s.ramFree)/s.ramTotal:null,'%');$('hwRamSize').textContent='Всего '+hwGiB(s.ramTotal);$('hwGpu').textContent=hwValue(hwMax(s.gpus.map(g=>g.load)),'%');$('hwGpuTemp').textContent='Температура: '+hwValue(hwMax(s.gpus.map(g=>g.temperature)),' °C');$('hwDisk').textContent=s.disks.length?s.disks.length+' шт.':'—';$('hwDiskInfo').textContent=s.volumes.length+' локальных томов'+(s.detailedAt?' · SMART: '+format(s.detailedAt):'');
 $('hwInventory').replaceChildren();hwRow('hwInventory',s.cpu,'Процессор');hwRow('hwInventory',s.board,'Материнская плата · BIOS '+(s.bios||'—'));hwRow('hwInventory',s.windows,'Операционная система');for(const g of s.gpus)hwRow('hwInventory',g.name,'Драйвер '+(g.driver||'—')+' · '+hwValue(g.temperature,' °C')+' · VRAM '+hwValue(g.usedMiB,' / ')+hwValue(g.totalMiB,' МиБ'));
 for(const a of s.software||[])hwRow('hwInventory',a.name,a.version||'Версия неизвестна');if(s.processes){const d=el('details');d.append(el('summary','Процессы (только имена) · '+s.processes.length));for(const p of s.processes)d.append(el('p',p.name+' × '+p.count));$('hwInventory').append(d);}
 $('hwStorage').replaceChildren();for(const d of s.disks)hwRow('hwStorage',d.name,(d.health||'—')+' · '+hwValue(d.temperature,' °C')+' · износ '+hwValue(d.wear,'%'));for(const v of s.volumes)hwRow('hwStorage',v.name,hwGiB(v.free)+' свободно из '+hwGiB(v.total));for(const w of [...warn,...s.warnings])hwRow('hwStorage','Внимание',w);
 const cpu={key:'cpuLoad',label:'CPU',color:'#ff745d',cls:'hwcpu'},ram={key:'ramLoad',label:'RAM',color:'#65c7f5',cls:'hwram'},gpu={key:'gpuLoad',label:'GPU',color:'#6bd8a5',cls:'hwgpu'};chart('hwLoadChart',data.history,[cpu,ram,gpu],100);chart('hwTempChart',data.history,[{...cpu,key:'cpuTemperature'},{...gpu,key:'gpuTemperature'}],150);
 }catch(e){if(request===hardwareRequest&&key===session){$('hardwareContent').hidden=true;$('hardwareNotice').textContent='Мониторинг: '+e.message;}}}
$('hardwarePc').onchange=refreshHardware;$('refreshHardware').onclick=refreshHardware;

function clearEnrollment(){bootstrapLoaded=false;bootstrapDirty.clear();$('bootstrapSuggestions').textContent='';renderSshSetup(null);for(const id of ['bootstrapClub','bootstrapAgentUser','bootstrapAdminUser','bootstrapReleaseKey','bootstrapSshKey'])$(id).value='';$('bootstrapDownload').disabled=true;$('bootstrapBundleNotice').textContent='';}

let lanTarget=null,lanRequest=0,remoteTarget=null,remoteBusy=false;let lanPicked=new Set(),lanHosts=[],lanPlans=[],lanBatchTargets=[],lanRemoteReady=false,lanBatchBusy=false;let trustedUpdaterFingerprint=null,clubDeploymentPolicy=null,sshReady=false,sshTrusted=new Set();
const remoteUiSecure=location.protocol==='https:';
function clearRemote(){remoteTarget=null;$('remoteUser').value='';$('remotePassword').value='';$('remoteError').textContent='';if($('remoteDialog').open)$('remoteDialog').close();}
$('remoteDialog').onclose=()=>{$('remotePassword').value='';$('remoteUser').value='';$('remoteAgentUser').value='';remoteTarget=null;};
$('remoteExecute').onclick=async()=>{if(!key||!remoteTarget||remoteBusy||lanBatchBusy)return;const a=remoteTarget,session=key,host=$('remoteHost').value.trim(),username=$('remoteUser').value.trim(),password=$('remotePassword').value,agentUser=$('remoteAgentUser').value.trim();if(agentUser&&!/^[A-Za-z0-9][A-Za-z0-9_.-]{0,19}$/.test(agentUser)){$('remoteError').textContent='Укажите локального пользователя без домена.';return;}if(!host||Boolean(username)!==Boolean(password)){$('remoteError').textContent='Укажите DNS-имя и оба реквизита либо оставьте оба пустыми для Kerberos.';return;}if(!confirm('Установить F5 на '+a.machine+' ('+a.ip+') по '+a.channel+'?'+(agentUser?' Агент: '+agentUser+' при входе.':'')))return;const useClubPolicy=a.channel==='SSH'||!!clubDeploymentPolicy&&$('remoteClubPolicy').checked;const updaterFingerprint=a.channel!=='SSH'&&$('remoteEnableUpdater').checked?trustedUpdaterFingerprint:null;if(updaterFingerprint&&!confirm('Подтвердите доверенный отпечаток ключа выпуска: '+updaterFingerprint))return;remoteBusy=true;$('remotePassword').value='';$('remoteUser').value='';$('remoteDialog').close();$('lanNotice').textContent='Запуск развёртывания '+a.machine;const poll=setInterval(()=>{if(key===session)refreshLan();},2500);try{const r=await api('/lan/approvals/'+encodeURIComponent(a.id)+'/execute','POST',{hostname:host,username,password,confirmed:true,agentUser:agentUser||null,updaterFingerprint,useClubPolicy});if(key===session)$('lanNotice').textContent=r.detail;}catch(e){if(key===session)$('lanNotice').textContent=e.message;}finally{clearInterval(poll);remoteBusy=false;if(key===session){await refreshLan();await refresh();}}};
function clearLan(){$('lanAcceptanceResults').replaceChildren();preflightCache.clear();$('lanPreflightResults').replaceChildren();lanPicked.clear();lanHosts=[];lanPlans=[];lanBatchTargets=[];$('lanBatchPassword').value='';$('lanBatchUser').value='';$('lanBatchResults').replaceChildren();$('lanBatchStatus').textContent='';if($('lanBatchDialog').open)$('lanBatchDialog').close();clearRemote();lanRequest++;lanTarget=null;$('lanRows').replaceChildren();$('lanPeripheralRows').replaceChildren();$('lanPeripheralCount').textContent='0';$('lanApprovals').replaceChildren();if($('lanDialog').open)$('lanDialog').close();}
async function refreshLan(){if(!key)return;const session=key,request=++lanRequest;try{const [data,remote]=await Promise.all([api('/lan'),api('/deployment/remote').catch(()=>({ready:false}))]);if(session!==key||request!==lanRequest)return;$('remoteReady').textContent=remote.ready?(remoteUiSecure?'Комплект '+remote.version+' готов · WinRM HTTPS'+(remote.sshReady?' / SSH':' · SSH не настроен'):'Комплект готов · откройте сайт по сетевому HTTPS'):'Для удалённой установки нужен Windows-сервер с полным комплектом текущей версии.';const hosts=data.hosts||[],approvals=data.approvals||[];lanHosts=hosts;lanPlans=approvals;lanRemoteReady=remote.ready===true;sshReady=remote.sshReady===true;sshTrusted=new Set(remote.sshTrusted||[]);trustedUpdaterFingerprint=remote.updaterFingerprint||null;clubDeploymentPolicy=remote.clubPolicy||null;for(const prefix of ['remote','lanBatch']){$(prefix+'ClubPolicy').disabled=!clubDeploymentPolicy;$(prefix+'ClubPolicyInfo').textContent=clubDeploymentPolicy?clubDeploymentPolicy.club+' · агент '+clubDeploymentPolicy.agentUser+' · SSH '+clubDeploymentPolicy.sshAdmin:'Общая политика не настроена.';}for(const [check,label] of [['remoteEnableUpdater','remoteKeyFingerprint'],['lanBatchEnableUpdater','lanBatchKeyFingerprint']]){$(check).disabled=!trustedUpdaterFingerprint;$(label).textContent=trustedUpdaterFingerprint?'Сверьте SHA-256 публичного ключа: '+trustedUpdaterFingerprint:'Ключ выпуска не настроен на сервере.';if(!trustedUpdaterFingerprint)$(check).checked=false;}for(const ip of lanPicked)if(!hosts.some(h=>h.ip===ip&&lanCandidate(h)))lanPicked.delete(ip);lanSelection();$('lanNotice').textContent=data.state+' · последний цикл: '+format(data.lastCycle);$('lanNetworks').textContent=(data.networks||[]).join(' · ')||'Нет подходящих диапазонов';$('lanTotal').textContent=hosts.filter(lanCandidate).length;$('lanOther').textContent=hosts.filter(h=>!lanCandidate(h)&&!lanPeripheral(h)).length;renderLanPeripherals(hosts);$('lanOnline').textContent=hosts.filter(h=>lanCandidate(h)&&h.reachable).length;$('lanManage').textContent=hosts.filter(h=>lanCandidate(h)&&h.reachable&&h.ports.some(p=>['SMB','WinRM HTTPS','WinRM HTTP','SSH','RPC / WMI'].includes(p))).length;$('lanApproved').textContent=approvals.filter(a=>a.state==='approved').length;F5Visuals.donut('lanTypeChart','Типы обнаруженных устройств', [{label:'Рабочие станции',value:hosts.filter(h=>h.deviceType==='windows-workstation').length,color:'#68d4ad'},{label:'Кандидаты Windows',value:hosts.filter(h=>h.deviceType==='windows-candidate').length,color:'#65bce8'},{label:'Серверы и инфраструктура',value:hosts.filter(h=>['windows-server','infrastructure'].includes(h.deviceType)).length,color:'#eab66e'},{label:'Контроллеры шкафчиков',value:hosts.filter(h=>h.deviceType==='cabinet-relay-candidate').length,color:'#b89bf3'},{label:'Принтеры и кандидаты',value:hosts.filter(h=>['printer','printer-candidate'].includes(h.deviceType)).length,color:'#73cbd5'},{label:'Не определены',value:hosts.filter(h=>!lanPeripheral(h)&&!['windows-workstation','windows-candidate','windows-server','infrastructure'].includes(h.deviceType)).length,color:'#7d8aa2'}]);F5Visuals.donut('lanConnectionChart','Доступность кандидатов',[{label:'Отвечают',value:hosts.filter(h=>lanCandidate(h)&&h.reachable).length,color:'#68d4ad'},{label:'Нет свежего ответа',value:hosts.filter(h=>lanCandidate(h)&&!h.reachable).length,color:'#7d8aa2'}]);$('lanRows').replaceChildren();for(const h of hosts.filter(lanVisible)){const tr=el('tr'),host=el('td',h.ip),check=el('input');check.type='checkbox';check.checked=lanPicked.has(h.ip);check.disabled=lanBatchBusy||!lanCandidate(h);check.setAttribute('aria-label','Выбрать '+h.ip);check.onchange=()=>{if(check.checked)lanPicked.add(h.ip);else lanPicked.delete(h.ip);lanSelection();};const cell=el('td');cell.append(check);tr.append(cell);host.append(el('small',h.hostname?(h.hostname+' · '+(h.nameSource==='netbios'?'NetBIOS':'DNS')):'Имя не определено'));host.append(el('small',({ 'windows-candidate':'Кандидат Windows','windows-workstation':'Рабочая станция Windows (проверено)','windows-server':'Windows Server (проверено)','infrastructure':'Инфраструктура (предположительно)','unknown':'Тип не определён'})[h.deviceType]||'Тип не определён'));tr.append(host,el('td',h.reachable?'Отвечает':'Нет свежего ответа',h.reachable?'':'bad'),el('td',h.ports.map(p=>p==='SSH'?'SSH '+(sshTrusted.has(h.ip)?'(ключ известен)':'(ключ не подтверждён)'):p).join(', ')||'—'));const matches=agents.filter(a=>(h.hostname&&a.snapshot?.machine?.toLowerCase()===h.hostname.split('.')[0].toLowerCase())||approvals.some(p=>p.ip===h.ip&&p.agentId===a.id));tr.append(el('td',matches.length===1?(matches[0].online||matches[0].serviceOnline?'F5 в сети (совпадение)':'F5 без связи (совпадение)'):'Не подтверждена'),el('td',format(h.lastSeen)));const action=el('td');const b=el('button','Одобрить','secondary');b.disabled=!lanCandidate(h)||!h.reachable||approvals.some(a=>a.ip===h.ip&&['approved','running','review'].includes(a.state));b.onclick=()=>{lanTarget=h;$('lanTarget').textContent=h.ip+' · '+(h.hostname||'Неизвестное имя');$('lanMachine').value=h.hostname?.split('.')[0]||'';$('lanClub').value=serverClub.name||'';$('lanChannel').replaceChildren(...['GPO / MDM',...h.ports.filter(p=>['WinRM HTTPS','SSH','SMB'].includes(p))].map(p=>new Option(p,p)));$('lanError').textContent='';$('lanDialog').showModal();};action.append(b);tr.append(action);tr.cells[5].dataset.sort=Number.isFinite(Date.parse(h.lastSeen))?String(Date.parse(h.lastSeen)):'';$('lanRows').append(tr);}if(!hosts.some(lanVisible)){const tr=el('tr');const td=el('td','Нет подходящих кандидатов Windows');td.colSpan=7;tr.append(td);$('lanRows').append(tr);}$('lanApprovals').replaceChildren();for(const a of approvals.slice().reverse()){const row=el('div',null,'item');row.append(el('strong',a.machine+' · '+a.ip+' · '+a.club),el('small',a.channel+' · '+({approved:'Одобрено / не установлено',revoked:'Отозвано',expired:'Истекло',running:'Установка выполняется',completed:'Служба в сети',review:'Требуется ручная проверка',reviewed:'Результат проверен'}[a.state]||a.state)+' · до '+format(a.expiresAt)));if(a.state==='approved'){const b=el('button','Отозвать','secondary');b.onclick=async()=>{if(!confirm('Отозвать одобрение '+a.machine+'?'))return;try{await api('/lan/approvals/'+encodeURIComponent(a.id),'DELETE');await refreshLan();}catch(e){$('lanNotice').textContent=e.message;}};row.append(b);if(['WinRM HTTPS','SSH'].includes(a.channel)){const run=el('button','Развернуть','primary');run.disabled=!remote.ready||!remoteUiSecure||remoteBusy||lanBatchBusy||(a.channel==='SSH'&&(!sshReady||!sshTrusted.has(a.ip)))||!hosts.some(h=>h.ip===a.ip&&lanCandidate(h)&&h.nameSource==='dns'&&h.reachable&&h.ports.includes(a.channel));run.onclick=()=>{remoteTarget=a;configureRemoteDialog(a.channel);$('remoteTarget').textContent=a.club+' / '+a.machine+' · '+a.ip+' · '+remote.version;$('remoteAgentUser').value='';$('remoteHost').value=hosts.find(h=>h.ip===a.ip)?.hostname||a.machine;$('remoteUser').value='';$('remotePassword').value='';$('remoteError').textContent='';$('remoteDialog').showModal();};row.append(run);}}if(a.detail)row.append(el('p',a.detail));if(a.state==='running'){const progress=await api('/operations/'+encodeURIComponent(a.id)).catch(()=>null);if(session!==key||request!==lanRequest)return;const bar=el('progress');bar.max=100;if(progress?.percent!=null)bar.value=progress.percent;row.append(bar,el('small',progress?.stage||'Ожидание данных операции'));}if(a.state==='review'){const b=el('button','Результат проверен вручную','secondary');b.onclick=async()=>{if(!confirm('Проверьте фактическое состояние '+a.machine+' и временный каталог установки. Отметить результат проверенным?'))return;try{await api('/lan/approvals/'+encodeURIComponent(a.id)+'/reviewed','POST');await refreshLan();}catch(e){$('lanNotice').textContent=e.message;}};row.append(b);}if(['completed','reviewed'].includes(a.state)&&a.agentId&&agents.some(x=>x.id===a.agentId&&x.serviceOnline&&!x.snapshot))row.append(el('small','Ожидается автоматический Agent в назначенном сеансе Windows.')); $('lanApprovals').append(row);}if(!approvals.length)$('lanApprovals').append(el('p','Нет одобренных планов'));}catch(e){if(session===key&&request===lanRequest)$('lanNotice').textContent='Обнаружение: '+e.message;}}
$('lanRefresh').onclick=refreshLan;
$('lanApprove').onclick=async()=>{if(!lanTarget||!key)return;const data={ip:lanTarget.ip,machine:$('lanMachine').value.trim(),club:serverClub.name||'',channel:$('lanChannel').value};if(!/^[a-zA-Z0-9][a-zA-Z0-9-]{0,14}$/.test(data.machine)||!data.club){$('lanError').textContent='Укажите проверенное имя Windows; клуб определяется сервером';return;}if(!confirm('Одобрить план для '+data.machine+' ('+data.ip+')? Установка не запускается.'))return;$('lanApprove').disabled=true;try{await api('/lan/approvals','POST',data);$('lanDialog').close();await refreshLan();}catch(e){$('lanError').textContent=e.message;}finally{$('lanApprove').disabled=false;}};

// On-demand inspector: never requests process data outside an explicit live view.
const softwareNames={openrgb:'OpenRGB',signalrgb:'SignalRGB','fury-ctrl':'Kingston FURY CTRL',nvidia:'NVIDIA Driver',ghub:'Logitech G HUB',msi:'MSI Center',zapret:'Zapret',warp:'Cloudflare WARP',fixnet:'Fixnet','nvidia-app':'NVIDIA App'};
const softwareLinks={openrgb:'https://openrgb.org/',signalrgb:'https://signalrgb.com/','fury-ctrl':'https://www.kingston.com/ru/gaming/fury-ctrl',nvidia:'https://www.nvidia.com/en-us/drivers/',ghub:'https://marketplace.logi.com/releasenotes/ghub/en',msi:'https://www.msi.com/Landing/MSI-Center',zapret:'https://github.com/Flowseal/zapret-discord-youtube/releases',warp:'https://developers.cloudflare.com/cloudflare-one/team-and-resources/devices/cloudflare-one-client/download/',fixnet:'https://fixnet.gg/','nvidia-app':'https://www.nvidia.com/en-us/software/nvidia-app/'};
let inspectPc=null,inspectGeneration=0,softwarePending=null,processLease=null,processRows=[],processBusy=false;
function numericVersion(v){return typeof v==='string'&&/^\d+(?:\.\d+){1,3}$/.test(v)?v.split('.').map(Number):null;}
function versionCompare(a,b){const x=numericVersion(a),y=numericVersion(b);if(!x||!y)return null;for(let i=0;i<Math.max(x.length,y.length);i++){const d=(x[i]||0)-(y[i]||0);if(d)return Math.sign(d);}return 0;}
async function loadInspection(){const id=inspectPc,g=inspectGeneration;if(!id||!key)return;try{const data=await api('/agents/'+id+'/software');if(g!==inspectGeneration)return;const sample=data.sample,baseline=data.baselines||{};$('inspectNotice').textContent=sample?'Инвентаризация: '+format(sample.at)+(Date.now()-Date.parse(sample.at)>3600000?' · данные устарели':''):'Нет данных инвентаризации; требуется работающая служба F5.';$('softwareRows').replaceChildren();$('baselineInputs').replaceChildren();for(const [k,name] of Object.entries(softwareNames)){const c=sample?.components?.find(x=>x.key===k),catalog=(data.catalog||[]).find(x=>x.key===k&&(k!=='zapret'||c?.evidence?.includes('Flowseal'))),available=c?.available||baseline[k]||catalog?.version,cmp=versionCompare(c?.version,available);const catalogTag=k==='zapret'&&!baseline[k]&&catalog&&c?.version; let state=c?.state==='installed'?'Обновление не проверено':c?.state==='not-detected'?'Не обнаружен':'Нет данных';if(c?.state==='installed'&&cmp!==null)state=cmp<0?'Требуется обновление':cmp>0?'Версия новее эталона/каталога':c.available||k==='warp'&&catalog&&!baseline[k]?'Актуален по каталогу':catalog&&!baseline[k]?'Соответствует семейству релиза':'Соответствует эталону';if(sample&&Date.now()-Date.parse(sample.at)>3600000)state='Данные устарели · '+state;if(c?.state==='installed'&&catalogTag)state=c.version===catalog.version?'Совпадает с релизом Flowseal':'Отличается от релиза Flowseal · проверить';const assessment=(data.assessments||[]).find(x=>x.key===k);if(assessment)state=assessment.label;const tr=el('tr'),label=el('td');if(softwareLinks[k]){const a=el('a',name);a.href=softwareLinks[k];a.target='_blank';a.rel='noopener noreferrer';label.append(a);}else label.textContent=name;tr.append(label,el('td',c?.state==='installed'?'Установлен':c?.state==='not-detected'?'Не найден':'Неизвестно'),el('td',c?.version||'—'),el('td',assessment?(assessment.available?assessment.available+(assessment.source==='baseline'?' · эталон':' · каталог'):'—'):available?(available+(c?.available||catalog&&!baseline[k]?' · каталог':' · эталон')):'—'),el('td',state,(assessment?assessment.state==='update':cmp<0)?'bad':''),el('td',[c?.activity,c?.evidence,catalog?.note].filter(Boolean).join(' · ')||'—'));const target=inspectPc,pc=agents.find(a=>a.id===target);if(['nvidia','ghub','nvidia-app'].includes(k)){const action=el('button',k==='nvidia'?'Обновить драйвер':k==='ghub'?'Обновить G HUB':'Обновить NVIDIA App','secondary');action.disabled=!pc?.serviceOnline||!pc?.automationReady||active(pc);action.onclick=()=>queueSoftware(k==='nvidia'?'update-nvidia-driver':k==='ghub'?'update-ghub':'update-nvidia-app',target,true);tr.lastChild.append(action);}if(['msi','warp','fixnet'].includes(k)){const action=el('button','Открыть источник на ПК','secondary');action.disabled=!pc?.online||!supports083(pc?.snapshot?.agentVersion)||active(pc);action.onclick=()=>reviewSoftware(k,name,target);tr.lastChild.append(action);} $('softwareRows').append(tr);const l=el('label',name),input=el('input');input.id='baseline-'+k;input.value=baseline[k]||'';input.placeholder='Не задан';l.append(input);$('baselineInputs').append(l);}renderLaunchers(sample,data.catalog||[],data.assessments||[]);renderGameDiagnostics(data.gameDiagnostics||[]);renderRgbRecommendations(data.rgbRecommendations);void loadRgbProfiles(id,g);$('gameRows').replaceChildren();for(const game of sample?.games||[])$('gameRows').append(el('div',game.name+' · '+game.launcher+(game.drive?' · '+game.drive:''),'item'));if(!sample?.games?.length)$('gameRows').append(el('p','Игры не обнаружены в поддерживаемых манифестах.'));$('gameNotes').textContent=(sample?.notes||[]).join(' ');}catch(e){if(g===inspectGeneration)$('inspectNotice').textContent=e.message;}}
function supports083(v){return (stableVersions.has(v))||/^0\.9\.\d+$/.test(v||'')||(/^0\.8\.\d+$/.test(v||'')&&Number(v.split('.')[2])>=3);}
async function reviewSoftware(k,name,target){const pc=agents.find(a=>a.id===target);if(!pc?.online||inspectPc!==target||!supports083(pc.snapshot?.agentVersion)||active(pc)||!confirm('Открыть источник '+name+' на '+pc.club+' / '+pc.name+'? Установка не запускается.'))return;try{const j=await api('/agents/'+encodeURIComponent(target)+'/software-review/'+k,'POST');$('inspectNotice').textContent='Запрос отправлен; установка не выполняется.';if(j?.id)softwarePending={target,id:j.id};await refresh();}catch(e){$('inspectNotice').textContent=e.message;}}
async function queueSoftware(kind,target,installation){const pc=agents.find(a=>a.id===target);if(!pc||inspectPc!==target||active(pc)||!pc.serviceOnline)return;if(kind==='update-software-scan'&&(!supportsSince(pc.serviceVersion,9))){$('inspectNotice').textContent='Для проверки по запросу требуется служба 0.7.9+';return;}if(kind==='update-steam'&&!supports083(pc.serviceVersion))return;if(installation&&(!pc.automationReady||!confirm('Запустить '+kinds[kind]+' на '+pc.club+' / '+pc.name+'? Убедитесь, что ПК свободен.')))return;try{const r=await api('/jobs/batch','POST',{agentIds:[target],kind,confirmInstallation:installation===true});$('inspectNotice').textContent=r[0]?.status==='queued'?'Задание принято. Ход выполнения — в журнале ПК.':('Задание не принято: '+(r[0]?.status||'нет ответа'));if(r[0]?.status==='queued'&&r[0]?.jobId)softwarePending={target,id:r[0].jobId};await refresh();}catch(e){$('inspectNotice').textContent=e.message;}}
function syncSoftwareJob(){if(!inspectPc||!$('inspectionDialog').open)return;const pc=agents.find(a=>a.id===inspectPc);$('refreshPcSoftware').disabled=!pc?.serviceOnline||active(pc)||!supportsSince(pc.serviceVersion,9);if(!softwarePending||softwarePending.target!==inspectPc)return;const j=pc?.jobs.find(j=>j.id===softwarePending.id);if(!j)return;$('inspectNotice').textContent=(states[j.state]||j.state)+(j.progress?' · '+j.progress:'')+(j.result?' · '+j.result:'');if(!['queued','delivered'].includes(j.state)){softwarePending=null;loadInspection().then(()=>{if(inspectPc===pc.id)$('inspectNotice').textContent+=(j.result?' · '+j.result:'');});}}
$('refreshPcSoftware').onclick=()=>queueSoftware('update-software-scan',inspectPc,false);
$('saveBaselines').onclick=async()=>{try{const body={};for(const k of Object.keys(softwareNames)){const v=$('baseline-'+k).value.trim();if(v)body[k]=v;}await api('/software/baselines','POST',body);await loadInspection();}catch(e){$('inspectNotice').textContent=e.message;}};
$('openInspection').onclick=()=>{if(!selected)return;stopProcesses();inspectPc=selected;inspectGeneration++;$('inspectName').textContent=agents.find(a=>a.id===selected)?.name||selected;$('softwareRows').replaceChildren();$('launcherRows').replaceChildren();$('gameRows').replaceChildren();$('gameDiagnosticRows').replaceChildren();$('rgbRecommendations').replaceChildren();$('inspectNotice').textContent='Загрузка…';$('inspectionDialog').showModal();syncSoftwareJob();loadInspection();$('startProcessView').click();};
$('closeInspection').onclick=()=>$('inspectionDialog').close();$('inspectionDialog').onclose=()=>{stopProcesses();inspectPc=null;softwarePending=null;inspectGeneration++;};
function drawProcesses(){const q=$('processFilter').value.trim().toLowerCase();$('processRows').replaceChildren();for(const p of processRows.filter(p=>p.name.toLowerCase().includes(q)||String(p.pid).includes(q))){const tr=el('tr'),cell=el('td'),b=el('button','Закрыть окно','secondary');b.disabled=!p.canClose||!processLease;b.onclick=async()=>{const lease=processLease,id=inspectPc;if(!lease||!id||!confirm('Закрыть '+p.name+' (PID '+p.pid+') на '+$('inspectName').textContent+'? Несохранённые данные могут быть потеряны.'))return;try{await api('/agents/'+id+'/process-view/close','POST',{leaseId:lease,pid:p.pid,startedUtcTicks:p.startedUtcTicks});$('processNotice').textContent='Запрос отправлен.';}catch(e){$('processNotice').textContent=e.message;}};cell.append(b);const pidCell=el('td',p.pid),memoryCell=el('td',Math.round(p.memoryBytes/1048576)+' МиБ');pidCell.dataset.sort=String(p.pid);memoryCell.dataset.sort=String(p.memoryBytes);tr.append(el('td',p.name),pidCell,memoryCell,cell);$('processRows').append(tr);}}
$('processFilter').oninput=drawProcesses;
async function pollProcesses(){if(processBusy||!processLease||!inspectPc||!key||document.hidden||!$('inspectionDialog').open)return;processBusy=true;const id=inspectPc,lease=processLease;try{const r=await api('/agents/'+id+'/process-view','POST',{leaseId:lease});if(lease!==processLease)return;const fresh=r.at&&Date.now()-Date.parse(r.at)<12000;processRows=fresh?r.processes:[];$('processNotice').textContent=(fresh?'Измерение: '+format(r.at):'Ожидаем свежий ответ агента')+(r.result?' · '+r.result:'')+(r.pending?' · Закрытие выполняется':'');drawProcesses();}catch(e){if(lease===processLease)$('processNotice').textContent=e.message;}finally{processBusy=false;}}
function stopProcesses(){const id=inspectPc,lease=processLease;processLease=null;processRows=[];$('startProcessView').disabled=false;$('stopProcessView').disabled=true;$('processNotice').textContent='Сбор выключен.';drawProcesses();if(key&&id&&lease)api('/agents/'+id+'/process-view/stop','POST',{leaseId:lease}).catch(()=>{});}
$('startProcessView').onclick=()=>{if(!inspectPc||!key||processLease)return;processLease=Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join('');$('startProcessView').disabled=true;$('stopProcessView').disabled=false;pollProcesses();};$('stopProcessView').onclick=stopProcesses;
document.addEventListener('visibilitychange',()=>{if(document.hidden)stopProcesses();});setInterval(pollProcesses,2000);

// File operations use the same admin API for local and SMB storage.
let storageConfigs=[], storagePath='', storageEpoch=0, storageBusy=false;
const storageQuery=(club,path)=>'?'+new URLSearchParams({club,path});
function resetStorage(){
 storageEpoch++;storageConfigs=[];storagePath='';storageBusy=false;
 $('storageEditPassword').value='';$('storageFile').value='';$('storageRows').replaceChildren();$('storageClub').replaceChildren();
 $('storageConfigured').hidden=true;$('storageConfigure').disabled=true;$('storageNotice').textContent='Загружаем настройки хранилища…';
 if($('storageDialog').open)$('storageDialog').close();
}
function storageSelect(){const club=serverClub.name||'';$('storageClub').replaceChildren(new Option(club||'Клуб не настроен',club));$('storageClub').value=club;}
function storageConfig(){return storageConfigs.find(c=>c.club===$('storageClub').value);}
function savedNas(){const c=storageConfig();return c?.local?null:c;}
async function initStorage(){
 const g=++storageEpoch,auth=key,previous=storageConfig();
 storageSelect();$('storageConfigured').hidden=true;$('storageConfigure').disabled=true;
 $('storageMode').textContent='На сервере или на сетевом диске NAS';
 $('storageNotice').textContent='Загружаем настройки хранилища…';
 try{
  const configs=await api('/storage');
  if(!auth||auth!==key||g!==storageEpoch)return;
  storageConfigs=configs;
  const c=storageConfig();
  if(previous?.root!==c?.root||previous?.club!==c?.club||previous?.local!==c?.local){
   storagePath='';$('storageFile').value='';$('storageNewFolder').value='';F5Visuals.reset('storageRows');
  }
  $('storageConfigure').disabled=false;
  await showStorage();
 }catch(e){if(g===storageEpoch)$('storageNotice').textContent=e.message;}
}
let storageDiscoveryRequest=0;
async function detectStorageAddress(){
 const request=++storageDiscoveryRequest,auth=key,root=$('storageEditRoot').value.trim(),out=$('storageDiscoveryStatus'),choices=$('storageDiscoveryChoices');
 choices.replaceChildren();out.textContent='Поиск NAS через локальную сеть…';
 const valid=()=>request===storageDiscoveryRequest&&key===auth&&$('storageDialog').open&&$('storageEditRoot').value.trim()===root;
 try{
  const result=await api('/storage/discovery?'+new URLSearchParams({root}));
  if(!valid())return;
  if(result.address){out.textContent='Локальный IP найден автоматически: '+result.address+'. Вводить IP не нужно.';return;}
  if(!result.candidates?.length){out.textContent='Локальный DNS не вернул однозначный адрес. Можно повторить поиск или использовать обычное имя NAS.';return;}
  out.textContent='Обнаружены устройства с таким именем. Подтвердите адрес своего NAS перед авторизацией.';
  for(const ip of result.candidates){
   const b=document.createElement('button');b.type='button';b.className='secondary';b.textContent='Использовать '+ip;
   b.onclick=()=>{if(!valid()||!confirm('Подтвердите, что '+ip+' принадлежит вашему NAS.'))return;const parts=root.split('\\');if(!parts[2]||!parts[3])return;
    if(!$('storageEditUser').value.includes('\\')&&!$('storageEditUser').value.includes('@'))$('storageEditUser').value=parts[2]+'\\'+$('storageEditUser').value;
    $('storageEditRoot').value='\\\\'+ip+'\\'+parts[3];choices.replaceChildren();out.textContent='Подтверждён адрес NAS: '+ip;};
   choices.append(b);
  }
 }catch(e){if(valid())out.textContent='Автообнаружение: '+e.message;}
}
$('storageDetect').onclick=detectStorageAddress;
$('storageEditRoot').addEventListener('input',()=>{++storageDiscoveryRequest;$('storageDiscoveryStatus').textContent='';$('storageDiscoveryChoices').replaceChildren();});
function openStorageConfig(){
 if(storageBusy)return;
 const c=savedNas(),dialog=$('storageDialog'),root=$('storageEditRoot'),user=$('storageEditUser');
 const defaultRoot='\\\\truenas\\SMBAdmin';
 $('storageEditClub').value=$('storageClub').value;$('storageEditClub').readOnly=true;
 root.value=c?.root||defaultRoot;user.value=c?.user||'f5admin';$('storageEditPassword').value='';
 $('storageError').textContent='';$('initOperation').hidden=true;$('storageUseDefault').hidden=true;
 $('storageDiscoveryChoices').replaceChildren();$('storageDiscoveryStatus').textContent='';
 dialog.showModal();
 if(c){detectStorageAddress();return;}
 // Opening the optional NAS form only reads defaults. Discovery requires an explicit click.
 const g=storageEpoch,auth=key,request=++storageDiscoveryRequest;
 api('/storage/defaults').then(d=>{
  if(g!==storageEpoch||key!==auth||!dialog.open||request!==storageDiscoveryRequest||savedNas())return;
  if(root.value===defaultRoot&&typeof d.root==='string')root.value=d.root;
  if(user.value==='f5admin'&&typeof d.user==='string')user.value=d.user;
  $('storageUseDefault').hidden=!d.serverPasswordAvailable;
 }).catch(()=>{ /* Manual SMB settings remain available. */ });
}
$('storageDialog').addEventListener('close',()=>{++storageDiscoveryRequest;$('storageEditPassword').value='';$('storageUseDefault').hidden=true;});
$('storageConfigure').onclick=openStorageConfig;
async function saveNas(useDefault){
 if(storageBusy||useDefault&&savedNas())return;
 const root=$('storageEditRoot'),user=$('storageEditUser'),password=$('storageEditPassword');
 const club=serverClub.name;
 if(!club||serverClub.conflict){$('storageError').textContent='Сначала подтвердите клуб сервера.';return;}
 if(!useDefault){
  const parts=root.value.trim().split('\\');
  let invalid=null,reason='';
  if(parts.length!==4||parts[0]||parts[1]||!parts[2]||!parts[3]||root.value.trim().length>260||parts[3].endsWith('$')){
   invalid=root;reason='Укажите UNC-путь к общей папке без вложенных каталогов и административных ресурсов.';
  }else if(!user.value.trim()||user.value.length>256){invalid=user;reason='Введите логин SMB (до 256 символов).';}
  else if(!password.value||password.value.length>512){invalid=password;reason='Введите пароль SMB (до 512 символов).';}
  if(invalid){$('storageError').textContent=reason;invalid.focus();return;}
 }
 const g=storageEpoch;
 const options=useDefault?{method:'POST'}:{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({club,root:root.value.trim(),user:user.value.trim(),password:password.value})};
 storageBusy=true;$('storageSave').disabled=$('storageUseDefault').disabled=true;
 password.value='';$('storageError').textContent='Проверяем доступ к NAS…';
 try{
  await storageTracked(useDefault?'/storage/default':'/storage',options,'init');
  if(g!==storageEpoch||!key)return;
  $('storageDialog').close();storagePath='';await initStorage();
 }catch(e){if(g===storageEpoch)$('storageError').textContent=e.message;}
 finally{storageBusy=false;$('storageSave').disabled=$('storageUseDefault').disabled=false;}
}
$('storageUseDefault').onclick=()=>saveNas(true);
$('storageSave').onclick=()=>saveNas(false);
async function showStorage(){
 const c=storageConfig(),g=++storageEpoch;
 $('storageConfigured').hidden=!c;$('storageRows').replaceChildren();
 $('storageConfigure').textContent=savedNas()?'Изменить подключение NAS':'Подключить NAS';
 $('storageForget').hidden=!savedNas();
 $('storageUser').hidden=!savedNas();
 if(!c){$('storageNotice').textContent='Нет данных о хранилище клуба.';return;}
 $('storageMode').textContent=c.local?'Локальная папка на сервере клуба':'Сетевой диск NAS';
$('storageRoot').textContent=c.root;$('storageUser').textContent=c.user;$('storagePath').textContent='/'+storagePath;$('storageUp').disabled=!storagePath;$('storageNotice').textContent='Проверяем доступ…';try{const folder=await (await storageTracked('/storage/files'+storageQuery(c.club,storagePath))).json();if(g!==storageEpoch||!key)return;for(const x of folder.entries){const tr=el('tr'),td=el('td'),b=el('button',x.directory?'Открыть':'Скачать','secondary'),path=[storagePath,x.name].filter(Boolean).join('/');b.onclick=()=>{if(x.directory){F5Visuals.reset('storageRows');storagePath=path;showStorage();}else downloadStorage(c.club,path,x.name);};td.append(b);if(path.split('/')[0].toLowerCase()!=='f5-deviceops'){for(const [action,label] of [['rename','Переименовать'],['move','Переместить'],['copy','Копировать'],['delete','В корзину'],['delete-permanent','Удалить без корзины']]){if(x.directory&&action==='copy')continue;const control=el('button',label,'secondary');control.onclick=async()=>{if(storageBusy||g!==storageEpoch)return;let destination=null;if(action!=='delete'&&action!=='delete-permanent'){const input=prompt(action==='rename'?'Новое имя':'Путь назначения от корня хранилища',action==='rename'?x.name:path);if(input===null||!input.trim())return;destination=action==='rename'?[storagePath,input.trim()].filter(Boolean).join('/'):input.trim();}if(!confirm(action==='delete-permanent'?'Удалить «'+path+'» без корзины F5? Восстановление средствами F5 невозможно.':label+' «'+path+'»'+(destination?' → «'+destination+'»':' в корзину F5')+'?'))return;if(action==='delete-permanent'&&prompt('Для удаления без корзины введите имя объекта:', '')!==x.name)return;storageBusy=true;try{await storageTracked('/storage/file-action?'+new URLSearchParams({club:c.club}),{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({path,action,destination,expectedModified:x.modified,directory:x.directory,confirmed:true,...(action==='delete-permanent'?{permanentConfirmed:true}:{})})});if(g===storageEpoch&&key)await showStorage();}catch(e){if(g===storageEpoch)$('storageNotice').textContent=e.message;}finally{storageBusy=false;}};td.append(control);}}tr.append(el('td',(x.directory?'📁 ':'')+x.name),el('td',x.directory?'—':(x.bytes/1048576).toFixed(1)+' МиБ'),el('td',format(x.modified)),td);tr.cells[1].dataset.sort=x.directory?'':String(x.bytes);tr.cells[2].dataset.sort=Number.isFinite(Date.parse(x.modified))?String(Date.parse(x.modified)):'';$('storageRows').append(tr);}const trashRow=el('tr'),trashCell=el('td'),trashLink=el('a','Корзина · восстановление и окончательное удаление');trashLink.href='/react/#storage';trashCell.colSpan=4;trashCell.append(trashLink);trashRow.append(trashCell);$('storageRows').append(trashRow);$('storageNotice').textContent='Объектов · '+folder.entries.length+(folder.truncated?' · показаны первые 2000':'');}catch(e){if(g===storageEpoch)$('storageNotice').textContent=e.message;}}
$('storageClub').onchange=()=>{storagePath='';showStorage();};$('storageRefresh').onclick=initStorage;$('storageUp').onclick=()=>{F5Visuals.reset('storageRows');storagePath=storagePath.split('/').slice(0,-1).join('/');showStorage();};
$('storageForget').onclick=async()=>{
 const c=savedNas(),g=storageEpoch;
 if(storageBusy||!c||!confirm('Переключить клуб «'+c.club+'» на локальную папку сервера? Настройки подключения будут удалены. Файлы останутся на NAS без переноса.'))return;
 storageBusy=true;$('storageForget').disabled=true;
 try{
  await api('/storage?'+new URLSearchParams({club:c.club}),'DELETE');
  if(g===storageEpoch&&key)await initStorage();
 }catch(e){if(g===storageEpoch)$('storageNotice').textContent=e.message;}
 finally{storageBusy=false;$('storageForget').disabled=false;}
};
$('storageMkdir').onclick=async()=>{const c=storageConfig(),name=$('storageNewFolder').value.trim();if(!c||!name)return;try{await storageTracked('/storage/folder?'+new URLSearchParams({club:c.club}),{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({path:storagePath,name})});$('storageNewFolder').value='';showStorage();}catch(e){$('storageNotice').textContent=e.message;}};
async function storageFetch(path,options={}){const r=await fetch('/api/v1/admin/storage'+path,{...options,headers:{Authorization:'Bearer '+key,...options.headers}});if(!r.ok){let msg='HTTP '+r.status;try{msg=(await r.json()).error||msg;}catch{}throw Error(msg);}return r;}
$('storageUpload').onclick=async()=>{const c=storageConfig(),f=$('storageFile').files[0];if(!c||!f||storageBusy)return;if(f.size>2*1024**3){$('storageNotice').textContent='Лимит 2 ГиБ.';return;}if(!confirm('Загрузить '+f.name+' в '+c.club+' / '+storagePath+'?'))return;storageBusy=true;$('storageUpload').disabled=true;$('storageNotice').textContent='Загрузка файла…';try{await storageTracked('/storage/upload?'+new URLSearchParams({club:c.club,path:storagePath,name:f.name}),{method:'POST',headers:{'Content-Type':'application/octet-stream'},body:f});$('storageFile').value='';await showStorage();}catch(e){$('storageNotice').textContent=e.message;}finally{storageBusy=false;$('storageUpload').disabled=false;}};
async function downloadStorage(club,path,name){try{$('storageNotice').textContent='Скачивание…';const blob=await storageTracked('/storage/download'+storageQuery(club,path),{},'storage',r=>r.blob());const url=URL.createObjectURL(blob),a=el('a');a.href=url;a.download=name;a.click();setTimeout(()=>URL.revokeObjectURL(url),60000);$('storageNotice').textContent='Файл получен.';}catch(e){$('storageNotice').textContent=e.message;}}


function jobProgress(j){
 const p=el('progress');
 p.max=100;p.className='jobprogress';p.setAttribute('aria-label',states[j.state]||j.state);
 const text=j.progress||'';
 if(j.state==='completed')p.value=100;
 else if(j.state==='queued')p.value=0;
 else if(j.state==='delivered'){
  const percent=text.match(/(?:^|\D)(\d{1,3})%/);
  const step=text.match(/^(?:FlaUI scenario: |(?:FlaUI|MSAA): шаг )(\d{1,4})\/([1-9]\d{0,3})$/);
  if(percent)p.value=Math.min(99,Number(percent[1]));
  else if(step&&Number(step[1])<=Number(step[2])){
   p.value=Math.min(99,Math.floor(100*Number(step[1])/Number(step[2])));
   p.title='Ход сценария · '+text;
   p.setAttribute('aria-valuetext',text);
  }
 }else{p.value=0;p.classList.add('failedprogress');}
 return p;
}
let visibleOperations={};
async function storageTracked(path,options={},prefix='storage',consume=async r=>r){const id=Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join(''),auth=key;visibleOperations[prefix]=id;const panel=$(prefix+'Operation'),bar=$(prefix+'Progress'),stage=$(prefix+'Stage');panel.hidden=false;bar.removeAttribute('value');stage.textContent='Подготовка…';let busy=false;const tick=async()=>{if(busy||key!==auth||visibleOperations[prefix]!==id)return;busy=true;try{const s=await api('/operations/'+id);if(key!==auth||visibleOperations[prefix]!==id)return;stage.textContent=s.stage;if(s.percent==null)bar.removeAttribute('value');else bar.value=s.percent;}catch{}finally{busy=false;}};const timer=setInterval(tick,700);try{const r=await fetch('/api/v1/admin'+path,{...options,headers:{Authorization:'Bearer '+auth,'X-F5-Operation':id,...options.headers}});if(!r.ok){let msg='HTTP '+r.status;try{msg=(await r.json()).error||msg;}catch{}throw Error(msg);}const result=await consume(r);if(key===auth&&visibleOperations[prefix]===id){bar.value=100;stage.textContent='Завершено';}return result;}catch(e){if(key===auth&&visibleOperations[prefix]===id){bar.value=0;stage.textContent='Ошибка: '+e.message;}throw e;}finally{clearInterval(timer);if(visibleOperations[prefix]===id)delete visibleOperations[prefix];}}
function refreshStaff(){if(key&&authenticated)$('staffAccountManage').click();}
let ticketEpoch=0,ticketBusy=false;
const ticketCategories={general:'Помощь администратора',audio:'Звук / микрофон',peripheral:'Периферия',game:'Игра / приложение',network:'Сеть'},ticketStates={new:'Новое',accepted:'Принято',closed:'Закрыто'};
async function refreshTickets(){
 if(!key||!authenticated)return;
 const auth=key,epoch=++ticketEpoch,filter=$('ticketStatus').value;
 try{
  const rows=await api('/guest-tickets'+(filter?'?status='+encodeURIComponent(filter):''));
  if(auth!==key||epoch!==ticketEpoch||filter!==$('ticketStatus').value)return;
  const body=$('ticketRows');body.replaceChildren();
  for(const row of rows){
   const t=row.ticket,tr=el('tr'),created=el('td',format(t.created)),updated=el('td',format(t.updated));created.dataset.sort=String(Date.parse(t.created)||0);updated.dataset.sort=String(Date.parse(t.updated)||0);
   tr.append(el('td',row.name),el('td',ticketCategories[t.category]||'Помощь'),el('td',ticketStates[t.status]||'Неизвестно','ticket-status ticket-'+(Object.hasOwn(ticketStates,t.status)?t.status:'unknown')),created,updated,el('td',row.assignee||'—'));
   const actions=el('td');for(const [next,label] of [['accepted','Принять'],['closed','Закрыть']]){
    if(t.status==='closed'||t.status==='accepted'&&next==='accepted')continue;
    const button=el('button',label,'secondary');button.type='button';button.onclick=async()=>{if(ticketBusy||key!==auth||!confirm(label+' обращение ПК '+row.name+'?'))return;ticketBusy=true;try{await api('/guest-tickets/'+encodeURIComponent(t.id)+'/status','POST',{expected:t.status,status:next,confirmed:true});await refreshTickets();}catch(e){if(key===auth)$('ticketNotice').textContent=e.message;}finally{ticketBusy=false;}};actions.append(button);
   }tr.append(actions);body.append(tr);
  }
  $('ticketNotice').textContent=rows.length?'Обращений: '+rows.length+(rows.length===500?' · показаны до 500':''):'Нет обращений выбранного статуса.';
 }catch(e){if(auth===key&&epoch===ticketEpoch){$('ticketRows').replaceChildren();$('ticketNotice').textContent='Обращения недоступны: '+e.message;}}
}
$('ticketRefresh').onclick=refreshTickets;$('ticketStatus').onchange=refreshTickets;
setInterval(()=>{if(key&&!document.hidden&&$('fleet').dataset.page==='tickets'&&!ticketBusy)refreshTickets();},5000);
let operationEpoch=0;
const operationKinds={'remote-deployment':'Удалённое развёртывание','storage-init':'Настройка хранилища','storage-browse':'Просмотр каталога','storage-mkdir':'Создание каталога','storage-upload':'Загрузка файла','storage-download':'Скачивание файла'};
const operationStates={running:'Выполняется',completed:'Завершена',failed:'Ошибка',unknown:'Исход неизвестен'};
async function refreshOperations(){
 if(!key||!authenticated)return;
 const auth=key,epoch=++operationEpoch,filter=$('operationStatus').value;
 try{
  const rows=await api('/operations?limit=500'+(filter?'&status='+encodeURIComponent(filter):''));
  if(auth!==key||epoch!==operationEpoch||filter!==$('operationStatus').value)return;
  const body=$('operationRows');body.replaceChildren();
  for(const s of rows){
   const tr=el('tr');const time=el('td',format(s.updated));time.dataset.sort=String(Date.parse(s.updated)||0);tr.append(time,el('td',operationKinds[s.kind]||s.kind));
   const state=el('td',operationStates[s.status]||'Неизвестно','op-status');if(Object.hasOwn(operationStates,s.status))state.classList.add('op-'+s.status);tr.append(state,el('td',s.stage));
   const progress=el('td');progress.dataset.sort=s.percent==null?'':String(s.percent);
   if(s.percent!=null){const bar=document.createElement('progress');bar.max=100;bar.value=s.percent;bar.setAttribute('aria-label','Прогресс операции');progress.append(el('span',s.percent+'%'),bar);}else progress.textContent='—';
   tr.append(progress,el('td',s.id));body.append(tr);
  }
  $('operationNotice').textContent=rows.length?'Операций: '+rows.length+(rows.length===500?' · показаны последние 500':''):'Нет операций выбранного статуса.';
 }catch(e){if(auth===key&&epoch===operationEpoch){$('operationRows').replaceChildren();$('operationNotice').textContent='История недоступна: '+e.message;}}
}
$('operationRefresh').onclick=refreshOperations;$('operationStatus').onchange=refreshOperations;
setInterval(()=>{if(key&&!document.hidden&&$('fleet').dataset.page==='operations')refreshOperations();},10000);
function syncEventPc(){const x=$('eventPc'),old=x.value;x.replaceChildren(new Option('Сервер',''));for(const a of agents)x.append(new Option(a.club+' / '+a.name,a.id));x.value=agents.some(a=>a.id===old)?old:'';}
const eventNames={'agent-fullscreen-opened':'Агент раскрыт на весь экран','agent-fullscreen-failed':'Ошибка открытия окна агента','started':'Компонент запущен','connected':'Связь установлена','disconnected':'Связь потеряна','job-started':'Начато задание','job-completed':'Задание завершено','job-failed':'Ошибка задания','job-declined':'Задание отклонено','inventory-failed':'Ошибка инвентаризации','inventory-completed':'Инвентаризация завершена','hardware-failed':'Ошибка мониторинга','software-failed':'Ошибка проверки ПО','software-completed':'Инвентаризация ПО завершена','device-tests-opened':'Открыты тесты устройств','device-tests-error':'Не все тесты открылись','events-dropped':'Буфер переполнен: старые события удалены'};
Object.assign(eventNames,{'worker-started':'Исполнитель автоматизации запущен','worker-stopped':'Исполнитель автоматизации остановлен','worker-job-started':'Графическая установка начата','worker-verified':'Подпись и SHA-256 проверены','worker-job-completed':'Окна установщика закрылись; проверяется версия','worker-review':'Требуется ручная проверка','studio-started':'Начата запись сценария','studio-completed':'Запись завершена','studio-saved':'Сценарий утверждён локально','updater-waiting':'Обновление F5 ожидает свободного ПК','updater-downloading':'Загрузка подписанного выпуска F5','updater-applying':'Замена компонентов F5','updater-completed':'Обновление F5 завершено','updater-failed':'Ошибка обновления F5','updater-rolled-back':'Восстановлена предыдущая версия F5'});for(let n=1;n<=40;n++)eventNames['worker-step-'+n]='Этап автоматизации №'+n;
const eventSources={agent:'Агент',service:'Служба',worker:'Исполнитель автоматизации',updater:'Updater',server:'Сервер'};
let eventRequest=0;
async function showEvents(){if(!key)return;const id=$('eventPc').value,auth=key,epoch=++eventRequest;try{const rows=await api((id?'/agents/'+id+'/events':'/events')+'?limit=2000');if(key!==auth||$('eventPc').value!==id||epoch!==eventRequest)return;$('eventRows').replaceChildren();for(const e of rows){const tr=el('tr');for(const v of [format(e.at),eventSources[e.source]||e.source,eventNames[e.code]||e.code,e.jobId||'—'])tr.append(el('td',v));tr.cells[0].dataset.sort=Number.isFinite(Date.parse(e.at))?String(Date.parse(e.at)):'';$('eventRows').append(tr);}$('eventNotice').textContent='Сохранено событий за последние 7 дней: '+rows.length+' (не более 2000 на источник).';const counts=new Map();for(const e of rows)counts.set(e.source,(counts.get(e.source)||0)+1);const colors=['#68d4ad','#65bce8','#eab66e','#c3a2f2','#e17e91','#7d8aa2'];F5Visuals.donut('eventSourceChart','Источники событий',[...counts].sort((a,b)=>String(a[0]).localeCompare(String(b[0]))).map(([source,value],i)=>({label:eventSources[source]||source,value,color:colors[i%colors.length]})));}catch(e){if(key===auth&&$('eventPc').value===id&&epoch===eventRequest){$('eventRows').replaceChildren();$('eventSourceChart').replaceChildren();delete $('eventSourceChart').dataset.signature;$('eventNotice').textContent=e.message;}}}
let diagnosticEpoch=0;
async function refreshDiagnostics(){
  if(!key)return;
  const auth=key,epoch=++diagnosticEpoch,params=new URLSearchParams({limit:'100'});
  const severity=$('diagnosticSeverity').value,id=$('diagnosticErrorId').value.trim();
  if(severity)params.set('severity',severity);
  if(id&&!/^[a-fA-F0-9]{32}$/.test(id)){$('diagnosticRows').replaceChildren();$('diagnosticNotice').textContent='Введите 32 шестнадцатеричных символа errorId.';return;}
  if(id)params.set('errorId',id);
  $('diagnosticNotice').textContent='Загрузка…';
  try{
    const data=await api('/diagnostics/errors?'+params);
    if(key!==auth||epoch!==diagnosticEpoch)return;
    $('diagnosticRows').replaceChildren();
    for(const entry of data.entries||[]){
      const row=el('tr');
      for(const value of [format(entry.at),entry.severity==='error'?'Ошибка':'Предупреждение',entry.code,entry.component+' · '+entry.context,entry.errorId||'—',entry.recommendation])row.append(el('td',value));
      $('diagnosticRows').append(row);
    }
    $('diagnosticNotice').textContent='Найдено: '+(data.entries||[]).length+' · хранение до '+data.retentionDays+' дней, максимум '+data.maxEntries+' · потеряно с запуска: '+data.droppedSinceStart;
  }catch(e){if(key===auth&&epoch===diagnosticEpoch){$('diagnosticRows').replaceChildren();$('diagnosticNotice').textContent='Диагностика недоступна: '+e.message;}}
}
$('diagnosticRefresh').onclick=refreshDiagnostics;
$('diagnosticSeverity').onchange=refreshDiagnostics;
document.addEventListener('f5-admin-session-ended',()=>{diagnosticEpoch++;$('diagnosticRows').replaceChildren();$('diagnosticErrorId').value='';$('diagnosticSeverity').value='';$('diagnosticNotice').textContent='Ожидание данных';});
let stationDiagnosticEpoch=0;
async function refreshStationDiagnostics(){
  if(!key)return;
  const auth=key,epoch=++stationDiagnosticEpoch,params=new URLSearchParams({limit:'100'});
  const select=$('stationDiagnosticPc'),old=select.value;
  select.replaceChildren(new Option('Все станции',''));
  for(const a of agents)select.append(new Option(a.club+' / '+a.name,a.id));
  select.value=agents.some(a=>a.id===old)?old:'';
  for(const [field,id] of [['stationId','stationDiagnosticPc'],['component','stationDiagnosticComponent'],['severity','stationDiagnosticSeverity']])if($(id).value)params.set(field,$(id).value);
  $('stationDiagnosticNotice').textContent='Загрузка…';
  try{
    const rows=await api('/diagnostics/stations?'+params);
    if(key!==auth||epoch!==stationDiagnosticEpoch)return;
    $('stationDiagnosticRows').replaceChildren();
    for(const entry of rows){
      const tr=el('tr'),station=agents.find(a=>a.id===entry.stationId);
      for(const value of [format(entry.at),station?station.club+' / '+station.name:entry.stationId,eventSources[entry.component]||entry.component,entry.severity==='error'?'Ошибка':'Предупреждение',entry.code,entry.jobId||'—',entry.recommendation])tr.append(el('td',value));
      $('stationDiagnosticRows').append(tr);
    }
    $('stationDiagnosticNotice').textContent='Найдено: '+rows.length+' · до 100 последних записей; история до 7 дней.';
  }catch(e){if(key===auth&&epoch===stationDiagnosticEpoch){$('stationDiagnosticRows').replaceChildren();$('stationDiagnosticNotice').textContent='Диагностика недоступна: '+e.message;}}
}
$('stationDiagnosticRefresh').onclick=refreshStationDiagnostics;
for(const id of ['stationDiagnosticPc','stationDiagnosticComponent','stationDiagnosticSeverity'])$(id).onchange=refreshStationDiagnostics;
document.addEventListener('f5-admin-session-ended',()=>{stationDiagnosticEpoch++;$('stationDiagnosticRows').replaceChildren();$('stationDiagnosticPc').replaceChildren(new Option('Все станции',''));$('stationDiagnosticComponent').value='';$('stationDiagnosticSeverity').value='';$('stationDiagnosticNotice').textContent='Ожидание данных';});
let recommendationEpoch=0;
async function refreshRecommendations(){
  if(!key)return;
  const auth=key,epoch=++recommendationEpoch,select=$('recommendationPc'),old=select.value;
  select.replaceChildren(new Option('Выберите ПК',''));
  for(const a of agents)select.append(new Option(a.club+' / '+a.name,a.id));
  select.value=agents.some(a=>a.id===old)?old:'';
  $('recommendationRows').replaceChildren();
  if(!select.value){$('recommendationNotice').textContent='Выберите ПК';return;}
  $('recommendationNotice').textContent='Загрузка…';
  try{
    const report=await api('/diagnostics/recommendations/'+encodeURIComponent(select.value));
    if(key!==auth||epoch!==recommendationEpoch)return;
    const categories={availability:'Доступность',hardware:'Оборудование',network:'Сеть',software:'ПО',security:'Безопасность'};
    for(const entry of report.recommendations){
      const tr=el('tr');
      for(const v of [categories[entry.category]||entry.category,entry.severity==='error'?'Ошибка':entry.severity==='warning'?'Предупреждение':'Информация',entry.evidence,entry.action,entry.observedAt?format(entry.observedAt):'Нет данных'])tr.append(el('td',v));
      $('recommendationRows').append(tr);
    }
    $('recommendationNotice').textContent='Рекомендаций: '+report.recommendations.length+' · оценка '+format(report.evaluatedAt)+'. Отсутствие рекомендаций не подтверждает полную исправность.';
  }catch(e){if(key===auth&&epoch===recommendationEpoch)$('recommendationNotice').textContent='Оценка недоступна: '+e.message;}
}
$('recommendationPc').onchange=refreshRecommendations;$('recommendationRefresh').onclick=refreshRecommendations;
document.addEventListener('f5-admin-session-ended',()=>{recommendationEpoch++;$('recommendationRows').replaceChildren();$('recommendationPc').replaceChildren(new Option('Выберите ПК',''));$('recommendationNotice').textContent='Выберите ПК';});
$('eventRefresh').onclick=()=>{showEvents();refreshDiagnostics();refreshStationDiagnostics();refreshRecommendations();};$('eventPc').onchange=showEvents;setInterval(()=>{if(key&&!document.hidden&&$('eventsPanel').getBoundingClientRect().top<innerHeight&&$('eventsPanel').getBoundingClientRect().bottom>0)showEvents();},10000);

const launcherSources={steam:['Steam','https://store.steampowered.com/about/'],epic:['Epic Games Launcher','https://www.epicgames.com/help/c-32735058/c-36403860/epic-games-launcher-a12304262'],riot:['Riot Client','https://support.riotgames.com/en-us/riot/client/riot-client-faq'],battlenet:['Battle.net','https://download.battle.net/en-us/desktop'],tlauncher:['TLauncher','https://tlauncher.org/en/news_26/']};
function renderLaunchers(sample,catalog,assessments=[]){$('launcherRows').replaceChildren();const fresh=sample&&Date.now()-Date.parse(sample.at)<=3600000;for(const [k,[name,url]] of Object.entries(launcherSources)){const item=sample?.launchers?.find(x=>x.key===k),vendor=catalog.find(x=>x.key===k);let compare=null;if(fresh&&item?.state==='installed'&&vendor?.version){if(k==='steam'&&item.evidence==='Steam client manifest'&&/^\d{10}$/.test(item.version||'')&&/^\d{10}$/.test(vendor.version))compare=Math.sign(Number(item.version)-Number(vendor.version));if(k==='epic'&&item.evidence==='Epic Preview registry'&&/^0\.\d+\.\d+$/.test(item.version||''))compare=versionCompare(item.version,vendor.version);}
const assessment=assessments.find(x=>x.key===k);if(assessment)compare=assessment.state==='update'?-1:assessment.state==='current'?0:assessment.state==='newer'?1:null;const status=assessment?.label||(!fresh?'Нет свежих данных':item?.state==='not-detected'?'Требуется установка / проверка':item?.state!=='installed'?'Неизвестно':compare===null?'Нужна проверка версии':compare<0?'Требуется обновление':compare===0?'Актуален по каталогу':'Версия новее каталога · проверить канал');const tr=el('tr'),action=el('td'),button=el('button',compare===-1?'Открыть инструкцию обновления':'Проверить у производителя','secondary');button.onclick=()=>{if(confirm('Открыть официальный источник для '+name+'? Установка на ПК не запускается.'))window.open(url,'_blank','noopener,noreferrer');};action.append(el('div',status,compare===-1||item?.state==='not-detected'?'bad':''),button);const target=inspectPc,pc=agents.find(a=>a.id===target),remote=el('button','Открыть на этом ПК','secondary');const supported=supportsSince(pc?.snapshot?.agentVersion,4);remote.disabled=!pc?.online||!supported;if(!supported)remote.title='Требуется агент 0.7.4+';remote.onclick=async()=>{if(inspectPc!==target||!confirm('Открыть официальный источник '+name+' на '+pc.club+' / '+pc.name+'? Установка автоматически не запускается.'))return;remote.disabled=true;try{await api('/agents/'+encodeURIComponent(target)+'/launcher-review/'+k,'POST');$('inspectNotice').textContent='Запрос отправлен. Результат — в журнале заданий ПК.';await refresh();}catch(e){$('inspectNotice').textContent=e.message;}finally{remote.disabled=false;}};action.append(remote);if(k==='steam'){const update=el('button','Обновить Steam (FlaUI)','secondary');update.disabled=!fresh||compare!==-1||!pc?.serviceOnline||!pc?.automationReady||!supports083(pc.serviceVersion)||active(pc);update.title='Требуется утверждённый сценарий для точного SHA-256. Steam должен быть закрыт.';update.onclick=()=>queueSoftware('update-steam',target,true);action.append(update);}if(vendor)action.append(el('small',vendor.note+' · '+format(vendor.checkedAt)));else action.append(el('small','Официальный источник ещё не проверен или недоступен.'));tr.append(el('td',name),el('td',item?.state==='installed'?'Установлен':item?.state==='not-detected'?'Не найден':'—'),el('td',item?.version||'—'),el('td',vendor?.version||'—'),action);$('launcherRows').append(tr);}}

// Design 0.9: no additional polling or dependencies.
let mapSignature='';
function stationGroup(id){return groupState.groups.find(g=>g.agentIds.includes(id));}
function liveMembers(g){return agents.filter(a=>a.club===g.club&&g.agentIds.includes(a.id));}
async function refreshGroups(redraw=true){
 if(!key||groupWriting)return;const session=key,epoch=++groupEpoch;
 try{const data=await api('/station-groups');if(key!==session||epoch!==groupEpoch)return;
 if(!data||!Number.isSafeInteger(data.revision)||!Array.isArray(data.groups))throw Error('Некорректный ответ групп');
 if(groupReady&&data.revision<groupState.revision)return;
 groupState=data;groupReady=true;$('groupNotice').textContent='';if(redraw&&authenticated)render();
 }catch(e){if(key===session&&epoch===groupEpoch){groupReady=false;$('groupNotice').textContent='Группы: '+e.message;if(redraw)renderGroups();}}
}
function syncGroupFilter(){
 const filter=$('groupFilter'),old=filter.value,club=$('club').value;
 filter.replaceChildren(new Option('Все группы',''),new Option('Без группы','ungrouped'));
 for(const g of groupState.groups.filter(g=>!club||g.club===club))filter.append(new Option(g.name+' · '+g.club,g.id));
 filter.value=[...filter.options].some(o=>o.value===old)?old:'';
}
function groupButton(title,fn,cls='secondary'){const b=el('button',title,cls);b.type='button';b.onclick=fn;return b;}
function selectGroup(id,operation){
 const g=groupState.groups.find(g=>g.id===id);if(!groupReady||!g)return;
 const members=liveMembers(g);if(!members.length)return;
 navigatePage('stations');$('club').value=serverClub.name||'';syncGroupFilter();$('groupFilter').value=g.id;$('search').value='';
 picked.clear();members.forEach(a=>picked.add(a.id));render();
 if(operation){$('operation').value=operation;$('operation').onchange();}
 $('batchResult').textContent='Группа «'+g.name+'»: '+members.length+' ПК. Проверьте команду и подтвердите выполнение.';
 $('batchPanel').scrollIntoView({block:'start'});
}
function tariffLabel(z){return ({standard:"Standard",premium:"Premium",vip:"VIP",elite:"Elite"})[z]||"Не назначен";}
function renderGroups(){
 const root=$('groupList');$('groupCreate').disabled=!groupReady||!agents.length||groupWriting||!serverClub.name||serverClub.conflict;
 const rows=groupState.groups.filter(g=>!$('club').value||g.club===$('club').value);
 const sig=JSON.stringify([groupReady,groupWriting,rows.map(g=>[g,liveMembers(g).map(a=>[a.id,a.online,a.serviceOnline])])]);
 if(root.dataset.signature===sig)return;root.dataset.signature=sig;root.replaceChildren();
 if(!groupReady){root.append(el('p','Группы недоступны. Обновите список.'));return;}
 if(!rows.length){root.append(el('p','Групп пока нет. Создайте группу из выбранных ПК или выберите состав в редакторе.'));return;}
 for(const g of rows){
 const members=liveMembers(g),online=members.filter(a=>a.online||a.serviceOnline).length,card=el('article',null,'group-card'),head=el('div',null,'toolbar');
 head.append(el('strong',g.name),el('span',online+' / '+members.length+' на связи','group-status'));
 card.append(head,el('small',g.club+' · Тариф: '+tariffLabel(g.tariffZone)),el('p',members.map(a=>a.name).join(', ')||'Нет зарегистрированных ПК'));
 const actions=el('div',null,'inline');for(const [title,fn] of [['Выбрать группу',()=>selectGroup(g.id)],['Плата',()=>selectGroup(g.id,'rgb-msi-board')],['Память',()=>selectGroup(g.id,'rgb-msi-dram')],['Мышь',()=>selectGroup(g.id,'rgb-mouse')],['Клавиатура',()=>selectGroup(g.id,'rgb-keyboard-persist')],['Изменить',()=>openGroup(g.id)],['Удалить',()=>deleteGroup(g.id)]]){const b=groupButton(title,fn);b.disabled=groupWriting;actions.append(b);}card.append(actions);root.append(card);
 }
}
function openGroup(id){
 if(!groupReady||groupWriting)return;
 const g=groupState.groups.find(x=>x.id===id),selectedRows=agents.filter(a=>picked.has(a.id)),clubs=[...new Set(agents.map(a=>a.club))].sort();
 if(!clubs.length)return;
 const club=serverClub.name;if(!club||serverClub.conflict)return;
 groupDraft={id:g?.id||Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join(''),revision:groupState.revision,club,ids:new Set(g?.agentIds||selectedRows.filter(a=>a.club===club).map(a=>a.id))};
 $('groupDialogTitle').textContent=g?'Изменить группу':'Создать группу';$('groupName').value=g?.name||'';$('groupTariffZone').value=g?.tariffZone||'';$('groupClub').replaceChildren(...clubs.map(x=>new Option(x,x)));$('groupClub').value=club;$('groupClub').disabled=true;$('groupMemberSearch').value='';$('groupError').textContent='';renderGroupMembers();$('groupDialog').showModal();$('groupName').focus();
}
function foundGroupMembers(){const q=$('groupMemberSearch').value.trim().toLowerCase();return agents.filter(a=>a.club===groupDraft?.club&&(!q||[a.name,a.snapshot?.machine||''].join(' ').toLowerCase().includes(q))).sort((a,b)=>a.name.localeCompare(b.name,'ru',{numeric:true}));}
function renderGroupMembers(){
 if(!groupDraft)return;const root=$('groupMembers');root.replaceChildren();
 for(const a of foundGroupMembers()){const label=el('label',null,'group-member'),cb=el('input');cb.type='checkbox';cb.checked=groupDraft.ids.has(a.id);cb.onchange=()=>{cb.checked?groupDraft.ids.add(a.id):groupDraft.ids.delete(a.id);$('groupMemberCount').textContent='Выбрано: '+groupDraft.ids.size+' / 100';};const other=stationGroup(a.id);label.append(cb,el('span',a.name+(other&&other.id!==groupDraft.id?' · сейчас: '+other.name:'')));root.append(label);}
 $('groupMemberCount').textContent='Выбрано: '+groupDraft.ids.size+' / 100';
}
async function writeGroups(groups,revision){
 if(!key||groupWriting)return false;const session=key;groupWriting=true;groupEpoch++;renderGroups();$('groupSave').disabled=true;
 try{const next=await api('/station-groups','POST',{confirm:true,revision,groups});if(key!==session)return false;groupState=next;groupReady=true;$('groupNotice').textContent='Группы сохранены.';render();return true;}
 catch(e){if(key===session){$('groupError').textContent=e.message;$('groupNotice').textContent=e.message;}return false;}
 finally{groupWriting=false;$('groupSave').disabled=false;if(key===session)renderGroups();}
}
async function deleteGroup(id){const g=groupState.groups.find(g=>g.id===id);if(!g||!groupReady||!confirm('Удалить группу «'+g.name+'»? ПК и их регистрации сохранятся.'))return;await writeGroups(groupState.groups.filter(x=>x.id!==id),groupState.revision);}
$('groupCreate').onclick=()=>openGroup(null);$('groupRefresh').onclick=()=>refreshGroups();
$('groupClub').onchange=()=>{if(groupDraft){groupDraft.club=$('groupClub').value;groupDraft.ids.clear();renderGroupMembers();}};
$('groupMemberSearch').oninput=renderGroupMembers;$('groupMemberAll').onclick=()=>{if(groupDraft){foundGroupMembers().forEach(a=>groupDraft.ids.add(a.id));renderGroupMembers();}};
$('groupMemberNone').onclick=()=>{if(groupDraft){groupDraft.ids.clear();renderGroupMembers();}};
$('groupDialog').addEventListener('close',()=>{groupDraft=null;});
$('groupSave').onclick=async()=>{
 const d=groupDraft,name=$('groupName').value.trim();if(!d||groupWriting)return;
 if(!name||name.length>60||d.ids.size<1||d.ids.size>100){$('groupError').textContent='Введите название и выберите 1–100 ПК.';return;}
 if(d.revision!==groupState.revision){$('groupError').textContent='Группы изменились. Закройте редактор и откройте его снова.';return;}
 const moved=groupState.groups.filter(g=>g.id!==d.id&&g.agentIds.some(id=>d.ids.has(id)));
 if(moved.length&&!confirm('Перенести выбранные ПК из групп: '+moved.map(g=>g.name).join(', ')+'? Пустые группы будут удалены.'))return;
 const next=groupState.groups.filter(g=>g.id!==d.id).map(g=>({...g,agentIds:g.agentIds.filter(id=>!d.ids.has(id))})).filter(g=>g.agentIds.length);
 next.push({id:d.id,name,club:d.club,agentIds:[...d.ids],tariffZone:$('groupTariffZone').value||null});if(await writeGroups(next,d.revision))$('groupDialog').close();
};
function pcTile(a){
 const btn=el('button',null,'pc-tile');btn.type='button';btn.dataset.pc=a.id;btn.classList.add(!a.online&&!a.serviceOnline?'offline':issues(a)?'attention':'online');btn.classList.toggle('picked',picked.has(a.id));const top=el('span',null,'pc-tile-top');top.append(el('span','▰','pc-glyph'),el('span',active(a)?'Задание':a.online?'Агент онлайн':a.serviceOnline?'Служба онлайн':'Нет связи','pc-state'));btn.append(top,el('strong',a.name),el('small',a.club+' · '+tariffLabel(stationGroup(a.id)?.tariffZone)));btn.title='Открыть '+a.name;btn.onclick=()=>{navigatePage('stations');selected=a.id;detail();$('detail').scrollIntoView({block:'start'});};return btn;
}
function renderMap(rows){
 const root=$('pcMap');const signature=JSON.stringify([rows.map(a=>[a.id,a.name,a.club,a.online,a.serviceOnline,issues(a),active(a)]),groupState.groups,groupReady]);
 if(signature===mapSignature){selection();return;}mapSignature=signature;root.replaceChildren();
 if(!rows.length){root.append(el('p','Нет компьютеров по текущему фильтру.','mapempty'));return;}
 const buckets=new Map();
 for(const a of rows){const g=stationGroup(a.id),k=g?.id||'ungrouped:'+a.club;if(!buckets.has(k))buckets.set(k,{group:g,club:a.club,rows:[]});buckets.get(k).rows.push(a);}
 for(const bucket of buckets.values()){
 const card=el('section',null,'pc-group'),head=el('div',null,'toolbar'),title=el('div');title.append(el('strong',bucket.group?.name||'Без группы'),el('small',bucket.club+' · '+bucket.rows.length+' ПК по фильтру'));head.append(title);
 if(bucket.group){const b=groupButton('Выбрать всю группу',()=>selectGroup(bucket.group.id));b.disabled=!groupReady;head.append(b);}
 const grid=el('div',null,'pc-group-grid');for(const a of bucket.rows)grid.append(pcTile(a));card.append(head,grid);root.append(card);
 }
}
$('toggleMap').onclick=()=>{const hide=!$('pcMap').hidden;$('pcMap').hidden=hide;$('toggleMap').textContent=hide?'Показать карту':'Свернуть карту';$('toggleMap').setAttribute('aria-expanded',String(!hide));};
function filterApi(){const q=$('apiSearch').value.toLowerCase().trim(),verb=$('apiVerb').value;let n=0;for(const row of $('endpoints').children){row.hidden=!!((verb&&row.dataset.verb!==verb)||(q&&!row.textContent.toLowerCase().includes(q)));if(!row.hidden)n++;}$('apiCount').textContent=n+' методов';}
$('apiSearch').oninput=filterApi;$('apiVerb').onchange=filterApi;
const pages={"stations":["Парк компьютеров","Состояние рабочих станций, периферия и задания."],"hardware":["Мониторинг","Телеметрия, состояние оборудования и история показателей."],"network":["Локальная сеть","Обнаружение и проверка доступности рабочих станций."],"webrules":["Правила сайтов","Категории запрещённых доменов и назначение станциям."],"traffic":["Сетевой трафик","Скорость, нагрузка и сетевые приложения."],"analytics":["Аналитика","Рейтинги игр, приложений и сетевой нагрузки."],"deployment":["Развёртывание","Регистрация, политика клуба и установка компонентов."],"storage":["Хранилище клуба","Файлы и кеш на сервере или NAS."],"assets":["Пакеты и сценарии","Библиотека установок и сценариев автоматизации."],"releases":["Обновления F5","Подписанные релизы, назначение и состояние обновлений."],"operations":["Центр операций","Текущие серверные операции и сохранённая история."],"staff":["Аккаунты администраторов","Управление персональным доступом."],"tickets":["Обращения гостей","Запросы помощи с рабочих станций."],"events":["Журнал событий","История операций и диагностика ошибок."],"api":["Документация API","Интерфейс интеграции F5 DeviceOps."]};
function navActive(id){for(const b of document.querySelectorAll('#mainNav button[data-route]')){b.classList.toggle('active',b.id===id);if(b.id===id)b.setAttribute('aria-current','page');else b.removeAttribute('aria-current');}}
function showPage(route,{load=true,scroll=true}={}){
 if(!Object.hasOwn(pages,route))route='stations';
 const button=document.querySelector('#mainNav [data-route="'+route+'"]');if(!button)return;
 navActive(button.id);$('fleet').dataset.page=route;$('fleet').hidden=!authenticated||route==='api'||!serverClub.name||serverClub.conflict;$('serverClubSetup').hidden=!authenticated||!!serverClub.name&&!serverClub.conflict||route==='api';$('login').hidden=authenticated||route==='api';$('apiPage').hidden=route!=='api';$('logout').hidden=!authenticated;$('add').hidden=!authenticated||route!=='stations'||!serverClub.name||serverClub.conflict;$('refresh').hidden=!authenticated||route==='api';
 $('pageTitle').textContent=pages[route][0];$('subtitle').textContent=pages[route][1];if(scroll)$('navToggle').setAttribute('aria-expanded','false');
 if(scroll)window.scrollTo(0,0);
 if(load&&authenticated&&serverClub.name&&!serverClub.conflict){if(route==='storage')initStorage();if(route==='hardware')refreshHardware();if(route==='network')refreshLan();if(route==='deployment')refreshSetupWizard();if(route==='traffic')refreshTraffic();if(route==='analytics')refreshAnalytics();if(route==='webrules')refreshWebRules();if(route==='releases')refreshReleases();if(route==='assets')refreshAssets();if(route==='operations')refreshOperations();if(route==='tickets')refreshTickets();if(route==='staff')refreshStaff();if(route==='events')$('eventRefresh').click();}
}
function navigatePage(route){if(!Object.hasOwn(pages,route))route='stations';if(location.hash!=='#'+route)location.hash=route;showPage(route);}
for(const b of document.querySelectorAll('#mainNav button[data-route]'))b.onclick=()=>navigatePage(b.dataset.route);
window.addEventListener('hashchange',()=>{const route=location.hash.slice(1)||'stations';if(route!==$('fleet').dataset.page)showPage(route);});
$('releaseChoose').onclick=()=>navigatePage('stations');
$('navToggle').onclick=()=>{$('navToggle').setAttribute('aria-expanded',String($('navToggle').getAttribute('aria-expanded')!=='true'));};
const logoutBase=$('logout').onclick;function clearAdminUi(){ticketEpoch++;$('ticketRows').replaceChildren();$('ticketNotice').textContent='Ожидание данных';operationEpoch++;$('operationRows').replaceChildren();$('operationNotice').textContent='Ожидание данных';clearTimeout(sessionTimer);sessionExpiry=0;authAttempt++;groupEpoch++;groupReady=false;groupState={revision:0,groups:[]};groupDraft=null;if($('groupDialog').open)$('groupDialog').close();$('groupList').replaceChildren();delete $('groupList').dataset.signature;$('groupNotice').textContent='';$('groupFilter').replaceChildren(new Option('Все группы',''),new Option('Без группы','ungrouped'));$('fleetTopology').replaceChildren();delete $('fleetTopology').dataset.signature;logoutBase();for(const d of document.querySelectorAll('dialog[open]'))d.close();for(const input of document.querySelectorAll('input[type=password]'))input.value='';document.dispatchEvent(new Event('f5-admin-session-ended'));serverClub={name:null,conflict:false,existingClubs:[]};$('stationStatus').value='';$('healthSort').value='default';syncServerClub();syncClubChoices();mapSignature='';$('pcMap').replaceChildren();navigatePage('stations');}
$('logout').onclick=logoutAdminSession;
showPage(location.hash.slice(1)||'stations',{load:false,scroll:false});
F5Visuals.init();


Object.assign(eventNames,{"migration-started":"Начат переход на новую версию F5","migration-completed":"Миграция F5 завершена","migration-review":"Миграция требует восстановления","migration-restored":"Прежняя версия F5 восстановлена"});

Object.assign(eventNames,{"device-tests-defect":"Проверка устройств: найдена неисправность","device-tests-passed":"Проверка устройств: все исправны","local-source-opened":"Открыт источник обновления на ПК","local-rgb-applied":"Локальная подсветка применена","local-rgb-failed":"Ошибка локальной подсветки","rgb-package-failed": "Подготовка OpenRGB или PawnIO не завершена", "rgb-pawn-reboot": "PawnIO · нужна перезагрузка", "rgb-openrgb-fallback": "Подсветка ПК переключена на OpenRGB", "rgb-switch-failed": "Не удалось переключить подсветку ПК","rgb-mouse-failed":"G HUB · не удалось изменить цвет мыши","rgb-keyboard-failed":"Redragon · не удалось изменить цвет клавиатуры","rgb-restore-keyboard-failed":"Не удалось восстановить цвет клавиатуры","rgb-restore-board-failed":"Не удалось восстановить цвет платы","rgb-restore-dram-failed":"Не удалось восстановить цвет памяти","rgb-restore-mouse-failed":"Не удалось восстановить цвет мыши"});

let pinTargets=[];
function clearPinFields(){$('adminPinValue').value='';$('adminPinRepeat').value='';$('adminPinError').textContent='';}
$('setAdminPin').onclick=()=>{pinTargets=agents.filter(a=>picked.has(a.id)).map(a=>a.id);if(!pinTargets.length||pinTargets.length>100)return;clearPinFields();$('adminPinTargets').textContent=pinTargets.length+' ПК: '+agents.filter(a=>pinTargets.includes(a.id)).map(a=>a.club+' / '+a.name).join(', ');$('adminPinDialog').showModal();$('adminPinValue').focus();};
$('adminPinDialog').addEventListener('close',()=>{clearPinFields();pinTargets=[];});
$('saveAdminPin').onclick=async()=>{const pin=$('adminPinValue').value,repeat=$('adminPinRepeat').value,ids=[...pinTargets],session=key;if(!/^[0-9]{6,10}$/.test(pin)||pin!==repeat){$('adminPinError').textContent='Введите совпадающий PIN из 6–10 цифр.';return;}if(!session||!ids.length)return;const b=$('saveAdminPin');b.disabled=true;clearPinFields();try{await api('/agents/admin-pin','POST',{agentIds:ids,pin});if(key!==session)return;$('adminPinDialog').close();$('batchResult').textContent='PIN назначен на '+ids.length+' ПК. Старые сеансы отозваны.';await refresh();}catch(e){if(key===session)$('adminPinError').textContent=e.message;}finally{b.disabled=false;}};

let desktopProfiles=[];
async function refreshDesktop(){if(!key)return;const session=key;try{const data=await api('/desktop/layouts');if(key!==session)return;desktopProfiles=data.profiles;const sel=$('desktopProfile'),old=sel.value;sel.replaceChildren(new Option('Выберите эталон',''));for(const p of desktopProfiles)sel.append(new Option(p.sourceName+' · '+p.grid.width+'×'+p.grid.height+' · '+p.grid.icons.length+' значков'+(p.contentCount?' · '+p.contentCount+' объектов':''),p.sourceId));if(desktopProfiles.some(p=>p.sourceId===old))sel.value=old;$('desktopTasks').replaceChildren();for(const t of data.tasks.slice(-30).reverse())$('desktopTasks').append(el('p',(agents.find(a=>a.id===t.agentId)?.name||t.agentId)+' · '+t.kind+' · '+t.state+(t.summary?' · '+t.summary:'')));}catch(e){if(key===session)$('desktopStatus').textContent=e.message;}}
async function desktopCommand(path,body){if(!key)return;try{await api('/desktop/'+path,'POST',body);$('desktopStatus').textContent='Задание сразу отправлено агенту.';await refreshDesktop();}catch(e){$('desktopStatus').textContent=e.message;}}
$('desktopRefresh').onclick=refreshDesktop;
$('desktopCapture').onclick=()=>{if(picked.size!==1){$('desktopStatus').textContent='Выберите ровно один эталонный ПК.';return;}const includeContent=$('desktopIncludeContent').checked;if(confirm(includeContent?'Сохранить схему и разрешённые файлы, папки и ярлыки выбранного ПК на Server? Убедитесь, что на эталоне нет личных данных.':'Сохранить схему выбранного ПК (имена значков и позиции)?'))desktopCommand('capture',{sourceId:[...picked][0],includeContent,confirm:true});};
$('desktopApply').onclick=()=>{const sourceId=$('desktopProfile').value,agentIds=[...picked];if(!sourceId||!agentIds.length){$('desktopStatus').textContent='Выберите эталон и целевые ПК.';return;}const includeContent=$('desktopIncludeContent').checked;if(confirm((includeContent?'Создать недостающие файлы, папки и ярлыки и применить сетку на ':'Применить расположение значков на ')+agentIds.length+' ПК? Существующие файлы не перезаписываются. Только доступные станции в сети.'))desktopCommand('apply',{sourceId,agentIds,confirm:true,includeContent});};
$('desktopRepair').onclick=()=>{const agentIds=[...picked];if(!agentIds.length)return;if(confirm('Исправить ярлыки на '+agentIds.length+' ПК? Ненайденные цели останутся на месте.'))desktopCommand('repair',{agentIds,confirm:true,quarantineMissing:false});};
$('desktopQuarantine').onclick=()=>{const agentIds=[...picked];if(!agentIds.length)return;if(confirm('Исправить ярлыки и переместить только подтверждённо отсутствующие цели в локальную резервную папку на '+agentIds.length+' ПК?'))desktopCommand('repair',{agentIds,confirm:true,quarantineMissing:true});};

function lanCandidate(h){return ['windows-candidate','windows-workstation'].includes(h.deviceType);}
function lanPeripheral(h){return ['cabinet-relay-candidate','printer','printer-candidate'].includes(h.deviceType);}
function lanPeripheralLabel(h){return ({'cabinet-relay-candidate':'Контроллер шкафчиков (вероятно)','printer':'Сетевой принтер','printer-candidate':'Принтер (предположительно)'})[h.deviceType]||'Устройство';}
function renderLanPeripherals(hosts){const rows=$('lanPeripheralRows'),items=hosts.filter(lanPeripheral);rows.replaceChildren();$('lanPeripheralCount').textContent=String(items.length);for(const h of items){const tr=el('tr');tr.append(el('td',h.ip),el('td',lanPeripheralLabel(h)),el('td',h.deviceModel||'—'),el('td',h.reachable?'Отвечает':'Нет свежего ответа',h.reachable?'':'bad'),el('td',h.typeSource==='http-fingerprint'?'HTTP-сигнатура':'Порты печати'),el('td',format(h.lastSeen)));rows.append(tr);}if(!items.length){const tr=el('tr'),td=el('td','Пока не обнаружены');td.colSpan=6;tr.append(td);rows.append(tr);}}
function lanVisible(h){const q=$('lanFilter').value.trim().toLowerCase(),mode=$('lanTransport').value;return (lanCandidate(h)||$('lanShowOther').checked&&!lanPeripheral(h))&&(!q||h.ip.includes(q)||(h.hostname||'').toLowerCase().includes(q))&&(mode==='auto'||h.ports.includes(mode));}
function channelFor(h){const mode=$('lanTransport').value;const ssh=sshReady&&sshTrusted.has(h.ip)&&h.ports.includes('SSH');if(mode==='SSH')return ssh?'SSH':null;if(mode==='auto'&&ssh){const proof=preflightCache.get(h.ip);if(proof&&proof.hostname===h.hostname&&Date.now()-Date.parse(proof.checkedAt)<120000&&proof.ssh==='verified'&&proof.winRm!=='verified')return 'SSH';}if(h.ports.includes('WinRM HTTPS'))return 'WinRM HTTPS';return mode==='auto'&&ssh?'SSH':null;}
function configureRemoteDialog(channel){const ssh=channel==='SSH';$('remoteTitle').textContent='Развёртывание F5 через '+channel;$('remoteTransportInfo').textContent=ssh?'SSH: используется проверенный ключ ПК и локальный ключ администратора сервера. Существующий SSH не изменяется.':'WinRM: проверяются сертификат, IP и имя Windows.';for(const id of ['remoteUser','remotePassword','remoteAgentUser','remoteEnableUpdater'])$(id).closest('label').hidden=ssh;$('remoteKeyFingerprint').hidden=ssh;$('remoteClubPolicy').checked=ssh||!!clubDeploymentPolicy;$('remoteClubPolicy').disabled=ssh||!clubDeploymentPolicy;}
function lanMatches(h){return agents.filter(a=>(h.hostname&&a.snapshot?.machine?.toLowerCase()===h.hostname.split('.')[0].toLowerCase())||lanPlans.some(p=>p.ip===h.ip&&p.agentId===a.id));}
function lanEligible(h){return lanCandidate(h)&&h.nameSource==='dns'&&h.reachable&&!!channelFor(h)&&/^[a-zA-Z0-9][a-zA-Z0-9-]{0,14}$/.test((h.hostname||'').split('.')[0])&&!lanMatches(h).length&&!lanPlans.some(a=>a.ip===h.ip&&['approved','running','review'].includes(a.state));}
function lanSelection(){$('lanCheckPicked').disabled=preflightBusy||lanBatchBusy||remoteBusy||!lanPicked.size||lanPicked.size>5;$('lanPickedStatus').textContent=lanPicked.size+' ПК';for(const id of ['lanApprovePicked','lanDeployPicked','lanUpdatePicked','lanSelectAll','lanClearPicked'])$(id).disabled=lanBatchBusy||(id!=='lanSelectAll'&&id!=='lanClearPicked'&&!lanPicked.size);if(lanPicked.size>30){$('lanApprovePicked').disabled=true;$('lanDeployPicked').disabled=true;}}
$('lanFilter').oninput=()=>refreshLan();$('lanTransport').onchange=refreshLan;$('lanShowOther').onchange=refreshLan;
$('lanScan').onclick=async()=>{if(!key)return;try{await api('/lan/scan','POST');$('lanBatchStatus').textContent='Запрошен новый цикл обнаружения. Результаты поступят в таблицу.';await refreshLan();}catch(e){$('lanBatchStatus').textContent=e.message;}};
$('lanSelectAll').onclick=()=>{lanPicked=new Set(lanHosts.filter(h=>lanVisible(h)&&lanEligible(h)).slice(0,30).map(h=>h.ip));lanSelection();refreshLan();};
$('lanClearPicked').onclick=()=>{lanPicked.clear();lanSelection();refreshLan();};
$('lanApprovePicked').onclick=async()=>{if(!key||lanBatchBusy)return;const club=serverClub.name||'',hosts=lanHosts.filter(h=>lanPicked.has(h.ip));if(!club||!hosts.length||hosts.length>30||hosts.some(h=>!lanEligible(h))){$('lanBatchStatus').textContent='Выберите до 30 новых ПК с DNS и доступным WinRM HTTPS или доверенным SSH.';return;}if(!confirm('Подтвердите принадлежность ПК клубу '+club+' и проверенные имена Windows:\n'+hosts.map(h=>h.hostname+' / '+h.ip).join('\n')))return;try{await api('/lan/approvals/batch','POST',{confirmed:true,hosts:hosts.map(h=>({ip:h.ip,machine:h.hostname.split('.')[0],club,channel:channelFor(h)}))});$('lanBatchStatus').textContent='Группа одобрена. Теперь выберите «Развернуть выбранные».';await refreshLan();}catch(e){$('lanBatchStatus').textContent=e.message;}};
$('lanDeployPicked').onclick=()=>{if(!key||!remoteUiSecure||!lanRemoteReady||remoteBusy||lanBatchBusy){$('lanBatchStatus').textContent='Требуется готовый Windows-сервер, сетевой HTTPS и отсутствие другой установки.';return;}const hosts=lanHosts.filter(h=>lanPicked.has(h.ip));const targets=hosts.map(h=>({h,a:lanPlans.find(a=>a.ip===h.ip&&a.state==='approved'&&['WinRM HTTPS','SSH'].includes(a.channel))}));if(!targets.length||targets.length>30||targets.some(t=>!t.a||!t.h.reachable||!t.h.ports.includes(t.a.channel)||(t.a.channel==='SSH'&&(!sshReady||!sshTrusted.has(t.h.ip)))||!t.h.hostname||t.h.hostname.split('.')[0].toLowerCase()!==t.a.machine.toLowerCase())||new Set(targets.map(t=>t.a.club)).size!==1){$('lanBatchStatus').textContent='Нужны свежие одобренные планы WinRM HTTPS / SSH одного клуба, проверенные ключи SSH и совпадающие DNS-имена.';return;}lanBatchTargets=targets.map(t=>({id:t.a.id,machine:t.a.machine,host:t.h.hostname,ip:t.h.ip,channel:t.a.channel}));$('lanBatchTargets').textContent=lanBatchTargets.map(t=>t.machine+' ('+t.ip+') · '+t.channel).join(', ');const onlySsh=lanBatchTargets.every(t=>t.channel==='SSH');$('lanBatchTransportInfo').textContent=onlySsh?'SSH: ключи сервера и подтверждённые ключи ПК, без паролей.':'WinRM / SSH: реквизиты применяются только к WinRM. SSH использует общую политику клуба.';for(const id of ['lanBatchUser','lanBatchPassword','lanBatchAgentUser','lanBatchEnableUpdater'])$(id).closest('label').hidden=onlySsh;$('lanBatchKeyFingerprint').hidden=onlySsh;$('lanBatchClubPolicy').checked=!!clubDeploymentPolicy||onlySsh;$('lanBatchUser').value=$('lanBatchPassword').value=$('lanBatchAgentUser').value=$('lanBatchError').textContent='';$('lanBatchDialog').showModal();};
$('lanBatchDialog').onclose=()=>{$('lanBatchPassword').value=$('lanBatchUser').value='';lanBatchTargets=[];};
$('lanBatchExecute').onclick=async()=>{if(!key||lanBatchBusy||remoteBusy||!lanBatchTargets.length)return;const targets=[...lanBatchTargets],session=key,username=$('lanBatchUser').value.trim(),password=$('lanBatchPassword').value,agentUser=$('lanBatchAgentUser').value.trim();const useClubPolicy=!!clubDeploymentPolicy&&$('lanBatchClubPolicy').checked;if((targets.some(t=>t.channel==='SSH')&&!useClubPolicy)||Boolean(username)!==Boolean(password)||(!useClubPolicy&&(!agentUser||!/^[A-Za-z0-9][A-Za-z0-9_.-]{0,19}$/.test(agentUser)))){$('lanBatchError').textContent='Укажите локального пользователя агента и оба реквизита либо оба пустыми для Kerberos.';return;}if(!confirm('Начать установку F5 на '+targets.length+' свободных ПК? Не закрывайте вкладку. При ошибке группа остановится.'))return;const updaterFingerprint=$('lanBatchEnableUpdater').checked?trustedUpdaterFingerprint:null;if(updaterFingerprint&&!confirm('Подтвердите доверенный отпечаток ключа выпуска: '+updaterFingerprint))return;lanBatchBusy=true;remoteBusy=true;$('lanBatchPassword').value=$('lanBatchUser').value='';$('lanBatchDialog').close();$('lanBatchResults').replaceChildren();lanSelection();const poll=setInterval(()=>{if(key===session)refreshLan();},3000);try{for(const t of targets){if(key!==session)break;const row=el('p',t.machine+' · установка…');$('lanBatchResults').append(row);try{const r=await api('/lan/approvals/'+encodeURIComponent(t.id)+'/execute','POST',{hostname:t.host,username:t.channel==='SSH'?'':username,password:t.channel==='SSH'?'':password,confirmed:true,agentUser:t.channel==='SSH'?null:agentUser||null,updaterFingerprint:t.channel==='SSH'?null:updaterFingerprint,useClubPolicy});if(key!==session)break;row.textContent=t.machine+' · '+r.detail;if(r.state!=='completed')break;}catch(e){if(key===session)row.textContent=t.machine+' · '+e.message;break;}}}finally{clearInterval(poll);lanBatchBusy=false;remoteBusy=false;if(key===session){$('lanBatchStatus').textContent='Цикл завершён. Проверьте результаты и необработанные планы.';lanSelection();await refreshLan();await refresh();}}};
$('lanUpdatePicked').onclick=async()=>{if(!key||lanBatchBusy)return;const hosts=lanHosts.filter(h=>lanPicked.has(h.ip)),rows=hosts.map(lanMatches);if(!hosts.length||rows.some(r=>r.length!==1)||new Set(rows.map(r=>r[0].club)).size!==1){$('lanBatchStatus').textContent='Выберите однозначно сопоставленные зарегистрированные ПК одного клуба.';return;}const ids=[...new Set(rows.map(r=>r[0].id))];if(ids.length>100)return;picked.clear();ids.forEach(id=>picked.add(id));selection();navigatePage('releases');$('releaseNotice').textContent='Выбрано '+ids.length+' ПК из LAN. Выберите подписанный релиз и подтвердите назначение.';await refreshReleases();};

let bootstrapLoaded=false;const bootstrapDirty=new Set();
const bootstrapFields=['bootstrapAgentUser','bootstrapAdminUser','bootstrapReleaseKey','bootstrapSshKey','bootstrapPreview'];
for(const id of bootstrapFields)$(id).addEventListener('input',()=>bootstrapDirty.add(id));
function renderSshSetup(status){
 const client=status?.client||'unknown',identity=status?.identity||'unknown',host=status?.hostTrust||'unknown';
 const set=(id,value,labels,good)=>{const node=$(id);node.textContent=labels[value]||'Не проверено';node.dataset.ready=String(good.includes(value));};
 set('bootstrapSshClient',client,{ready:'Установлен',missing:'Не установлен',unsupported:'Требуется Windows'},['ready']);
 set('bootstrapSshIdentity',identity,{available:'Доступен',missing:'Не создан',review:'Требует проверки'},['available']);
 set('bootstrapHostTrust',host,{configured:'Файл задан',empty:'Нет ключей ПК',missing:'Не настроено',review:'Требует проверки'},[]);
 $('bootstrapPrepareSsh').disabled=client!=='ready'||identity==='review';
 $('bootstrapSshHint').textContent=client==='missing'?'На административном ПК откройте «Пуск → F5 DeviceOps Server → Подготовить OpenSSH Client», подтвердите UAC и затем обновите запросы.':identity==='review'?'Существующий ключ не подтверждён. Проверьте владельца, права и наличие пары ключей на F5 Server. Автоматическая замена запрещена.':host==='configured'?'Наличие файла доверия не подтверждает доступ к конкретному ПК.':host==='empty'?'Пара сервера не подтверждает подлинность станций. Нужны проверенные ключи хостов.':'Проверка SSH не меняет Windows и не доверяет неизвестным станциям.';
}
function applyBootstrapSuggestions(b){renderSshSetup(b.sshSetup);const d=b.defaults||b.suggestions||{}, values={bootstrapAgentUser:d.agentUser||'USER',bootstrapAdminUser:d.ssh?.adminUser||d.adminUser||'',bootstrapReleaseKey:d.releasePublicKey||'',bootstrapSshKey:d.ssh?.publicKey||d.sshPublicKey||''};for(const [id,value] of Object.entries(values)){if(!bootstrapDirty.has(id)&&(!bootstrapLoaded||!$(id).value))$(id).value=value;}if(b.defaults&&!bootstrapDirty.has('bootstrapPreview')&&!bootstrapLoaded)$('bootstrapPreview').checked=b.defaults.ssh.allowPreviewMsi;bootstrapLoaded=true;$('bootstrapClub').value=serverClub.name||'';const found=[d.releasePublicKey?'RSA найден':'RSA не настроен',(d.ssh?.publicKey||d.sshPublicKey)?'SSH-ключ найден':'SSH-ключ не настроен'];$('bootstrapSuggestions').textContent=b.defaults?'Загружена сохранённая политика клуба.':found.join(' · ')+'. SSH-ключ можно подготовить здесь. Для RSA нужен публичный ключ, соответствующий подписи релизов.';syncClubChoices();}
async function refreshBootstrap(){if(!key)return;const session=key;try{const b=await api('/bootstrap');if(session!==key)return;$('bootstrapStatus').textContent=b.ready?'Обнаружение готово: '+b.origin:'Нужен настроенный сетевой HTTPS и общие параметры клуба.';applyBootstrapSuggestions(b);
$('bootstrapDownload').disabled=!b.automaticReady;$('bootstrapStatus').textContent=b.automaticReady?'Готов к автоматическому подключению: '+b.origin:'Проверьте сетевой HTTPS и готовность комплекта.';}catch(e){if(session===key){$('bootstrapDownload').disabled=true;$('bootstrapStatus').textContent=e.message;}}}
$('bootstrapRefresh').onclick=refreshBootstrap;
$('bootstrapDownload').onclick=async()=>{
 if(!key||$('bootstrapDownload').disabled)return;
 const session=key,button=$('bootstrapDownload');button.disabled=true;
 try{
  const response=await fetch('/api/v1/admin/bootstrap/bundle',{method:'POST',credentials:'same-origin',cache:'no-store',headers:{Authorization:'Bearer '+session}});
  if(!response.ok){if(response.status===401&&session===key&&session.startsWith('f5-session:'))expireAdminSession();let detail='HTTP '+response.status;try{detail=(await response.json()).error||detail;}catch{}throw Error(detail);}
  const blob=await response.blob();if(session!==key)return;
  const url=URL.createObjectURL(blob),link=document.createElement('a');link.href=url;link.download='F5-Club-Updater.zip';link.click();setTimeout(()=>URL.revokeObjectURL(url),2000);
  $('bootstrapBundleNotice').textContent='Комплект готов. Распакуйте и запустите F5.Updater.exe.';
 }catch(e){if(session===key)$('bootstrapBundleNotice').textContent=e.message;}
 finally{if(session===key)await refreshBootstrap();}
};
$('bootstrapRevoke').onclick=async()=>{
 if(!key||!confirm('Отозвать ранее выданные комплекты? Уже подключённые станции сохранятся.'))return;
 const session=key;try{await api('/bootstrap/bundle/revoke','POST');if(session===key)$('bootstrapBundleNotice').textContent='Разрешения отозваны.';}catch(e){if(session===key)$('bootstrapBundleNotice').textContent=e.message;}
};
$('bootstrapPrepareSsh').onclick=async()=>{
 if(!key||!confirm('Подготовить SSH-ключ на сервере? Существующий ключ не будет заменён, доверие к ПК не изменится.'))return;
 const session=key,button=$('bootstrapPrepareSsh');button.disabled=true;
 try{const result=await api('/bootstrap/ssh-identity','POST',{confirm:true});if(session!==key)return;
 const field=$('bootstrapSshKey');if(field.value.trim()&&field.value.trim()!==result.publicKey){
 if(!confirm('Подставить публичный ключ сервера вместо введённого? Политика клуба не изменится до сохранения.'))return;}
 field.value=result.publicKey;bootstrapDirty.add('bootstrapSshKey');
 $('bootstrapSuggestions').textContent=result.created?'SSH-ключ подготовлен. Закрытая часть осталась на сервере.':'Используется существующий публичный ключ сервера.';
 }catch(e){if(session===key){await refreshBootstrap();$('bootstrapSuggestions').textContent='SSH: '+e.message;}}
 finally{if(session===key&&button.disabled){const b=await api('/bootstrap').catch(()=>null);if(b&&session===key)renderSshSetup(b.sshSetup);}}
};
$('bootstrapSave').onclick=async()=>{if(!key||!confirm('Сохранить общую политику первичного развёртывания? Ожидающие запросы будут сброшены.'))return;try{await api('/bootstrap/defaults','POST',{club:serverClub.name||'',agentUser:$('bootstrapAgentUser').value.trim(),releasePublicKey:$('bootstrapReleaseKey').value.trim(),ssh:{adminUser:$('bootstrapAdminUser').value.trim(),publicKey:$('bootstrapSshKey').value.trim(),allowPreviewMsi:$('bootstrapPreview').checked}});bootstrapLoaded=false;bootstrapDirty.clear();await refreshBootstrap();}catch(e){$('bootstrapStatus').textContent=e.message;}};

let preflightBusy=false;const preflightCache=new Map();
const preflightLabels={'windows-server':'сервер Windows — не ПК','verified':'личность и админ подтверждены','read-only':'чтение подтверждено','denied':'доступ не подтверждён','not-observed':'порт не обнаружен','unsupported':'защищённый режим недоступен','identity-required':'сначала подтвердите идентичность','existing-session':'есть существующий SMB-сеанс; не изменён','key-pinned':'доверенный ключ задан; вход не проверялся','untrusted-key':'нет подтверждённого ключа','unknown':'не подтверждено'};
$('lanCheckPicked').onclick=async()=>{if(!key||preflightBusy||lanBatchBusy||remoteBusy)return;const session=key,hosts=lanHosts.filter(h=>lanPicked.has(h.ip));if(!hosts.length||hosts.length>5||hosts.some(h=>!h.reachable||!h.hostname)){$('lanBatchStatus').textContent='Выберите до пяти доступных ПК с DNS-именами.';return;}if(!confirm('Проверить доступ от учётной записи сервера только к выбранным ПК? Без установки и изменения настроек: '+hosts.map(h=>h.hostname+' / '+h.ip).join(', ')))return;
preflightBusy=true;lanSelection();$('lanPreflightResults').replaceChildren();try{for(const h of hosts){if(key!==session)break;const row=el('div',null,'item');row.append(el('strong',h.hostname+' · '+h.ip));const line=el('p','Проверяется…');row.append(line);$('lanPreflightResults').append(row);try{const r=await api('/deployment/preflight','POST',{ip:h.ip,hostname:h.hostname,confirmed:true});if(key!==session)break;preflightCache.set(h.ip,r);line.textContent=({ 'windows-workstation':'Рабочая станция Windows','windows-server':'Windows Server — исключён','unknown':'Тип ОС не подтверждён'})[r.deviceType]+' · WinRM: '+preflightLabels[r.winRm]+' · SSH: '+preflightLabels[r.ssh]+' · WMI: '+preflightLabels[r.wmi]+' · SMB: '+preflightLabels[r.smb]+' · '+format(r.checkedAt);}catch(e){if(key===session)line.textContent=e.message;}}}finally{preflightBusy=false;if(key===session){lanSelection();await refreshLan();}}};

$('lanAcceptance').onclick=async()=>{if(!key)return;const session=key,hostRows=lanHosts.filter(h=>lanPicked.has(h.ip)).map(lanMatches);if(!hostRows.length||hostRows.length>30||hostRows.some(r=>r.length!==1)){$('lanAcceptanceResults').textContent='Выберите до 30 однозначно сопоставленных зарегистрированных ПК.';return;}const ids=[...new Set(hostRows.map(r=>r[0].id))];const button=$('lanAcceptance');button.disabled=true;$('lanAcceptanceResults').replaceChildren();try{for(const id of ids){if(session!==key)break;const report=await api('/deployment/acceptance/'+encodeURIComponent(id));if(session!==key)break;const row=el('div',null,'item');row.append(el('strong',report.name+' · '+report.club+' · v'+report.expectedVersion),el('p',report.state==='pending'?'Есть неподтверждённые этапы':'Связь и отчёты подтверждены; необходим ручной пилот'));for(const check of report.checks)row.append(el('small',({'confirmed':'Подтверждено','pending':'Ожидание','manual':'Ручная проверка'})[check.state]+' · '+check.key+' · '+check.detail));$('lanAcceptanceResults').append(row);}}catch(e){if(session===key)$('lanAcceptanceResults').append(el('p',e.message));}finally{button.disabled=false;}};

function displayLabel(d){const w=Math.max(d.width,d.height),h=Math.min(d.width,d.height);const labels={'1920x1080':'Full HD','2560x1440':'QHD / 2K','2048x1080':'DCI 2K','3840x2160':'4K UHD','4096x2160':'DCI 4K','7680x4320':'8K UHD','1280x720':'HD','3440x1440':'UWQHD'};return (labels[w+'x'+h]?labels[w+'x'+h]+' · ':'')+d.width+' × '+d.height+' · '+(d.hertz==null?'Гц неизвестны':d.hertz+' Гц')+(d.primary?' · основной':'');}
function displayModel(d,monitors){const m=[...new Set((monitors||[]).filter(x=>d.code&&x.code.toLowerCase()===d.code.toLowerCase()).map(x=>x.model))];return m.length===1?m[0]:d.name;}
function healthLabel(h){return h?.score==null?'Недостаточно данных':h.score+'% · '+({good:'исправное',attention:'требует внимания',poor:'критическое'})[h.state];}
function peripheralLabel(d){return ({Keyboard:'Клавиатура',Mouse:'Мышь',AudioEndpoint:'Аудиоустройство',MEDIA:'Мультимедиа',HIDClass:'HID',Monitor:'Монитор',Display:'Видеоустройство'})[d.class]||d.class;}

function renderStationHealth(data){renderPeripheralBaseline(data);renderComponentBaseline(data);renderEquipmentHistory(data);const h=data.health,inv=data.inventory,s=data.latest?.sample;chart('hwHealthChart',(data.history||[]).filter(p=>p.healthRevision===2),[{key:'healthScore',label:'Состояние',color:'#6bd8a5',cls:'hwgpu'},{key:'healthCoverage',label:'Полнота диагностики',color:'#65c7f5',cls:'hwram'}],100);$('hwAdvice').replaceChildren();for(const a of adviceFor(h))$('hwAdvice').append(el('p',a));if(!$('hwAdvice').children.length)$('hwAdvice').append(el('p','Нет рекомендаций по измеренным признакам.'));$('hwHealth').textContent=healthLabel(h);$('hwHealth').classList.toggle('bad',h?.state==='poor'||h?.state==='attention');$('hwHealthBar').hidden=h?.score==null;$('hwHealthBar').value=h?.score??0;$('hwCoverage').textContent=h?h.coverage+'%':'—';$('hwCoverageBar').value=h?.coverage??0;$('hwFactors').replaceChildren();for(const f of h?.factors||[])hwRow('hwFactors',f.label,(f.score==null?'Нет данных':f.score+'%')+' · полнота диагностики '+f.coverage+'% · '+f.detail);
$('hwDisplays').replaceChildren();$('hwPeripherals').replaceChildren();renderWindowsEvents(s?.eventHealth);
const detailFresh=s?.detailedAt&&Date.now()-Date.parse(s.detailedAt)<=900000;const monitors=detailFresh?s.monitors||[]:[];
hwRow('hwDisplays','Режимы пользовательского сеанса',inv?.at?format(inv.at)+(inv.online&&Date.now()-Date.parse(inv.at)<=900000?'':' · устарело / агент не в сети'):'Нет данных о времени');
for(const d of inv?.displays||[])hwRow('hwDisplays',displayModel(d,monitors),displayLabel(d));
if(!inv?.displays?.length)hwRow('hwDisplays','Режимы не определены','Нужен работающий агент в пользовательском сеансе.');
for(const m of s?.monitors||[])hwRow('hwDisplays','EDID · '+m.model,m.code+(detailFresh?'':' · устаревшие сведения'));
hwRow('hwPeripherals','Инвентаризация',inv?.at?format(inv.at)+(inv.online?'':' · агент не в сети'):'Нет свежих сведений');
if(inv?.error)hwRow('hwPeripherals','Ошибка','Инвентаризация не подтверждена.');
const seen=new Set();for(const d of inv?.devices||[]){const k=[d.class,d.name,d.status].join('\0');if(seen.has(k))continue;seen.add(k);hwRow('hwPeripherals',peripheralLabel(d)+' · '+d.name,d.status||'Неизвестно');}
if(!seen.size)hwRow('hwPeripherals','Нет данных','Отсутствие записи не доказывает отсутствие устройства.');
}

function stationStatusMatches(a,mode){switch(mode){case 'online':return a.online;case 'offline':return !a.online;case 'service-offline':return !a.serviceOnline;case 'issues':return issues(a);case 'busy':return active(a);default:return true;}}
function orderHealth(rows,mode){if(mode==='default')return rows;const name=(a,b)=>a.name.localeCompare(b.name,'ru',{numeric:true})||a.id.localeCompare(b.id);if(mode==='name')return [...rows].sort(name);if(mode==='name-desc')return [...rows].sort((a,b)=>-name(a,b));if(mode==='recent')return [...rows].sort((a,b)=>(Date.parse(b.lastSeen)||0)-(Date.parse(a.lastSeen)||0)||name(a,b));return [...rows].sort((a,b)=>{const x=a.health?.score,y=b.health?.score;if(x==null||y==null){if(x==null&&y==null)return a.name.localeCompare(b.name,'ru',{numeric:true});return (x==null?1:-1)*(mode==='unknown'?-1:1);}return (mode==='best'?y-x:x-y)||((b.health?.coverage??0)-(a.health?.coverage??0))||a.name.localeCompare(b.name,'ru',{numeric:true});});}
const healthAdvice={'boot':'Проверить отчёт BCD / EFI / WinRE и политику восстановления на свободном ПК с физическим доступом. Не изменять загрузчик автоматически.','events':'Проверить повторяющиеся события WHEA, драйвера, накопителей и перезагрузок; событие не доказывает конкретную поломку.','cpu-temp':'Проверить охлаждение CPU, вентиляторы и радиатор на свободном ПК.','gpu-temp':'Проверить охлаждение GPU и сравнить с допустимой температурой модели.','disk':'Проверить SMART и резервную копию данных, при подтверждённой неисправности вывести ПК из эксплуатации.','wear':'Проверить ресурс накопителя и подготовить замену.','space':'Проверить свободное место и безопасно очистить ненужные файлы.','ram':'Проверить процессы и доступную RAM; высокая нагрузка не означает поломку.','peripheral':'Проверить подключения и выполнить ручной тест устройств.','windows':'Запустить диагностику Windows и изучить проблемные признаки.','integrity':'Проверить DISM/SFC в окно обслуживания; изучить журнал до ремонта.','chkdsk':'Проверить журнал CHKDSK и резервную копию перед исправлением.'};
function adviceFor(h){const out=(h?.factors||[]).filter(f=>f.score!=null&&f.score<85).sort((a,b)=>a.score-b.score).map(f=>healthAdvice[f.key]).filter(Boolean);if((h?.coverage??0)<70)out.push('Недостаточно данных диагностики: проверить связь службы, доступность датчиков и актуальность диагностики.');return [...new Set(out)];}

function renderWindowsEvents(e){$('hwWindowsEvents').replaceChildren();if(!e){hwRow('hwWindowsEvents','Нет данных','Нужна новая версия службы.');return;}const stale=Date.now()-Date.parse(e.at)>1200000;hwRow('hwWindowsEvents','Сбор',format(e.at)+(stale?' · устарело':''));hwRow('hwWindowsEvents','Начало доступного журнала',e.oldest?format(e.oldest):'Не подтверждено');const names={whea:'WHEA · аппаратные ошибки',display:'Display 4101 · сбой драйвера',storage:'Disk · ошибки ввода/вывода',controller:'Сброс контроллера',restart:'Kernel-Power 41 · неожиданный перезапуск'};for(const g of e.groups||[])hwRow('hwWindowsEvents',names[g.key]||g.key,(g.count7d==null?'Неизвестно':(g.capped?'Не менее ':'')+g.count24h+' / '+g.count7d+' за 24 ч / 7 дней')+(g.latest?' · '+format(g.latest):''));}

function healthFleetSummary(rows){const known=rows.filter(a=>a.health?.score!=null),mean=known.length?Math.round(known.reduce((n,a)=>n+a.health.score,0)/known.length)+'%':'—',coverage=rows.length?Math.round(rows.reduce((n,a)=>n+(a.health?.coverage??0),0)/rows.length):0;return 'Средняя оценка состояния: '+mean+' · полнота '+coverage+'% · исправные: '+known.filter(a=>a.health.state==='good').length+' · внимание: '+known.filter(a=>a.health.state==='attention').length+' · критические: '+known.filter(a=>a.health.state==='poor').length+' · без оценки: '+(rows.length-known.length)+' / '+rows.length;}

function renderPeripheralBaseline(data){
 const b=data.peripheralBaseline,inv=data.inventory,id=$('hardwarePc').value,session=key,btn=$('hwBaselineCapture');
 const labels={'not-configured':'Эталон не задан',unknown:'Текущий состав не подтверждён',match:'Соответствует эталону',changed:'Обнаружены отличия моделей'};
 $('hwBaselineState').textContent=(labels[b?.state]||'Нет данных')+(b?.capturedAt?' · сохранён '+format(b.capturedAt):'');
 $('hwBaselineRows').replaceChildren();
 for(const m of b?.expected||[])hwRow('hwBaselineRows','Эталон · '+m.class,m.name);
 for(const m of b?.missing||[])hwRow('hwBaselineRows','Не обнаружено · '+m.class,m.name);
 for(const m of b?.added||[])hwRow('hwBaselineRows','Новая модель · '+m.class,m.name);
 const fresh=inv?.at&&Date.now()-Date.parse(inv.at)<=900000&&Date.parse(inv.at)-Date.now()<=60000;
 btn.disabled=!(id&&inv?.online&&!inv.error&&fresh&&inv.devices?.length>0&&inv.devices.length<500);
 btn.onclick=async()=>{if(btn.disabled||key!==session||$('hardwarePc').value!==id||!confirm('Сохранить текущие модели периферии выбранного ПК как эталон? Предыдущий эталон будет заменён.'))return;
 btn.disabled=true;try{await api('/agents/'+encodeURIComponent(id)+'/hardware/peripheral-baseline','POST',{confirm:true,inventoryAt:inv.at});if(key===session&&$('hardwarePc').value===id)await refreshHardware();}catch(e){if(key===session&&$('hardwarePc').value===id)$('hwBaselineState').textContent=e.message;}};
}

function renderComponentBaseline(data){
 const b=data.componentBaseline,r=data.latest,s=r?.sample,id=$('hardwarePc').value,session=key,btn=$('hwComponentCapture');
 const labels={'not-configured':'Эталон не задан',unknown:'Данные неполные или устарели',match:'Соответствует эталону',changed:'Есть отличия'};
 const names={cpu:'Процессор',gpu:'Видеокарты',ram:'RAM (байт, доступно Windows)',board:'Материнская плата',disk:'Накопители'};
 $('hwComponentState').textContent=(labels[b?.state]||'Нет данных')+(b?.capturedAt?' · сохранён '+format(b.capturedAt):'');
 $('hwComponentRows').replaceChildren();for(const m of b?.categories||[])hwRow('hwComponentRows',names[m.key]||m.key,(labels[m.state]||'Нет данных')+' · эталон: '+m.expected.join(' / ')+' · сейчас: '+(m.current.join(' / ')||'—'));
 const fresh=at=>at&&Date.now()-Date.parse(at)<=180000&&Date.parse(at)-Date.now()<=60000;
 const detail=s?.detailedAt&&Date.now()-Date.parse(s.detailedAt)<=900000&&Date.parse(s.detailedAt)-Date.now()<=60000;
 btn.disabled=!(id&&agents.find(a=>a.id===id)?.serviceOnline&&fresh(r?.at)&&detail&&s.cpu&&s.board&&s.ramTotal&&s.gpus?.length&&s.disks?.length);
 btn.onclick=async()=>{if(btn.disabled||key!==session||$('hardwarePc').value!==id||!confirm('Сохранить текущие комплектующие как эталон выбранного ПК? Предыдущий эталон будет заменён.'))return;btn.disabled=true;try{await api('/agents/'+encodeURIComponent(id)+'/hardware/component-baseline','POST',{confirm:true,readingAt:r.at});if(key===session&&$('hardwarePc').value===id)await refreshHardware();}catch(e){if(key===session&&$('hardwarePc').value===id)$('hwComponentState').textContent=e.message;}};
}

function renderEquipmentHistory(data){
 const rows=$('hwEquipmentHistory');rows.replaceChildren();
 const names={peripheral:'Периферия',components:'Комплектующие','components:cpu':'CPU','components:gpu':'GPU','components:ram':'RAM','components:board':'Плата','components:disk':'Диски'};
 const kinds={'baseline-set':'Эталон сохранён',changed:'Обнаружено отклонение',restored:'Соответствие восстановлено'};
 for(const e of (data.equipmentHistory||[]).slice(-100).reverse())hwRow('hwEquipmentHistory',format(e.at)+' · '+(names[e.scope]||e.scope)+' · '+(kinds[e.kind]||e.kind),(e.details||[]).join(' · ')||'—');
 if(!rows.children.length)rows.append(el('p','История пока пуста.'));
}

function renderFleetVisuals(rows){
 F5Visuals.donut('fleetConnectionChart','Связь со станциями',[
  {label:'Агент и служба',value:rows.filter(a=>a.online&&a.serviceOnline).length,color:'#68d4ad'},
  {label:'Только агент или служба',value:rows.filter(a=>Boolean(a.online)!==Boolean(a.serviceOnline)).length,color:'#eab66e'},
  {label:'Нет связи',value:rows.filter(a=>!a.online&&!a.serviceOnline).length,color:'#e17e91'}]);
 const colors={good:'#68d4ad',attention:'#eab66e',poor:'#e17e91',unknown:'#7d8aa2'};
 const healthy=rows.filter(a=>a.health?.state==='good'||a.health?.state==='healthy').length,attention=rows.filter(a=>a.health?.state==='attention').length,poor=rows.filter(a=>a.health?.state==='poor').length;
 F5Visuals.donut('fleetHealthChart','Оценка состояния',[
 {label:'Хорошее',value:healthy,color:colors.good},{label:'Внимание',value:attention,color:colors.attention},{label:'Проблемы',value:poor,color:colors.poor},{label:'Прочее / без оценки',value:rows.length-healthy-attention-poor,color:colors.unknown}]);
 F5Visuals.topology('fleetTopology',agents,club=>{navigatePage('stations');$('club').value=club;$('groupFilter').value='';picked.clear();render();},groupState.groups,id=>selectGroup(id),a=>pcTile(a));
}
function renderFleetEquipment(rows){
 const names={peripheral:'Периферия',cpu:'CPU',gpu:'GPU',ram:'RAM',board:'Плата',disk:'Диски'},labels={changed:'Отклонения',match:'Совпадает',partial:'Частичный эталон',unknown:'Нет свежих данных','not-configured':'Нет эталона'};
 const current=a=>a.equipment?.state||'unknown',filter=$('equipmentFilter').value;
 const count=s=>rows.filter(a=>current(a)===s).length;
 $('fleetEquipmentSummary').textContent='ПК: '+rows.length+' · '+Object.keys(labels).map(s=>labels[s]+': '+count(s)).join(' · ');
 const root=$('fleetEquipmentRows');root.replaceChildren();
 const selected=rows.filter(a=>filter==='all'||(filter.startsWith('state:')?current(a)===filter.slice(6):a.equipment?.categories?.some(x=>x.key===filter&&x.state==='changed')));
 for(const a of selected.sort((a,b)=>(current(a)==='changed'?0:1)-(current(b)==='changed'?0:1)||a.name.localeCompare(b.name,'ru',{numeric:true}))){
   const line=el('div',null,'item'),title=el('strong',a.club+' / '+a.name),details=el('small',(labels[current(a)]||'Нет данных')+' · '+(a.equipment?.categories||[]).filter(x=>x.state==='changed').map(x=>names[x.key]||x.key).join(', ')),btn=el('button','Оборудование и история','secondary');
   btn.onclick=()=>{$('navHardware').click();syncHardware();$('hardwarePc').value=a.id;refreshHardware();};line.append(title,details,btn);root.append(line);
 }
 if(!selected.length)root.append(el('p','Нет ПК по выбранному фильтру.'));
}

function renderGameDiagnostics(items){const root=$('gameDiagnosticRows');root.replaceChildren();for(const item of items){const line=el('div',null,'item');line.append(el('strong',item.name),el('small',item.label+(item.evidence?.length?' · '+item.evidence.join(' / '):'')),el('small',item.next));const target=inspectPc,pc=agents.find(a=>a.id===target),button=el('button','Запросить проверку техником','secondary');button.disabled=!pc?.online||!pc?.snapshot?.gameRecoveryReady||!pc?.adminPinConfigured||active(pc);button.onclick=async()=>{if(inspectPc!==target||!confirm('Назначить проверку техником '+item.name+' на '+pc.club+' / '+pc.name+'? Нужен свободный ПК и локальный PIN.'))return;button.disabled=true;try{await api('/agents/'+encodeURIComponent(target)+'/game-recovery/'+encodeURIComponent(item.key),'POST',{confirm:true});$('inspectNotice').textContent='Задание назначено. Техник подтверждает итог на ПК.';await refresh();}catch(e){$('inspectNotice').textContent=e.message;}finally{button.disabled=false;}};line.append(button);root.append(line);}if(!items.length)root.append(el('small','Диагностика недоступна на этой версии сервера.'));}

function appendZoneControls(root){
 const target=inspectPc,pc=agents.find(a=>a.id===target);if(!pc)return;
 const zones=[['rgb-msi-board','pc'],['rgb-msi-dram','dram'],['rgb-mouse','mouse'],['rgb-keyboard-persist','keyboard']];
 const feedback={queued:'Задание отправлено',busy:'На станции уже выполняется задание',offline:'Станция не в сети','old-agent':'Обновите агент','not-ready':'Проверьте разрешение на управление подсветкой'};
 for(const [kind,zone] of zones){
  const row=el('div',null,'inline'),label=kinds[kind],value=el('input'),btn=el('button','Применить','secondary');
  value.type='color';value.classList.add('rgb-device-color');value.value=pc.desiredRgb?.[zone]||'#f54927';value.setAttribute('aria-label','Цвет · '+label);
  btn.setAttribute('aria-label','Применить · '+label);btn.disabled=!pc.online||!pc.policyRgbReady||active(pc);
  btn.onclick=async()=>{
   if(inspectPc!==target||!confirm(pc.name+' · '+label+' · '+value.value.toUpperCase()+'?'))return;
   btn.disabled=true;
   try{
    const [result]=await api('/jobs/batch','POST',{agentIds:[target],kind,color:value.value});
    if(inspectPc===target)$('inspectNotice').textContent=label+' · '+(feedback[result.status]||result.status);
    await refresh();
   }catch(e){if(inspectPc===target)$('inspectNotice').textContent=e.message;}
   finally{btn.disabled=false;}
  };
  row.append(el('strong',label),value,btn);root.append(row);
 }
}
function renderRgbRecommendations(data){const root=$('rgbRecommendations');root.replaceChildren();appendZoneControls(root);if(!data){root.append(el('small','Нет данных'));return;}for(const x of data.controllers||[]){const line=el('div',null,'item');line.append(el('strong',x.name),el('small',x.recommendation+' · '+x.observation),el('small',x.control));if(x.key==='signalrgb'){const target=inspectPc,pc=agents.find(a=>a.id===target),controls=el('div',null,'inline');const value=el('input');value.type='number';value.min=0;value.max=100;value.value=50;value.setAttribute('aria-label','Яркость SignalRGB');controls.append(value);for(const [mode,label] of [['on','Включить всё'],['off','Выключить всё'],['brightness','Яркость']]){const btn=el('button',label,'secondary');btn.disabled=!pc?.online||!pc?.snapshot?.maintenanceAllowed||!pc?.snapshot?.rgb||active(pc);btn.onclick=async()=>{if(inspectPc!==target||!confirm('SignalRGB: изменить подсветку ВСЕХ управляемых устройств на '+pc.name+'?'))return;const brightness=mode==='brightness'?Number(value.value):null;if(mode==='brightness'&&(!Number.isInteger(brightness)||brightness<0||brightness>100)){ $('inspectNotice').textContent='Яркость 0–100';return;}btn.disabled=true;try{await api('/agents/'+encodeURIComponent(target)+'/signal-rgb','POST',{mode,brightness,confirm:true});$('inspectNotice').textContent='Запрос отправлен; результат в журнале.';await refresh();}catch(e){$('inspectNotice').textContent=e.message;}finally{btn.disabled=false;}};controls.append(btn);}line.append(controls);}root.append(line);}if(data.openRgb!=null){root.append(el('strong','OpenRGB · обнаруженные SDK-устройства'));for(const d of data.openRgb){
const row=el('div',null,'item');row.append(el('strong',d.name+' · '+d.vendor),el('small',d.leds+' LED · '+d.mode+' · зоны: '+(d.zones.join(' / ')||'—')));
root.append(row);}if(!data.openRgb.length)root.append(el('small','SDK ответил, устройств нет'));}if(data.recovery){const r=data.recovery,states={armed:'Разрешено',observed:'Процесс обнаружен',waiting:'Ожидание отсутствующего процесса',blocked:'Ожидает свободный ПК / нет подтверждения',started:'Запуск запрошен',failed:'Запуск не подтверждён',limit:'Лимит попыток',changed:'EXE изменился; разрешите заново'};root.append(el('p','Watchdog: '+r.controller+' · '+(states[r.state]||r.state)+' · '+r.attempts+'/2 · '+(r.persistent?'сохранённое разрешение':'только PIN-сеанс')));}else root.append(el('small','Watchdog: нет свежего разрешения/отчёта'));root.append(el('p',data.note));const palettes=el('div',null,'item');palettes.id='clubRgbProfiles';root.append(palettes);}

async function loadRgbProfiles(id,g){
 const root=$('clubRgbProfiles');if(!root)return;
 try{
 const path='/agents/'+encodeURIComponent(id)+'/rgb-profiles',data=await api(path);
 if(g!==inspectGeneration||inspectPc!==id||$('clubRgbProfiles')!==root)return;
 root.replaceChildren(el('strong','Цветовые профили клуба'),el('small','Выбор цвета заполняет поля OpenRGB. Для изменения устройства отдельно подтвердите применение.'));
 const profiles=data.profiles||[];
 const commit=async next=>{try{await api(path,'POST',{confirm:true,revision:data.revision,profiles:next});if(inspectPc===id)void loadRgbProfiles(id,g);}catch(e){if(inspectPc===id){$('inspectNotice').textContent=e.message;void loadRgbProfiles(id,g);}}};
 for(const p of profiles){
   const line=el('div',null,'inline'),swatch=el('input');swatch.type='color';swatch.value=p.color;swatch.disabled=true;swatch.setAttribute('aria-label',p.name);
   const use=el('button',p.name,'secondary');use.onclick=()=>{if(inspectPc===id)for(const input of $('rgbRecommendations').querySelectorAll('.rgb-device-color'))input.value=p.color;};
   const remove=el('button','Удалить','secondary');remove.onclick=()=>{if(inspectPc===id&&confirm('Удалить профиль «'+p.name+'» у клуба?')){remove.disabled=true;void commit(profiles.filter(x=>x.name!==p.name));}};
   line.append(swatch,use,remove);root.append(line);
 }
 const name=el('input'),color=el('input'),add=el('button','Сохранить цвет клуба','secondary');name.maxLength=40;name.placeholder='Название профиля';color.type='color';color.value='#f54927';color.setAttribute('aria-label','Цвет профиля');add.disabled=profiles.length>=16;
 add.onclick=()=>{const n=name.value.trim();if(inspectPc!==id||!n||profiles.some(x=>x.name.toLowerCase()===n.toLowerCase())){$('inspectNotice').textContent='Укажите уникальное название профиля';return;}add.disabled=true;void commit([...profiles,{name:n,color:color.value}]);};
 const controls=el('div',null,'inline');controls.append(name,color,add);root.append(controls);
 }catch(e){if(inspectPc===id&&$('clubRgbProfiles')===root)root.textContent='Профили клуба: '+e.message;}
}


// Verified public catalog snapshot from https://f5center.com/ (2026-12-08).
// No request is sent to F5 from a club's local installation.
const officialClubChoices=[["Медведково","Широкая, 17к1"],["Солнцево","Авиаторов, 7А"],["Коломенская","проспект Андропова, 38"],["Семёновская","Вельяминовская, 6"],["Выхино","Вешняковская, 22А"],["Южная","Кировоградская, 9к1"],["Щёлковская","Щёлковское шоссе, 91А, стр. 1"],["Сокол","Ленинградский проспект, 71кБ"],["Люблино","Новороссийская, 16к2"]];
const clubChoiceIds=['serverClubName'];
const choiceControls=new Map();
function registeredClubNames(){return [...new Set(agents.map(a=>a.club).filter(Boolean))].sort((a,b)=>a.localeCompare(b,'ru'));}
function choiceGroup(select,label,items,seen){
 const group=document.createElement('optgroup');group.label=label;
 for(const [value,title] of items){if(!value||seen.has(value))continue;seen.add(value);group.append(new Option(title,value));}
 if(group.children.length)select.append(group);
}
function syncChoice(inputId){
 const state=choiceControls.get(inputId);if(!state)return;
 const {input,select}=state,registered=registeredClubNames(),current=input.value.trim();
 const items=inputId==='groupName'?[
  ['Типовые названия',['Premium','VIP','Elite','Standard','Основной зал','Резерв'].map(n=>[n,n])],
  ['Существующие группы',[...new Set(groupState.groups.map(g=>g.name))].map(n=>[n,n])]
 ]:[
  ['Зарегистрированные клубы',registered.map(n=>[n,n])],
  ['Официальный каталог F5',officialClubChoices.map(([name,address])=>['F5 '+name,'F5 '+name+' · '+address])]
 ];
 const signature=JSON.stringify([items,current,input.readOnly,input.disabled]);
 if(state.signature===signature)return;state.signature=signature;
 select.replaceChildren(new Option(inputId==='groupName'?'Выбрать название группы':'Выбрать клуб',''));
 const seen=new Set(['']);
 for(const [label,values] of items)choiceGroup(select,label,values,seen);
 if(current&&!seen.has(current))choiceGroup(select,'Текущее название',[[current,current]],seen);
 // An option value cannot collide with a legitimate club name: custom mode is identified by its marker, not its value.
 const custom=new Option(inputId==='groupName'?'Другое название…':'Другой клуб…','');custom.dataset.custom='true';select.append(custom);
 select.value=current||'';
 select.disabled=input.readOnly||input.disabled;
}
function syncClubChoices(){for(const id of choiceControls.keys())syncChoice(id);}
function installChoice(inputId){
 const input=$(inputId);if(!input||choiceControls.has(inputId))return;
 const select=document.createElement('select');select.id=inputId+'Choice';select.className='catalog-choice';select.setAttribute('aria-label',inputId==='groupName'?'Готовые названия групп':'Справочник клубов');
 input.before(select);choiceControls.set(inputId,{input,select,signature:''});
 const sync=()=>syncChoice(inputId);select.addEventListener('focus',sync);select.addEventListener('pointerdown',sync);input.addEventListener('input',sync);input.addEventListener('focus',sync);
 select.onchange=()=>{
   if(input.readOnly||input.disabled){sync();return;}
   const opt=select.selectedOptions[0];
   if(opt?.dataset.custom){input.value='';input.focus();input.dispatchEvent(new Event('input',{bubbles:true}));return;}
   if(opt?.value){input.value=opt.value;input.dispatchEvent(new Event('input',{bubbles:true}));input.dispatchEvent(new Event('change',{bubbles:true}));}
 };
 const observer=new MutationObserver(sync);observer.observe(input,{attributes:true,attributeFilter:['readonly','disabled']});
 const dialog=input.closest('dialog');if(dialog)observer.observe(dialog,{attributes:true,attributeFilter:['open']});
 sync();
}
for(const id of [...clubChoiceIds,'groupName'])installChoice(id);

function syncServerClub(){
 const name=serverClub.name||'';
 $('currentClubName').textContent=name||'Клуб не выбран';$('headerClubName').textContent=name?' · '+name:'';
 $('serverClubStatus').textContent=serverClub.conflict?'В старых данных найдены разные клубы: '+serverClub.existingClubs.join(', ')+'. Сохраните резервную копию и разделите данные по отдельным серверам. Ничего не удалено.':'Выберите один клуб для этого сервера.';
 $('serverClubSave').disabled=serverClub.conflict||!!name;
 $('serverClubName').disabled=serverClub.conflict||!!name;
 for(const id of ['bootstrapClub','lanClub','storageEditClub']){$(id).value=name;$(id).readOnly=true;}
 syncClubChoices();
}
$('serverClubSave').onclick=async()=>{
 if(!authenticated||serverClub.conflict||serverClub.name)return;
 const name=$('serverClubName').value.trim();if(!name){$('serverClubStatus').textContent='Укажите название клуба.';return;}
 if(!confirm('Закрепить сервер за клубом «'+name+'»? Для другого клуба требуется отдельный сервер.'))return;
 $('serverClubSave').disabled=true;
 try{serverClub=await api('/server-club','POST',{name,confirm:true});syncServerClub();navigatePage('stations');await refresh();}catch(e){$('serverClubStatus').textContent=e.message;}finally{$('serverClubSave').disabled=serverClub.conflict||!!serverClub.name;}
};

function setAdminSession(data){
 if(!data||typeof data.token!=='string'||!data.token.startsWith('f5-session:'))throw Error('Некорректная сессия сервера');
 const expires=data.expiresAt==null?Infinity:Date.parse(data.expiresAt);if(!(expires>Date.now()))throw Error('Сессия истекла');
 key=data.token;sessionExpiry=expires;clearTimeout(sessionTimer);if(Number.isFinite(expires))sessionTimer=setTimeout(expireAdminSession,Math.max(0,expires-Date.now()));
}
function expireAdminSession(){if(!key)return;clearAdminUi();$('error').textContent='Сессия истекла. Войдите в аккаунт снова.';}
async function restoreAdminSession(){
 const attempt=++authAttempt;$('connect').disabled=true;
 try{const r=await fetch('/api/v1/admin/session',{headers:{'X-F5-Session':'restore'},cache:'no-store'});if(attempt!==authAttempt||r.status===204||!r.ok)return;const data=await r.json();if(attempt!==authAttempt)return;setAdminSession(data);await refresh();}
 catch(e){if(attempt===authAttempt&&key){clearAdminUi();$('error').textContent=e.message;}}
 finally{$('connect').disabled=false;}
}
async function loginAdminSession(){
 const login=$('accountLogin').value.trim();const secret=$('adminKey').value;$('error').textContent='';if(!secret){$('error').textContent='Введите пароль или ключ сервера.';$('adminKey').focus();return;}$('adminKey').value='';
 const attempt=++authAttempt;$('connect').disabled=true;
 try{const r=await fetch(login?'/api/v1/auth/session':'/api/v1/admin/session',login?{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({login,password:secret}),cache:'no-store'}:{method:'POST',headers:{Authorization:'Bearer '+secret.trim()},cache:'no-store'});if(attempt!==authAttempt)return;if(!r.ok)throw Error(r.status===401?'Неверный логин, пароль или ключ сервера.':r.status===429?'Слишком много попыток. Повторите позже.':'Вход не подтверждён сервером (HTTP '+r.status+').');const data=await r.json();if(attempt!==authAttempt)return;setAdminSession(data);await refresh();}
 catch(e){if(attempt===authAttempt)$('error').textContent=e.message;}
 finally{$('connect').disabled=false;}
}
async function logoutAdminSession(){
 const auth=key;if(!auth){clearAdminUi();return;}$('logout').disabled=true;
 try{const r=await fetch('/api/v1/admin/session',{method:'DELETE',headers:{Authorization:'Bearer '+auth},cache:'no-store'});if(!r.ok&&r.status!==401)throw Error('HTTP '+r.status);if(key===auth)clearAdminUi();}
 catch(e){if(key===auth)$('subtitle').textContent='Выход не подтверждён сервером. Повторите попытку.';}
 finally{$('logout').disabled=false;}
}
document.addEventListener('visibilitychange',()=>{if(!document.hidden&&key&&sessionExpiry&&Date.now()>=sessionExpiry)expireAdminSession();});
void restoreAdminSession();

let setupRequest=0;
async function refreshSetupWizard(){
 if(!key||!authenticated)return;
 const request=++setupRequest,session=key;
 $('setupClub').textContent=serverClub.name||'Клуб не настроен';
 $('setupNetworkStatus').textContent='Проверяем текущую конфигурацию…';
 try{
   const n=await api('/network-setup');if(session!==key||request!==setupRequest)return;
   $('setupInterface').replaceChildren(...(n.interfaces||[]).map(x=>new Option(x.name+' · '+x.address,x.address)));
   if(!$('setupInterface').options.length)$('setupInterface').append(new Option(n.interfacesComplete===false?'Список IPv4 недоступен':'Нет активных IPv4-интерфейсов',''));
   $('setupListener').textContent='Адреса прослушивания: '+((n.listeners||[]).join(', ')||'Не определены');
   $('setupNetworkStatus').textContent=n.requestHttps&&!n.loopback?'Панель открыта по сетевому HTTPS.':'Текущая панель не подтверждает сетевой HTTPS. Для другого ПК нужен действующий сетевой адрес.';
   if(n.interfacesComplete===false)$('setupNetworkStatus').textContent+=' Список сетевых интерфейсов может быть неполным. Проверьте адаптеры на сервере.';
   $('setupAddress').textContent=(n.advertisedOrigin?'На игровом ПК откройте '+n.advertisedOrigin+'/api/health и проверьте ответ status: ok. ':n.requestHttps&&!n.loopback?'На игровом ПК откройте '+location.origin+'/api/health и проверьте ответ status: ok. ':'Сетевой адрес автоматического подключения не задан. Используйте существующую конфигурацию HTTPS по документации. ')+'Сертификаты и брандмауэр не изменяются.';
 }catch(e){if(session===key&&request===setupRequest)$('setupNetworkStatus').textContent='Проверка недоступна: '+e.message;}
}
$('setupCheck').onclick=refreshSetupWizard;
$('setupRemote').onclick=()=>navigatePage('network');
$('setupAuto').onclick=()=>{$('setupMethodHint').textContent='Updater.exe: скачайте доверенный комплект клуба и запустите EXE на свободном ПК. Подключение выполняется автоматически.';$('setupAutoTarget').scrollIntoView({block:'start'});$('bootstrapAgentUser').focus({preventScroll:true});};
document.addEventListener('f5-admin-session-ended',()=>{setupRequest++;$('setupClub').textContent='—';$('setupNetworkStatus').textContent='Нажмите «Проверить подключение».';$('setupInterface').replaceChildren();$('setupListener').textContent='';$('setupAddress').textContent='Проверьте сетевой HTTPS на игровой станции.';});

let webRules=null,webDraft=null,webEpoch=0,webBusy=false;
function webGuid(){return Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join('');}
function renderWebRules(){
 const root=$('webRulesList');root.replaceChildren();
 for(const c of webRules?.categories||[]){const row=el('div',null,'item web-rule-card');const state=c.enabled?'Включена':'Выключена';row.dataset.search=[c.name,state,...c.domains,...agents.filter(a=>c.agentIds.includes(a.id)).map(a=>a.name)].join(' ');const title=el('div',null,'web-rule-title');title.append(el('strong',c.name),el('span',state,'web-rule-state'+(c.enabled?' enabled':'')));row.append(title,el('p',c.domains.length+' доменов · '+c.agentIds.length+' ПК'),el('small',c.domains.slice(0,3).join(' · ')+(c.domains.length>3?' · ещё '+(c.domains.length-3):''),'web-rule-preview'));for(const [label,action] of [['Изменить',()=>editWebRule(c)], [c.enabled?'Выключить':'Включить',()=>saveWebRules(webRules.categories.map(x=>x.id===c.id?{...x,enabled:!x.enabled}:x))],['Удалить',()=>saveWebRules(webRules.categories.filter(x=>x.id!==c.id))]]){const b=el('button',label,'secondary');b.onclick=action;row.append(b);}root.append(row);}
}
async function refreshWebRules(){if(!authenticated||!key||webBusy)return;const session=key,epoch=++webEpoch;try{const [state,status]=await Promise.all([api('/website-rules'),api('/website-rules/status')]);if(session!==key||epoch!==webEpoch)return;webRules=state;renderWebRules();$('webRulesStatus').replaceChildren();for(const a of status)$('webRulesStatus').append(el('div',a.name+' · '+({applied:'Политика подтверждена',conflict:'Конфликт существующей политики',failed:'Ошибка применения',pending:'Ожидание службы'})[a.state]));$('webRulesNotice').textContent='';}catch(e){if(session===key&&epoch===webEpoch)$('webRulesNotice').textContent=e.message;}}
function editWebRule(c){
 if(!webRules||webBusy)return;webDraft=c?.id||webGuid();$('webRulesName').value=c?.name||'';$('webRulesDomains').value=(c?.domains||[]).join('\n');$('webRulesEnabled').checked=!!c?.enabled;
 $('webRulesGroup').replaceChildren(new Option('Выберите группу',''),...groupState.groups.map(g=>new Option(g.name,g.id)));
 const root=$('webRulesMembers');root.replaceChildren();for(const a of agents){const label=el('label'),cb=el('input');cb.type='checkbox';cb.value=a.id;cb.checked=!!c?.agentIds.includes(a.id);cb.onchange=webRuleCount;label.append(cb,document.createTextNode(a.name));root.append(label);}webRuleCount();$('webRulesRange').value='';$('webRulesDialogError').textContent='';$('webRulesDialog').showModal();
}
const webBoxes=()=>[...$('webRulesMembers').querySelectorAll('input[type=checkbox]')];
function webRuleCount(){$('webRulesCount').textContent='Выбрано: '+webBoxes().filter(x=>x.checked).length+' ПК';}
function webRuleSelect(ids,checked){webBoxes().filter(x=>ids.has(x.value)).forEach(x=>x.checked=checked);webRuleCount();}
$('webRulesAll').onclick=()=>webRuleSelect(new Set(agents.map(a=>a.id)),true);$('webRulesNone').onclick=()=>webRuleSelect(new Set(agents.map(a=>a.id)),false);
function webRuleGroup(checked){const g=groupState.groups.find(g=>g.id===$('webRulesGroup').value);if(g){webRuleSelect(new Set(g.agentIds),checked);$('webRulesDialogError').textContent='';}else $('webRulesDialogError').textContent='Выберите группу ПК.';}
$('webRulesAddGroup').onclick=()=>webRuleGroup(true);$('webRulesRemoveGroup').onclick=()=>webRuleGroup(false);
function webRuleRange(checked){
 const parts=$('webRulesRange').value.trim().split(',');const nums=new Set();
 for(const part of parts){const m=part.trim().match(/^(\d{1,5})(?:-(\d{1,5}))?$/);if(!m||+m[1]>+(m[2]||m[1])||+(m[2]||m[1])-+m[1]>1000){$('webRulesDialogError').textContent='Укажите диапазон 1-10,15.';return;}for(let n=+m[1];n<=+(m[2]||m[1]);n++)nums.add(n);}
 const ids=new Set(agents.filter(a=>{const m=a.name.match(/(\d+)$/);return m&&nums.has(+m[1]);}).map(a=>a.id));webRuleSelect(ids,checked);$('webRulesDialogError').textContent='Найдено по номеру в конце имени: '+ids.size+' ПК. Проверьте выбор.';
}
$('webRulesAddRange').onclick=()=>webRuleRange(true);$('webRulesRemoveRange').onclick=()=>webRuleRange(false);
async function saveWebRules(categories){
 if(!webRules||webBusy||!confirm('Сохранить правила для указанных рабочих станций?'))return false;webBusy=true;const session=key;
 try{const state=await api('/website-rules','POST',{confirm:true,revision:webRules.revision,categories});if(session!==key)return false;webRules=state;renderWebRules();$('webRulesNotice').textContent='Сохранено. Ожидается подтверждение службы.';return true;}catch(e){if(session===key){$('webRulesNotice').textContent=e.message;$('webRulesDialogError').textContent=e.message;}return false;}finally{webBusy=false;}
}
$('webRulesSave').onclick=async()=>{if(!webDraft||!webRules)return;const category={id:webDraft,name:$('webRulesName').value.trim(),domains:[...new Set($('webRulesDomains').value.split(/\s+/).filter(Boolean).map(s=>s.toLowerCase()))],enabled:$('webRulesEnabled').checked,agentIds:webBoxes().filter(x=>x.checked).map(x=>x.value)};const list=webRules.categories.some(c=>c.id===webDraft)?webRules.categories.map(c=>c.id===webDraft?category:c):[...webRules.categories,category];if(await saveWebRules(list)){$('webRulesDialog').close();await refreshWebRules();}};
$('webRulesCancel').onclick=()=>$('webRulesDialog').close();$('webRulesNew').onclick=()=>editWebRule(null);$('webRulesRefresh').onclick=refreshWebRules;
document.addEventListener('f5-admin-session-ended',()=>{webEpoch++;webRules=null;webDraft=null;$('webRulesList').replaceChildren();$('webRulesStatus').replaceChildren();$('webRulesMembers').replaceChildren();$('webRulesDomains').value='';});
setInterval(()=>{if(key&&!document.hidden&&$('fleet').dataset.page==='webrules'&&!$('webRulesDialog').open)refreshWebRules();},15000);

let trafficEpoch=0,trafficDetailEpoch=0,trafficBusy=false;
const mbps=n=>n==null?'—':Number(n).toLocaleString('ru-RU',{maximumFractionDigits:2})+' Мбит/с';
function trafficBar(root,label,rx,tx,max){
 const row=el('div',null,'traffic-row'),heading=el('strong',label);row.dataset.name=label;row.dataset.metric=rx==null||tx==null?'':String(rx+tx);
 const graph=el('div',null,'traffic-bars');
 for(const [name,value] of [['Входящий',rx],['Исходящий',tx]]){const p=el('progress');p.max=Math.max(1,max);p.value=value??0;p.setAttribute('aria-label',name);graph.append(el('small',name+' · '+mbps(value)),p);}
 row.append(heading,graph);root.append(row);return row;
}
async function refreshTraffic(){
 if(!key||!authenticated||trafficBusy)return;trafficBusy=true;const session=key,epoch=++trafficEpoch;
 try{
  const rows=await api('/network-traffic');if(key!==session||epoch!==trafficEpoch)return;
  const fresh=rows.filter(x=>x.fresh&&x.latest?.sample.downloadMbps!=null&&x.latest?.sample.uploadMbps!=null),sum=k=>fresh.length?fresh.reduce((n,x)=>n+x.latest.sample[k],0):null;
  $('trafficRx').textContent=mbps(sum('downloadMbps'));$('trafficTx').textContent=mbps(sum('uploadMbps'));$('trafficCount').textContent=fresh.length+' / '+rows.length;
  const max=Math.max(1,...fresh.map(x=>Math.max(x.latest.sample.downloadMbps,x.latest.sample.uploadMbps)));
  const list=$('trafficRanking');list.replaceChildren();const sorted=[...rows].sort((a,b)=>(b.fresh?(b.latest?.sample.downloadMbps??0)+(b.latest?.sample.uploadMbps??0):-1)-(a.fresh?(a.latest?.sample.downloadMbps??0)+(a.latest?.sample.uploadMbps??0):-1));
  for(const a of sorted){const s=a.fresh?a.latest?.sample:null;const row=trafficBar(list,a.name+(a.fresh?'':' · нет свежих данных'),s?.downloadMbps,s?.uploadMbps,max);const b=el('button','Подробнее','secondary');b.onclick=()=>{$('trafficPc').value=a.id;refreshTrafficDetail();};row.append(b);}
  const select=$('trafficPc'),old=select.value;select.replaceChildren(...rows.map(x=>new Option(x.name,x.id)));select.value=rows.some(x=>x.id===old)?old:rows[0]?.id||'';
  $('trafficStatus').textContent=rows.length?'Рейтинг по сумме входящей и исходящей скорости. Все зарегистрированные ПК; поиск и страницы ниже.':'Нет зарегистрированных ПК.';
  await refreshTrafficDetail();
 }catch(e){if(session===key&&epoch===trafficEpoch)$('trafficStatus').textContent=e.message;}finally{trafficBusy=false;}
}
async function refreshTrafficDetail(){
 const id=$('trafficPc').value,session=key,epoch=++trafficDetailEpoch;if(id!==trafficLimitId)void refreshTrafficLimit();for(const x of ['trafficInfo','trafficHistory','trafficApps','trafficRouting'])$(x).replaceChildren();
 if(!id||!session)return;
 try{
  const d=await api('/network-traffic/'+encodeURIComponent(id));if(key!==session||epoch!==trafficDetailEpoch||$('trafficPc').value!==id)return;
  const s=d.latest?.sample;const info=$('trafficInfo');
  info.append(el('p',d.name+' · '+(d.fresh?'Свежие данные':'Нет свежих данных')+(d.latest?' · '+format(d.latest.at):'')));
  info.append(el('p','Локальные IP: '+((s?.localIps||[]).join(', ')||'—')+' · IP соединения: '+(d.latest?.observedIp||'—')));
  info.append(el('p','Внешний IP: '+(s?.publicIp||'—')+' · Страна / регион выхода: '+([d.country,d.region].filter(Boolean).join(' / ')||'Не определён')));
  const h=d.history||[],max=Math.max(1,...h.flatMap(p=>[p.downloadMbps??0,p.uploadMbps??0]));
  chart('trafficHistory',h,[{key:'downloadMbps',label:'Входящий, Мбит/с',color:'#67d6a4',cls:'hwgpu'},{key:'uploadMbps',label:'Исходящий, Мбит/с',color:'#65c7f5',cls:'hwram'}],Math.ceil(max),4,45000);
  const a=d.fresh?(s?.applications||[]):[],appMax=Math.max(1,...a.flatMap(x=>[x.downloadMbps,x.uploadMbps]));
  for(const item of a)trafficBar($(item.routing?'trafficRouting':'trafficApps'),item.name,item.downloadMbps,item.uploadMbps,appMax);
  if(!$('trafficApps').children.length)$('trafficApps').append(el('p',!d.fresh?'Нет свежих данных':s?.applicationState==='estimated'?'Нет измеренного трафика приложений':'ETW недоступен'));
  if(!$('trafficRouting').children.length)$('trafficRouting').append(el('p','Нет измеренных данных средств маршрутизации.'));
 }catch(e){if(key===session&&epoch===trafficDetailEpoch)$('trafficInfo').textContent=e.message;}
}
$('trafficRefresh').onclick=refreshTraffic;$('trafficPc').onchange=refreshTrafficDetail;
document.addEventListener('f5-admin-session-ended',()=>{trafficEpoch++;trafficDetailEpoch++;for(const x of ['trafficRanking','trafficInfo','trafficHistory','trafficApps','trafficRouting','trafficPc'])$(x).replaceChildren();for(const x of ['trafficRx','trafficTx','trafficCount'])$(x).textContent='—';$('trafficStatus').textContent='';});
setInterval(()=>{if(key&&!document.hidden&&$('fleet').dataset.page==='traffic')refreshTraffic();},10000);

let trafficLimitId='',trafficLimitEpoch=0,trafficLimitBusy=false,trafficLimitAvailable=false,trafficLimitHasQueue=false;
async function refreshTrafficLimit(){
 const id=$('trafficPc').value,session=key,epoch=++trafficLimitEpoch;trafficLimitId=id;trafficLimitAvailable=false;trafficLimitHasQueue=false;$('trafficLimitApply').disabled=true;$('trafficLimitRemove').disabled=true;
 if(!session||!id){$('trafficLimitStatus').textContent='Выберите ПК.';return;}
 try{const x=await api('/network-traffic/'+encodeURIComponent(id)+'/limit');if(session!==key||epoch!==trafficLimitEpoch)return;trafficLimitAvailable=x.available&&x.state!=='error'&&x.state!=='conflict';trafficLimitHasQueue=x.state!=='none';$('trafficLimitStatus').textContent=(x.mbps==null?'':x.mbps+' Мбит/с в каждом направлении · ')+x.detail;if(x.mbps!=null)$('trafficLimitMbps').value=x.mbps;$('trafficLimitApply').disabled=!trafficLimitAvailable||trafficLimitBusy;$('trafficLimitRemove').disabled=!trafficLimitAvailable||trafficLimitBusy||!trafficLimitHasQueue;}catch(e){if(session===key&&epoch===trafficLimitEpoch)$('trafficLimitStatus').textContent=e.message;}
}
async function changeTrafficLimit(remove){
 const id=$('trafficPc').value,session=key,rate=remove?0:Number($('trafficLimitMbps').value);
 if(!id||!session||!trafficLimitAvailable||trafficLimitBusy||!Number.isInteger(rate)||rate<0||rate>10000||!remove&&rate===0)return;
 const pc=agents.find(a=>a.id===id)?.name||id;
 if(!confirm((remove?'Снять ограничение скорости с ':'Ограничить входящую и исходящую скорость до '+rate+' Мбит/с для ')+pc+'?'))return;
 trafficLimitBusy=true;$('trafficLimitApply').disabled=$('trafficLimitRemove').disabled=true;
 try{await api('/network-traffic/'+encodeURIComponent(id)+'/limit','POST',{mbps:rate,confirm:true});if(session===key&&$('trafficPc').value===id)await refreshTrafficLimit();}catch(e){if(session===key&&$('trafficPc').value===id)$('trafficLimitStatus').textContent=e.message;}finally{trafficLimitBusy=false;if(session===key){$('trafficLimitApply').disabled=!trafficLimitAvailable;$('trafficLimitRemove').disabled=!trafficLimitAvailable||!trafficLimitHasQueue;}}
}
$('trafficLimitApply').onclick=()=>changeTrafficLimit(false);$('trafficLimitRemove').onclick=()=>changeTrafficLimit(true);
$('trafficRefresh').addEventListener('click',()=>refreshTrafficLimit());
document.addEventListener('f5-admin-session-ended',()=>{trafficLimitEpoch++;trafficLimitId='';trafficLimitAvailable=false;trafficLimitHasQueue=false;$('trafficLimitStatus').textContent='Выберите ПК.';$('trafficLimitApply').disabled=$('trafficLimitRemove').disabled=true;});

let analyticsEpoch=0,analyticsGameRows=[];
const analyticsHours=n=>Number((n||0)/3600).toLocaleString('ru-RU',{maximumFractionDigits:2})+' ч';
const analyticsBytes=n=>{const units=['Б','КБ','МБ','ГБ','ТБ','ПБ'];let i=0,v=n||0;while(v>=1000&&i<units.length-1){v/=1000;i++;}return v.toLocaleString('ru-RU',{maximumFractionDigits:2})+' '+units[i];};
function analyticsRank(id,rows,metric,fmt){
 const host=$(id);host.replaceChildren();
 const sorted=[...rows].filter(x=>Number.isFinite(metric(x))&&metric(x)>0).sort((a,b)=>metric(b)-metric(a)||a.name.localeCompare(b.name,'ru',{numeric:true}));
 if(!sorted.length){host.append(el('p','Нет измерений','analytics-empty'));return;}
 const max=metric(sorted[0]);
 for(const [i,x] of sorted.entries()){const row=el('div',null,'analytics-rank'),label=el('div',null,'analytics-rank-label'),bar=el('progress');row.dataset.name=x.name;row.dataset.metric=String(metric(x));label.append(el('span',String(i+1),'rank-index'),el('span',x.name,'rank-name'),el('strong',fmt(metric(x))));bar.max=max;bar.value=metric(x);bar.setAttribute('aria-label',x.name);row.append(label,bar);host.append(row);}
}
const analyticsIds=['analyticsTraffic','analyticsPeak','analyticsGameStarts','analyticsGames','analyticsApps','analyticsRunning','analyticsAppStarts','analyticsActivity','analyticsGameStations','analyticsAppActivity','analyticsReach'];
function renderGameStations(){
 const game=$('analyticsGame').value;
 const metric=$('analyticsGameMetric').value;analyticsRank('analyticsGameStations',analyticsGameRows.filter(x=>x.game===game),x=>x[metric],metric==='observedStarts'?n=>n.toLocaleString('ru-RU'):analyticsHours);
}
$('analyticsGame').onchange=renderGameStations;$('analyticsGameMetric').onchange=renderGameStations;
async function refreshAnalytics(){
 if(!key||!authenticated)return;const session=key,epoch=++analyticsEpoch,select=$('analyticsPc'),old=select.value;
 select.replaceChildren(new Option('Весь клуб',''),...agents.map(a=>new Option(a.name,a.id)));select.value=agents.some(a=>a.id===old)?old:'';
 const id=select.value,days=$('analyticsDays').value;$('analyticsStatus').textContent='Загрузка…';
 try{
 const d=await api('/analytics?days='+encodeURIComponent(days)+(id?'&id='+encodeURIComponent(id):''));if(key!==session||epoch!==analyticsEpoch)return;
 const t=d.traffic||[],g=d.games||[],a=d.applications||[],activity=d.activity||[],sum=(rows,k)=>rows.reduce((n,x)=>n+(x[k]||0),0);
 $('analyticsRx').textContent=t.length?analyticsBytes(sum(t,'downloadBytes')):'—';$('analyticsTx').textContent=t.length?analyticsBytes(sum(t,'uploadBytes')):'—';
 $('analyticsGameHours').textContent=activity.length?analyticsHours(sum(activity,'gameSeconds')):'—';$('analyticsAppHours').textContent=activity.length?analyticsHours(sum(activity,'activeSeconds')-sum(activity,'gameSeconds')):'—';
 analyticsRank('analyticsTraffic',t,x=>x.downloadBytes+x.uploadBytes,analyticsBytes);analyticsRank('analyticsPeak',t,x=>Math.max(x.peakDownloadMbps,x.peakUploadMbps),mbps);analyticsRank('analyticsGameStarts',g,x=>x.observedStarts,n=>n.toLocaleString('ru-RU'));analyticsRank('analyticsGames',g,x=>x.activeSeconds,analyticsHours);analyticsRank('analyticsApps',a,x=>x.activeSeconds,analyticsHours);analyticsRank('analyticsRunning',a,x=>x.runningSeconds,analyticsHours);analyticsRank('analyticsAppStarts',a,x=>x.observedStarts,n=>n.toLocaleString('ru-RU'));analyticsRank('analyticsActivity',activity,x=>x.gameSeconds,analyticsHours);analyticsRank('analyticsAppActivity',activity,x=>x.activeSeconds-x.gameSeconds,analyticsHours);analyticsRank('analyticsReach',g,x=>x.stations,n=>n.toLocaleString('ru-RU')+' ПК');
 analyticsGameRows=d.gameStations||[];const game=$('analyticsGame'),prevGame=game.value,gameNames=[...new Set(analyticsGameRows.map(x=>x.game))].sort((a,b)=>a.localeCompare(b));game.replaceChildren(...(gameNames.length?gameNames.map(n=>new Option(n,n)):[new Option('Нет игр','')]));game.disabled=!gameNames.length;$('analyticsGameMetric').disabled=!gameNames.length;game.value=gameNames.includes(prevGame)?prevGame:gameNames[0]||'';renderGameStations();
 $('analyticsStatus').textContent=(id?agents.find(x=>x.id===id)?.name||'ПК':'Весь клуб')+' · '+d.stations+' ПК в выборке · с '+new Date(d.from).toISOString().slice(0,10)+' UTC. '+(t.length||activity.length?'Данные обновлены.':'Ожидаются измерения от обновлённых агентов.');
 }catch(e){if(key===session&&epoch===analyticsEpoch){analyticsGameRows=[];$('analyticsGame').replaceChildren();for(const id of analyticsIds)$(id).replaceChildren();for(const id of ['analyticsRx','analyticsTx','analyticsGameHours','analyticsAppHours'])$(id).textContent='—';$('analyticsStatus').textContent=e.message;}}
}
$('analyticsRefresh').onclick=refreshAnalytics;$('analyticsPc').onchange=refreshAnalytics;$('analyticsDays').onchange=refreshAnalytics;
document.addEventListener('f5-admin-session-ended',()=>{analyticsEpoch++;analyticsGameRows=[];$('analyticsGame').replaceChildren();for(const id of analyticsIds)$(id).replaceChildren();$('analyticsPc').replaceChildren(new Option('Весь клуб',''));for(const id of ['analyticsRx','analyticsTx','analyticsGameHours','analyticsAppHours'])$(id).textContent='—';$('analyticsStatus').textContent='';});
setInterval(()=>{if(key&&!document.hidden&&$('fleet').dataset.page==='analytics')refreshAnalytics();},60000);

// Local accounts and password management for the staff view.
(()=>{
 const node=id=>document.getElementById(id);
function make(tag,text){const el=document.createElement(tag);if(text!=null)el.textContent=text;return el;}
let resetTarget=null;
function closeReset(){resetTarget=null;node('staffResetPanel').hidden=true;node('staffResetPassword').value='';}
async function loadProfile(){
 const session=key;try{
 const a=await api('/accounts/me');if(key!==session||node('staffAccountPanel').hidden)return;
 node('staffMyProfile').hidden=!a.personal;
 node('staffMyIdentity').textContent=a.personal?a.name+' · '+a.login+' · Администратор':'';
 }catch(e){if(key===session)node('staffAccountNotice').textContent=e.message;}
}
node('staffMyEventsRefresh').onclick=async()=>{const session=key;try{const rows=await api('/accounts/me/events');if(key!==session||node('staffAccountPanel').hidden)return;const root=node('staffMyEvents');root.replaceChildren();for(const e of rows)root.append(make('p',new Date(e.at).toLocaleString('ru-RU')+' · '+e.code));if(!rows.length)root.append(make('p','Нет записей.'));}catch(e){node('staffAccountNotice').textContent=e.message;}};
node('staffChangePassword').onclick=async()=>{const currentPassword=node('staffCurrentPassword').value,newPassword=node('staffNewPassword').value;if(!confirm('Сменить пароль? Все ваши веб-сессии будут завершены.'))return;node('staffCurrentPassword').value=node('staffNewPassword').value='';try{await api('/accounts/me/password','POST',{currentPassword,newPassword});expireAdminSession();}catch(e){node('staffAccountNotice').textContent=e.message;}};
node('staffResetCancel').onclick=closeReset;
node('staffResetApply').onclick=async()=>{const id=resetTarget,newPassword=node('staffResetPassword').value;if(!id||!confirm('Сбросить пароль и завершить все сессии аккаунта?'))return;closeReset();try{await api('/accounts/'+encodeURIComponent(id)+'/reset-password','POST',{newPassword,confirm:true});node('staffAccountNotice').textContent='Пароль изменён.';await loadAccounts();}catch(e){node('staffAccountNotice').textContent=e.message;}};
async function loadAccounts(){
 const session=typeof key==='undefined'?null:key;if(!authenticated)return;
 const root=node('staffAccountRows');try{
 const rows=await api('/accounts');if(!authenticated||(session!==null&&key!==session)||node('staffAccountPanel').hidden)return;
 root.replaceChildren();
 if(!rows.length)root.append(make('p','Аккаунтов пока нет.'));
 for(const a of rows){const row=make('article');row.className='staff-member';const line=make('div');line.className='inline';line.append(make('strong',a.name),make('span',a.login+' · '+(a.enabled?'Активен':'Заблокирован')));const button=make('button',a.enabled?'Заблокировать':'Восстановить');button.className='secondary';button.onclick=async()=>{if(!confirm((a.enabled?'Заблокировать аккаунт и завершить все его сессии?':'Восстановить доступ аккаунта?')))return;button.disabled=true;try{await api('/accounts/'+encodeURIComponent(a.id)+(a.enabled?'':'/enable'),a.enabled?'DELETE':'POST');await loadAccounts();}catch(e){node('staffAccountNotice').textContent=e.message;}finally{button.disabled=false;}};const reset=make('button','Сбросить пароль');reset.className='secondary';reset.onclick=()=>{resetTarget=a.id;node('staffResetTitle').textContent='Сброс пароля · '+a.login;node('staffResetPassword').value='';node('staffResetPanel').hidden=false;};
 line.append(button,reset);
 row.append(line);root.append(row);}
 }catch(e){node('staffAccountNotice').textContent=e.message;}
}
function closeAccounts(){closeReset();node('staffMyProfile').hidden=true;node('staffMyIdentity').textContent='';node('staffMyEvents').replaceChildren();node('staffCurrentPassword').value=node('staffNewPassword').value='';node('staffAccountPanel').hidden=true;node('staffAccountRows').replaceChildren();node('staffAccountName').value='';node('staffAccountLogin').value='';node('staffAccountPassword').value='';node('staffAccountNotice').textContent='';}
node('staffAccountManage').onclick=()=>{node('staffAccountPanel').hidden=false;node('staffAccountNotice').textContent='';loadAccounts();loadProfile();};
node('staffAccountClose').onclick=closeAccounts;
node('staffAccountCreate').onclick=async()=>{const name=node('staffAccountName').value.trim(),login=node('staffAccountLogin').value.trim(),password=node('staffAccountPassword').value;node('staffAccountPassword').value='';node('staffAccountCreate').disabled=true;try{await api('/accounts','POST',{name,login,password});node('staffAccountName').value='';node('staffAccountLogin').value='';node('staffAccountNotice').textContent='Аккаунт создан.';await loadAccounts();}catch(e){node('staffAccountNotice').textContent=e.message;}finally{node('staffAccountCreate').disabled=false;}};
node('logout').addEventListener('click',closeAccounts);
document.addEventListener('f5-admin-session-ended',closeAccounts);
})();
