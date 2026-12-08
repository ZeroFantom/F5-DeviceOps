// Independent JSON contract check on isolated CI server. No real service execution.
import assert from 'node:assert/strict';
const base=process.env.F5_TEST_URL||'http://127.0.0.1:5275';
const key=process.env.F5_ADMIN_KEY;
if(!key)throw Error('F5_ADMIN_KEY required');
async function call(path,method='GET',token=key,body,expected=200){
 const r=await fetch(base+'/api/v1/'+path,{method,headers:{Authorization:'Bearer '+token,...(body===undefined?{}:{'Content-Type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body)});
 assert.equal(r.status,expected,path+' HTTP status');const t=await r.text();return t?JSON.parse(t):null;
}
const pc=await call('admin/agents','POST',key,{name:'FIXES-MOCK-'+Date.now(),club:'LAB'});
const a='agent/'+pc.id,s='service/'+pc.id;
const batch=(kind,extra={})=>({agentIds:[pc.id],kind,...extra});
try{
 const snapshot={machine:'FIXES-MOCK',os:'Windows fixture',devices:[{class:'Mouse',name:'Test mouse',status:'OK'}],agentVersion:'0.3.1',maintenanceAllowed:true,elevated:false};
 await call(a+'/heartbeat','POST',pc.token,{snapshot});
 const job=await call('admin/agents/'+pc.id+'/jobs/device-test','POST');
 assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot})).job.id,job.id);
 const result={state:'completed',summary:'Mock device result'};
 await call(a+'/jobs/'+job.id+'/result','POST',pc.token,result);
 await call(a+'/jobs/'+job.id+'/result','POST',pc.token,result);
 let fleet=await call('admin/agents');assert(Array.isArray(fleet));let view=fleet.find(x=>x.id===pc.id);
 assert(view?.online,'heartbeat');assert.equal(view.snapshot.devices[0].name,'Test mouse');assert.equal(view.jobs.at(-1).state,'completed');assert.equal(view.jobs.at(-1).result,result.summary);
 console.log('PASS: independent JSON fleet snapshot and job persistence');
 await call('admin/jobs/batch','POST',key,batch('fix-apex-network'),400);
 const enqueue=async(kind,extra={})=>(await call('admin/jobs/batch','POST',key,batch(kind,extra)))[0];
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9'});
 assert.equal((await enqueue('fix-apex-network',{confirmNetwork:true})).status,'old-service');
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true});
 assert.equal((await enqueue('fix-apex-network',{confirmNetwork:true})).status,'network-profile-not-ready');
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,apexNetworkReady:true});
 for(const kind of ['fix-apex-network','fix-apex-network-restart']){
  const j=await enqueue(kind,{confirmNetwork:true});assert.equal(j.status,'queued');
  assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot:null})).job,null);
  assert.equal((await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true})).job,null);
  const poll=await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,apexNetworkReady:true});
  assert.equal(poll.job.id,j.jobId);assert.equal(poll.job.kind,kind);
  await call(s+'/jobs/'+j.jobId+'/result','POST',pc.serviceToken,{state:'completed',summary:'Mock only'});
  view=(await call('admin/agents')).find(x=>x.id===pc.id);assert.equal(view.jobs.at(-1).state,'completed');
 }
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
 const warp=await enqueue('fix-apex-warp',{confirmNetwork:true});assert.equal(warp.status,'queued');
 assert.equal((await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true})).job,null);
 const wp=await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,warpFallbackReady:true});assert.equal(wp.job.kind,'fix-apex-warp');
 await call(s+'/jobs/'+warp.jobId+'/result','POST',pc.serviceToken,{state:'completed',summary:'Mock only'});
 assert.equal((await enqueue('fix-windows-diagnose')).status,'old-service');
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsHealthReady:true});
 const diag=await enqueue('fix-windows-diagnose');assert.equal(diag.status,'queued');
 assert.equal((await call(a+'/heartbeat','POST',pc.token,{snapshot:null})).job,null);
 assert.equal((await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true})).job,null);
 const dp=await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsHealthReady:true});assert.equal(dp.job.id,diag.jobId);
 await call(s+'/jobs/'+diag.jobId+'/result','POST',pc.serviceToken,{state:'completed',summary:'Mock Windows health'});
 assert.equal((await call('admin/agents')).find(x=>x.id===pc.id).windowsHealthReady,true);
 console.log('PASS: Windows diagnostic capability and service-only delivery');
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
 console.log('PASS: Apex, WARP and package approvals, stale capability, role isolation and result persistence');
}finally{await call('admin/agents/'+pc.id,'DELETE',key,undefined,204);}
