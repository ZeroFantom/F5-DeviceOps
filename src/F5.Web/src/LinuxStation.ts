// Display hints only. The Linux client always enforces the supported operations locally.
export interface StationOs {snapshot?:unknown}
export function linuxMode(station?:StationOs){
 const snapshot=station?.snapshot;
 if(!snapshot||typeof snapshot!=='object'||!('os' in snapshot))return null;
 const os=snapshot.os;
 if(typeof os!=='string'||!os.includes(' · Linux '))return null;
 return os.endsWith(' · без окна')?'headless':'desktop';
}
export function linuxLabel(station:StationOs){
 const mode=linuxMode(station);
 return mode==='desktop'?'Linux · с окном':mode==='headless'?'Linux · терминал':null;
}
export function linuxIssue(station:StationOs,kind:string){
 const mode=linuxMode(station);
 if(!mode||kind==='inventory')return null;
 if(kind==='toast'||kind==='agent-fullscreen')return mode==='headless'?'Агент Linux запущен без окна':null;
 return kind==='center'?'Блокировка ввода недоступна на Linux':'Эта команда недоступна на Linux';
}
