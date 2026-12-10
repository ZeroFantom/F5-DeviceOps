// Production executable, isolated local data, no fixture flag in the server.
// A clean or corrupt installation must never expose the administrative API.
import assert from 'node:assert/strict';
import {mkdtemp,rm,writeFile,readFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join,resolve,dirname} from 'node:path';
import {randomBytes} from 'node:crypto';
import {spawn} from 'node:child_process';
import {once} from 'node:events';
import {createServer} from 'node:net';
import {initializedFixture} from './initialized_fixture.mjs';
const exe=resolve(process.argv[2]||'out/server/F5.Server.exe');
const root=await mkdtemp(join(tmpdir(),'f5-initialization-gate-'));
const key=randomBytes(32).toString('hex');
const socket=createServer();socket.listen(0,'127.0.0.1');await once(socket,'listening');const port=socket.address().port;await new Promise(r=>socket.close(r));
const base='http://127.0.0.1:'+port, delay=ms=>new Promise(r=>setTimeout(r,ms));
let child;
async function start(expected){
 child=spawn(exe,['--urls',base],{cwd:dirname(exe),env:{...process.env,F5_DATA_DIR:root,F5_ADMIN_KEY:key,F5_VENDOR_CATALOG:'false',F5_LAN_DISCOVERY:'false',F5_NETWORK_GEO:'false',Logging__LogLevel__Default:'Warning'},stdio:['ignore','inherit','inherit']});
 let failure;child.on('error',e=>failure=e);
 for(let i=0;i<80;i++){if(failure)throw failure;if(child.exitCode!==null)throw Error('server exited');try{const r=await fetch(base+'/api/health',{signal:AbortSignal.timeout(1000)});if(expected===503&&r.status===503)return;if(r.ok&&(await r.json()).status===expected)return;}catch{}await delay(250);}throw Error('health state not reached: '+expected);
}
async function stop(){if(!child)return;const p=child;child=null;if(p.exitCode!==null||p.signalCode!==null)return;const done=once(p,'exit');p.kill();await done;}
async function expect(path,status,method='GET',body){const r=await fetch(base+path,{method,headers:{Authorization:'Bearer '+key,...(body===undefined?{}:{'Content-Type':'application/json',Origin:base})},body:body===undefined?undefined:JSON.stringify(body),redirect:'manual',signal:AbortSignal.timeout(5000)});assert.equal(r.status,status,method+' '+path);return r;}
try{
 await start('initialization-required');
 for(const path of ['/api/v1/admin/agents','/api/v1/admin/session','/api/v1/agent/'+'a'.repeat(32)+'/software','/api/openapi.json','/hubs/f5','/react/index.html','/openapi.json','/unknown'])await expect(path,503);
 await expect('/api/v1/auth/session',503,'POST',{login:'fixture',password:'Fixture-password-123'});
 await expect('/api/v1/admin/session',503,'POST');
 await expect('/api/v1/agent/'+'a'.repeat(32)+'/heartbeat',503,'POST',{});
 await expect('/api/v1/service/'+'a'.repeat(32)+'/heartbeat',503,'POST',{});
 await expect('/api/bootstrap/hello',503,'POST',{});
 assert.equal((await expect('/',302)).headers.get('location'),'/setup');
 const page=await expect('/setup',200);assert((await page.text()).includes('id="root"'));
 await expect('/api/v1/setup/state',401);
 await expect('/api/v1/setup/session',401,'POST',{code:'0'.repeat(32)});
 await stop();
 const receipt=join(root,'server-initialization.json');
 await writeFile(receipt,'{}',{flag:'wx'});
 await start(503);
 await expect('/setup',503);await expect('/api/v1/setup/state',503);await expect('/api/v1/admin/agents',503);
 // Deleting a damaged receipt while the process is running must not turn it into a fresh setup.
 await rm(receipt);
 await delay(1200);
 await expect('/api/health',503);await expect('/setup',503);
 await expect('/api/v1/setup/session',503,'POST',{code:'0'.repeat(32)});
 await expect('/api/v1/admin/agents',503);
 await stop();
 // Test fixture only: normal operational tests require an already-completed installation.
 try{const rows=JSON.parse(await readFile(join(root,'admin-accounts.json'),'utf8'));assert.deepEqual(rows,[]);await rm(join(root,'admin-accounts.json'));}catch(e){if(e.code!=='ENOENT')throw e;}
 await initializedFixture(root,'LAB');await start('ok');
 await expect('/setup',404);await expect('/api/v1/setup/state',404);await expect('/api/v1/setup/session',404,'POST',{code:'0'.repeat(32)});
 await expect('/api/v1/admin/agents',200);await expect('/',200);
 console.log('PASS: production first-run gate, local wizard, emergency key refusal, corrupt receipt and ready routing');
}finally{await stop();await rm(root,{recursive:true,force:true});}
