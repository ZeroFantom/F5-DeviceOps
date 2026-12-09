'use strict';
// Minimal SignalR JSON/WebSocket notification client (no external CDN or npm runtime).
// Commands and data remain on the existing authenticated REST routes.
class F5Realtime {
  constructor(token, onEvent, onState, endpoint = null) {
    this.token=token; this.onEvent=onEvent; this.onState=onState;
    this.endpoint=endpoint; this.retry=2000; this.stopped=false; this.ready=false;
    this.connect();
  }
  connect(){
    if(this.stopped||this.ws)return;
    let ws;
    try{
      const url=this.endpoint||`${location.protocol==='https:'?'wss:':'ws:'}//${location.host}/hubs/f5`;
      ws=new WebSocket(url);this.ws=ws;
    }catch{this.schedule();return;}
    let handshake=false, buffer='', last=Date.now();
    const send=value=>{if(ws.readyState===WebSocket.OPEN)ws.send(JSON.stringify(value)+'\x1e');};
    let closing=false;
    const close=()=>{if(closing)return;closing=true;try{ws.close();}catch{}};
    const timer=setInterval(()=>{
      if(closing||this.stopped||this.ws!==ws)return;
      if(Date.now()-last>(this.ready?45000:10000)){close();return;}
      if(handshake)send({type:6});
    },5000);
    ws.onopen=()=>{if(!closing&&!this.stopped&&this.ws===ws)send({protocol:'json',version:1});};
    ws.onmessage=e=>{
      if(closing||this.stopped||this.ws!==ws)return;
      last=Date.now();if(typeof e.data!=='string'){close();return;}
      buffer+=e.data;if(buffer.length>65536){close();return;}
      let i;while((i=buffer.indexOf('\x1e'))!==-1){
        const raw=buffer.slice(0,i);buffer=buffer.slice(i+1);let msg;
        try{msg=JSON.parse(raw);}catch{close();return;}
        if(!msg||typeof msg!=='object'||Array.isArray(msg)){close();return;}
        if(!handshake){if(msg.error||msg.type!==undefined){close();return;}handshake=true;send({type:1,invocationId:'subscribe',target:'SubscribeAdmin',arguments:[this.token]});continue;}
        if(msg.type===3&&msg.invocationId==='subscribe'){
          if(this.ready||msg.result!==true||msg.error){close();return;}
          this.ready=true;this.retry=2000;this.onState(true);
          if(this.stopped||this.ws!==ws)return;
          this.onEvent('FleetChanged');
          if(!this.stopped&&this.ws===ws)this.onEvent('EventsChanged');
        }else if(msg.type===1&&this.ready&&['FleetChanged','EventsChanged'].includes(msg.target))this.onEvent(msg.target);
        else if(msg.type===7){close();return;}
      }
    };
    ws.onerror=close;
    ws.onclose=()=>{closing=true;clearInterval(timer);if(this.ws!==ws)return;this.ws=null;this.ready=false;this.onState(false);this.schedule();};
    this.cleanup=()=>clearInterval(timer);
  }
  schedule(){if(this.stopped)return;clearTimeout(this.reconnect);this.reconnect=setTimeout(()=>this.connect(),this.retry+Math.floor(Math.random()*1000));this.retry=Math.min(this.retry*2,60000);}
  stop(){this.stopped=true;this.ready=false;this.token='';clearTimeout(this.reconnect);this.cleanup?.();const ws=this.ws;this.ws=null;try{ws?.close();}catch{}this.onState(false);}
}
