import {checkResponse} from './openapi_response.mjs';
// Isolated synthetic fleet. Never connects to real PCs or executes maintenance commands.
// Usage: node tests/api_load.mjs out/server/F5.Server.exe
import assert from 'node:assert/strict';
import {initializedFixture} from './initialized_fixture.mjs';
import {mkdtemp,rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join,resolve,dirname} from 'node:path';
import {randomBytes} from 'node:crypto';
import {spawn} from 'node:child_process';
import {once} from 'node:events';
import {createServer} from 'node:net';
const exe=resolve(process.argv[2]||'out/server/F5.Server.exe');
const root=await mkdtemp(join(tmpdir(),'f5-api-load-'));
const key=randomBytes(32).toString('hex');
const listener=createServer();listener.listen(0,'127.0.0.1');await once(listener,'listening');const port=listener.address().port;await new Promise(r=>listener.close(r));
const base=`http://127.0.0.1:${port}`;
const sleep=ms=>new Promise(r=>setTimeout(r,ms));
const samples={};
async function call(path,method='GET',auth=key,body,metric){const start=performance.now();const r=await fetch(base+'/api/v1/'+path,{method,signal:AbortSignal.timeout(20000),headers:{Authorization:'Bearer '+auth,...(body===undefined?{}:{'Content-Type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body)});const text=await r.text();assert(r.ok,`${method} ${path}: ${r.status}`);if(metric)(samples[metric]??=[]).push(performance.now()-start);return text?JSON.parse(text):null;}
async function pool(items,n,work){let i=0;await Promise.all(Array.from({length:Math.min(n,items.length)},async()=>{while(i<items.length){const j=i++;await work(items[j],j);}}));}
await initializedFixture(root,'LAB');
const child=spawn(exe,['--urls',base],{cwd:dirname(exe),env:{...process.env,F5_DATA_DIR:root,F5_ADMIN_KEY:key,F5_LAN_DISCOVERY:'false',F5_VENDOR_CATALOG:'false',Logging__LogLevel__Default:'Warning'},stdio:['ignore','inherit','inherit']});
let launchError;child.on('error',e=>launchError=e);
try{
 let ready=false;for(let i=0;i<80;i++){if(launchError)throw launchError;if(child.exitCode!==null)throw Error('server exited');try{ready=(await (await fetch(base+'/api/health',{signal:AbortSignal.timeout(1000)})).json()).status==='ok';if(ready)break;}catch{}await sleep(250);}assert(ready,'startup timeout');
 await call('admin/server-club','POST',key,{name:'SYNTHETIC',confirm:true});
 const count=100;const pcs=await call('admin/deployment/enroll','POST',key,Array.from({length:count},(_,i)=>({machine:`LAB-${i}`,name:`LAB-${i}`,club:'SYNTHETIC'})));assert.equal(pcs.length,count);checkResponse('post','/api/v1/admin/deployment/enroll',pcs);
 const start=performance.now();
 for(let round=0;round<4;round++){
   await pool(pcs,12,async(pc,i)=>{
     const snapshot=round===0?{machine:`LAB-${i}`,os:'Windows fixture',devices:[],agentVersion:'0.9.2'}:null;
     const a=await call(`agent/${pc.id}/heartbeat`,'POST',pc.token,{snapshot},'agentHeartbeat');assert.equal(a.job,null);
     const b=await call(`service/${pc.id}/heartbeat`,'POST',pc.serviceToken,{version:'0.9.2',automationReady:false},'serviceHeartbeat');assert.equal(b.job,null);
     if(round===0)await call(`service/${pc.id}/hardware`,'POST',pc.serviceToken,{cpu:'Fixture',cpuLoad:20,ramTotal:16000000000,ramFree:8000000000,gpus:[],disks:[],volumes:[],warnings:[]},'hardware');
   });
   const view=await call('admin/agents','GET',key,undefined,'fleet');assert.equal(view.length,count);checkResponse('get','/api/v1/admin/agents',view);assert(view.every(a=>a.online&&a.serviceOnline));
 }
 const stats=Object.fromEntries(Object.entries(samples).map(([k,v])=>{v.sort((a,b)=>a-b);return [k,{count:v.length,p50Ms:+v[Math.floor(v.length*.5)].toFixed(2),p95Ms:+v[Math.floor((v.length-1)*.95)].toFixed(2),maxMs:+v.at(-1).toFixed(2)}];}));
 console.log(JSON.stringify({pcs:count,elapsedMs:Math.round(performance.now()-start),stats},null,2));
 console.log('PASS: synthetic fleet, concurrent heartbeats, telemetry, online status');
}finally{if(child.pid&&child.exitCode===null&&child.signalCode===null){const exited=once(child,'exit');child.kill();await exited;}await rm(root,{recursive:true,force:true});}
