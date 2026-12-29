// Isolated loopback API test: no actual desktop modification or network transfer to club PCs.
import assert from 'node:assert/strict';
import {testMaintenanceBatch} from './maintenance_batch.mjs';
import {createHash,randomBytes} from 'node:crypto';
const base=process.env.F5_TEST_URL||'http://127.0.0.1:5275', key=process.env.F5_ADMIN_KEY;
if(!key)throw Error('F5_ADMIN_KEY required');
async function call(path,method='GET',token=key,body,expected=200){
 const r=await fetch(base+'/api/v1/'+path,{method,headers:{Authorization:'Bearer '+token,...(body===undefined?{}:{'Content-Type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body),redirect:'error'});
 assert.equal(r.status,expected,path+' status');const t=await r.text();return t&&r.ok?JSON.parse(t):null;
}
await testMaintenanceBatch(call, key);
const peers=[];
async function create(name,club){
 const p=await call('admin/agents','POST',key,{name,club});peers.push(p);
 await call('admin/agents/admin-pin','POST',key,{agentIds:[p.id],pin:'654321'},204);
 await call('agent/'+p.id+'/heartbeat','POST',p.token,{snapshot:null,pinProtection:true,stationTools:true});
 p.session=(await call('agent/'+p.id+'/admin-pin/verify','POST',p.token,{pin:'654321'})).session;
 return p;
}
const work=(p,code=200)=>call('agent/'+p.id+'/desktop/work?shortcuts=1','GET',p.token,undefined,code);
const result=(p,body,code=204)=>call('agent/'+p.id+'/desktop/result','POST',p.token,body,code);
const tx=(p,op,body={},code=200,session=p.session)=>call('agent/'+p.id+'/transfer/'+op,'POST',p.token,{session,...body},code);
try{
 const a=await create('Layout-A','LAB'),b=await create('Layout-B','LAB'),c=await create('Layout-C','LAB'),d=await create('Layout-D','LAB');
 const browserKinds=['chrome-check','chrome-check-steam','chrome-check-discord','chrome-check-youtube'];
 const diagnose=(kind,color=null)=>call('admin/jobs/batch','POST',key,{agentIds:[c.id],kind,color},color?400:200);
 assert.equal((await diagnose('chrome-check'))[0].status,'old-agent');
 await diagnose('chrome-check','https://invalid.example/');
 const browserPoll=()=>call('agent/'+c.id+'/heartbeat','POST',c.token,{snapshot:{machine:'Layout-C',os:'Windows',devices:[],agentVersion:'1.4.10'},pinProtection:true,stationTools:true,remoteCommands:true});
 await browserPoll();
 for(const kind of browserKinds){
   assert.equal((await diagnose(kind))[0].status,'queued');
   const {job}=await browserPoll();assert.equal(job.kind,kind);assert.equal(job.origin,'admin-api');
   await call('agent/'+c.id+'/jobs/'+job.id+'/result','POST',c.token,{state:'completed',summary:'Fixture only'});
 }
 console.log('PASS: Chrome diagnostics on a current Agent, no URL or arbitrary input accepted');
 // Readiness is rechecked at dispatch. A stale service must never receive the queued installer.
 const serviceState=body=>call('service/'+d.id+'/heartbeat','POST',d.serviceToken,{version:'1.4.10',...body});
 const station=async p=>(await call('admin/agents')).find(row=>row.id===p.id);
 // Client preflight must not disclose raw digests to the dashboard or mask a local conflict.
 const network={combinedNetworkReady:true,clubNetworkInstallers:true,fixesReady:true,apexNetworkReady:true,warpFallbackReady:true};
 await serviceState({...network,networkProbe:{zapret:'local',warp:'blocked'}});
 const blocked=await station(d);
 assert.equal(blocked.apexNetworkReady,true);
 assert.equal(blocked.warpFallbackReady,false);
 assert.equal(blocked.networkIssues.warp,'local');
 assert.equal((await call('admin/jobs/batch','POST',key,{agentIds:[d.id],kind:'fix-apex-warp',confirmNetwork:true}))[0].status,'warp-profile-not-ready');
 const digest='CABD'.repeat(16);
 await serviceState({...network,networkProbe:{zapret:'absent',warp:digest},warpFallbackReady:false});
 assert.equal((await station(d)).networkIssues.warp,'signature');
 assert.equal(JSON.stringify(await station(d)).includes(digest),false);
 await serviceState({...network,networkProbe:{zapret:'absent',warp:digest},networkIssues:{warp:'spoofed'}});
 const supported=await station(d);
 assert.equal(supported.warpFallbackReady,true);
 assert.equal(supported.networkIssues??null,null);
 const update=async()=>(await call('admin/jobs/batch','POST',key,{agentIds:[d.id],kind:'update-ghub',confirmInstallation:true}))[0];
 await serviceState({automationReady:true});
 assert.equal((await station(d)).automationReady,true);
 for(const status of ['missing','occupied','starting','recording','provider-failed','studio','pending','claimed','stale','unavailable','paused','unknown-value']){
   await serviceState({automationStatus:status,automationReady:true});
   const current=await station(d);
   assert.equal(current.automationReady,false);
   assert.equal(current.automationStatus,status==='unknown-value'?'unavailable':status);
 }
 assert.equal((await update()).status,'automation-not-ready');
 await serviceState({automationStatus:'ready',automationReady:true});
 const queued=await update();assert.equal(queued.status,'queued');
 assert.equal((await serviceState({automationStatus:'stale',automationReady:false})).job,null);
 const declined=(await station(d)).jobs.find(j=>j.id===queued.jobId);
 assert.equal(declined.state,'declined');assert.match(declined.result,/FlaUI/);
 assert.equal((await serviceState({automationStatus:'ready',automationReady:true})).job,null);
 // Test the three vendor commands end-to-end through both approval paths without running an installer.
 const mouseUpdate={agentIds:[d.id],kind:'rgb-mouse',color:'#2277AA',confirmGHubBeforeMouse:true,confirmInstallation:true};
 for(const bad of [{kind:'rgb-pc'},{confirmInstallation:false},{kind:'update-ghub',color:null},{color:null}])
   await call('admin/jobs/batch','POST',key,{...mouseUpdate,...bad},400);
 const bundle={agentIds:[d.id],kind:'update-nvidia-driver',confirmInstallation:true,confirmNvidiaBundle:true};
 for(const bad of [{confirmInstallation:false},{kind:'update-nvidia-app'},{kind:'update-ghub'},{kind:'update-nvidia-check'}])
   await call('admin/jobs/batch','POST',key,{...bundle,...bad},400);
 for(const kind of ['update-ghub','update-nvidia-app','update-nvidia-driver']){
   await serviceState({automationStatus:'missing',automationReady:false});
   const local=async()=>{
     const grant={kind,requestId:randomBytes(16).toString('hex')};
     await call('agent/'+d.id+'/admin-pin/local-operation','POST',d.token,{...grant,session:d.session},204);
     const [answer]=await call('service/'+d.id+'/local-job','POST',d.serviceToken,grant);
     await call('service/'+d.id+'/local-job','POST',d.serviceToken,grant,403);
     return answer;
   };
   const web=async()=>(await call('admin/jobs/batch','POST',key,{agentIds:[d.id],kind,confirmInstallation:true}))[0];
   const confirmed=async()=>(await call('admin/jobs/batch','POST',key,bundle))[0];
   for(const issue of [local,web])assert.equal((await issue()).status,'automation-not-ready');
   for(const ready of [{automationStatus:'ready',automationReady:true},{automationStatus:'on-demand',automationReady:false}]){
   await serviceState(ready);
   assert.equal((await station(d)).automationReady,ready.automationReady);
   // Following a failed bundle, neither a local grant nor a generic web retry inherits its consent.
   for(const issue of kind==='update-nvidia-driver'?[confirmed,local,web]:[local,web]){
     const result=await issue();assert.equal(result.status,'queued');
     const {job}=await serviceState(ready);assert.equal(job.id,result.jobId);assert.equal(job.kind,kind);
     assert.equal(job.confirmNvidiaBundle??false,issue===confirmed);
     if(issue===confirmed)assert.equal(job.origin,'admin-api');
     if(kind==='update-ghub')assert.equal(job.origin,issue===web?'admin-api':'local-service');
     const summary='FlaUI · тестовый отказ · '+kind;
     await call('service/'+d.id+'/jobs/'+job.id+'/result','POST',d.serviceToken,{state:'failed',summary});
     const saved=(await station(d)).jobs.find(x=>x.id===job.id);
     assert.equal(saved.state,'failed');assert.equal(saved.result,summary);
     assert.equal((await serviceState(ready)).job,null);
   }
 }
 }
 console.log('PASS: G HUB, NVIDIA App and driver use ready or on-demand Worker, preserve failures and never requeue');
 {
 const ready={automationStatus:'on-demand',desktopAppsReady:true,appsStatus:'ready'};
 const start=(kind,more={},code=200)=>call('admin/jobs/batch','POST',key,{agentIds:[d.id],kind,...more},code);
 for(const kind of ['app-youtube','app-discord','app-stop-media','app-refresh-steam','app-open-unknown','app-open-../x'])await start(kind,{},400);
 assert.deepEqual((await start('app-open-steam',{agentIds:[a.id,d.id]})).map(row=>row.status),['service-offline','not-ready']);
 await start('app-open-steam',{color:'https://example.org'},400);
 assert.equal((await start('app-open-steam'))[0].status,'not-ready');
 await serviceState({appsStatus:'locked'});
 assert.equal((await station(d)).appsStatus,'locked');
 await serviceState({appsStatus:'not-a-status'});
 assert.equal((await station(d)).appsStatus??null,null);
 await serviceState({appsStatus:'paused'});
 assert.equal((await start('app-stop-media',{confirmNetwork:true}))[0].status,'not-ready');
 await serviceState({appsStatus:'stale'});
 const [stop]=await start('app-stop-media',{confirmNetwork:true});
 assert.equal(stop.status,'queued');
 assert.equal((await serviceState({appsStatus:'stale'})).job.id,stop.jobId);
 await call('service/'+d.id+'/jobs/'+stop.jobId+'/result','POST',d.serviceToken,{state:'completed',summary:'Fixture only'});
 const shell={launcherOpenReady:true,appsStatus:'shell'};
 await serviceState(shell);
 assert.equal((await station(d)).appsStatus,'shell');
 assert.equal((await station(d)).launcherOpenReady,true);
 const diagnostics=['app-check-gta6','app-check-gta-session','app-check-profile','app-check-installation','app-check-tlauncher'];
 const roblox='app-open-roblox';
 const approveRoblox={confirmInstallation:true};
 const launchRoblox=async()=>(await start(roblox,approveRoblox))[0];
 const langame='app-langame-cs2';
 for(const bad of [{},{confirmServicing:true,color:'730'},{confirmServicing:true,game:'apex'},
        {confirmServicing:true,confirmInstallation:true}])await start(langame,bad,400);
 await start('app-langame-apex',{confirmServicing:true},400);
 assert.equal((await start(langame,{confirmServicing:true}))[0].status,'old-agent');
 const local=['app-open-vodka','app-open-gta6','app-open-gta6-plus',...diagnostics];
 for(const kind of local){
   assert.deepEqual((await start(kind,{agentIds:[a.id,d.id]})).map(row=>row.status),['service-offline','not-ready']);
   await start(kind,{color:'file.exe'},400);
   assert.equal((await start(kind))[0].status,'not-ready');
 }
 for(const kind of ['app-refresh-vodka','app-site-gta6','app-refresh-gta6-plus','app-site-gta6-plus'])await start(kind,{},400);
 for(const kind of ['app-youtube','app-discord'])assert.equal((await start(kind,{confirmNetwork:true}))[0].status,'region-blocked');
 for(const kind of ['app-stop-media','app-open-steam','app-site-epic']){
   const [accepted]=await start(kind,{confirmNetwork:true});
   assert.equal(accepted.status,'queued',kind);
   const {job}=await serviceState(shell);
   assert.equal(job.id,accepted.jobId);assert.equal(job.kind,kind);
   await call('service/'+d.id+'/jobs/'+job.id+'/result','POST',d.serviceToken,{state:'completed',summary:'Fixture only'});
 }
 assert.equal((await start('app-refresh-steam',{confirmInstallation:true}))[0].status,'not-ready');
 assert.equal((await start('app-site-steam'))[0].status,'queued');
 assert.equal((await serviceState({})).job,null);
 await serviceState(ready);
 assert.equal((await station(d)).desktopAppsReady,true);
 const [revoked]=await start('app-open-steam');assert.equal(revoked.status,'queued');
 assert.equal((await serviceState({})).job,null);
 assert.equal((await station(d)).jobs.find(j=>j.id===revoked.jobId).state,'declined');
 await serviceState(ready);
 const apps=(await call('admin/jobs/catalog')).filter(x=>x.kind.startsWith('app-'));
 const tlMaintenance=['app-refresh-tlauncher-repair','app-refresh-tlauncher-auto-on','app-refresh-tlauncher-auto-off'];
 for(const kind of tlMaintenance){
   assert.equal(apps.filter(app=>app.kind===kind).length,1);
   await start(kind,{},400);
   await start(kind,{confirmInstallation:true,color:'https://example.org'},400);
 }
 assert.equal(apps.filter(app=>app.kind===roblox&&app.confirmation==='installation'&&app.queueMinutes===2).length,1);
 assert.equal(apps.filter(app=>!app.kind.startsWith('app-close-')).length,35+tlMaintenance.length+diagnostics.length);
 assert.equal(apps.filter(app=>app.kind.startsWith('app-close-')).length,12);
 for(const kind of local)assert.equal(apps.filter(app=>app.kind===kind).length,1);
 for(const kind of local)assert.equal((await start(kind))[0].status,'not-ready');
 const reportRoblox=(agentVersion,remoteCommands=true,elevated=false)=>call('agent/'+d.id+'/heartbeat','POST',d.token,{
   snapshot:{machine:'Layout-D',os:'Windows',devices:[],agentVersion,elevated},pinProtection:true,stationTools:true,remoteCommands});
 await start(roblox,{},400);
 for(const args of [{path:'Roblox.exe'},{url:'https://example.invalid'},{confirmServicing:true},{confirmNetwork:true},
     {confirmRestart:true},{color:'#FFFFFF'},{waitForDesktop:true},{elfStations:{[d.id]:'0'.repeat(64)}}])
   await start(roblox,{...approveRoblox,...args},400);
 await call('service/'+d.id+'/local-job','POST',d.serviceToken,{kind:roblox},400);
 await reportRoblox('1.4.9');
 assert.equal((await station(d)).robloxLaunchReady,false);
 assert.equal((await launchRoblox()).status,'old-agent');
 await reportRoblox('1.4.10');
 await serviceState({...ready,version:'1.4.9'});
 assert.equal((await station(d)).robloxLaunchReady,false);
 assert.equal((await launchRoblox()).status,'old-service');
 await serviceState(ready);
 await reportRoblox('1.4.10',true,true);
 assert.equal((await station(d)).robloxLaunchReady,false);
 assert.equal((await launchRoblox()).status,'not-ready');
 await reportRoblox('1.4.10',false);
 assert.equal((await launchRoblox()).status,'not-ready');
 await reportRoblox('1.4.10');
 assert.equal((await station(d)).robloxLaunchReady,true);
 const staleAgent=await launchRoblox();
 assert.equal(staleAgent.status,'queued');
 await reportRoblox('1.4.9');
 assert.equal((await serviceState(ready)).job,null);
 assert.equal((await station(d)).jobs.find(j=>j.id===staleAgent.jobId).state,'declined');
 await reportRoblox('1.4.10');
 for(const revoked of [{...ready,version:'1.4.9'},shell,{...ready,appsStatus:'locked'}]){
   const first=await launchRoblox();
   assert.equal(first.status,'queued');
   assert.equal((await launchRoblox()).status,'busy');
   assert.equal((await serviceState(revoked)).job,null);
   const current=await station(d);
   assert.equal(current.robloxLaunchReady,false);
   assert.equal(current.jobs.find(j=>j.id===first.jobId).state,'declined');
   await serviceState(ready);
 }
 console.log('PASS: Roblox installation consent, closed arguments, previous releases, session and dispatch revalidation');
 await serviceState(shell);
 assert.equal((await start(langame,{confirmServicing:true}))[0].status,'not-ready');
 for(const kind of local)assert.equal((await start(kind))[0].status,'not-ready');
 await serviceState(ready);
 for(const {kind,maxTargets,executor} of apps){
   assert.equal(maxTargets,100);assert.equal(executor,'service');
   const approvals=kind===langame||kind.startsWith('app-close-')?{confirmServicing:true}:kind===roblox||kind.startsWith('app-refresh-')?{confirmInstallation:true}:
     ['app-discord','app-youtube','app-stop-media'].includes(kind)?{confirmNetwork:true}:{};
   const [result]=await start(kind,approvals);
   if(kind==='app-youtube'||kind==='app-discord'){
     assert.equal(result.status,'region-blocked',kind);assert.equal(result.jobId,null);
     const blocked=await serviceState(ready);
     assert.equal(blocked.zapretAllowed,false);assert.equal(blocked.job,null);
     continue;
   }
   assert.equal(result.status,'queued',kind);
   const {job}=await serviceState(ready);
   assert.equal(job.id,result.jobId);assert.equal(job.origin,'admin-api');assert.equal(job.kind,kind);
   const dispatch=await call('agent/'+d.id+'/heartbeat','POST',d.token,{snapshot:null,stationTools:true,remoteCommands:true});
   assert.equal(dispatch.serviceJob.id,job.id);assert.equal(dispatch.job,null);
   if(kind===roblox){
     assert.equal((await serviceState(ready)).job,null);
     assert.equal((await serviceState({...ready,jobId:job.id})).job,null);
   }
   await call('service/'+d.id+'/jobs/'+job.id+'/result','POST',d.serviceToken,{state:'completed',summary:'Fixture only'});
 }
 assert.equal((await start(langame,{confirmServicing:true}))[0].status,'busy');
 console.log('PASS: one-shot LANGAME and confirmed app commands, ordinary session only for VODKA and both GTA 6 launch modes, regional start restriction, media stop, revocation and matching desktop delivery');
 }
 {
 const rec='admin/agents/'+d.id+'/recording',rx='service/'+d.id+'/recording';
 const leaseId=randomBytes(16).toString('hex');
 const control=(command,expected=200,extra={})=>call(rec,'POST',key,{leaseId,command,...extra},expected);
 const agentPoll=()=>call('agent/'+d.id+'/heartbeat','POST',d.token,{snapshot:null,remoteCommands:true,stationTools:true});
 await call(rec,'POST',d.token,{leaseId,command:'start',target:'application'},401);
 await control('start',400,{target:'unknown'});
 await control('start',200,{target:'update-ghub'});
 await control('start',409,{target:'update-ghub',leaseId:randomBytes(16).toString('hex')});
 await control('read',404,{leaseId:randomBytes(16).toString('hex')});
 const order=(await agentPoll()).recording;
 assert.equal(order.command,'start');assert.equal(order.target,'update-ghub');assert.notEqual(order.id,leaseId);
 assert.equal((await call('agent/'+a.id+'/heartbeat','POST',a.token,{snapshot:null})).recording,null);
 assert.notEqual((await update()).status,'queued');
 const id=order.id,exchange=(phase,steps=[],extra={},expected=200)=>call(rx,'POST',d.serviceToken,{id,phase,steps,...extra},expected);
 await call(rx,'POST',d.token,{id,phase:'waiting',steps:[]},401);
 await call('service/'+a.id+'/recording','POST',a.serviceToken,{id,phase:'waiting',steps:[]},409);
 await exchange('waiting');assert.equal((await agentPoll()).recording,null);
 const hash={sha256:'A'.repeat(64),application:'Logitech G HUB'};
 const button={kind:'button',window:'Logitech G HUB',name:'Install',automationId:'install',atMs:420};
 for(const unsafe of [{kind:'setText'},{name:'Restart'},{window:'Other'},{kind:'tab'},{atMs:-5}])
   await exchange('recording',[{...button,...unsafe}],hash,400);
 await exchange('recording',[button],{},400);
 await exchange('recording',[button],hash);
 await exchange('recording',[],hash,400);
 await exchange('recording',[button],{...hash,sha256:'B'.repeat(64)},400);
 assert.equal((await control('read')).frame.steps[0].name,'Install');
 await control('pause');assert.equal((await exchange('recording',[button],hash)).command,'pause');
 await exchange('paused',[button],hash);await control('resume');
 assert.equal((await exchange('paused',[button],hash)).command,'resume');
 const recorded=[button,{...button,name:'Close',automationId:'close',atMs:1500}];
 await exchange('recording',recorded,hash);await control('stop');
 assert.equal((await exchange('recording',recorded,hash)).command,'stop');
 await exchange('stopped',recorded,hash);await exchange('stopped',recorded,hash,409);
 assert.deepEqual((await control('read')).frame.steps,recorded);
 await serviceState({automationStatus:'on-demand'});
 const next=await control('start',200,{target:'mouse'});
 assert.notEqual(next.frame.id,id);
 await exchange('waiting',[],{},409);
 await exchange('waiting',[],{id:next.frame.id});
 const tab={atMs:80,kind:'tab',name:'Кнопки мыши'};
 await exchange('recording',[{...tab,name:'Other'}],{id:next.frame.id},400);
 await exchange('stopped',[tab],{id:next.frame.id});
 await serviceState({automationStatus:'on-demand'});
 const general=await control('start',200,{target:'application'});
 await exchange('waiting',[],{id:general.frame.id});
 await exchange('recording',[{...tab,kind:'edit'}],{id:general.frame.id},400);
 await exchange('recording',[tab],{id:general.frame.id,application:'C:/Private.exe'},400);
 await exchange('recording',[{...tab,application:'Test',windowIndex:1}],{id:general.frame.id,application:'Test'},400);
 await exchange('stopped',[tab],{id:general.frame.id,application:'Test'});
 const save={key:randomBytes(16).toString('hex'),revision:0,name:'UI test',recordingId:general.frame.id,order:[0]};
 const list='admin/recordings';
 await call(list,'GET',d.token,undefined,401);
 await call(list,'POST',key,{...save,order:[1]},400);
 await call(list,'POST',key,{...save,order:[0,0]},400);
 await call(list,'POST',key,{...save,recordingId:id+'x'},409);
 assert.equal((await call(list,'POST',key,save)).revision,1);
 await call(list,'POST',key,save,409);
 assert.equal((await call(list)).find(s=>s.key===save.key).steps[0].name,tab.name);
 await serviceState({automationStatus:'on-demand'});
 await control('play',409,{key:save.key,revision:0});
 const job=(await control('play',200,{key:save.key,revision:1})).frame.id;
 assert.equal((await agentPoll()).recording.command,'play');
 const path='agent/'+d.id+'/recording/play', step={id:job,state:'waiting',completed:0};
 await call(path,'POST',d.serviceToken,step,401);
 await call('agent/'+a.id+'/recording/play','POST',a.token,step,409);
 assert.equal((await call(path,'POST',d.token,step)).application,'Test');
 await call(path,'POST',d.token,{...step,state:'stopped',completed:1},400);
 await call(path,'POST',d.token,{...step,state:'playing'});
 await call(path,'POST',d.token,{...step,state:'playing',completed:2},400);
 await call(path,'POST',d.token,{...step,state:'stopped',completed:1});
 assert.equal((await control('read')).frame.phase,'stopped');
 await call(path,'POST',d.token,step,409);
 // A different station receives the same approved plan. A web stop invalidates its next permit.
 const receiver=await create('Playback-E','LAB'),lease=randomBytes(16).toString('hex');
 const target='admin/agents/'+receiver.id+'/recording',rxPlay='agent/'+receiver.id+'/recording/play';
 await call('service/'+receiver.id+'/heartbeat','POST',receiver.serviceToken,{version:'1.4.10',automationStatus:'on-demand'});
 const other=await call(target,'POST',key,{leaseId:lease,command:'play',key:save.key,revision:1});
 const waiting={...step,id:other.frame.id};
 const permit=await call(rxPlay,'POST',receiver.token,waiting);
 assert.equal(permit.steps[0].name,tab.name);
 const halted=await call(target,'POST',key,{leaseId:lease,command:'stop'});
 assert.equal(halted.frame.error,'cancelled');
 await call(rxPlay,'POST',receiver.token,{...waiting,state:'playing'},409);
 await call(list+'/'+save.key+'?revision=1','DELETE',d.token,undefined,401);
 await call(list+'/'+save.key+'?revision=0','DELETE',key,undefined,409);
 await call(list+'/'+save.key+'?revision=1','DELETE',key,undefined,204);
 await call(list+'/'+save.key+'?revision=1','DELETE',key,undefined,404);
 await serviceState({automationStatus:'on-demand'});
 const free=(await control('start',200,{target:'free'})).frame.id;
 assert.equal((await agentPoll()).recording.target,'free');
 await exchange('waiting',[],{id:free});
 const apps={id:free,application:'Несколько окон'};
 const first={atMs:10,kind:'shortcut',name:'Steam',application:'explorer',windowIndex:1};
 const second={atMs:20,kind:'tab',name:'Library',application:'Example',windowIndex:1};
 const third={...second,atMs:30,kind:'button',windowIndex:2,name:'Help'};
 for(const change of [{application:'Consent'},{application:'F5.Agent'},{application:'C:/App'},
  {application:'KeePassXC'},{kind:'edit'},{name:'D:/Private'},{window:'Hidden title'},{automationId:'raw'},
  {windowIndex:0},{windowIndex:41},{windowIndex:null},{application:null},{kind:'shortcut'}])
  await exchange('recording',[{...second,...change}],apps,400);
 await exchange('recording',[first],{...apps,application:'explorer'},400);
 await exchange('recording',[first,second],apps);
 await exchange('recording',[first,{...second,application:'Other'}],apps,400);
 await exchange('stopped',[first,second,third],apps);
 const mixed={...save,name:'Several windows',key:randomBytes(16).toString('hex'),recordingId:free,order:[0,1,2]};
 const flow=await call(list,'POST',key,mixed);
 assert.equal(flow.target,'free');
 assert.deepEqual(flow.steps.map(x=>[x.application,x.windowIndex]),[['explorer',1],['Example',1],['Example',2]]);
 await call('service/'+receiver.id+'/heartbeat','POST',receiver.serviceToken,{version:'1.4.10',automationStatus:'on-demand'});
 const multi=await call(target,'POST',key,{leaseId:lease,command:'play',key:mixed.key,revision:1});
 const multiPlay=state=>({id:multi.frame.id,state,completed:0});
 assert.deepEqual((await call(rxPlay,'POST',receiver.token,multiPlay('waiting'))).steps,flow.steps);
 await call(rxPlay,'POST',receiver.token,multiPlay('playing'));
 await call(target,'POST',key,{leaseId:lease,command:'stop'});
 await call(rxPlay,'POST',receiver.token,multiPlay('playing'),409);
 await call(list+'/'+mixed.key+'?revision=1','DELETE',key,undefined,204);
 console.log('PASS: free recorder, application/window identity, shortcut scope, immutable history, credential and non-control exclusions, cross-station stop');
 console.log('PASS: recording library, revision checks, station-bound playback, progress and terminal state');
 console.log('PASS: visible recording contract, exclusive lease, pause, resume, immutable steps, trusted targets and station isolation');
 }
 const palette=p=>'admin/agents/'+p.id+'/rgb-profiles';const initial=await call(palette(a));assert.deepEqual(initial.profiles,[]);
 await call(palette(a),'GET',a.token,undefined,401);await call(palette(a),'POST',key,{confirm:false,revision:0,profiles:[]},400);
 await call(palette(a),'POST',key,{confirm:true,revision:initial.revision,profiles:[{name:'Invalid',color:'red'}]},400);
 const saved=await call(palette(a),'POST',key,{confirm:true,revision:initial.revision,profiles:[{name:'F5',color:'#f54927'}]});assert.equal(saved.profiles[0].color,'#F54927');assert.deepEqual((await call(palette(b))).profiles,saved.profiles);assert.deepEqual((await call(palette(d))).profiles,saved.profiles);
 await call(palette(b),'POST',key,{confirm:true,revision:initial.revision,profiles:[]},409);await call(palette(a),'POST',key,{confirm:true,revision:saved.revision,profiles:[]});
 // Software report compatibility: six legacy required keys, three optional keys, no arbitrary names.
 const component=k=>({key:k,state:'installed',version:'1.2.3',available:null,activity:null,evidence:'Synthetic registry fixture'});
 const oldKeys=['nvidia','ghub','msi','zapret','warp','fixnet'];
 const oldReport={at:new Date().toISOString(),components:oldKeys.map(component),games:[],notes:[]};
 const sw='service/'+a.id+'/software',view='admin/agents/'+a.id+'/software';
 await call(sw,'POST',a.serviceToken,oldReport,204);
 assert.equal((await call(view)).sample.components.length,6);
 const extended={...oldReport,components:[...oldReport.components,...['nvidia-app','signalrgb','fury-ctrl'].map(component)],games:[{name:'PUBG: BATTLEGROUNDS',launcher:'Steam',drive:'D:'},{name:'Fortnite',launcher:'Epic Games',drive:'D:'},{name:'Call of Duty',launcher:'Steam',drive:'D:'},{name:'Phasmophobia',launcher:'Локальная папка (кандидат)',drive:'D:'}]};
 await call(sw,'POST',a.serviceToken,extended,204);
 let data=await call(view);assert.equal(data.sample.components.length,9);const rgbReport={...extended,components:[...extended.components,component('openrgb')]};await call(sw,'POST',a.serviceToken,rgbReport,204);const rgbData=await call(view);assert.equal(rgbData.sample.components.length,10);assert.equal(rgbData.rgbRecommendations.controllers.find(x=>x.key==='openrgb').installed,true);const gd=Object.fromEntries(data.gameDiagnostics.map(x=>[x.key,x.state]));assert.equal(gd.pubg,'manifest');assert.equal(gd.fortnite,'manifest');assert.equal(gd.warzone,'candidate');assert.equal(gd.phasmophobia,'candidate');assert.equal(gd.roblox,'not-detected');assert.equal(data.assessments.find(x=>x.key==='signalrgb').key,'signalrgb');assert.equal(data.assessments.find(x=>x.key==='fury-ctrl').key,'fury-ctrl');
 await call(sw,'POST',a.serviceToken,{...extended,components:[...oldReport.components,component('arbitrary')]},400);
 await call(sw,'POST',a.serviceToken,{...extended,components:[...oldReport.components,component('signalrgb'),component('signalrgb')]},400);
 await call(sw,'POST',a.serviceToken,{...extended,components:extended.components.filter(x=>x.key!=='ghub')},400);
 const rgbAt=new Date().toISOString(),sdkDevices=[{name:'Logitech G502',vendor:'Logitech',type:6,leds:2,mode:'Direct',zones:['Logo','Wheel'],direct:true}],rgb={at:rgbAt,processes:['ghub','msi','signalrgb','fury-ctrl','openrgb'].map(key=>({key,state:key==='openrgb'?'observed':'not-observed'})),openRgb:sdkDevices},rgbSnapshot={machine:'Layout-A',os:'Windows',devices:[],inventoryAt:rgbAt,rgb};
 const hb='agent/'+a.id+'/heartbeat';
 await call(hb,'POST',a.token,{snapshot:{...rgbSnapshot,rgb:{...rgb,openRgb:[{...sdkDevices[0],leds:4097}]}},adminSession:a.session,pinProtection:true,stationTools:true},400);
 await call(hb,'POST',a.token,{snapshot:{...rgbSnapshot,rgb:{...rgb,openRgb:Array.from({length:32},()=>({...sdkDevices[0],zones:Array(64).fill('X'.repeat(160))}))}},adminSession:a.session,pinProtection:true,stationTools:true},400);
 await call(hb,'POST',a.token,{snapshot:rgbSnapshot,adminSession:a.session,pinProtection:true,stationTools:true});
 const sdks=[{key:'ghub',version:'9.00',state:'cached'},{key:'msi',version:'1.0.0.08',state:'manual'}];
 const reportSdk=(rows,code=200)=>call(hb,'POST',a.token,{snapshot:{...rgbSnapshot,rgb:{...rgb,sdks:rows}},adminSession:a.session,pinProtection:true,stationTools:true},code);
 await reportSdk([sdks[0],sdks[0]],400);
 await reportSdk([sdks[0],{...sdks[1],state:'unknown'}],400);
 await reportSdk([sdks[0],{...sdks[1],version:'incorrect'}],400);
 await reportSdk(sdks);assert.deepEqual((await station(a)).snapshot.rgb.sdks,sdks);
 const reportLights=(colors,code=200)=>call(hb,'POST',a.token,{
   snapshot:{...rgbSnapshot,rgb:{...rgb,sdks,...colors}},adminSession:a.session,pinProtection:true,stationTools:true
 },code);
 const mouseLight={source:'ghub',color:'#AACC11',zones:2,acceptedAt:rgbAt};
 await reportLights({mouse:mouseLight,keyboard:{source:'ucal',color:'#000000'}});
 const lights=(await station(a)).snapshot.rgb;
 assert.equal(lights.mouse.color,mouseLight.color);
 assert.equal(lights.mouse.zones,2);
 assert.equal(Date.parse(lights.mouse.acceptedAt),Date.parse(rgbAt));
 assert.equal(lights.keyboard.color,'#000000');
 await reportLights({keyboard:{source:'openrgb',color:null}});
 const changedLight=(await station(a)).snapshot.rgb;
 assert.ok(!changedLight.mouse);
 assert.equal(changedLight.keyboard.source,'openrgb');
 assert.equal(changedLight.keyboard.color,null);
 await reportLights({keyboard:mouseLight},400);
 await reportLights({mouse:{...mouseLight,zones:0}},400);
 await reportLights({mouse:{...mouseLight,acceptedAt:new Date(Date.now()+3600000).toISOString()}},400);
 await reportLights({keyboard:{source:'ucal',color:'invalid'}},400);
 await reportLights({});
 assert.ok(!(await station(a)).snapshot.rgb.keyboard);
 console.log('PASS: mouse and keyboard telemetry, removal, invalid sources and legacy heartbeat');
 const hubSettings=(state,at=rgbAt,code=200)=>call(hb,'POST',a.token,{snapshot:{...rgbSnapshot,rgb:{...rgb,sdks,ghubSettings:{state,at}}},adminSession:a.session,pinProtection:true,stationTools:true},code);
 await hubSettings('invalid',rgbAt,400);
 await hubSettings('ready',new Date(Date.now()+3600000).toISOString(),400);
 await hubSettings('waiting');assert.equal((await station(a)).snapshot.rgb.ghubSettings.state,'waiting');
 await hubSettings('applied');assert.equal((await station(a)).snapshot.rgb.ghubSettings.state,'applied');
 console.log('PASS: G HUB preference state, changed report without process scan, invalid and future state rejection');
 const pcReport=(mode='msi',pkg='ready',status=200)=>call(hb,'POST',a.token,{snapshot:{...rgbSnapshot,agentVersion:'1.4.10',maintenanceAllowed:true,
    rgb:{...rgb,setupAvailable:true,pcLighting:{mode,package:pkg}}},adminSession:a.session,pinProtection:true,stationTools:true},status);
 const openRgb={agentIds:[a.id],kind:'rgb-openrgb-pc',color:'#F58911'};
 const offerOpen=async payload=>(await call('admin/jobs/batch','POST',key,payload))[0].status;
 assert.equal(await offerOpen(openRgb),'old-agent');
 await pcReport('unrecognised','ready',400);
 await pcReport('msi','preparing');
 assert.equal(await offerOpen(openRgb),'not-ready');
 await pcReport();
 await call('admin/jobs/batch','POST',key,{...openRgb,color:'blue'},400);
 assert.equal(await offerOpen(openRgb),'queued');
 const rgbOffer=(await pcReport()).job;
 assert.deepEqual([rgbOffer.origin,rgbOffer.kind,rgbOffer.color],['admin-api',openRgb.kind,openRgb.color]);
 await call('agent/'+a.id+'/jobs/'+rgbOffer.id+'/result','POST',a.token,{state:'completed',summary:'OpenRGB · ПК и DRAM · #F58911.'});
 const both=(await pcReport('openrgb')).desiredRgb;
 assert.deepEqual([both.pc,both.dram],[openRgb.color,openRgb.color]);
 assert.equal(await offerOpen({...openRgb,kind:'rgb-openrgb-board',color:'#00A0FF'}),'queued');
 const single=(await pcReport('openrgb')).job;
 await call('agent/'+a.id+'/jobs/'+single.id+'/result','POST',a.token,{state:'completed',summary:'OpenRGB · ПК · #00A0FF.'});
 const scoped=(await pcReport('openrgb')).desiredRgb;
 assert.deepEqual([scoped.pc,scoped.dram],['#00A0FF',openRgb.color]);
 for(const kind of ['rgb-openrgb-dram','rgb-openrgb-both']){
   const specific={...openRgb,kind,color:kind.endsWith('dram')?'#FF8200':'#AC38FF'};
   await pcReport('openrgb','driver');
   assert.equal(await offerOpen(specific),'not-ready');
   await pcReport('openrgb');
   assert.equal(await offerOpen(specific),'queued');
   const scopedJob=(await pcReport('openrgb')).job;
   assert.equal(scopedJob.kind,kind);
   await call('agent/'+a.id+'/jobs/'+scopedJob.id+'/result','POST',a.token,{state:'completed',summary:'OpenRGB · '+(kind.endsWith('dram')?'DRAM':'MB и DRAM')+' · '+specific.color+'.'});
   const desired=(await pcReport('openrgb')).desiredRgb;
   assert.deepEqual([desired.pc,desired.dram],[kind.endsWith('dram')?'#00A0FF':specific.color,specific.color]);
 }
 console.log('PASS: managed OpenRGB capability, startup mode and independent board/DRAM persistence');
 const lampReport=setupAvailable=>call(hb,'POST',a.token,{snapshot:{...rgbSnapshot,agentVersion:'1.4.10',maintenanceAllowed:true,rgb:{...rgb,setupAvailable}},adminSession:a.session,pinProtection:true,stationTools:true});
 await lampReport(false);
 assert.equal((await call('admin/jobs/batch','POST',key,{agentIds:[a.id],kind:'rgb-setup-msi'}))[0].status,'old-agent');
 for(const kind of ['rgb-msi-board','rgb-msi-dram','rgb-msi-both']){
   const payload={agentIds:[a.id],kind,color:'#00A0FF'};
   await call('admin/jobs/batch','POST',key,{...payload,color:'blue'},400);
   assert.equal((await call('admin/jobs/batch','POST',key,payload))[0].status,'old-agent');
   await lampReport(true);
   assert.equal((await call('admin/jobs/batch','POST',key,payload))[0].status,'queued');
   const {job}=await lampReport(true);
   assert.deepEqual([job.origin,job.kind,job.color],['admin-api',kind,payload.color]);
   await call('agent/'+a.id+'/jobs/'+job.id+'/result','POST',a.token,{state:'completed',summary:'Fixture only'});
   await lampReport(false);
 }
 await lampReport(true);
 for(const kind of ['rgb-setup-msi','rgb-setup-ghub']){
   await call('admin/jobs/batch','POST',key,{agentIds:[a.id,a.id],kind},400);
   await call('admin/jobs/batch','POST',key,{agentIds:[a.id],kind,color:'#000000'},400);
   const [accepted]=await call('admin/jobs/batch','POST',key,{agentIds:[a.id],kind});
   assert.equal(accepted.status,'queued');
   const {job}=await lampReport(true);
   assert.equal(job.origin,'admin-api');
   assert.equal(job.kind,kind);
   await call('agent/'+a.id+'/jobs/'+job.id+'/result','POST',a.token,{state:'completed',summary:'Fixture only'});
 }
 console.log('PASS: built-in lighting workflows require support and unique targets, no custom arguments');
 const recovery={persistent:false,controller:'openrgb',state:'armed',attempts:0,at:rgbAt};await call(hb,'POST',a.token,{snapshot:{...rgbSnapshot,rgb:{...rgb,recovery:{...recovery,attempts:3}}},adminSession:a.session,pinProtection:true,stationTools:true},400);await call(hb,'POST',a.token,{snapshot:{...rgbSnapshot,rgb:{...rgb,recovery}},adminSession:a.session,pinProtection:true,stationTools:true});
 const sdkView=(await call(view)).rgbRecommendations;assert.equal(Date.parse(sdkView.recovery.at),Date.parse(recovery.at));assert.deepEqual({...sdkView.recovery,at:recovery.at},recovery);assert.deepEqual(sdkView.openRgb,sdkDevices.map(d=>({...d,target:null})));assert(sdkView.controllers.find(x=>x.key==='openrgb').recommendation.includes('SDK'));
 await call(hb,'POST',a.token,{snapshot:{...rgbSnapshot,rgb:{...rgb,at:new Date(Date.now()-120000).toISOString()}},adminSession:a.session,pinProtection:true,stationTools:true});
 assert.equal((await call(view)).rgbRecommendations.openRgb,null);
 await call(view,'GET',a.token,undefined,401);
 await call(sw,'POST',a.serviceToken,oldReport,204);
 assert.equal((await call(view)).sample.components.length,6);
 const reportPath='admin/deployment/acceptance/'+a.id;
 await call(reportPath,'GET',a.token,undefined,401);
 await call('admin/deployment/acceptance/'+'0'.repeat(32),'GET',key,undefined,404);
 const acceptance=await call(reportPath);assert.equal(acceptance.state,'pending');assert.equal(acceptance.checks.find(c=>c.key==='service').state,'pending');assert.equal(acceptance.checks.find(c=>c.key==='pin').state,'confirmed');assert.equal(acceptance.checks.find(c=>c.key==='ssh').state,'manual');assert.equal(acceptance.checks.find(c=>c.key==='updater').state,'pending');assert(!JSON.stringify(acceptance).includes(a.token));
 const grid={width:1920,height:1040,stepX:80,stepY:80,icons:[{key:'Steam.lnk',x:0,y:0},{key:'Apex.lnk',x:1760,y:880}]};
 await call('agent/'+d.id+'/heartbeat','POST',d.token,{snapshot:null,pinProtection:true});
 await call('admin/desktop/capture','POST',key,{sourceId:d.id},409);
 await call('agent/'+d.id+'/heartbeat','POST',d.token,{snapshot:null,pinProtection:true,stationTools:true});
 // Disallow capture on versions that still send entire files and unfiltered previews.
 await call('admin/desktop/capture','POST',key,{sourceId:a.id},409);
 const modernDesktop=p=>call('agent/'+p.id+'/heartbeat','POST',p.token,{snapshot:{machine:p===a?'Layout-A':p===b?'Layout-B':'Layout-C',os:'Windows',devices:[],agentVersion:'1.4.10'},pinProtection:true,stationTools:true,remoteCommands:true});
 for(const p of [a,b,c])await modernDesktop(p);
 const unknown='0'.repeat(32);
 await call('admin/desktop/capture','POST',a.token,{sourceId:a.id},401);
 await call('admin/desktop/capture','POST',key,{sourceId:a.id},204);
 await work(b,204);
 // A pre-release client with matching version but no shortcut-only capability gets no payload.
 await call('agent/'+a.id+'/desktop/work','GET',a.token,undefined,204);
 await call('admin/desktop/capture','POST',key,{sourceId:a.id},204);
 const cap=await work(a);assert.equal(cap.kind,'capture');
 await result(b,{id:cap.id,success:true,summary:'Mock',grid},404);
 await result(a,{id:cap.id,success:true,summary:'Bad',grid:{...grid,width:0}},400);
 const preview=Buffer.alloc(400000,1);preview[0]=255;preview[1]=216;preview[preview.length-2]=255;preview[preview.length-1]=217;
 await result(a,{id:cap.id,success:true,summary:'Mock',grid,preview:preview.toString('base64')},400);
 await result(a,{id:cap.id,success:true,summary:'Mock',grid:{...grid,icons:[{key:'private.txt',x:0,y:0}]}},400);
 await result(a,{id:cap.id,success:true,summary:'Mock',grid});
 assert.ok(!(await call('admin/desktop/layouts?preview='+a.id)).profiles.find(x=>x.sourceId===a.id).preview);
 await call('admin/desktop/apply','POST',key,{sourceId:a.id,agentIds:[b.id],excludeIcons:['invalid'],confirm:true},400);

 await result(a,{id:cap.id,success:true,summary:'Mock',grid});
 const dashboard=await call('admin/desktop/layouts');assert.deepEqual(dashboard.profiles.find(p=>p.sourceId===a.id).grid,grid);
 await call('admin/desktop/apply','POST',key,{sourceId:a.id,agentIds:[b.id],confirm:false},400);
 await call('admin/desktop/apply','POST',key,{sourceId:a.id,agentIds:[b.id,unknown],confirm:true},409);
 await work(b,204);
 await call('admin/desktop/apply','POST',key,{sourceId:a.id,agentIds:[b.id,c.id],confirm:true},204);
 for(const p of [b,c]){const task=await work(p);assert.equal(task.kind,'apply');assert.deepEqual(task.grid,grid);await result(p,{id:task.id,success:true,summary:'Mock only'});}
 const remote=await call('admin/agents','POST',key,{name:'NO-PIN-'+Date.now(),club:'LAB'});peers.push(remote);
 await call('agent/'+remote.id+'/heartbeat','POST',remote.token,{snapshot:null,stationTools:true,remoteCommands:true,pinProtection:true});
 await call('admin/desktop/repair','POST',key,{agentIds:[remote.id],confirm:true},204);
 const task=await work(remote);assert.equal(task.kind,'repair');await result(remote,{id:task.id,success:true,summary:'No local session'});
 await call('agent/'+remote.id+'/admin-pin/software','POST',remote.token,{session:'invalid'},403);
 console.log('PASS: remote desktop work without configured PIN leaves local tools locked');
 await call('admin/desktop/repair','POST',key,{agentIds:[b.id],confirm:false},400);
 await call('admin/desktop/repair','POST',key,{agentIds:[b.id],confirm:true},204);const repair=await work(b);assert.equal(repair.kind,'repair');await result(b,{id:repair.id,success:true,summary:'Mock only'});
 const source=dashboard.profiles.find(p=>p.sourceId===a.id);
 const layout={sourceId:a.id,agentIds:[b.id],confirm:true,excludeIcons:['Apex.lnk'],capturedAt:source.capturedAt};
 await call('admin/desktop/apply','POST',key,{...layout,capturedAt:'2024-01-01T00:00:00Z'},409);
 await call('admin/desktop/apply','POST',key,layout,204);
 const partial=await work(b);assert.deepEqual(partial.grid.icons,[grid.icons[0]]);
 await result(b,{id:partial.id,success:true,summary:'Mock only'});
 const edit={sourceId:a.id,capturedAt:source.capturedAt,icons:[{key:'Steam.lnk',x:80,y:160,newKey:'Игры.lnk'},grid.icons[1]]};
 const editUrl='admin/desktop/edit';
 await call(editUrl,'POST',a.token,edit,401);
 for(const newKey of ['../bad.lnk','CON.lnk','Apex.lnk','bad.cmd','C:\\bad.lnk'])
  await call(editUrl,'POST',key,{...edit,icons:[{...edit.icons[0],newKey},grid.icons[1]]},400);
 const editedProfile=await call(editUrl,'POST',key,edit);
 assert.equal(editedProfile.grid.icons[0].key,'Игры.lnk');assert.equal(editedProfile.grid.icons[0].x,80);
 await call(editUrl,'POST',key,edit,409);
 await call('admin/desktop/apply','POST',key,layout,409);
 const secondEdit=await call(editUrl,'POST',key,{...edit,capturedAt:editedProfile.capturedAt,icons:[{...editedProfile.grid.icons[0],newKey:'Steam Club.lnk'},grid.icons[1]]});
 await call('admin/desktop/apply','POST',key,{...layout,capturedAt:secondEdit.capturedAt,agentIds:[b.id,c.id]},204);
 for(const target of [b,c]){
  const edited=await work(target);assert.equal(edited.kind,'apply-edited');
  assert.deepEqual(edited.renames,[{from:'Steam.lnk',to:'Steam Club.lnk'},{from:'Игры.lnk',to:'Steam Club.lnk'}]);
  assert.deepEqual(edited.grid.icons,[{key:'Steam Club.lnk',x:80,y:160}]);
  await result(target,{id:edited.id,success:true,summary:'Mock only'});
 }
 console.log('PASS: desktop edits, aliases, invalid paths, stale version, two targets and exclusions');
 const rollout=body=>call('admin/desktop/rollout','POST',key,body,204);
 const picture={target:'both',jpeg:'/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAMCAgICAgMCAgIDAwMDBAYEBAQEBAgGBgUGCQgKCgkICQkKDA8MCgsOCwkJDRENDg8QEBEQCgwSExIQEw8QEBD/2wBDAQMDAwQDBAgEBAgQCwkLEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBD/wAARCAACAAIDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAn/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFAEBAAAAAAAAAAAAAAAAAAAAAP/EABQRAQAAAAAAAAAAAAAAAAAAAAD/2gAMAwEAAhEDEQA/AJVAA//Z'};
 const combined={...layout,capturedAt:secondEdit.capturedAt,repair:true,background:picture};
 for(const body of [{...combined,capturedAt:source.capturedAt},{...combined,background:{target:'lock',jpeg:preview.toString('base64')}}])
  await call('admin/desktop/rollout','POST',key,body,body.capturedAt===source.capturedAt?409:400);
 await work(b,204);
 await rollout(combined);
 for(const kind of ['repair-only','apply-edited','wallpaper-both']){
  const pending=await work(b);assert.equal(pending.kind,kind);
  assert.equal((await work(b)).id,pending.id);
  if(kind==='wallpaper-both')assert.deepEqual(pending.background,picture);
  else assert.ok(!pending.background);
  await result(b,{id:pending.id,success:true,summary:'ok'});
 }
 await work(b,204);
 const captureUrl='admin/desktop/capture';
 const refresh={sourceId:a.id,includeContent:true,confirm:true,refreshMetadata:true,capturedAt:secondEdit.capturedAt};
 await call(captureUrl,'POST',key,{...refresh,capturedAt:source.capturedAt},409);
 await call(captureUrl,'POST',key,{...refresh,confirm:false},400);
 await call(captureUrl,'POST',key,refresh,204);
 const rescan=await work(a);
 assert.equal(rescan.kind,'capture-content');
 const png='iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=';
 const launch={name:'Steam',target:'D:\\Steam\\steam.exe'};
 const reportIcons=programs=>({id:rescan.id,success:true,summary:'ok',grid:{...grid,width:2560,programs,icons:[
  {...grid.icons[0],originalTarget:launch.target,originalIconPng:png},
  {key:'Extra.lnk',x:200,y:40}]},content:{entries:[{path:'Steam.lnk',kind:'shortcut',exe:'steam.exe',parent:'Steam'}]}});
 for(const programs of [[null],[launch,launch],[{...launch,target:'D:\\Users\\Guest\\x.exe'}],[{...launch,target:'\\\\host\\share\\app.exe'}]])
  await result(a,reportIcons(programs),400);
 await result(a,reportIcons([launch]));
 const refreshed=(await call('admin/desktop/layouts?detail='+a.id)).profiles[0];
 assert.deepEqual(refreshed.grid.programs,[launch]);
 assert.equal(refreshed.grid.width,grid.width);
 assert.deepEqual(refreshed.grid.icons,[{key:'Steam Club.lnk',x:80,y:160,originalTarget:launch.target,originalIconPng:png},grid.icons[1]]);
 const brief=(await call('admin/desktop/layouts')).profiles.find(p=>p.sourceId===a.id).grid;
 assert.equal(brief.programs,undefined);assert.equal(brief.icons[0].originalIconPng,undefined);
 const newTarget='D:\\Клуб\\Steam\\steam.exe';
 const mapped=await call(editUrl,'POST',key,{sourceId:a.id,capturedAt:refreshed.capturedAt,
   icons:[{...refreshed.grid.icons[0],target:newTarget},grid.icons[1]]});
 await rollout({...layout,capturedAt:mapped.capturedAt});
 const targetEdit=await work(b);
 assert.equal(targetEdit.grid.programs,undefined);
 assert.equal(targetEdit.grid.icons[0].originalTarget,undefined);
 assert.equal(targetEdit.grid.icons[0].target,newTarget);assert.equal(targetEdit.grid.icons[0].iconPng,png);
 assert.equal(targetEdit.content,null);
 await result(b,{id:targetEdit.id,success:true,summary:'ok'});
 console.log('PASS: icon refresh preserves grid and aliases, private program catalogue, D: target and original icon');
 await call('admin/desktop/capture','POST',key,{sourceId:a.id,includeContent:true,confirm:true},204);
 const snapshotId=(await work(a)).id;
 const returnContent=(entries,code)=>result(a,{id:snapshotId,success:true,summary:'test',grid,content:{entries}},code);
 for(const entry of [{path:'folder',kind:'directory'},{path:'Steam.lnk',kind:'file',data:'AA=='},{path:'folder/Game.lnk',kind:'shortcut',exe:'app.exe',parent:'App'}])
  await returnContent([entry],400);
 await returnContent([{path:'Steam.lnk',kind:'shortcut',exe:'steam.exe',parent:'Steam'}],204);
 const savedDesktop=(await call('admin/desktop/layouts?detail='+a.id)).profiles[0];
 const customization={sourceId:a.id,capturedAt:savedDesktop.capturedAt,icons:[{...grid.icons[0],target:'C:\\Program Files\\Steam\\steam.exe'},grid.icons[1]]};
 await call(editUrl,'POST',key,{...customization,icons:[{...grid.icons[0],target:'C:\\Windows\\cmd.exe'},grid.icons[1]]},400);
 const savedEdit=await call(editUrl,'POST',key,customization);
 await rollout({...layout,includeContent:true,agentIds:[a.id],applySource:true,capturedAt:savedEdit.capturedAt});
 const atSource=await work(a);assert.equal(atSource.grid.icons[0].target,customization.icons[0].target);
 await result(a,{id:atSource.id,success:true,summary:'ok'});
 console.log('PASS: shortcut-only desktop, screenshot rejection, atomic validation and ordered wallpaper rollout');
 // The source is an authorized remote agent with no PIN and no local admin session.
 await modernDesktop(remote);
 const imageWork=(pc,code=200)=>call('agent/'+pc.id+'/desktop/work?shortcuts=1&backgrounds=1&slides=1','GET',pc.token,undefined,code);
 const grab={sourceId:remote.id,includeContent:true,confirm:true,captureBackgrounds:'both'};
 const detailImages=async()=>(await call('admin/desktop/layouts?detail='+remote.id)).profiles[0];
 const jpeg=Buffer.from(picture.jpeg,'base64');
 const backdrops={desktop:picture.jpeg,lock:Buffer.concat([jpeg.subarray(0,2),Buffer.from([255,254,0,3,65]),jpeg.subarray(2)]).toString('base64')};
 const captured={success:true,summary:'captured',content:{entries:[]},grid,backdrops};
 for(const body of [{...grab,confirm:false},{...grab,captureBackgrounds:'screen'},{...grab,refreshMetadata:true}]){
  await call(captureUrl,'POST',key,body,400);
 }
 await call(captureUrl,'POST',key,grab,204);
 await work(remote,204); // A legacy agent may not handle a background capture.
 await call(captureUrl,'POST',key,{...grab,captureBackgrounds:null},204);
 const noPhotos=await imageWork(remote);
 await result(remote,{...captured,id:noPhotos.id},400);
 await result(remote,{id:noPhotos.id,success:false,summary:'cancel'});
 await call(captureUrl,'POST',key,grab,204);
 const taking=(await call('admin/desktop/layouts')).tasks.find(t=>t.agentId===remote.id&&t.state==='queued');
 assert.equal(Date.parse(taking.expiresAt)-Date.parse(taking.createdAt),10000);
 const imageJob=await imageWork(remote);assert.equal(imageJob.captureBackgrounds,'both');
 assert.equal(imageJob.id,taking.id);
 await result(remote,{...captured,id:imageJob.id,backdrops:{desktop:'AA=='}},400);
 await result(remote,{...captured,id:imageJob.id,preview:picture.jpeg},400);
 await result(remote,{...captured,id:imageJob.id});
 const sample=await detailImages();assert.deepEqual(sample.backdrops,backdrops);
 const shortList=await call('admin/desktop/layouts');
 assert.ok(shortList.profiles.some(p=>p.sourceId===remote.id&&p.hasDesktop&&p.hasLock&&!p.backdrops));
 assert.ok(!JSON.stringify(shortList).includes(picture.jpeg));
 const sendPhotos={agentIds:[b.id],sourceId:remote.id,capturedAt:sample.capturedAt,confirm:true,profileBackgrounds:'both',skipGrid:true};
 for(const bad of [{...sendPhotos,background:picture},{...sendPhotos,includeContent:true},{...sendPhotos,profileBackgrounds:'screen'}])
  await call('admin/desktop/rollout','POST',key,bad,400);
 await rollout(sendPhotos);
 for(const which of ['desktop','lock']){
  const photo=await imageWork(b);
  assert.equal(photo.kind,'wallpaper-'+which);
  assert.deepEqual(photo.background,{target:which,jpeg:backdrops[which]});
  assert.ok(!photo.grid&&!photo.content);
  await result(b,{id:photo.id,success:true,summary:'ok'});
 }
 await imageWork(b,204);
 await call(captureUrl,'POST',key,{...refresh,sourceId:remote.id,capturedAt:sample.capturedAt},204);
 const refreshJob=await imageWork(remote);
 assert.ok(!refreshJob.captureBackgrounds);
 await result(remote,{...captured,id:refreshJob.id,backdrops:null});
 const renewed=await detailImages();assert.deepEqual(renewed.backdrops,backdrops);
 const adjusted=await call(editUrl,'POST',key,{...customization,sourceId:remote.id,capturedAt:renewed.capturedAt});
 assert.deepEqual((await detailImages()).backdrops,backdrops);
 await call('admin/desktop/rollout','POST',key,sendPhotos,409);
 await rollout({...sendPhotos,capturedAt:adjusted.capturedAt,skipGrid:false,profileBackgrounds:'lock'});
 const iconsOnly=await imageWork(b);assert.ok(iconsOnly.grid&&!iconsOnly.background);
 await result(b,{id:iconsOnly.id,success:true,summary:'ok'});
 const lockOnly=await imageWork(b);assert.equal(lockOnly.background.jpeg,backdrops.lock);
 await result(b,{id:lockOnly.id,success:true,summary:'ok'});
 await imageWork(b,204);
 await call(captureUrl,'POST',key,{...grab,captureBackgrounds:'desktop'},204);
 const oneImage=await imageWork(remote);
 await result(remote,{...captured,id:oneImage.id},400);
 await result(remote,{...captured,id:oneImage.id,grid:{...grid,icons:[]},backdrops:{desktop:backdrops.desktop}});
 const justWallpaper=await detailImages();
 assert.ok(justWallpaper.hasDesktop&&!justWallpaper.hasLock&&!justWallpaper.backdrops.lock);
 await call('admin/desktop/rollout','POST',key,{...sendPhotos,capturedAt:justWallpaper.capturedAt},409);
 await rollout({...sendPhotos,capturedAt:justWallpaper.capturedAt,profileBackgrounds:'desktop'});
 const backgroundJob=await imageWork(b);
 assert.equal(backgroundJob.kind,'wallpaper-desktop');
 await result(b,{id:backgroundJob.id,success:true,summary:'ok'});
 await call('agent/'+remote.id+'/admin-pin/software','POST',remote.token,{session:'invalid'},403);
 console.log('PASS: immediate PIN-free capture, opt-in backgrounds, isolated summaries, revisions, partial and combined rollout');
 // Two independent streams, including one crossing a chunk boundary, with a stale revision in flight.
 {
  const agentJob=(pc,code=200,placement=false)=>call('agent/'+pc.id+'/desktop/work?shortcuts=1&backgrounds=1&exact=1&folders=1&slides=1'+(placement?'&placement=1':''),'GET',pc.token,undefined,code);
  const chunk=(pc,action,body,code)=>call('agent/'+pc.id+'/desktop/archive/'+action,'POST',pc.token,body,code);
  const block=256*1024;
  const frame2=Buffer.from(backdrops.lock,'base64');
  const shots=[...Array.from({length:Math.ceil(block/jpeg.length)},()=>jpeg),frame2];
  const desktop=Buffer.concat(shots),lock=Buffer.concat([frame2,jpeg]);
  const album=(id,frames,intervalMs,shuffle,position)=>({
    id,sha256:createHash('sha256').update(Buffer.concat(frames)).digest('hex'),
    lengths:frames.map(f=>f.length),intervalMs,shuffle,position
  });
  const start=async(placement=false)=>{
    await call(captureUrl,'POST',key,grab,204);
    return (await agentJob(remote,200,placement)).id;
  };
  const id=await start();
  const desktopSlides=album(id,shots,60000,true,4),lockSlides=album(id,[frame2,jpeg],0,false,0);
  const both={...backdrops,desktopSlides,lockSlides};
  const uploadPart={jobId:id,screen:'desktop',offset:0,data:desktop.subarray(0,block).toString('base64')};
  await chunk(b,'upload',uploadPart,404);
  await chunk(remote,'upload',{...uploadPart,screen:'../desktop'},400);
  await chunk(remote,'upload',uploadPart,204);
  await result(remote,{...captured,id,backdrops:both},400);
  assert.equal((await detailImages()).capturedAt,justWallpaper.capturedAt);
  await chunk(remote,'upload',{...uploadPart,offset:block,data:desktop.subarray(block).toString('base64')},204);
  await chunk(remote,'upload',{...uploadPart,screen:'lock',data:lock.toString('base64')},204);
  for (const bad of [{id:remote.id},{sha256:'0'.repeat(64)},{lengths:[1,desktop.length-1]},{position:6},{intervalMs:-1}]){
    await result(remote,{...captured,id,backdrops:{...both,desktopSlides:{...desktopSlides,...bad}}},400);
  }
  const exactGrid={width:2560,height:1392,stepX:75,stepY:98,rawCoordinates:true,
    icons:[{key:'Discord.lnk',x:679,y:792},{key:'Звук.lnk',x:360,y:798}],
    systemIcons:[{key:'recycleBin',x:2160,y:113}]};
  const exactContent={entries:[{path:'Discord.lnk',kind:'shortcut',recipe:'discord'},{path:'Звук.lnk',kind:'shortcut',recipe:'windows-sound'}]};
  const complete={...captured,id,backdrops:both,grid:exactGrid,content:exactContent,incompleteGrid:false};
  await result(remote,{...complete,grid:{...exactGrid,systemIcons:[{key:'other',x:1,y:2}]}},400);
  await result(remote,complete);
  const reference=await detailImages();
  assert.deepEqual(reference.grid.icons.map(i=>i.y),[792,798]);
  assert.equal(reference.desktopSlideCount,shots.length);
  assert.equal(reference.lockSlideCount,2);
  assert.deepEqual(reference.backdrops,backdrops);
  assert.equal(reference.grid.systemIcons[0].key,'recycleBin');
  assert.notEqual(reference.grid.rawCoordinates,true,'Legacy poll cannot attest raw positions');
  const placementRequest={agentIds:[b.id],confirm:true,sourceId:remote.id,capturedAt:reference.capturedAt,includeContent:true,exact:true};
  await call('admin/desktop/rollout','POST',key,{...placementRequest,alignToGrid:false},409);
  await call('admin/desktop/rollout','POST',key,{...placementRequest,exact:false,alignToGrid:true},400);
  await rollout({...placementRequest,alignToGrid:true});
  await agentJob(b,204); // A prerelease Agent with the same version but no capability receives nothing.
  await rollout({...placementRequest,alignToGrid:true});
  const aligned=await agentJob(b,200,true);
  assert.equal(aligned.alignToGrid,true);
  assert.equal(aligned.kind,'apply-content-exact');
  await result(b,{id:aligned.id,success:true,summary:'aligned synthetic'});
  await call('admin/desktop/rollout','POST',key,{agentIds:[b.id],confirm:true,
    background:{target:'desktop',jpeg:backdrops.desktop,slideshow:desktopSlides}},400);
  const batch={...sendPhotos,capturedAt:reference.capturedAt};
  await rollout({...batch,skipGrid:false,includeContent:true,exact:true});
  const sync=await agentJob(b);
  assert.equal(sync.kind,'apply-content-exact');
  assert.equal(sync.content.entries[0].recipe,'discord');
  assert.deepEqual(sync.grid.icons.map(i=>i.y),[792,798]);
  await result(b,{id:sync.id,success:true,partial:true,summary:'partial'});
  assert.equal((await call('admin/desktop/layouts')).tasks.find(t=>t.id===sync.id).state,'partial');
  // Deletion is a revision-bound operation on the saved template only. In-flight slide jobs
  // retain immutable content and remain readable after deletion of the source reference.
  const deleteUrl='admin/desktop/layouts/delete';
  const deletion={sourceId:remote.id,capturedAt:reference.capturedAt,confirm:true};
  await call(deleteUrl,'POST',remote.token,deletion,401);
  const crossOrigin=await fetch(base+'/api/v1/'+deleteUrl,{method:'POST',
    headers:{Authorization:'Bearer '+key,Origin:'https://invalid.example','Content-Type':'application/json'},
    body:JSON.stringify(deletion),redirect:'error'});
  assert.equal(crossOrigin.status,401);
  for(const bad of [{...deletion,confirm:false},{sourceId:remote.id,confirm:true},
    {...deletion,sourceId:'invalid'},{...deletion,capturedAt:'invalid'}])
    await call(deleteUrl,'POST',key,bad,400);
  await call(deleteUrl,'POST',key,{...deletion,sourceId:unknown},404);
  await call(deleteUrl,'POST',key,{...deletion,capturedAt:new Date(0).toISOString()},409);
  await call(captureUrl,'POST',key,grab,204);
  const queuedCapture=(await call('admin/desktop/layouts')).tasks.find(t=>t.agentId===remote.id&&t.state==='queued');
  assert.ok(queuedCapture);
  await call(deleteUrl,'POST',key,deletion,409);
  await call('admin/desktop/tasks/'+queuedCapture.id+'/cancel','POST',key,{agentId:remote.id,confirm:true},204);
  await call(captureUrl,'POST',key,{sourceId:remote.id,includeContent:true,confirm:true,refreshMetadata:true,capturedAt:reference.capturedAt},204);
  const refreshPending=await agentJob(remote);
  await call(deleteUrl,'POST',key,deletion,409);
  await result(remote,{id:refreshPending.id,success:false,summary:'Cancel fixture refresh'});
  const beforeDelete=await call('admin/desktop/layouts');
  assert.ok(beforeDelete.profiles.some(p=>p.sourceId===a.id));
  await call(deleteUrl,'POST',key,deletion,204);
  await call(deleteUrl,'POST',key,deletion,404);
  assert.equal(await detailImages(),undefined);
  const afterDelete=await call('admin/desktop/layouts');
  assert.deepEqual(afterDelete.profiles,beforeDelete.profiles.filter(p=>p.sourceId!==remote.id));
  assert.deepEqual(afterDelete.tasks,beforeDelete.tasks);
  assert.ok((await call('admin/agents')).some(p=>p.id===remote.id));
  await call('admin/desktop/rollout','POST',key,placementRequest,404);
  const replacement=await start(true);
  await result(remote,{...captured,id:replacement,grid:exactGrid,content:exactContent,incompleteGrid:false});
  const rawReference=await detailImages();
  assert.equal(rawReference.desktopSlideCount,0);
  assert.equal(rawReference.grid.rawCoordinates,true);
  for(const [screen,bytes,expected] of [['desktop',desktop,desktopSlides],['lock',lock,lockSlides]]){
   const task=await agentJob(b);
   assert.equal(task.kind,'wallpaper-'+screen);
   assert.equal(task.background.slideshow.sha256.toLowerCase(),expected.sha256);
   assert.equal(task.background.slideshow.intervalMs,expected.intervalMs);
   assert.equal(task.background.slideshow.shuffle,expected.shuffle);
   const request={jobId:task.id,screen,offset:0};
   await chunk(remote,'read',request,404);
   await chunk(b,'read',{...request,screen:screen==='lock'?'desktop':'lock'},409);
   for(let offset=0;offset<bytes.length;offset+=block){
    const read=await chunk(b,'read',{...request,offset},200);
    assert.equal(read.screen,screen);
    assert.deepEqual(Buffer.from(read.data,'base64'),bytes.subarray(offset,offset+block));
   }
   await result(b,{id:task.id,success:true,summary:'ok'});
   await chunk(b,'read',request,404);
  }
  await rollout({...placementRequest,capturedAt:rawReference.capturedAt,alignToGrid:false});
  const free=await agentJob(b,200,true);
  assert.equal(free.alignToGrid,false);
  assert.equal(free.grid.rawCoordinates,true);
  assert.deepEqual(free.grid.icons.map(i=>i.y),[792,798]);
  await result(b,{id:free.id,success:true,summary:'free synthetic'});
  await agentJob(b,204,true);
  console.log('PASS: explicit grid/free placement capability, old client non-delivery and raw proof');
  console.log('PASS: exact coordinates, local shortcut recipes, native icons, partial status, both slideshows, integrity, blocks and in-flight reference isolation');
  console.log('PASS: reference delete authorization, source revision, pending capture rejection, retained queued streams, history and station registration');
 }
 const studio='admin/agents/'+a.id+'/process-view',leaseId='f'.repeat(32);
 const startup={leaseId,startup:true};
 const entry={id:'a'.repeat(64),name:'Steam',source:'run',enabled:true,canChange:true};
 const request={leaseId,id:entry.id,enabled:false};
 const liveReport=(body,status=204)=>call('agent/'+a.id+'/process-view','POST',a.token,{leaseId,processes:[],...body},status);
 await call(studio,'POST',key,startup);
 await call(studio+'/startup','POST',key,request,409);
 await liveReport({startup:[entry,entry]},409);
 await liveReport({startup:[{...entry,canChange:false}]});
 await call(studio+'/startup','POST',key,request,409);
 await liveReport({startup:[{...entry,name:'Example'}]},409);
 await liveReport({startup:[entry]});
 await call(studio+'/startup','POST',key,{...request,enabled:true},409);
 await call(studio+'/startup','POST',key,request,204);
 await call(studio+'/startup','POST',key,request,409);
 const pollStartup=async()=> (await call('agent/'+a.id+'/heartbeat','POST',a.token,{pinProtection:true,stationTools:true})).inspection;
 const action=await pollStartup();
 assert.equal(action.startup,true);
 assert.equal(action.change.id,entry.id);
 assert.equal(action.change.enabled,false);
 assert.equal((await pollStartup()).change,null);
 await liveReport({startup:[{...entry,id:'b'.repeat(64),enabled:false}],requestId:action.change.requestId,result:'ok'});
 const updated=await call(studio,'POST',key,startup);
 assert.equal(updated.startup[0].enabled,false);
 assert.equal(updated.pending,false);
 await call(studio+'/stop','POST',key,{leaseId},204);
 const inspect={leaseId,studioDialog:'sound'};
 await call(studio,'POST',key,inspect);
 assert.equal((await call('agent/'+a.id+'/heartbeat','POST',a.token,{pinProtection:true,stationTools:true})).inspection.studioDialog,'sound');
 const window={dialog:'sound',pid:42,controls:[{kind:'tab',name:'Recording'}]};
 const report={leaseId,processes:[],window};
 await call('agent/'+a.id+'/process-view','POST',a.token,{...report,window:{...window,controls:[{kind:'edit',name:'text'}]}},409);
 await call('agent/'+a.id+'/process-view','POST',a.token,report,204);
 assert.deepEqual((await call(studio,'POST',key,inspect)).window.controls,window.controls);
 await call(studio+'/stop','POST',key,{leaseId},204);
 // Studio transmits fixed failure codes only. No raw device error or subsequent scan after a terminal result.
 const failedLease={leaseId:'9'.repeat(32),studioDialog:'application'};
 await call(studio,'POST',key,failedLease);
 const failScan=(result,code=204,extra={})=>call('agent/'+a.id+'/process-view','POST',a.token,{leaseId:failedLease.leaseId,processes:[],result,...extra},code);
 await failScan('C:/Users/private',409);
 await failScan('uia-unsupported',409,{requestId:'1'.repeat(32)});
 await failScan('studio-busy');
 assert.equal((await call(studio,'POST',key,failedLease)).result,'studio-busy');
 assert.equal((await call('agent/'+a.id+'/heartbeat','POST',a.token,{pinProtection:true,stationTools:true})).inspection.studioDialog,'application');
 await failScan('uia-unsupported');
 assert.equal((await call(studio,'POST',key,failedLease)).result,'uia-unsupported');
 assert.ok(!(await call('agent/'+a.id+'/heartbeat','POST',a.token,{pinProtection:true,stationTools:true})).inspection);
 await failScan('studio-busy',409);
 await call(studio+'/stop','POST',key,{leaseId:failedLease.leaseId},204);
 const appLease={leaseId:'e'.repeat(32),studioDialog:'application'};
 const appWindow={dialog:'application',application:'Example',pid:415,controls:[{name:'Открыть',kind:'button'}]};
 await call(studio,'POST',key,appLease);
 const appReport={leaseId:appLease.leaseId,processes:[],window:appWindow};
 await call('agent/'+a.id+'/process-view','POST',a.token,report,409);
 await call('agent/'+a.id+'/process-view','POST',a.token,{...appReport,window:{...appWindow,controls:[{kind:'edit',name:'test'}]}},409);
 await call('agent/'+a.id+'/process-view','POST',a.token,appReport,204);
 assert.deepEqual((await call(studio,'POST',key,appLease)).window,appWindow);
 assert.ok(!(await call('agent/'+a.id+'/heartbeat','POST',a.token,{pinProtection:true,stationTools:true})).inspection);
 await call(studio+'/stop','POST',key,{leaseId:appLease.leaseId},204);
 const bytes=Buffer.from('F5 transfer mock'),sha=createHash('sha256').update(bytes).digest('hex');
 const offer={targetId:b.id,name:'sample.txt',size:bytes.length,sha256:sha};
 await tx(a,'list',{},403,'bad');await tx(a,'offer',{...offer,targetId:unknown},409);
 await tx(a,'offer',{...offer,name:'../sample.txt'},400);await tx(a,'offer',{...offer,name:'CON.txt'},400);await tx(a,'offer',{...offer,size:17*1024*1024},400);
 const t=await tx(a,'offer',offer);assert.equal(t.state,'offered');
 const hint=await call('agent/'+b.id+'/heartbeat','POST',b.token,{snapshot:null,pinProtection:true,stationTools:true});assert.equal(hint.transferPending,true);assert(!JSON.stringify(hint).includes('sample.txt'));
 assert.equal((await call('agent/'+c.id+'/heartbeat','POST',c.token,{snapshot:null,pinProtection:true,stationTools:true})).transferPending,false);
 await tx(a,'upload',{id:t.id,offset:0,data:bytes.toString('base64')},409);
 await tx(a,'accept',{id:t.id},403);await tx(c,'accept',{id:t.id},404);
 await tx(b,'accept',{id:t.id},403,'bad');await tx(b,'read',{id:t.id,offset:0},409);
 await tx(b,'accept',{id:t.id});await tx(b,'upload',{id:t.id,offset:0,data:bytes.toString('base64')},403);
 await tx(a,'upload',{id:t.id,offset:1,data:bytes.toString('base64')},409);
 const ready=await tx(a,'upload',{id:t.id,offset:0,data:bytes.toString('base64')});assert.equal(ready.state,'ready');
 await tx(a,'read',{id:t.id,offset:0},403);await tx(c,'read',{id:t.id,offset:0},404);
 await call('admin/agents/admin-pin','POST',key,{agentIds:[b.id],pin:'345678'},204);
 await tx(b,'read',{id:t.id,offset:0},403);
 b.session=(await call('agent/'+b.id+'/admin-pin/verify','POST',b.token,{pin:'345678'})).session;
 const chunk=await tx(b,'read',{id:t.id,offset:0});assert.deepEqual(Buffer.from(chunk.data,'base64'),bytes);
 await tx(b,'receipt',{id:t.id,sha256:'0'.repeat(64)},400);
 await tx(b,'receipt',{id:t.id,sha256:sha},204);await tx(b,'receipt',{id:t.id,sha256:sha},204);
 await tx(b,'read',{id:t.id,offset:0},409);
 assert.equal((await call('agent/'+b.id+'/heartbeat','POST',b.token,{snapshot:null,pinProtection:true,stationTools:true})).transferPending,false);
 const bad=await tx(a,'offer',{...offer,sha256:'0'.repeat(64)});await tx(b,'accept',{id:bad.id});await tx(a,'upload',{id:bad.id,offset:0,data:bytes.toString('base64')},400);await tx(b,'read',{id:bad.id,offset:0},409);
 const cancel=await tx(a,'offer',offer);await tx(b,'cancel',{id:cancel.id},204);await tx(a,'upload',{id:cancel.id,offset:0,data:bytes.toString('base64')},409);
 console.log('PASS: desktop layout authorization, batch scope, capture/repair; file consent, PIN rotation, hash and isolation');
}finally{for(const p of peers)await call('admin/agents/'+p.id,'DELETE',key,undefined,204);}

await import('./station_policies.mjs');
// Node 22.18+ supports direct type stripping for the independent target selector.
if(process.features.typescript)await import('./policy_targets.mjs');
