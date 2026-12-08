// Real server data exclusion and offline backup test. No production data.
import assert from 'node:assert/strict';
import {mkdtemp,rm,readdir,readFile,stat} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join,resolve,dirname} from 'node:path';
import {randomBytes} from 'node:crypto';
import {spawn} from 'node:child_process';
import {once} from 'node:events';
import {createServer} from 'node:net';
const exe=resolve(process.argv[2]||'out/server/F5.Server.exe');
const root=await mkdtemp(join(tmpdir(),'f5-server-backup-'));
const key=randomBytes(32).toString('hex');
const listener=createServer();listener.listen(0,'127.0.0.1');await once(listener,'listening');const port=listener.address().port;await new Promise(r=>listener.close(r));
const base='http://127.0.0.1:'+port, sleep=ms=>new Promise(r=>setTimeout(r,ms));
let child;
const env=data=>({...process.env,F5_DATA_DIR:data,F5_ADMIN_KEY:key,F5_VENDOR_CATALOG:'false',F5_LAN_DISCOVERY:'false'});
async function start(data){
 child=spawn(exe,['--urls',base],{cwd:dirname(exe),env:env(data),stdio:'inherit'});
 for(let i=0;i<80;i++){if(child.exitCode!==null)throw Error('server exited');try{if((await (await fetch(base+'/api/health',{signal:AbortSignal.timeout(1000)})).json()).status==='ok')return;}catch{}await sleep(250);}throw Error('startup timeout');
}
async function stop(){if(!child)return;const p=child;child=null;if(p.exitCode!==null||p.signalCode!==null)return;const done=once(p,'exit');p.kill();await done;}
async function backup(){const p=spawn(exe,['--backup-data'],{cwd:dirname(exe),env:env(root),stdio:'inherit'});const [code]=await once(p,'exit');return code;}
async function call(path,method='GET',body){const r=await fetch(base+'/api/v1/admin/'+path,{method,signal:AbortSignal.timeout(5000),headers:{Authorization:'Bearer '+key,'Content-Type':'application/json'},body:body===undefined?undefined:JSON.stringify(body)});assert(r.ok,path+' '+r.status);return r.json();}
try{
 await start(root);await call('server-club','POST',{name:'BACKUP-LAB',confirm:true});const pc=await call('agents','POST',{name:'Backup PC',club:'BACKUP-LAB'});
 assert.notEqual(await backup(),0,'live backup was allowed');
 await stop();assert.equal(await backup(),0);
 const folder=join(root,'.backups');const dirs=await readdir(folder);assert.equal(dirs.length,1);
 const snapshot=join(folder,dirs[0]);assert((await stat(join(snapshot,'.backup-complete.json'))).isFile());assert((await stat(join(snapshot,'deviceops.sqlite3'))).size>0);
 assert(!(await readdir(snapshot)).includes('.server-instance.lock'));
 await start(snapshot);assert.equal((await call('server-club')).name,'BACKUP-LAB');assert.equal((await call('agents'))[0].id,pc.id);
 console.log('PASS: offline SQLite backup, running instance refusal and restored registration in isolated data directory');
}finally{await stop();await rm(root,{recursive:true,force:true});}
