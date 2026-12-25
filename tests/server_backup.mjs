// Real server data exclusion and offline backup test. No production data.
import assert from 'node:assert/strict';
import {initializedFixture,staffFixture} from './initialized_fixture.mjs';
import {mkdtemp,rm,readdir,readFile,stat,mkdir,writeFile,cp} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join,resolve,dirname} from 'node:path';
import {randomBytes,randomUUID,createHash} from 'node:crypto';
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
async function offline(data,...args){const p=spawn(exe,args,{cwd:dirname(exe),env:env(data),stdio:'inherit'});const [code]=await once(p,'exit');return code;}
async function keyed(data,secret,...args){
 const p=spawn(exe,args,{cwd:dirname(exe),env:env(data),stdio:['pipe','inherit','inherit']});
 p.stdin.on('error',()=>{});p.stdin.end(secret.toString('base64')+'\n');
 const [code]=await once(p,'exit');return code;
}
const backup=(data=root)=>offline(data,'--backup-data');
const verify=data=>offline(data,'--verify-backup');
const due=(data=root,hours='24')=>offline(data,'--backup-if-due',hours);
async function request(path,method='GET',body,token=key,status=200,guestToken=null){const r=await fetch(base+'/api/v1/'+path,{method,signal:AbortSignal.timeout(10000),headers:{Authorization:'Bearer '+token,...(guestToken?{'X-F5-Guest-Session':guestToken}:{}),'Content-Type':'application/json'},body:body===undefined?undefined:JSON.stringify(body)});assert.equal(r.status,status,path);const text=await r.text();return text?JSON.parse(text):null;}
const call=(path,method='GET',body,status=200)=>request('admin/'+path,method,body,key,status);
const uuid=()=>randomUUID().replaceAll('-','');
try{
 await initializedFixture(root,'BACKUP-LAB');
 await start(root);await call('server-club','POST',{name:'BACKUP-LAB',confirm:true});const pc=await call('agents','POST',{name:'Backup PC',club:'BACKUP-LAB'});
 const creds={login:staffFixture.login,password:staffFixture.password};
 const account=(await call('accounts')).find(x=>x.id===staffFixture.id);assert(account);
 const group={id:uuid(),name:'Backup VIP',club:'BACKUP-LAB',agentIds:[pc.id],tariffZone:'vip'};
 const groups=await call('station-groups');
 const groupState=await call('station-groups','POST',{revision:groups.revision,groups:[group],confirm:true});
 await call('guest-support/config','POST',{agentIds:[pc.id],enabled:true,confirmed:true},204);
 await call('guest-support/accounts','POST',{agentIds:[pc.id],enabled:true,confirmed:true},204);
 await call('guest-support/config','POST',{agentIds:[pc.id],enabled:false,confirmed:true},204);
 const guestCredentials={nick:'BackupGuest',password:'Fixture-'+uuid()};
 const guest=await request('agent/'+pc.id+'/guest-account/register','POST',guestCredentials,pc.token);
 const idea=await request('agent/'+pc.id+'/guest-ideas','POST',{text:'Backup fixture idea',confirmed:true},pc.token,200,guest.token);
 await call('guest-ideas/'+idea.id,'POST',{state:'planned',confirmed:true},204);
 const draft=await call('guest-scenario-drafts','POST',{key:uuid(),revision:0,dialog:'sound',days:7,steps:[{kind:'tab',name:'Запись'}]});
 const graph=await call('guest-scenario-graph-drafts','POST',{key:uuid(),revision:0,dialog:'sound',entry:'check',nodes:[{id:'check',kind:'condition',element:{kind:'tab',name:'Запись'}}],positions:[{nodeId:'check',x:200,y:300}]});
 const originalAccountFile=await readFile(join(root,'admin-accounts.json'));
 assert(!originalAccountFile.includes(creds.password),'plaintext password persisted');
 assert.notEqual(await backup(),0,'live backup was allowed');
 assert.notEqual(await due(),0,'scheduled live backup was allowed');
 await stop();
 const emptyClubFolder=join('club-files','0123456789ABCDEF','Обои','Пустая папка');
 await mkdir(join(root,emptyClubFolder),{recursive:true});
 const extraDir=join(root,'restore-test','nested');
 await mkdir(extraDir,{recursive:true});
 const large=randomBytes(1024*1024+57);
 await writeFile(join(extraDir,'large.bin'),large);
 await writeFile(join(extraDir,'empty.bin'),'');
 assert.equal(await backup(),0);
 const folder=join(root,'.backups');const dirs=await readdir(folder);assert.equal(dirs.length,1);
 const snapshot=join(folder,dirs[0]);assert((await stat(join(snapshot,'.backup-complete.json'))).isFile());assert((await stat(join(snapshot,'deviceops.sqlite3'))).size>0);
 assert(!(await readdir(snapshot)).includes('.server-instance.lock'));
 for(const name of ['server-initialization.json','admin-accounts.json','guest-accounts-enabled.json','guest-scenario-drafts.json','guest-scenario-graph-drafts.json']){
   assert.deepEqual(await readFile(join(snapshot,name)),await readFile(join(root,name)),name+' copied');
 }
 assert.equal(await verify(snapshot),0,'fresh snapshot failed verification');
 // Stage a verified backup into a new sibling of the live data directory.
 const stagingParent=await mkdtemp(join(tmpdir(),'f5-restore-staging-'));
 try{
   const archive=join(stagingParent,'snapshot.f5backup'),secret=randomBytes(32);
   assert.equal(await keyed(root,secret,'--export-encrypted-backup',snapshot,archive),0,'encrypted export failed');
   assert.equal(await keyed(root,secret,'--verify-encrypted-backup',archive),0,'encrypted verification failed');
   assert.notEqual(await keyed(root,randomBytes(32),'--verify-encrypted-backup',archive),0,'wrong key accepted');
   const encryptedBytes=await readFile(archive);
   assert(!encryptedBytes.includes(Buffer.from(guestCredentials.nick)),'guest nick exposed in ciphertext');
   assert.notEqual(await keyed(root,secret,'--export-encrypted-backup',snapshot,archive),0,'encrypted archive overwritten');
   assert.deepEqual(await readFile(archive),encryptedBytes);
   const restore=(input,dest,withKey=secret)=>keyed(root,withKey,'--stage-encrypted-backup',input,dest);
   const decrypted=join(stagingParent,'decrypted');
   const assertClean=async()=>{
     const names=await readdir(stagingParent);
     assert(!names.includes('rejected-archive')&&!names.some(n=>n.startsWith('.f5-restore-')),'incomplete restore left files');
   };
   const rejectedArchive=join(stagingParent,'rejected-archive');
   assert.notEqual(await restore(archive,rejectedArchive,randomBytes(32)),0,'wrong restore key accepted');
   await assertClean();
   assert.notEqual(await restore(archive,join(root,'restore')),0,'restored into live data');
   assert.notEqual(await restore(archive,archive),0,'overwrote input archive');
   assert.equal(await restore(archive,decrypted),0,'encrypted staging failed');
   assert.equal(await verify(decrypted),0,'restored inventory failed verification');
   assert.deepEqual(await readdir(join(decrypted,emptyClubFolder)),[],'encrypted restore lost empty club folder');
   for(const name of ['deviceops.sqlite3','.backup-complete.json','admin-accounts.json','guest-accounts-enabled.json','restore-test/nested/empty.bin','restore-test/nested/large.bin']){
     assert.deepEqual(await readFile(join(decrypted,name)),await readFile(join(snapshot,name)),name+' changed after decryption');
   }
   assert.notEqual(await restore(archive,decrypted),0,'existing decrypted snapshot overwritten');
   assert.equal(await verify(decrypted),0);
   assert.deepEqual(await readFile(archive),encryptedBytes);
   await assertClean();
   const broken=join(stagingParent,'broken.f5backup');
   const changed=Buffer.from(encryptedBytes);changed[changed.length-17]^=1;
   for(const bad of [changed,encryptedBytes.subarray(0,-1),Buffer.concat([encryptedBytes,Buffer.from([0])])]){
     await writeFile(broken,bad);
     assert.notEqual(await keyed(root,secret,'--verify-encrypted-backup',broken),0,'invalid encrypted archive accepted');
     assert.notEqual(await restore(broken,rejectedArchive),0,'damaged archive published');
     await assertClean();
   }
   const staged=join(stagingParent,'staged');
   assert.equal(await offline(root,'--stage-backup',snapshot,staged),0,'verified snapshot staging failed');
   assert.equal(await verify(staged),0,'staged snapshot failed verification');
   assert.deepEqual(await readdir(join(staged,emptyClubFolder)),[],'plain restore lost empty club folder');
   await rm(join(staged,emptyClubFolder),{recursive:true});
   assert.notEqual(await verify(staged),0,'missing club folder not detected');
   await mkdir(join(staged,emptyClubFolder));
   assert.deepEqual(await readFile(join(staged,'deviceops.sqlite3')),await readFile(join(snapshot,'deviceops.sqlite3')));
   assert.deepEqual(await readFile(join(staged,'.backup-complete.json')),await readFile(join(snapshot,'.backup-complete.json')),'staging changed the verified manifest');
   assert.equal(await verify(snapshot),0,'staging changed the source snapshot');
   assert(!(await readdir(staged)).some(name=>name.startsWith('.f5-sqlite-check-')),'private SQLite check directory was published');
   // A matching SHA-256 inventory alone does not establish that the database is readable.
   const invalidSnapshot=join(stagingParent,'invalid-sqlite');
   await cp(snapshot,invalidSnapshot,{recursive:true});
   const invalidDb=Buffer.from('not a SQLite database');
   await writeFile(join(invalidSnapshot,'deviceops.sqlite3'),invalidDb);
   const invalidMarker=join(invalidSnapshot,'.backup-complete.json');
   const invalidManifest=JSON.parse(await readFile(invalidMarker,'utf8'));
   const sidecars=['deviceops.sqlite3-wal','deviceops.sqlite3-shm','deviceops.sqlite3-journal'];
   for(const name of sidecars)await rm(join(invalidSnapshot,name),{force:true});
   invalidManifest.files=invalidManifest.files.filter(x=>!sidecars.includes(x.Path)).map(x=>x.Path==='deviceops.sqlite3'
     ?{...x,Bytes:invalidDb.length,Sha256:createHash('sha256').update(invalidDb).digest('hex').toUpperCase()}:x);
   await writeFile(invalidMarker,JSON.stringify(invalidManifest));
   assert.equal(await verify(invalidSnapshot),0,'invalid SQLite fixture inventory does not match');
   const invalidArchive=join(stagingParent,'invalid.f5backup');
   assert.equal(await keyed(root,secret,'--export-encrypted-backup',invalidSnapshot,invalidArchive),0);
   assert.notEqual(await restore(invalidArchive,rejectedArchive),0,'authenticated but invalid SQLite published');
   await assertClean();
   const invalidDestination=join(stagingParent,'invalid-destination');
   assert.notEqual(await offline(root,'--stage-backup',invalidSnapshot,invalidDestination),0,'unreadable SQLite staged despite matching hashes');
   assert(!(await readdir(stagingParent)).includes('invalid-destination'),'unreadable database published');
   assert(!(await readdir(stagingParent)).some(name=>name.startsWith('.f5-restore-')),'incomplete private staging directory remains');

   assert.notEqual(await offline(root,'--stage-backup',snapshot,staged),0,'existing destination overwritten');
   assert.notEqual(await offline(root,'--stage-backup',snapshot,join(root,'restore')),0,'live data subtree accepted');
   const damagedFile=join(snapshot,'admin-accounts.json'),originalBytes=await readFile(damagedFile);
   await writeFile(damagedFile,Buffer.concat([originalBytes,Buffer.from(' ')]));
   try{
     const rejected=join(stagingParent,'rejected');
     assert.notEqual(await offline(root,'--stage-backup',snapshot,rejected),0,'corrupt snapshot staged');
     assert(!(await readdir(stagingParent)).includes('rejected'),'invalid staging published');
   }finally{await writeFile(damagedFile,originalBytes);}
 }finally{await rm(stagingParent,{recursive:true,force:true});}
 const manifest=JSON.parse(await readFile(join(snapshot,'.backup-complete.json'),'utf8'));
 assert(manifest.files.some(x=>x.Path==='deviceops.sqlite3'&&x.Sha256.length===64));
 const checkedFile=join(snapshot,'admin-accounts.json'),original=await readFile(checkedFile);
 await writeFile(checkedFile,Buffer.concat([original,Buffer.from(' ')]));
 assert.notEqual(await verify(snapshot),0,'modified file accepted');
 await rm(checkedFile);assert.notEqual(await verify(snapshot),0,'missing file accepted');
 await writeFile(checkedFile,original);
 const extra=join(snapshot,'unexpected.fixture');await writeFile(extra,'unexpected');
 assert.notEqual(await verify(snapshot),0,'extra file accepted');await rm(extra);
 assert.equal(await verify(snapshot),0,'restored fixture failed verification');
 assert.equal(await due(),0,'fresh verified copy did not suppress backup');
 assert.equal((await readdir(folder)).length,1,'duplicate scheduled backup created');
 assert.notEqual(await due(root,'0'),0,'invalid schedule interval accepted');
 await writeFile(checkedFile,Buffer.concat([original,Buffer.from(' ')]));
 assert.equal(await due(),0,'damaged snapshot prevented fresh backup');
 assert.equal((await readdir(folder)).length,2,'damaged snapshot was not replaced by a new copy');
 assert.deepEqual(await readFile(checkedFile),Buffer.concat([original,Buffer.from(' ')]),'scheduled backup deleted or changed old copy');
 await writeFile(checkedFile,original);
 await start(snapshot);assert.equal((await call('server-club')).name,'BACKUP-LAB');assert.equal((await call('agents'))[0].id,pc.id);
 const login=await request('auth/session','POST',creds);
 assert.equal(login.accountId,account.id);
 assert.deepEqual(await call('station-groups'),groupState);
 const restoredGuest=(await call('guest-accounts')).find(g=>g.id===guest.profile.id);
 assert.equal(restoredGuest.nick,guestCredentials.nick);assert.equal(restoredGuest.session,null);
 const guestLogin=await request('agent/'+pc.id+'/guest-account/login','POST',guestCredentials,pc.token);
 assert.equal(guestLogin.profile.id,guest.profile.id);
 assert.equal((await call('guest-ideas')).find(x=>x.id===idea.id).state,'planned');
 assert.deepEqual((await call('guest-scenario-drafts')).find(x=>x.key===draft.key),draft);
 assert.deepEqual((await call('guest-scenario-graph-drafts')).find(x=>x.key===graph.key),graph);
 await request('agent/'+pc.id+'/heartbeat','POST',{snapshot:null},pc.token);
 await call('guest-scenario-drafts','POST',{key:draft.key,revision:draft.revision,dialog:'sound',days:7,name:'Restored edit',steps:draft.steps});
 await stop();
 const originalDrafts=JSON.parse(await readFile(join(root,'guest-scenario-drafts.json'),'utf8'));
 assert.equal(originalDrafts.find(x=>x.key===draft.key).revision,draft.revision,'restore must not mutate original');
 assert.deepEqual(await readFile(join(root,'admin-accounts.json')),originalAccountFile);
 // A corrupt database must not receive the completed marker.
 const damaged=join(root,'damaged-fixture');await mkdir(damaged);
 const invalid=Buffer.from('not a SQLite database');await writeFile(join(damaged,'deviceops.sqlite3'),invalid);
 assert.notEqual(await backup(damaged),0,'corrupt database backup accepted');
 assert.deepEqual(await readFile(join(damaged,'deviceops.sqlite3')),invalid,'source modified');
 const failed=join(damaged,'.backups');for(const name of await readdir(failed)){
   assert(!(await readdir(join(failed,name))).includes('.backup-complete.json'),'failed backup marked complete');
 }
 console.log('PASS: offline SQLite + JSON backup, live refusal, restored agent token, accounts, groups, ideas, linear and graph drafts, isolated edits');
}finally{await stop();await rm(root,{recursive:true,force:true});}
