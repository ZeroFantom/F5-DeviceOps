import {ApiError,messageOf,writeAdmin,type Session} from './api';
import type {Station} from './TelemetryUi';
import {emptyDesktop,type DesktopDraft,type DesktopData} from './PolicyDesktop';
import {transferTitle} from './DesktopTransfer';
import {initialLights,type Lights} from './PolicyColors';
import {linuxLighting,linuxMode} from './LinuxStation';

export interface PolicyStation extends Station {
 policyBrowsers?:string[];policyRgbReady?:boolean;serviceVersion?:string|null;serverHost?:boolean;
 remoteCommands?:boolean;stationToolsReady?:boolean;
 snapshot?:{agentVersion?:string;maintenanceAllowed?:boolean}|null;
 jobs:{id:string;state:string;cancelRequested?:boolean;result?:string}[];
 browserModes?:{key:string;state:string;override?:string|null;clubState?:string|null}[]|null;
}
export type Layouts=DesktopData;
export type Plan={id:string;planId:string;created:string;steps:{kind:string;color?:string|null;state:string;jobId?:string|null}[]};
export type Receipt={id:string;planId?:string|null;status:string};
export type ActionReport={names:string[];action:string;ok:boolean;message:string};
export const browsers=[['chrome','Google Chrome'],['edge','Microsoft Edge'],['yandex','Яндекс Браузер'],['firefox','Firefox']] as const;
export type BrowserKey=typeof browsers[number][0];
export type BrowserDraft=Record<BrowserKey,'skip'|'normal'|'forced'>;
export const emptyModes:BrowserDraft={chrome:'skip',edge:'skip',yandex:'skip',firefox:'skip'};
export const modeText={skip:'Не менять',normal:'Обычный',forced:'Инкогнито'};
export const ongoing=(state:string)=>['waiting','queued','delivered'].includes(state);
const active=(plan:Plan)=>plan.steps.some(s=>ongoing(s.state));
export type Draft={modes:BrowserDraft;lights:Lights;desk:DesktopDraft}|{ucal:true};
export function buildReview(targets:PolicyStation[],plans:Plan[],layouts:Layouts|null,draft:Draft){
 const ucal='ucal' in draft;
 const {modes,lights,desk}=ucal?{modes:emptyModes,lights:initialLights,desk:emptyDesktop}:draft;
 const source=desk.sourceId&&layouts?.profiles.find(p=>p.sourceId===desk.sourceId);
 const sourcePc=targets.find(s=>s.id===desk.sourceId);
 const updates=browsers.flatMap(([key])=>modes[key]==='skip'?[]:[{key,state:modes[key]}]);
 const hasLights=lights.pc.enabled||lights.mouse.enabled;
 const deskBusy=new Set(layouts?.tasks.filter(t=>ongoing(t.state)).map(t=>t.agentId));
 const pending=new Set(plans.filter(active).map(p=>p.id));
 const recipients=targets.map(p=>{
  const notes:string[]=[];
  const busy=pending.has(p.id);
  if(busy&&(ucal||updates.length||hasLights))notes.push('Ещё выполняется предыдущее назначение');
  const linux=linuxMode(p);
  if(linux)notes.push('Linux · только подсветка через OpenRGB');
  let browser=!linux&&!busy&&updates.length>0;
  if(browser&&updates.some(u=>!p.policyBrowsers?.includes(u.key))){
   browser=false;notes.push('Нет отчёта о режиме браузеров');
  }
  let color=!busy&&hasLights;
  if(color&&(!p.policyRgbReady||linux&&!linuxLighting(p))){
   color=false;notes.push('Нет совместимого агента или разрешения на подсветку');
  }
  const useSource=!linux&&!!desk.sourceId&&desk.sourceId!==p.id;
  let layout=useSource&&!desk.skipGrid,wall=!linux&&!!desk.image||useSource&&!!desk.profileBackgrounds;
  if(desk.sourceId===p.id)notes.push('Эталон · свои настройки пропускаем');
  if(layout||wall){
   const reason=deskBusy.has(p.id)?'Рабочий стол занят':
    !p.online?'ПК вне сети · рабочий стол пропущен':
    p.snapshot?.agentVersion!==document.documentElement.dataset.release?'Для рабочего стола обновите агент':
    !p.stationToolsReady||!p.remoteCommands?'Рабочий стол недоступен':'';
   if(reason){layout=false;wall=false;notes.push(reason);}
  }
  if(ucal&&p.serverHost)notes.push('Установка на сервере недоступна');
  const install=ucal&&!linux&&!busy&&!p.serverHost;
  const waits=(browser&&!p.serviceOnline)||(color&&!p.online)||(install&&(!p.online||!p.serviceOnline));
  if(waits)notes.push('После подключения');
  if(install&&(p.serviceVersion!=='1.1.39'||p.snapshot?.agentVersion!=='1.1.39'))notes.push('Потребуются агент и служба 1.1.39');
  if(install&&!p.remoteCommands)notes.push('Потребуется разрешение на удалённые команды');
  if((install||browser||color)&&p.jobs.some(j=>ongoing(j.state)))notes.push('После текущего задания');
  if(browser&&p.browserModes?.some(b=>b.override&&updates.some(u=>u.key===b.key)))notes.push('Личные исключения сохранятся');
  return {id:p.id,name:p.name,browser,color,layout,wall,install,notes,waits,send:install||browser||color||layout||wall};
 });
 const count=(field:'browser'|'color'|'layout'|'wall'|'send')=>recipients.filter(r=>r[field]).length;
 const summary:{title:string;detail:string;count:number;hex?:string}[]=[];
 if(ucal)summary.push({title:'Redragon 2.0',detail:'При обнаружении UCAL PRO / PRO-MAX · 24 ч',count:count('send')});
 if(updates.length){
  const all=updates.length===4&&updates.every(u=>u.state===updates[0].state);
  const title=all?'Все браузеры':'Браузеры';
  const detail=all?modeText[updates[0].state]:updates.map(u=>browsers.find(b=>b[0]===u.key)?.[1]+' · '+modeText[u.state]).join(', ');
  summary.push({title,detail,count:count('browser')});
 }
 if(lights.pc.enabled)summary.push({title:'Подсветка платы',detail:lights.pc.value,hex:lights.pc.value,count:count('color')});
 if(lights.mouse.enabled)summary.push({title:'Подсветка мыши',detail:lights.mouse.value,hex:lights.mouse.value,count:count('color')});
 if(source&&!desk.skipGrid)summary.push({title:transferTitle[desk.transfer],detail:source.sourceName,count:count('layout')});
 if(source&&desk.profileBackgrounds)summary.push({title:'Фоны из эталона',detail:source.sourceName+' · '+({desktop:'Рабочий стол',lock:'Экран блокировки',both:'Оба экрана'})[desk.profileBackgrounds],count:count('wall')});
 if(desk.image)summary.push({title:'Обои',detail:desk.file+' · '+({desktop:'Рабочий стол',lock:'Экран блокировки',both:'Оба экрана'})[desk.screen],count:count('wall')});
 return {ucal,recipients,summary,count:count('send'),updates,desk,lights,sourcePc,archive:source?source.archive:null};
}
export type Review=ReturnType<typeof buildReview>;

// Confirmation freezes exact recipients and profile revision. A late refresh may only cause
// a server rejection. It cannot append recipients or substitute another version of a layout.
export async function submitReview(review:Review,session:Session,report:(row:ActionReport)=>void){
 const {recipients,updates,lights,desk}=review;
 type Row=typeof recipients[number];
 const reasons:Record<string,string>={'not-ready':'Недостаточно данных или прав',busy:'Выполняется другое назначение','not-found':'ПК удалён'};
 async function batches(action:string,rows:Row[],send:(list:Row[])=>Promise<void>){
  for(let i=0;i<rows.length;i+=100){
   const list=rows.slice(i,i+100);
   try{await send(list);}
   catch(e){
    if(e instanceof ApiError&&e.status===401)throw e;
    report({names:list.map(p=>p.name),action,ok:false,message:messageOf(e)+' · проверьте историю перед повтором'});
   }
  }
 }
 async function policy(action:string,rows:Row[],settings:object){
  await batches(action,rows,async list=>{
   const agentIds=list.map(p=>p.id);
   const answer=await writeAdmin<Receipt[]>('/station-policies',session,{agentIds,confirm:true,...settings});
   if(!Array.isArray(answer)||answer.length!==list.length||new Set(answer.map(x=>x.id)).size!==list.length||
     answer.some(x=>!agentIds.includes(x.id)||!x.status||x.status==='accepted'&&!x.planId))throw new Error('Неполный ответ сервера');
   for(const status of new Set(answer.map(x=>x.status))){
    const ids=new Set(answer.filter(x=>x.status===status).map(x=>x.id));
    report({names:list.filter(r=>ids.has(r.id)).map(r=>r.name),action,ok:status==='accepted',
      message:status==='accepted'?'Назначено':reasons[status]||'Отклонено'});
   }
  });
 }
 if(review.ucal){
  return policy('Redragon 2.0 при обнаружении',recipients.filter(r=>r.install),{installUcal:true,confirmInstallation:true});
 }
 for(const [browser,color] of [[true,true],[true,false],[false,true]]){
  const action=browser&&color?'Браузеры и подсветка':browser?'Браузеры':'Подсветка';
  await policy(action,recipients.filter(r=>r.browser===browser&&r.color===color),{
    browsers:browser?updates:undefined,pcColor:color&&lights.pc.enabled?lights.pc.value:undefined,
    mouseColor:color&&lights.mouse.enabled?lights.mouse.value:undefined});
 }
 // The reference PC may get wallpaper, but must never receive its own shortcut layout.
 for(const layout of [true,false]){
  const action=layout?transferTitle[desk.transfer]+(desk.image||desk.profileBackgrounds?' и обои':''):'Обои';
  await batches(action,recipients.filter(r=>r.layout===layout&&(r.wall||r.layout)),async list=>{
   await writeAdmin('/desktop/rollout',session,{confirm:true,agentIds:list.map(p=>p.id),
    ...(layout||desk.profileBackgrounds?{sourceId:desk.sourceId,capturedAt:desk.capturedAt}:{}),
    ...(layout?{includeContent:desk.transfer!=='positions',...(desk.transfer==='exact'?{exact:true}:{})}:{}),
    ...(desk.profileBackgrounds?{profileBackgrounds:desk.profileBackgrounds,...(!layout?{skipGrid:true}:{})}:{}),
    ...(desk.image?{background:{jpeg:desk.image,target:desk.screen}}:{})});
   report({names:list.map(p=>p.name),action,ok:true,message:'Отправлено'});
  });
 }
}
