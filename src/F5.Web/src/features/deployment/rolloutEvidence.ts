/** Evidence is about this assignment, not a diagnosis of a Windows process. */
export interface RolloutTarget {
  id:string; version:string; state:string; detail:string; updated:string;
  repairId?:string|null; repairExpires?:string|null;
  attemptId?:string|null; attemptConfirmed?:boolean; requireAttempt?:boolean;
  milestone?:string|null; rollbackVerified?:boolean;
}
export interface RolloutStation {
  id:string; online:boolean; serviceOnline:boolean; lastSeen?:string|null; serviceLastSeen?:string|null;
  snapshot?:{agentVersion?:string|null}|null; serviceVersion?:string|null;
  agentImageState?:string|null; serviceScmState?:string|null;
  jobs?:{state:string}[];
}
type Proof='match'|'different'|'unknown';
function component(fresh:boolean,version:string|null|undefined,seen:string|null|undefined,boundary:number,target:string):Proof {
  if(!fresh||!version||!/^\d+\.\d+\.\d+$/.test(version)||!seen||!Number.isFinite(Date.parse(seen))||Date.parse(seen)<=boundary)return 'unknown';
  return version===target?'match':'different';
}
export function completionProof(target:RolloutTarget,station:RolloutStation|undefined,stale:boolean) {
  const boundary=Date.parse(target.updated);
  if(stale||!station||target.state!=='completed'||!Number.isFinite(boundary))return {agent:'unknown' as Proof,service:'unknown' as Proof,status:'unknown' as const};
  const agent=component(station.online,station.snapshot?.agentVersion,station.lastSeen,boundary,target.version);
  const service=component(station.serviceOnline,station.serviceVersion,station.serviceLastSeen,boundary,target.version);
  return {agent,service,status:agent==='different'||service==='different'?'different' as const:agent==='match'&&service==='match'?'confirmed' as const:'unknown' as const};
}
export function connectionEvidence(s:RolloutStation|undefined,stale:boolean) {
  if(stale||!s)return 'Нет свежих данных';
  if(s.online&&s.serviceOnline)return 'Agent и Service на связи';
  if(s.online){
    const detail=s.serviceScmState==='stopped'?'SCM: служба остановлена. Проверьте запуск только Service на ПК.':s.serviceScmState==='running'?'SCM: служба запущена; проверьте её связь с сервером и журнал.':s.serviceScmState==='pending'?'SCM: переходное состояние службы.':s.serviceScmState==='paused'?'SCM: служба приостановлена.':'Причина не подтверждена.';
    return 'Agent на связи, Service не отвечает. '+detail;
  }
  if(s.serviceOnline){
    const detail=s.agentImageState==='not-observed'?'Service не обнаружила установленный образ Agent; возможен выход пользователя или незапущенный Agent.':s.agentImageState==='present'?'Service обнаружила образ Agent, но его режим и связь не подтверждены.':'Причина не подтверждена.';
    return 'Service на связи, Agent не отвечает. '+detail;
  }
  return 'Оба компонента не отвечают. Сеть, питание или процессы — причина неизвестна.';
}
export function evidenceSteps(t:RolloutTarget,stale:boolean) {
  // No inference from generic waiting/downloading/applying/completed reports from older clients.
  const rank=stale?0:t.milestone==='started'?4:t.milestone==='verified'?2:t.milestone==='received'?1:0;
  return ['Получено','Подпись и пакет проверены','Файлы установлены / сверены','Service подтвердил запуск'].map((label,i)=>({label,confirmed:rank>i}));
}
export function retryEligible(t:RolloutTarget,s:RolloutStation|undefined,versions:string[],stale:boolean) {
  return !stale&&!!s?.serviceOnline&&!s.jobs?.some(j=>j.state==='queued'||j.state==='delivered')&&!!s.serviceVersion&&/^\d+\.\d+\.\d+$/.test(s.serviceVersion)&&
    new Intl.Collator('en',{numeric:true}).compare(s.serviceVersion,t.version)<=0&&versions.includes(t.version)&&
    !t.repairId&&['failed','rolled-back'].includes(t.state)&&t.attemptConfirmed===true&&/^[0-9a-f]{32}$/i.test(t.attemptId??'')&&Number.isFinite(Date.parse(t.updated));
}
