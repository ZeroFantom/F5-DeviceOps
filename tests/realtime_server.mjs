// Run only against an isolated F5 test server; does not execute PC operations.
import assert from 'node:assert/strict';
const base=process.env.F5_TEST_URL||'http://127.0.0.1:5275',key=process.env.F5_ADMIN_KEY;
if(!key)throw Error('F5_ADMIN_KEY required');
async function call(path,method='GET',token=key,body){const r=await fetch(base+'/api/v1/'+path,{method,headers:{Authorization:'Bearer '+token,...(body===undefined?{}:{'Content-Type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body)});if(!r.ok)throw Error(`${path}: HTTP ${r.status}`);const text=await r.text();return text?JSON.parse(text):null;}
const delay=ms=>new Promise(r=>setTimeout(r,ms));
const sockets=[];const ids=[];
async function connect(method,args){const ws=new WebSocket(base.replace(/^http/,'ws')+'/hubs/f5');sockets.push(ws);const events=[];Object.defineProperty(events,"socket",{value:ws});let buffer='',handshake=false,ready=false;
 await new Promise((resolve,reject)=>{const timeout=setTimeout(()=>reject(Error('Subscription timeout')),5000);const fail=e=>{clearTimeout(timeout);reject(e);};const send=x=>ws.send(JSON.stringify(x)+'\x1e');ws.addEventListener('open',()=>send({protocol:'json',version:1}));ws.addEventListener('error',()=>fail(Error('WebSocket error')));ws.addEventListener('close',()=>{if(!ready)fail(Error('WebSocket closed'));});ws.addEventListener('message',e=>{buffer+=e.data;let n;while((n=buffer.indexOf('\x1e'))>=0){const m=JSON.parse(buffer.slice(0,n));buffer=buffer.slice(n+1);if(!handshake){if(m.error){fail(Error(m.error));return;}handshake=true;send({type:1,invocationId:'1',target:method,arguments:args});}else if(m.type===3&&m.invocationId==='1'){if(m.result!==true){fail(Error('Subscription refused'));return;}ready=true;clearTimeout(timeout);resolve();}else if(m.type===1)events.push(m.target);}});});return events;}
async function wait(events,name){for(let i=0;i<60;i++){if(events.includes(name))return;await delay(100);}throw Error('Missing notification '+name);}
try{
 const pc=await call('admin/agents','POST',key,{name:'SIGNALR-'+Date.now(),club:'LAB'});ids.push(pc.id);
 const a=await connect('SubscribePc',[pc.id,pc.token,false]);const s=await connect('SubscribePc',[pc.id,pc.serviceToken,true]);const ui=await connect('SubscribeAdmin',[key]);const relay=await connect('SubscribeRelay',[pc.id,pc.serviceToken]);
 await assert.rejects(connect('SubscribePc',[pc.id,pc.token,true]));await assert.rejects(connect('SubscribeRelay',[pc.id,pc.token]));
 await call(`agent/${pc.id}/heartbeat`,'POST',pc.token,{snapshot:{machine:'LAB',os:'Windows',devices:[],agentVersion:'0.8.2'}});
 await call(`service/${pc.id}/heartbeat`,'POST',pc.serviceToken,{version:'0.8.2'});
 await delay(700);ui.length=0;
 const job=await call(`admin/agents/${pc.id}/jobs/inventory`,'POST');await wait(a,'JobAvailable');await wait(ui,'FleetChanged');assert(!s.includes('JobAvailable'));await wait(relay,'JobAvailable');relay.length=0;
 let delivered=await call(`agent/${pc.id}/heartbeat`,'POST',pc.token,{snapshot:null});assert.equal(delivered.job.id,job.id);
 await call(`agent/${pc.id}/jobs/${job.id}/result`,'POST',pc.token,{state:'completed',summary:'test only'});
 a.length=0;const batch=await call('admin/jobs/batch','POST',key,{agentIds:[pc.id],kind:'browser-normal'});assert.equal(batch[0].status,'queued');await wait(s,'JobAvailable');assert(!a.includes('JobAvailable'));await wait(relay,'JobAvailable');
 await call('admin/agents/'+pc.id,'DELETE');
 ids.splice(ids.indexOf(pc.id),1);
 for(let i=0;i<100&&[a,s,relay].some(x=>x.socket.readyState!==WebSocket.CLOSED);i++)await delay(100);
 for(const x of [a,s,relay])assert.equal(x.socket.readyState,WebSocket.CLOSED,'revoked station connection remains open');
 assert.equal(ui.socket.readyState,WebSocket.OPEN,'unrelated admin disconnected');
 await assert.rejects(connect('SubscribePc',[pc.id,pc.token,false]));
 await assert.rejects(connect('SubscribeRelay',[pc.id,pc.serviceToken]));
 console.log('PASS: SignalR subscriptions, role isolation, wake hints, REST delivery and station revocation');
}finally{for(const ws of sockets)ws.close();for(const id of ids)await call('admin/agents/'+id,'DELETE').catch(()=>{});}
