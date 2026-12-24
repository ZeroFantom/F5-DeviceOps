import {checkResponse} from './openapi_response.mjs';
// Independent JSON contract check on isolated CI server. No real service execution.
import assert from 'node:assert/strict';
const base=process.env.F5_TEST_URL||'http://127.0.0.1:5275';
const key=process.env.F5_ADMIN_KEY;
if(!key)throw Error('F5_ADMIN_KEY required');
async function call(path,method='GET',token=key,body,expected=200){
 const r=await fetch(base+'/api/v1/'+path,{method,headers:{Authorization:'Bearer '+token,...(body===undefined?{}:{'Content-Type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body)});
 assert.equal(r.status,expected,path+' HTTP status');const t=await r.text(), value=t?JSON.parse(t):null;
 if(expected===200&&method==='POST'){
   const template=path.replace(/^(agent|service)\/[a-f0-9]{32}\/heartbeat$/i,'$1/{id}/heartbeat').replace(/^admin\/agents\/[a-f0-9]{32}\/jobs\/[^/]+$/i,'admin/agents/{id}/jobs/{kind}');
   if(['admin/agents','admin/jobs/batch','admin/agents/{id}/jobs/{kind}','agent/{id}/heartbeat','service/{id}/heartbeat'].includes(template))checkResponse('post','/api/v1/'+template,value);
 }
 return value;
}
const pc=await call('admin/agents','POST',key,{name:'FIXES-MOCK-'+Date.now(),club:'LAB'});
const a='agent/'+pc.id,s='service/'+pc.id;
const batch=(kind,extra={})=>({agentIds:[pc.id],kind,...extra});
try{
 const event={id:'a'.repeat(32),at:new Date().toISOString(),code:'realtime-unavailable'};
 await call(s+'/events','POST',pc.token,{events:[event]},401);
 await call(s+'/events','POST',pc.serviceToken,{events:[]},400);
 await call(s+'/events','POST',pc.serviceToken,{events:[event]},204);
 const rows=await call('admin/agents/'+pc.id+'/events');
 checkResponse('get','/api/v1/admin/agents/{id}/events',rows);
 assert(rows.some(e=>e.id===event.id&&e.source==='service'&&e.code===event.code));
 await call(s+'/management-address','GET',pc.token,undefined,401);
 const address=await call(s+'/management-address','GET',pc.serviceToken);
 checkResponse('get','/api/v1/service/{id}/management-address',address);
 assert.equal(address.address,null);
 assert.equal(address.ssh??null,null);
 await call(s+'/management-address?sshRepair=true','GET',pc.token,undefined,401);
 const repair=await call(s+'/management-address?sshRepair=true','GET',pc.serviceToken);
 assert.equal(repair.ssh??null,null); // plain HTTP never returns a profile
 const snapshot={machine:'FIXES-MOCK',os:'Windows fixture',devices:[{class:'Mouse',name:'Test mouse',status:'OK'}],agentVersion:'0.3.1',maintenanceAllowed:true,elevated:false};
 await call(a+'/heartbeat','POST',pc.token,{snapshot});
 const queued=await call('admin/agents/'+pc.id+'/jobs/inventory','POST');
 const cancelPath='admin/agents/'+pc.id+'/jobs/'+queued.id+'/cancel';
 await call(cancelPath,'POST',pc.token,undefined,401);
 await call('admin/agents/'+pc.id+'/jobs/invalid/cancel','POST',key,undefined,400);
 await call('admin/agents/'+pc.id+'/jobs/'+'0'.repeat(32)+'/cancel','POST',key,undefined,404);
 const cancelled=await call(cancelPath,'POST');assert.equal(cancelled.state,'cancelled');assert.equal(cancelled.cancelledBy,'server-key');checkResponse('post','/api/v1/admin/agents/{id}/jobs/{jobId}/cancel',cancelled);
 assert.deepEqual(await call(cancelPath,'POST'),cancelled);
 assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot})).job,null);
 await call(a+'/jobs/'+queued.id+'/result','POST',pc.token,{state:'completed',summary:'Invalid late result'},404);
 const job=await call('admin/agents/'+pc.id+'/jobs/device-test','POST');
 assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot})).job.id,job.id);
 await call('admin/agents/'+pc.id+'/jobs/'+job.id+'/cancel','POST',key,undefined,409);
 const result={state:'completed',summary:'Mock device result'};
 await call(a+'/jobs/'+job.id+'/result','POST',pc.token,result);
 await call(a+'/jobs/'+job.id+'/result','POST',pc.token,result);
 let fleet=await call('admin/agents');assert(Array.isArray(fleet));checkResponse('get','/api/v1/admin/agents',fleet);let view=fleet.find(x=>x.id===pc.id);
 assert(view?.online,'heartbeat');assert.equal(view.snapshot.devices[0].name,'Test mouse');assert.equal(view.jobs.at(-1).state,'completed');assert.equal(view.jobs.at(-1).result,result.summary);
 assert.equal(view.jobs.find(j=>j.id===queued.id).state,'cancelled');
 await call('admin/agents/'+pc.id+'/jobs/'+job.id+'/cancel','POST',key,undefined,409);
 console.log('PASS: independent JSON fleet snapshot, cancellation and job persistence');
 {
  const jobs='admin/agents/'+pc.id+'/jobs/';
  const cancel=(id,status=200,token=key,query='?active=true')=>call(jobs+id+'/cancel'+query,'POST',token,undefined,status);
  const pollAgent=()=>call(a+'/heartbeat','POST',pc.token,{snapshot});
  const pollService=(extra={})=>call(s+'/heartbeat','POST',pc.serviceToken,{version:'1.1.42',...extra});
  const finish=(channel,id,body,status=200)=>call(channel+'/jobs/'+id+'/result','POST',channel===a?pc.token:pc.serviceToken,body,status);
  const lookup=async id=>(await call('admin/agents')).find(row=>row.id===pc.id).jobs.find(row=>row.id===id);
  const stopped={state:'cancelled',summary:'Fixture stopped before changes'};
  const waiting=await call(jobs+'inventory','POST');
  for(const query of ['?active=wrong','?active=true&active=false'])await cancel(waiting.id,400,key,query);
  const immediate=await cancel(waiting.id);
  assert.equal(immediate.state,'cancelled');
  assert(!('cancelRequested' in immediate));
  await finish(a,waiting.id,{state:'cancelled',summary:immediate.result},404);
  assert.equal((await pollAgent()).job,null);

  const active=await call(jobs+'inventory','POST');
  const first=await pollAgent();
  assert.equal(first.job.id,active.id);
  assert(!('cancelRequested' in first.job || 'cancelJobId' in first));
  await finish(a,active.id,stopped,404);
  await cancel(active.id,401,pc.serviceToken);
  await cancel(active.id,409,key,'?active=false');
  const requested=await cancel(active.id);
  checkResponse('post','/api/v1/admin/agents/{id}/jobs/{jobId}/cancel',requested);
  assert.equal(requested.state,'delivered');
  assert.equal(requested.cancelRequested,true);
  assert.equal(requested.cancelledBy,'server-key');
  assert.deepEqual(await cancel(active.id),requested);
  await cancel(active.id,409,key,'');
  assert(!('cancelJobId' in await pollService()));
  const again=await pollAgent();
  assert.equal(again.cancelJobId,active.id);
  assert.deepEqual(again.job,requested);
  await call(jobs+'inventory','POST',key,undefined,409);
  await finish(s,active.id,stopped,404);
  await finish(a,active.id,stopped);
  await finish(a,active.id,stopped);
  await finish(a,active.id,{...stopped,summary:'Different result'},404);
  await finish(a,active.id,result,404);
  const confirmed=await cancel(active.id);
  assert.equal(confirmed.state,'cancelled');
  assert.equal(confirmed.result,stopped.summary);
  assert(!('cancelJobId' in await pollAgent()));
  const evt={id:'b'.repeat(32),at:new Date().toISOString(),code:'job-cancelled',jobId:active.id};
  await call(a+'/events','POST',pc.token,{events:[evt]},204);
  assert((await call('admin/agents/'+pc.id+'/events')).some(e=>e.code===evt.code&&e.jobId===active.id));

  // A paused or temporarily incompatible client still needs the ID, without reissuing the payload.
  const [scan]=await call('admin/jobs/batch','POST',key,batch('update-software-scan'));
  assert.equal(scan.status,'queued');
  assert.equal((await pollService()).job.id,scan.jobId);
  await finish(s,scan.jobId,stopped,404);
  await cancel(scan.jobId);
  const paused=await pollService({maintenancePaused:true});
  assert.equal(paused.job,null);
  assert.equal(paused.cancelJobId,scan.jobId);
  const desktop=await pollAgent();
  assert.equal(desktop.job,null);
  assert(!('cancelJobId' in desktop));
  const resumed=await pollService({jobId:scan.jobId,progress:'Fixture pending'});
  assert.equal(resumed.job.id,scan.jobId);
  assert.equal(resumed.job.cancelRequested,true);
  assert.equal(resumed.cancelJobId,scan.jobId);
  await finish(a,scan.jobId,stopped,404);
  await finish(s,scan.jobId,stopped);
  await finish(s,scan.jobId,stopped);
  assert.equal((await lookup(scan.jobId)).state,'cancelled');
  assert(!('cancelJobId' in await pollService()));

  // A real terminal result wins if the client finished before observing the request.
  for(const state of ['completed','failed','declined']){
    const race=await call(jobs+'inventory','POST');
    await pollAgent();
    await cancel(race.id);
    await finish(a,race.id,{state,summary:'Already finished'});
    await cancel(race.id,409);
    await finish(a,race.id,stopped,404);
    const saved=await lookup(race.id);
    assert.equal(saved.state,state);
    assert.equal(saved.cancelledBy,'server-key');
    assert(!('cancelRequested' in saved));
  }
  console.log('PASS: cooperative cancellation, role isolation, pause, retries, terminal races and event journal');
 }
 const rollback='admin/agents/'+pc.id+'/browser-privacy/rollback';
 await call(rollback,'POST',pc.token,{backupId:'0'.repeat(32),confirm:true},401);
 await call(rollback,'POST',key,{backupId:'../invalid',confirm:true},400);
 await call(rollback,'POST',key,{backupId:'0'.repeat(32),confirm:false},400);
 await call('admin/jobs/batch','POST',key,batch('fix-browser-privacy-rollback',{color:'0'.repeat(32)}),400);
 await call(s+'/heartbeat','POST',pc.serviceToken,{fixesReady:true});
 const privacy=(await call('admin/jobs/batch','POST',key,batch('fix-browser-privacy')))[0];assert.equal(privacy.status,'queued');
 await call(s+'/heartbeat','POST',pc.serviceToken,{fixesReady:true});
 await call(s+'/jobs/'+privacy.jobId+'/result','POST',pc.serviceToken,{state:'completed',summary:'Fixture privacy'});
 await call(rollback,'POST',key,{backupId:privacy.jobId,confirm:true},409);
 await call(s+'/heartbeat','POST',pc.serviceToken,{fixesReady:true,browserRollbackReady:true});
 await call(rollback,'POST',key,{backupId:'0'.repeat(32),confirm:true},409);
 const rb=await call(rollback,'POST',key,{backupId:privacy.jobId,confirm:true});
 assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot:null})).job,null);
 assert.equal((await call(s+'/heartbeat','POST',pc.serviceToken,{fixesReady:true})).job,null);
 const delivered=await call(s+'/heartbeat','POST',pc.serviceToken,{fixesReady:true,browserRollbackReady:true});assert.equal(delivered.job.id,rb.id);assert.equal(delivered.job.color,privacy.jobId);
 await call(s+'/jobs/'+rb.id+'/result','POST',pc.serviceToken,{state:'completed',summary:'Fixture rollback'});
 await call(rollback,'POST',key,{backupId:privacy.jobId,confirm:true},409);
 console.log('PASS: browser rollback authorization, backup selection and service capability');
 const browserModes=['edge','yandex','firefox','chrome'].map(key=>({key,state:'normal'}));
 assert.equal((await call('admin/jobs/batch','POST',key,batch('browser-edge-force')))[0].status,'old-service');
 await call(s+'/heartbeat','POST',pc.serviceToken,{fixesReady:true,browserModes});
 for(const target of ['all','edge','yandex','firefox','chrome']){
   for(const mode of ['force','normal']){
     const kind='browser-'+target+'-'+mode;
     const command=(await call('admin/jobs/batch','POST',key,batch(kind)))[0];assert.equal(command.status,'queued');
     assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot:null})).job,null);
     const poll=await call(s+'/heartbeat','POST',pc.serviceToken,{fixesReady:true,browserModes});
     assert.equal(poll.job.kind,kind);assert.equal(poll.job.id,command.jobId);
     await call(s+'/jobs/'+command.jobId+'/result','POST',pc.serviceToken,{state:'completed',summary:'Fixture browser policy'});
   }
 }
 assert.deepEqual((await call('admin/agents')).find(x=>x.id===pc.id).browserModes,browserModes);
 await call('admin/jobs/batch','POST',key,batch('browser-unknown-force'),400);
 await call('admin/jobs/batch','POST',key,{agentIds:[pc.id,pc.id],kind:'device-test-local'},400);
 const partialModes=browserModes.map(b=>({...b,state:b.key==='firefox'?'unknown':'normal'}));
 await call(s+'/heartbeat','POST',pc.serviceToken,{fixesReady:true,browserModes:partialModes});
 for(const kind of ['browser-all-force','browser-firefox-normal'])assert.equal((await call('admin/jobs/batch','POST',key,batch(kind)))[0].status,'not-ready');
 const edge=(await call('admin/jobs/batch','POST',key,batch('browser-edge-force')))[0];assert.equal(edge.status,'queued');
 assert.equal((await call(s+'/heartbeat','POST',pc.serviceToken,{fixesReady:true,browserModes:partialModes})).job.id,edge.jobId);
 await call(s+'/jobs/'+edge.jobId+'/result','POST',pc.serviceToken,{state:'completed',summary:'Fixture partial browser policy'});
 await call(s+'/heartbeat','POST',pc.serviceToken,{fixesReady:true,browserModes});
 console.log('PASS: explicit browser scopes, service routing and reported policy');
 const changes=[{key:'chrome',state:'forced'},{key:'edge',state:'disabled'}];
 const override=(browserChanges,status=200)=>call('admin/jobs/batch','POST',key,batch('browser-overrides',{browserChanges}),status);
 for(const invalid of [[],[changes[0],changes[0]],[{key:'fake',state:'normal'}],[{key:'chrome',state:'unknown'}]])await override(invalid,400);
 assert.equal((await override(changes))[0].status,'not-ready');
 const browserPolicy={fixesReady:true,browserModes:browserModes.map(b=>({...b,state:'normal',clubState:'normal'}))};
 await call(s+'/heartbeat','POST',pc.serviceToken,browserPolicy);
 assert.equal((await override(changes))[0].status,'queued');
 const individual=(await call(s+'/heartbeat','POST',pc.serviceToken,browserPolicy)).job;
 assert.deepEqual(individual.browserChanges,changes);
 await call(s+'/jobs/'+individual.id+'/result','POST',pc.serviceToken,{state:'completed',summary:'Mock only'});
 await call(s+'/heartbeat','POST',pc.serviceToken,{...browserPolicy,browserModes:browserPolicy.browserModes.map(b=>b.key==='chrome'?{...b,override:'forced',state:'forced'}:b)});
 assert.equal((await call('admin/agents')).find(p=>p.id===pc.id).browserModes.find(b=>b.key==='chrome').override,'forced');
 console.log('PASS: station browser overrides, reported policy and invalid mode rejection');
 const recovery='admin/agents/'+pc.id+'/game-recovery/pubg';
 await call(recovery,'POST',pc.token,{confirm:true},401);
 await call(recovery,'POST',key,{confirm:false},400);
 await call('admin/agents/'+pc.id+'/game-recovery/unknown','POST',key,{confirm:true},400);
 await call(recovery,'POST',key,{confirm:true},409);
 await call('admin/agents/admin-pin','POST',key,{agentIds:[pc.id],pin:'654321'},204);
 await call(a+'/heartbeat','POST',pc.token,{snapshot:{...snapshot,gameRecoveryReady:true},pinProtection:true});
 await call(recovery,'POST',key,{confirm:true},409);
 const autoPath='admin/agents/'+pc.id+'/game-maintenance';
 const observeIdle=async (run,maintenanceIdle,running=[],gameRecoveryAvailable)=>{
   const usage={runId:run.repeat(32),sequence:1,running,foreground:null,idle:gameRecoveryAvailable===undefined,maintenanceIdle,gameRecoveryAvailable};
   await call(a+'/heartbeat','POST',pc.token,{snapshot:{...snapshot,gameRecoveryReady:true},pinProtection:true,usage});
   return (await call(autoPath)).ready;
 };
 assert.equal(await observeIdle('c',false),false);
 assert.equal(await observeIdle('d',true),true);
 assert.equal(await observeIdle('e',true,['cs2']),true);
 assert.equal(await observeIdle('f',false,['lghub'],true),true);
 assert.equal(await observeIdle('a',false,[],false),false);
 assert.equal(await observeIdle('9',false,['cs2'],true),true);
 assert.equal((await call(autoPath)).activity,'game-observed');
 console.log('PASS: manual recovery during play, legacy clients and locked desktops');
 const compatibility='admin/station-compatibility/'+pc.id;
 const policy=await call(compatibility+'/policy');
 const ordinary=await call(compatibility+'/policy','POST',key,{revision:policy.policy.revision,mode:'ordinary',confirm:true});
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'1.1.0'});
 const window=await call(compatibility+'/maintenance','POST',key,{revision:ordinary.revision,minutes:15,confirm:true});
 assert.equal(await observeIdle('8',true,['cs2'],false),false); // An approved window cannot override a lock.
 const usage={runId:'b'.repeat(32),sequence:1,running:['cs2'],foreground:null,idle:true};
 await call(a+'/heartbeat','POST',pc.token,{snapshot:{...snapshot,gameRecoveryReady:true},pinProtection:true,usage});
 const recoveryJob=await call(recovery,'POST',key,{confirm:true});
 assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot:null,pinProtection:true})).job,null);
 const pin=(await call(a+'/admin-pin/verify','POST',pc.token,{pin:'654321'})).session;
 const rp=await call(a+'/heartbeat','POST',pc.token,{snapshot:{...snapshot,gameRecoveryReady:true},adminSession:pin,pinProtection:true});
 assert.equal(rp.job.id,recoveryJob.id);
 assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot:null,adminSession:pin,pinProtection:true})).job,null);
 await call('admin/agents/'+pc.id+'/jobs/'+recoveryJob.id+'/cancel?active=true','POST');
 const oneShot=await call(a+'/heartbeat','POST',pc.token,{snapshot:null,adminSession:pin,pinProtection:true});
 assert.equal(oneShot.job,null);
 assert.equal(oneShot.cancelJobId,recoveryJob.id);
 await call(a+'/jobs/'+recoveryJob.id+'/result','POST',pc.token,{state:'cancelled',summary:'Fixture technician stopped'});
 await call(recovery,'POST',key,{confirm:true},409);
 const history='admin/agents/'+pc.id+'/game-recovery-jobs';
 const reviewed=await call(history+'/'+recoveryJob.id+'/review','POST',key,{confirm:true,outcome:'stopped-unverified',note:'Fixture operation stopped'});
 assert.equal(reviewed.gameReview.outcome,'stopped-unverified');
 await call(compatibility+'/maintenance/'+window.id,'DELETE',key,undefined,204);
 console.log('PASS: game recovery maintenance window, PIN, single delivery and review');
 const localReport=a+'/admin-pin/peripheral-report';
 const report={id:'e'.repeat(32),session:pin,result:{state:'completed',summary:'Локальный тест периферии: оператор отметил замечания. Требуется проверка. Нажатия и аудио не сохранены.',findings:[{key:'mouse-buttons',state:'attention'}],operatorNote:'Мышь: срыв удержания ЛКМ'}};
 await call(localReport,'POST',pc.token,{...report,session:'invalid'},403);
 await call(localReport,'POST',pc.serviceToken,report,401);
 await call(localReport,'POST',pc.token,{...report,result:{...report.result,operatorNote:'x'.repeat(501)}},403);
 await call(localReport,'POST',pc.token,report,204);
 await call(localReport,'POST',pc.token,report,204);
 await call(localReport,'POST',pc.token,{...report,result:{...report.result,operatorNote:'Different note'}},403);
 const savedReport=(await call('admin/agents')).find(x=>x.id===pc.id).jobs.filter(j=>j.id===report.id);
 assert.equal(savedReport.length,1);assert.equal(savedReport[0].operatorNote,report.result.operatorNote);
 console.log('PASS: PIN-bound local peripheral report, note validation and idempotent storage');
 const sig='admin/agents/'+pc.id+'/signal-rgb', rgb={at:new Date().toISOString(),processes:['ghub','msi','signalrgb','fury-ctrl','openrgb'].map(key=>({key,state:key==='signalrgb'?'observed':'not-observed'}))};
 await call(sig,'POST',pc.token,{mode:'off',confirm:true},401);
 await call(sig,'POST',key,{mode:'brightness',brightness:101,confirm:true},400);
 await call(sig,'POST',key,{mode:'off',confirm:false},400);
 await call(sig,'POST',key,{mode:'off',confirm:true},409);
 await call(a+'/heartbeat','POST',pc.token,{snapshot:{...snapshot,rgb,maintenanceAllowed:true},adminSession:pin,pinProtection:true});
 const sj=await call(sig,'POST',key,{mode:'brightness',brightness:40,confirm:true});
 assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot:null,pinProtection:true})).job,null);
 const sr=await call(a+'/heartbeat','POST',pc.token,{snapshot:{...snapshot,rgb,maintenanceAllowed:true},adminSession:pin,pinProtection:true});
 assert.equal(sr.job.id,sj.id);assert.equal(sr.job.color,'40');
 await call(a+'/jobs/'+sj.id+'/result','POST',pc.token,{state:'completed',summary:'Fixture SignalRGB only'});
 await call('admin/jobs/batch','POST',key,batch('rgb-signal-off'),400);
 const open='admin/agents/'+pc.id+'/open-rgb',target='A'.repeat(64),device={name:'Fixture RGB mouse',vendor:'Fixture',type:5,leds:2,mode:'Direct',zones:['Logo'],direct:true,target},openWatch={at:new Date().toISOString(),processes:rgb.processes.map(p=>({...p,state:p.key==='openrgb'?'observed':'not-observed'})),openRgb:[device]};
 const request={target,color:'#112233',confirm:true};
 await call(open,'POST',pc.token,request,401);
 await call(open,'POST',key,{...request,confirm:false},400);
 await call(open,'POST',key,{...request,color:'invalid'},400);
 await call(open,'POST',key,request,409);
 await call(a+'/heartbeat','POST',pc.token,{snapshot:{...snapshot,rgb:{...openWatch,openRgb:[device,device]},maintenanceAllowed:true},adminSession:pin,pinProtection:true});
 await call(open,'POST',key,request,409);
 await call(a+'/heartbeat','POST',pc.token,{snapshot:{...snapshot,rgb:openWatch,maintenanceAllowed:true},adminSession:pin,pinProtection:true});
 await call(open,'POST',key,{...request,target:'B'.repeat(64)},409);
 const oj=await call(open,'POST',key,request);
 assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot:null,pinProtection:true})).job,null);
 const op=await call(a+'/heartbeat','POST',pc.token,{snapshot:{...snapshot,rgb:openWatch,maintenanceAllowed:true},adminSession:pin,pinProtection:true});
 assert.equal(op.job.id,oj.id);assert.equal(op.job.kind,'rgb-openrgb-device');assert.equal(op.job.color,target+':#112233');
 await call(a+'/jobs/'+oj.id+'/result','POST',pc.token,{state:'completed',summary:'Fixture OpenRGB only'});
 await call('admin/jobs/batch','POST',key,{...batch('rgb-openrgb-device'),color:target+':#112233'},400);
 const rgbHeartbeat={snapshot:{...snapshot,agentVersion:'1.1.42',maintenanceAllowed:false},remoteCommands:true,pinProtection:true};
 await call(a+'/heartbeat','POST',pc.token,rgbHeartbeat);
 for(const [kind,options,expected] of [['rgb-keyboard-persist',{color:'#BB33FF'},'#BB33FF'],['rgb-keyboard',{color:'#12A0F4'},'#BB33FF'],['rgb-keyboard-restore',{},null]]){
   const request=batch(kind,options);
   await call('admin/jobs/batch','POST',key,{...request,confirmServicing:true},400);
   await call('admin/jobs/batch','POST',key,{...request,agentIds:[pc.id,pc.id]},400);
   await call('admin/jobs/batch','POST',key,{...request,color:options.color?'#12QQ00':'#123456'},400);
   await call('admin/jobs/batch','POST',pc.token,request,401);
   const [entry]=await call('admin/jobs/batch','POST',key,request);
   assert.equal(entry.status,'queued');
   const {job}=await call(a+'/heartbeat','POST',pc.token,rgbHeartbeat);
   assert.equal(job.id,entry.jobId);
   assert.equal(job.origin,'admin-api');
   assert.equal(job.kind,kind);
   assert.equal(job.color,options.color??null);
   await call(a+'/jobs/'+entry.jobId+'/result','POST',pc.token,{state:'completed',summary:'Fixture keyboard only'});
   assert.equal((await call(a+'/heartbeat','POST',pc.token,rgbHeartbeat)).desiredRgb?.keyboard??null,expected);
 }
 console.log('PASS: temporary keyboard colour, restore, actor isolation and input validation');
 for(const [kind,color,state] of [['rgb-pc','#123456','completed'],['rgb-mouse','#654321','completed'],['rgb-mouse','#010203','failed'],['rgb-pc','#FFFFFF','failed']]){
  const [entry]=await call('admin/jobs/batch','POST',key,batch(kind,{color}));assert.equal(entry.status,'queued');
  assert.equal((await call(a+'/heartbeat','POST',pc.token,rgbHeartbeat)).job.id,entry.jobId);
  await call(a+'/jobs/'+entry.jobId+'/result','POST',pc.token,{state,summary:'Fixture only'});
 }
 assert.deepEqual((await call(a+'/heartbeat','POST',pc.token,rgbHeartbeat)).desiredRgb,{pc:'#123456',mouse:'#654321'});
 assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot:null,pinProtection:true})).desiredRgb,null);
 await call('admin/agents/'+pc.id+'/rgb-targets','DELETE',key,undefined,204);
 assert.equal((await call(a+'/heartbeat','POST',pc.token,rgbHeartbeat)).desiredRgb,null);
 for(const [url,watch,body] of [[sig,rgb,{mode:'off',confirm:true}],[open,openWatch,request]]){
  const beat={...rgbHeartbeat,snapshot:{...rgbHeartbeat.snapshot,rgb:watch}};
  await call(a+'/heartbeat','POST',pc.token,beat);
  const remote=await call(url,'POST',key,body);
  assert.equal((await call(a+'/heartbeat','POST',pc.token,beat)).job.id,remote.id);
  await call(a+'/jobs/'+remote.id+'/result','POST',pc.token,{state:'completed',summary:'Fixture remote RGB'});
 }
 console.log('PASS: RGB, SignalRGB, OpenRGB and automatic targets without a local PIN session');
 const peripheralBeat={...rgbHeartbeat,snapshot:{...rgbHeartbeat.snapshot,peripheralHealthReady:true}};
 await call(a+'/heartbeat','POST',pc.token,peripheralBeat);
 const [test]=await call('admin/jobs/batch','POST',key,batch('device-test-local'));
 assert.equal(test.status,'queued');
 assert.equal((await call(a+'/heartbeat','POST',pc.token,peripheralBeat)).job.id,test.jobId);
 await call(a+'/jobs/'+test.jobId+'/result','POST',pc.token,{state:'declined',summary:'Fixture only'});
 const grant={kind:'fix-windows-diagnose',requestId:'9'.repeat(32)}, local=a+'/admin-pin/local-operation';
 await call(s+'/local-job','POST',pc.serviceToken,grant,403);
 await call(local,'POST',pc.token,{...grant,session:'wrong'},403);
 await call(local,'POST',pc.token,{...grant,session:pin},204);
 await call(s+'/local-job','POST',pc.serviceToken,{...grant,kind:'fix-boot-diagnose'},403);
 await call(s+'/local-job','POST',pc.serviceToken,{...grant,requestId:'8'.repeat(32)},403);
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsHealthReady:true});
 const [queuedLocal]=await call(s+'/local-job','POST',pc.serviceToken,grant);
 assert.equal(queuedLocal.status,'queued');
 await call(s+'/local-job','POST',pc.serviceToken,grant,403);
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsHealthReady:true});
 await call(s+'/jobs/'+queuedLocal.jobId+'/result','POST',pc.serviceToken,{state:'declined',summary:'Fixture only'});
 console.log('PASS: local operations require a one-use PIN grant for the exact command');
 console.log('PASS: SignalRGB and selected OpenRGB command, unique target and PIN gate');
 await call('admin/jobs/batch','POST',key,batch('fix-apex-network'),400);
 const enqueue=async(kind,extra={})=>(await call('admin/jobs/batch','POST',key,batch(kind,extra)))[0];
 {
  // Synthetic heartbeats only. No installer runs, and a retry must not inherit an earlier decision.
  const app='update-nvidia-app', approved={confirmInstallation:true,confirmNvidiaAppTerms:true};
  const request=batch(app,approved), current=rgbHeartbeat.snapshot.agentVersion;
  const appService=(version=current)=>call(s+'/heartbeat','POST',pc.serviceToken,{version,automationStatus:'ready',automationReady:true});
  const appAgent=(agentVersion=current)=>call(a+'/heartbeat','POST',pc.token,{
    ...peripheralBeat,snapshot:{...peripheralBeat.snapshot,agentVersion}
  });
  const saved=async id=>(await call('admin/agents')).find(x=>x.id===pc.id).jobs.find(j=>j.id===id);
  for(const token of [pc.token,pc.serviceToken])await call('admin/jobs/batch','POST',token,request,401);
  const foreign=await fetch(base+'/api/v1/admin/jobs/batch',{method:'POST',headers:{
    Authorization:'Bearer '+key,'Content-Type':'application/json',Origin:'https://other.invalid'
  },body:JSON.stringify(request)});
  assert.equal(foreign.status,401);
  for(const extra of [
    {confirmInstallation:false},{confirmInstallation:undefined},{agentIds:[pc.id,pc.id]},
    {kind:'update-nvidia-driver'},{kind:'update-nvidia-check'},{kind:'update-ghub'},
    {confirmNvidiaBundle:true},{confirmGHubBeforeMouse:true},{confirmRestart:true},{confirmNetwork:true},
    {confirmServicing:true},{urgentRestart:true},{silentRestart:true},{restartReason:'fixture'},
    {color:'#112233'},{browserChanges:[{key:'chrome',state:'forced'}]},{unrecognized:true}
  ])await call('admin/jobs/batch','POST',key,{...request,...extra},400);
  await appAgent('1.1.36');await appService();
  assert.equal((await enqueue(app,approved)).status,'old-agent');
  await appAgent();await appService('1.1.36');
  assert.equal((await enqueue(app,approved)).status,'old-service');
  await appService();
  const stale=await enqueue(app,approved);
  assert.equal(stale.status,'queued');
  await appAgent('1.1.36');
  assert.equal((await appService()).job,null);
  assert.equal((await saved(stale.jobId)).state,'declined');
  await appAgent();
  for(const [kind,options] of [[app,approved],[app,{confirmInstallation:true}],
      [app,{confirmInstallation:true,confirmNvidiaAppTerms:false}],
      ['update-nvidia-driver',{confirmInstallation:true,confirmNvidiaBundle:true}]]){
    const entry=await enqueue(kind,options);
    assert.equal(entry.status,'queued');
    assert.equal((await appAgent()).job,null);
    const {job}=await appService();
    assert.equal(job.id,entry.jobId);
    assert.equal(job.kind,kind);
    assert.equal(job.confirmNvidiaBundle??false,!!options.confirmNvidiaBundle);
    if(options.confirmNvidiaAppTerms){
      assert.equal(job.confirmNvidiaAppTerms,true);
      assert.equal(job.origin,'admin-api');
      assert.equal(job.actor,'server-key');
    }else assert(!Object.hasOwn(job,'confirmNvidiaAppTerms'));
    await call(s+'/jobs/'+job.id+'/result','POST',pc.serviceToken,{state:'failed',summary:'Fixture only. No installer.'});
    const completed=await saved(job.id);
    assert.equal(completed.state,'failed');
    assert.equal(completed.confirmNvidiaAppTerms,job.confirmNvidiaAppTerms);
  }
  console.log('PASS: separate NVIDIA App terms, admin origin, current clients and no consent reuse');
 }
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9'});
 assert.equal((await enqueue('fix-apex-network',{confirmNetwork:true})).status,'old-service');
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true});
 assert.equal((await enqueue('fix-apex-network',{confirmNetwork:true})).status,'network-profile-not-ready');
 // An authenticated station cannot self-certify its region or borrow an unrelated address.
 const networkReady={version:'0.9.9',fixesReady:true,apexNetworkReady:true,zapretAllowed:true};
 const beforeNetwork=(await call('admin/agents')).find(row=>row.id===pc.id).jobs.length;
 assert.equal((await call(s+'/heartbeat','POST',pc.serviceToken,networkReady)).zapretAllowed,false);
 assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot:null,zapretAllowed:true})).zapretAllowed,false);
 for(const kind of ['fix-apex-network','fix-apex-network-restart']){
  const j=await enqueue(kind,{confirmNetwork:true});
  assert.equal(j.status,'region-blocked');assert.equal(j.jobId,null);
  assert.equal((await call(s+'/heartbeat','POST',pc.serviceToken,networkReady)).job,null);
 }
 view=(await call('admin/agents')).find(row=>row.id===pc.id);
 assert.equal(view.zapretAllowed,false);assert.equal(view.jobs.length,beforeNetwork);
 await call('admin/jobs/batch','POST',key,batch('fix-network-stage-zapret'),400);
 assert.equal((await enqueue('fix-network-stage-zapret',{confirmInstallation:true})).status,'old-service');
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,zapretStageReady:true});
 const stage=await enqueue('fix-network-stage-zapret',{confirmInstallation:true});assert.equal(stage.status,'queued');
 assert.equal((await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true})).job,null);
 const staged=await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,zapretStageReady:true});assert.equal(staged.job.kind,'fix-network-stage-zapret');
 await call(s+'/jobs/'+stage.jobId+'/result','POST',pc.serviceToken,{state:'completed',summary:'Mock only'});
 await call('admin/jobs/batch','POST',key,batch('fix-apex-warp'),400);
 assert.equal((await enqueue('fix-apex-warp',{confirmNetwork:true})).status,'warp-profile-not-ready');
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,warpFallbackReady:true});
 assert.equal((await enqueue('fix-apex-warp',{confirmNetwork:true})).status,'warp-profile-not-ready');
 const combined={version:'1.1.42',fixesReady:true,warpFallbackReady:true,combinedNetworkReady:true,apexNetworkReady:true};
 await call(s+'/heartbeat','POST',pc.serviceToken,combined);
 const warp=await enqueue('fix-apex-warp',{confirmNetwork:true});
 assert.equal(warp.status,'region-blocked');assert.equal(warp.jobId,null);
 assert.equal((await call(s+'/heartbeat','POST',pc.serviceToken,combined)).job,null);
 assert.equal((await enqueue('fix-windows-diagnose')).status,'old-service');
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsHealthReady:true});
 const diag=await enqueue('fix-windows-diagnose');assert.equal(diag.status,'queued');
 assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot:null})).job,null);
 assert.equal((await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true})).job,null);
 const dp=await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsHealthReady:true});assert.equal(dp.job.id,diag.jobId);
 await call(s+'/jobs/'+diag.jobId+'/result','POST',pc.serviceToken,{state:'completed',summary:'Mock Windows health'});
 assert.equal((await call('admin/agents')).find(x=>x.id===pc.id).windowsHealthReady,true);
 console.log('PASS: Windows diagnostic capability and service-only delivery');
 {
  // Synthetic station only. A JSON heartbeat receives these jobs, no USB hardware is touched.
  const approved={confirmServicing:true};
  const poll=version=>call(s+'/heartbeat','POST',pc.serviceToken,{version});
  const state=async id=>(await call('admin/agents')).find(x=>x.id===pc.id).jobs.find(j=>j.id===id).state;
  await call('admin/jobs/batch','POST',key,batch('usb-reconnect-any',approved),400);
  for(const kind of ['usb-reconnect-headset','usb-reconnect-mouse','usb-reconnect-keyboard','update-keyboard-check','update-keyboard-cache']){
   const request=batch(kind,approved);
   for(const token of [pc.token,pc.serviceToken])await call('admin/jobs/batch','POST',token,request,401);
   const foreign=await fetch(base+'/api/v1/admin/jobs/batch',{method:'POST',headers:{
     Authorization:'Bearer '+key,'Content-Type':'application/json',Origin:'https://other.invalid'
   },body:JSON.stringify(request)});
   assert.equal(foreign.status,401);
   await call('admin/agents/'+pc.id+'/jobs/'+kind,'POST',key,undefined,400);
   await call(a+'/admin-pin/local-operation','POST',pc.token,{kind,requestId:'a'.repeat(32),session:'fixture'},400);
   await call(s+'/local-job','POST',pc.serviceToken,{kind},400);
   await call('admin/jobs/batch','POST',key,batch(kind),400);
   for(const extra of [{confirmServicing:false},{agentIds:[pc.id,pc.id]},{color:'#112233'},{deviceId:'fixture'},
                      {restartReason:'fixture'},{browserChanges:[{key:'chrome',state:'forced'}]}])
    await call('admin/jobs/batch','POST',key,{...request,...extra},400);
   await poll('1.1.33');
   assert.equal((await enqueue(kind,approved)).status,'old-service');
   await poll('1.1.42');
   const stale=await enqueue(kind,approved);
   assert.equal(stale.status,'queued');
   assert.equal((await poll('1.1.33')).job,null);
   assert.equal(await state(stale.jobId),'declined');
   await poll('1.1.42');
   const job=await enqueue(kind,approved);
   assert.equal(job.status,'queued');
   assert.equal((await enqueue(kind,approved)).status,'busy');
   assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot:null})).job,null);
   const {job:usb}=await poll('1.1.42');
   assert.equal(usb.id,job.jobId);
   assert.equal(usb.kind,kind);
   assert.equal(usb.origin,'admin-api');
   assert.equal(usb.actor,'server-key');
   assert.equal(usb.color,null);
   assert.equal((await poll('1.1.33')).job,null);
   assert.equal(await state(job.jobId),'delivered');
   assert.equal((await poll('1.1.42')).job.id,job.jobId);
   const result={state:'completed',summary:'Fixture USB only'};
   await call(a+'/jobs/'+job.jobId+'/result','POST',pc.token,result,404);
   await call(s+'/jobs/'+job.jobId+'/result','POST',pc.serviceToken,result);
  }
  await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsHealthReady:true});
  console.log('PASS: USB confirmation, target and argument limits, audit, local denial and service version at dispatch');
 }
 await call('admin/jobs/batch','POST',key,batch('fix-windows-sfc-repair'),400);
 await call('admin/jobs/batch','POST',key,{agentIds:[pc.id,pc.id],kind:'fix-windows-sfc-repair',confirmServicing:true},400);
 await call(s+'/local-job','POST',pc.serviceToken,{kind:'fix-windows-sfc-repair'},400);
 assert.equal((await enqueue('fix-windows-sfc-verify',{confirmServicing:true})).status,'old-service');
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsServicingReady:true});
 for(const kind of ["fix-windows-sfc-verify","fix-windows-dism-check","fix-windows-dism-scan","fix-windows-dism-restore","fix-windows-sfc-repair"]){
  const j=await enqueue(kind,{confirmServicing:true});assert.equal(j.status,'queued');
  assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot:null})).job,null);
  assert.equal((await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true})).job,null);
  const p=await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsServicingReady:true});assert.equal(p.job.kind,kind);
  await call(s+'/jobs/'+j.jobId+'/result','POST',pc.serviceToken,{state:'completed',summary:'Mock only'});
 }
 console.log('PASS: explicit Windows servicing confirmation, capability and role isolation');
 assert.equal((await enqueue('fix-storage-health')).status,'old-service');
 assert.equal((await enqueue('fix-windows-chkdsk-read',{confirmServicing:true})).status,'old-service');
 await call('admin/jobs/batch','POST',key,batch('fix-windows-chkdsk-read'),400);
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsServicingReady:true,storageHealthReady:true});
 for(const kind of ['fix-storage-health','fix-windows-chkdsk-read']){
  const j=await enqueue(kind,{confirmServicing:true});assert.equal(j.status,'queued');
  assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot:null})).job,null);
  assert.equal((await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsServicingReady:true})).job,null);
  const p=await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsServicingReady:true,storageHealthReady:true});assert.equal(p.job.kind,kind);
  await call(s+'/jobs/'+j.jobId+'/result','POST',pc.serviceToken,{state:'completed',summary:'Mock only'});
 }
 console.log('PASS: storage capability, read-only CHKDSK confirmation and service isolation');
 assert.equal((await enqueue('fix-boot-diagnose')).status,'old-service');
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,bootHealthReady:true});
 const boot=await enqueue('fix-boot-diagnose');assert.equal(boot.status,'queued');
 assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot:null})).job,null);
 assert.equal((await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true})).job,null);
 const bp=await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,bootHealthReady:true});assert.equal(bp.job.id,boot.jobId);
 await call(s+'/jobs/'+boot.jobId+'/result','POST',pc.serviceToken,{state:'completed',summary:'Fixture boot only',findings:[{key:'boot-bcd',state:'ok'},{key:'boot-efi',state:'unknown'},{key:'boot-winre',state:'attention'}]});
 assert.equal((await call('admin/agents')).find(x=>x.id===pc.id).bootHealthReady,true);
 console.log('PASS: Boot diagnostic capability and typed findings');
 assert.equal((await enqueue('fix-game-network-diagnose')).status,'old-service');
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,gameNetworkReady:true});
 const net=await enqueue('fix-game-network-diagnose');assert.equal(net.status,'queued');
 assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot:null})).job,null);
 assert.equal((await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true})).job,null);
 const np=await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,gameNetworkReady:true});assert.equal(np.job.kind,'fix-game-network-diagnose');
 await call(s+'/jobs/'+net.jobId+'/result','POST',pc.serviceToken,{state:'completed',summary:'Fixture network only'});
 assert.equal((await call('admin/agents')).find(x=>x.id===pc.id).gameNetworkReady,true);
 await call(s+'/local-job','POST',pc.serviceToken,{kind:'fix-game-network-diagnose'},400);
 console.log('PASS: regional gate on Zapret and WARP, profile readiness and independent package staging');
}finally{await call('admin/agents/'+pc.id,'DELETE',key,undefined,204);}
