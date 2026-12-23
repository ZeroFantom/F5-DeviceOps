import {createContext,useContext,useEffect,useMemo,useState} from 'react';
import type {ReactNode} from 'react';
import type {Session} from './api';

type Hint='FleetChanged'|'EventsChanged';
type Listener=(hint:Hint)=>void;
interface Bus {subscribe:(fn:Listener)=>()=>void;connected:boolean}
const Context=createContext<Bus>({subscribe:()=>()=>{},connected:false});
const separator='\x1e';

// SignalR JSON transport, matching the existing server protocol. No token in URL,
// no CDN or external service. REST is still authoritative for commands and data.
class RealtimeConnection {
 private socket:WebSocket|null=null;
 private stopped=false;
 private retry=2000;
 private reconnect:number|undefined;
 private heartbeat:number|undefined;
 constructor(private token:string,private event:Listener,private status:(ready:boolean)=>void){this.connect();}
 private schedule(){if(this.stopped)return;window.clearTimeout(this.reconnect);this.reconnect=window.setTimeout(()=>this.connect(),this.retry+Math.floor(Math.random()*1000));this.retry=Math.min(60000,this.retry*2);}
 private connect(){
  if(this.stopped||this.socket)return;
  let ws:WebSocket;
  try{ws=new WebSocket((location.protocol==='https:'?'wss:':'ws:')+'//'+location.host+'/hubs/f5');}catch{this.schedule();return;}
  this.socket=ws;let handshake=false,ready=false,closing=false,buffer='',last=Date.now();
  const valid=()=>!this.stopped&&this.socket===ws&&!closing;
  const send=(value:object)=>{if(valid()&&ws.readyState===WebSocket.OPEN)ws.send(JSON.stringify(value)+separator);};
  const close=()=>{if(closing)return;closing=true;try{ws.close();}catch{}};
  this.heartbeat=window.setInterval(()=>{if(!valid())return;if(Date.now()-last>(ready?45000:10000)){close();return;}if(handshake)send({type:6});},5000);
  ws.onopen=()=>send({protocol:'json',version:1});
  ws.onmessage=e=>{
   if(!valid())return;last=Date.now();if(typeof e.data!=='string'){close();return;}
   buffer+=e.data;if(buffer.length>65536){close();return;}
   let end:number;
   while(valid()&&(end=buffer.indexOf(separator))>=0){
    const raw=buffer.slice(0,end);buffer=buffer.slice(end+1);
    let msg:Record<string,unknown>;try{const value:unknown=JSON.parse(raw);if(!value||typeof value!=='object'||Array.isArray(value))throw Error();msg=value as Record<string,unknown>;}catch{close();return;}
    if(!handshake){if(msg.error||msg.type!==undefined){close();return;}handshake=true;send({type:1,invocationId:'subscribe',target:'SubscribeAdmin',arguments:[this.token]});continue;}
    if(msg.type===3&&msg.invocationId==='subscribe'){
     if(ready||msg.error||msg.result!==true){close();return;}ready=true;this.retry=2000;this.status(true);this.event('FleetChanged');this.event('EventsChanged');
    }else if(msg.type===1&&ready&&(msg.target==='FleetChanged'||msg.target==='EventsChanged'))this.event(msg.target);
    else if(msg.type===7){close();return;}
   }
  };
  ws.onerror=close;
  ws.onclose=()=>{closing=true;if(this.socket!==ws)return;window.clearInterval(this.heartbeat);this.socket=null;this.status(false);this.schedule();};
 }
 stop(){this.stopped=true;this.token='';window.clearTimeout(this.reconnect);window.clearInterval(this.heartbeat);const ws=this.socket;this.socket=null;try{ws?.close();}catch{}}
}
export function RealtimeProvider({session,children}:{session:Session|null;children:ReactNode}){
 const [connected,setConnected]=useState(false),listeners=useMemo(()=>new Set<Listener>(),[]);
 const subscribe=useMemo(()=> (fn:Listener)=>{listeners.add(fn);return()=>{listeners.delete(fn);};},[listeners]);
 useEffect(()=>{setConnected(false);if(!session)return;let disposed=false;
  const connection=new RealtimeConnection(session.token,hint=>{if(!disposed)for(const fn of [...listeners])fn(hint);},ready=>{if(!disposed)setConnected(ready);});
  return()=>{disposed=true;connection.stop();};
 },[session,listeners]);
 const value=useMemo(()=>({subscribe,connected}),[subscribe,connected]);
 return <Context.Provider value={value}>{children}</Context.Provider>;
}
export const useRealtime=()=>useContext(Context);
export function RealtimeStatus(){const {connected}=useRealtime();return <span className={'transport-status '+(connected?'online':'muted')} role="status" title={connected?'Сервер на связи':'Переподключение к серверу'}>{connected?'SignalR · в сети':'HTTP · резервный режим'}</span>;}
