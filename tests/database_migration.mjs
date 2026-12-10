// Isolated real-server test. Requires a built executable; no client operations are executed.
import assert from 'node:assert/strict';
import {initializedFixture} from './initialized_fixture.mjs';
import {mkdtemp, mkdir, writeFile, readFile, rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join,resolve,dirname} from 'node:path';
import {createHash,randomBytes,randomUUID} from 'node:crypto';
import {spawn} from 'node:child_process';
import {once} from 'node:events';
const exe=resolve(process.argv[2]||'out/server/F5.Server.exe');
const root=await mkdtemp(join(tmpdir(),'f5-db-test-'));
const id=randomUUID().replaceAll('-',''), token=randomBytes(32).toString('hex'), serviceToken=randomBytes(32).toString('hex'), key=randomBytes(32).toString('hex');
const hash=s=>createHash('sha256').update(s).digest('hex').toUpperCase(), now=new Date().toISOString();
const eventId=randomUUID().replaceAll('-','');
const port=5289,base=`http://127.0.0.1:${port}`;
let child;
const sleep=ms=>new Promise(r=>setTimeout(r,ms));
async function call(path,method='GET',auth=key,body){const r=await fetch(base+'/api/v1/'+path,{method,headers:{Authorization:'Bearer '+auth,...(body===undefined?{}:{'Content-Type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body)});assert(r.ok,`${method} ${path}: ${r.status}`);const text=await r.text();return text?JSON.parse(text):null;}
async function put(path,data){await writeFile(join(root,path),JSON.stringify(data));}
async function start(){child=spawn(exe,['--urls',base],{cwd:dirname(exe),env:{...process.env,F5_DATA_DIR:root,F5_ADMIN_KEY:key,F5_LAN_DISCOVERY:'false',F5_VENDOR_CATALOG:'false'},stdio:'inherit'});let failed;child.on('error',e=>failed=e);for(let i=0;i<60;i++){if(failed)throw failed;if(child.exitCode!==null)throw Error('server exited');try{if((await (await fetch(base+'/api/health')).json()).status==='ok')return;}catch{}await sleep(250);}throw Error('server start timeout');}
async function stop(){if(!child)return;const p=child;child=null;if(p.exitCode!==null||p.signalCode!==null)return;const exited=once(p,'exit');p.kill();await exited;}
try{
 await initializedFixture(root,'LAB');
 for(const name of ['hardware','events','software'])await mkdir(join(root,name));
 const agent={Id:id,Name:'MIGRATION-PC',Club:'LAB',TokenHash:hash(token),ServiceTokenHash:hash(serviceToken),LastSeen:null,Snapshot:null,Jobs:[]};
 await put('agents.json',[agent]);
 await put(`hardware/${id}.json`,{Latest:null,History:[{At:now,CpuLoad:10,CpuTemperature:null,RamLoad:30,GpuLoad:null,GpuTemperature:null}]});
 await put(`events/${id}.json`,[...Array.from({length:249},(_,i)=>({Id:randomUUID().replaceAll('-',''),At:new Date(Date.parse(now)-(250-i)*1000).toISOString(),Source:'agent',Code:'fixture-'+i,JobId:null,Received:new Date(Date.parse(now)-(250-i)*1000).toISOString()})),{Id:eventId,At:now,Source:'agent',Code:'fixture',JobId:null,Received:now}]);
 await put(`software/${id}.json`,{At:now,Components:[],Games:[{Name:'Fixture Game',Launcher:'Steam',Drive:'D:'}],Notes:[]});
 await put('software-baselines.json',{msi:'1.2.3'});
 const original=await readFile(join(root,'agents.json'),'utf8');
 await start();
 assert.equal((await call('admin/agents'))[0].id,id);
 assert.equal((await call('admin/server-club')).name,'LAB');
 assert.equal((await call(`admin/agents/${id}/hardware`)).history[0].cpuLoad,10);
 const legacyEvents=await call(`admin/agents/${id}/events`);
 assert.equal(legacyEvents[0].id,eventId);assert.equal(legacyEvents.length,200);
 const allEvents=await call(`admin/agents/${id}/events?limit=2000`);
 assert.equal(allEvents.length,250);assert.equal(allEvents.at(-1).code,'fixture-0');
 assert.equal((await call(`admin/agents/${id}/events?limit=1`)).length,1);
 assert.equal((await call(`admin/agents/${id}/events?limit=999999`)).length,250);
 assert.equal((await call(`admin/agents/${id}/software`)).sample.games[0].name,'Fixture Game');
 assert.equal((await call('admin/software/baselines')).msi,'1.2.3');
 await call(`agent/${id}/heartbeat`,'POST',token,{snapshot:{machine:'LAB',os:'Windows',devices:[],agentVersion:'0.8.2'}});
 await call(`service/${id}/heartbeat`,'POST',serviceToken,{version:'0.8.2'});
 const job=await call(`admin/agents/${id}/jobs/inventory`,'POST');
 assert.equal((await call(`agent/${id}/heartbeat`,'POST',token,{snapshot:null})).job.id,job.id);
 await stop();await start();
 assert.equal((await call(`agent/${id}/heartbeat`,'POST',token,{snapshot:null})).job.id,job.id);
 await call(`agent/${id}/jobs/${job.id}/result`,'POST',token,{state:'completed',summary:'fixture'});
 await call(`admin/agents/${id}`,'DELETE');
 await stop();await start();assert.equal((await call('admin/agents')).length,0);
 assert.equal(await readFile(join(root,'agents.json'),'utf8'),original);
 console.log('PASS: transactional legacy migration, token/job continuity, restart and no reimport after deletion');
}finally{await stop();await rm(root,{recursive:true,force:true});}
