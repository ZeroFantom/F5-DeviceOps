// Display hints only. The Linux client always enforces the supported operations locally.
interface StationOs {snapshot?:{os?:string}|null}
export function linuxMode(station?:StationOs){
 const os=station?.snapshot?.os;
 if(!os?.includes(' · Linux '))return null;
 return os.endsWith(' · без окна')?'headless':'desktop';
}
export function linuxIssue(station:StationOs,kind:string){
 const mode=linuxMode(station);
 if(!mode||kind==='inventory')return null;
 if(kind==='toast'||kind==='agent-fullscreen')return mode==='headless'?'Агент Linux запущен без окна':null;
 return kind==='center'?'Блокировка ввода недоступна на Linux':'Эта команда недоступна на Linux';
}
