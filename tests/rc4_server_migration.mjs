// Real published RC4 -> current build -> restored RC4. Synthetic isolated data only.
import assert from 'node:assert/strict';
import {initializedFixture,staffFixture} from './initialized_fixture.mjs';
import {mkdtemp,rm,readdir,readFile,stat} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join,resolve,dirname} from 'node:path';
import {randomBytes,randomUUID} from 'node:crypto';
import {spawn} from 'node:child_process';
import {once} from 'node:events';
import {createServer} from 'node:net';
assert.equal(process.argv.length,4,'Pass old and new executable paths');
const old=resolve(process.argv[2]),current=resolve(process.argv[3]);
assert.notEqual(old,current);
const root=await mkdtemp(join(tmpdir(),'f5-rc4-upgrade-'));
const key=randomBytes(32).toString('hex'),uuid=()=>randomUUID().replaceAll('-','');
const listener=createServer();listener.listen(0,'127.0.0.1');await once(listener,'listening');const port=listener.address().port;await new Promise(r=>listener.close(r));
const base='http://127.0.0.1:'+port,sleep=ms=>new Promise(r=>setTimeout(r,ms));
let child;
const env=data=>({...process.env,F5_DATA_DIR:data,F5_ADMIN_KEY:key,F5_VENDOR_CATALOG:'false',F5_LAN_DISCOVERY:'false',F5_NETWORK_GEO:'false',F5_ROUTEROS_URL:'',F5_ROUTEROS_USER:'',F5_ROUTEROS_PASSWORD:'',F5_NAS_PASSWORD:'',F5_SCENARIO_AI_MODEL:'',Logging__LogLevel__Default:'Warning'});
async function start(exe,data,expected='ok'){
 child=spawn(exe,['--urls',base],{cwd:dirname(exe),env:env(data),stdio:'inherit'});
 let failure;child.on('error',e=>failure=e);
 for(let i=0;i<100;i++){if(failure)throw failure;if(child.exitCode!==null)throw Error('server exited');try{const health=await (await fetch(base+'/api/health',{signal:AbortSignal.timeout(1000)})).json();if(health.status===expected)return health;}catch{}await sleep(250);}
 throw Error('server startup timeout');
}
async function stop(){if(!child)return;const p=child;child=null;if(p.exitCode!==null||p.signalCode!==null||!p.pid)return;const done=once(p,'exit');p.kill();await done;}
async function call(path,method='GET',body,token=key,status=200){
 const r=await fetch(base+'/api/v1/'+path,{method,signal:AbortSignal.timeout(10000),headers:{Authorization:'Bearer '+token,'Content-Type':'application/json'},body:body===undefined?undefined:JSON.stringify(body)});
 assert.equal(r.status,status,method+' '+path);const text=await r.text();return text?JSON.parse(text):null;
}
const admin=(path,method,body,status)=>call('admin/'+path,method,body,key,status);
const agent=(pc,body,token=pc.token,status=200)=>call('agent/'+pc.id+'/heartbeat','POST',body,token,status);
const service=pc=>call('service/'+pc.id+'/heartbeat','POST',{version:'1.0.0'},pc.serviceToken);
async function backup(){
 const p=spawn(current,['--backup-data'],{cwd:dirname(current),env:env(root),stdio:'inherit'});
 const [code]=await once(p,'exit');assert.equal(code,0,'offline backup failed');
}
try{
 assert.equal((await start(old,root)).version,'1.0.0');
 await admin('server-club','POST',{name:'MIGRATION-LAB',confirm:true});
 const pc=await admin('agents','POST',{name:'RC4-01',club:'MIGRATION-LAB'});
 const other=await admin('agents','POST',{name:'RC4-02',club:'MIGRATION-LAB'});
 const groups=await admin('station-groups');
 const group={id:uuid(),name:'VIP',club:'MIGRATION-LAB',agentIds:[pc.id,other.id]};
 const saved=await admin('station-groups','POST',{confirm:true,revision:groups.revision,groups:[group]});
 const policy=await admin('website-rules');
 const rule={id:uuid(),name:'Fixture',domains:['example.org'],enabled:true,agentIds:[pc.id]};
 const rules=await admin('website-rules','POST',{confirm:true,revision:policy.revision,categories:[rule]});
 assert.deepEqual((await service(pc)).websitePolicy.domains,['example.org']);
 await agent(pc,{snapshot:null});
 const job=await admin('agents/'+pc.id+'/jobs/inventory','POST');
 await stop();
 // New backup utility reads the actual database produced by the published release.
 await backup();
 const folder=join(root,'.backups'),dirs=await readdir(folder);assert.equal(dirs.length,1);
 const snapshot=join(folder,dirs[0]);assert((await stat(join(snapshot,'.backup-complete.json'))).isFile());
 const before=await readFile(join(snapshot,'deviceops.sqlite3'));
 // Migrated RC4 data without a receipt must not grant normal access.
 await start(current,root,'initialization-required');
 await admin('agents','GET',undefined,503);
 await admin('session','POST',undefined,503);
 await stop();
 // The rest of the migration test checks operational data using an offline synthetic fixture.
 // Do not overwrite any imported account: the RC4 test creates none.
 try{const existing=JSON.parse(await readFile(join(root,'admin-accounts.json'),'utf8'));assert.deepEqual(existing,[]);await rm(join(root,'admin-accounts.json'));}catch(e){if(e.code!=='ENOENT')throw e;}
 await initializedFixture(root,'MIGRATION-LAB');
 await start(current,root);
 assert.equal((await admin('server-club')).name,'MIGRATION-LAB');
 assert.deepEqual((await admin('agents')).map(x=>x.id).sort(),[pc.id,other.id].sort());
 const migrated=await admin('station-groups');
 assert.equal(migrated.revision,saved.revision);
 assert.deepEqual(migrated.groups,[{...group,tariffZone:null}]);
 assert.equal((await admin('website-rules')).revision,rules.revision);
 assert.deepEqual((await service(pc)).websitePolicy.domains,['example.org']);
 await agent(pc,{snapshot:null},other.token,401);
 assert.equal((await agent(pc,{snapshot:null})).job.id,job.id);
 await call('agent/'+pc.id+'/jobs/'+job.id+'/result','POST',{state:'completed',summary:'Migration fixture'},pc.token,200);
 const completed=(await admin('agents')).find(x=>x.id===pc.id).jobs.find(x=>x.id===job.id);
 assert.equal(completed.state,'completed');
 const updated=await admin('station-groups','POST',{confirm:true,revision:migrated.revision,groups:[{...group,tariffZone:'vip'}]});
 assert.equal(updated.groups[0].tariffZone,'vip');
 const creds={login:staffFixture.login,password:staffFixture.password};
 const account=(await admin('accounts')).find(x=>x.id===staffFixture.id);assert(account);
 assert.equal((await call('auth/session','POST',creds)).accountId,account.id);
 await stop();
 await start(current,root);
 assert.equal((await admin('station-groups')).groups[0].tariffZone,'vip');
 assert.equal((await call('auth/session','POST',creds)).accountId,account.id);
 await stop();
 assert.deepEqual(await readFile(join(snapshot,'deviceops.sqlite3')),before,'backup mutated before rollback');
 // Do not run old code over the migrated database. Roll back by opening the isolated pre-upgrade snapshot.
 assert.equal((await start(old,snapshot)).version,'1.0.0');
 assert.equal((await admin('server-club')).name,'MIGRATION-LAB');
 assert.deepEqual(await admin('station-groups'),saved);
 assert.deepEqual((await service(pc)).websitePolicy.domains,['example.org']);
 assert.equal((await agent(pc,{snapshot:null})).job.id,job.id);
 await stop();
 await start(current,root);
 assert.equal((await admin('station-groups')).groups[0].tariffZone,'vip','rollback changed upgraded data');
 console.log('PASS: published RC4 migration, agent/service tokens, job continuity, policies, tariff schema, mandatory setup gate, initialized account and isolated rollback');
}finally{await stop();await rm(root,{recursive:true,force:true});}
