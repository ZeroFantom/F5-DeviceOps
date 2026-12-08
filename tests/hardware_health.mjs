import assert from 'node:assert/strict';
const base=process.env.F5_TEST_URL||'http://127.0.0.1:5275',key=process.env.F5_ADMIN_KEY;
async function call(path,method='GET',token=key,body,expected=200){const r=await fetch(base+'/api/v1/'+path,{method,headers:{Authorization:'Bearer '+token,...(body===undefined?{}:{'Content-Type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body)});assert.equal(r.status,expected,path);const t=await r.text();return t&&r.ok?JSON.parse(t):null;}
const pc=await call('admin/agents','POST',key,{name:'HEALTH-MOCK-'+Date.now(),club:'LAB'});const a='agent/'+pc.id,s='service/'+pc.id,path='admin/agents/'+pc.id+'/hardware';
try{
 const stamp=new Date().toISOString(),snapshot={machine:'PC',os:'Windows fixture',devices:[{class:'Keyboard',name:'Test keyboard',status:'OK'},{class:'Mouse',name:'Test mouse',status:'OK'}],inventoryAt:stamp,displays:[{name:'Generic PnP',code:'DEL1234',width:2560,height:1440,hertz:165,primary:true}]};
 await call(a+'/heartbeat','POST',pc.token,{snapshot:{...snapshot,displays:[{...snapshot.displays[0],hertz:1001}]}},400);
 await call(a+'/heartbeat','POST',pc.token,{snapshot});
 let d=await call(path);assert.equal(d.inventory.displays[0].hertz,165);assert.equal(d.health.score,null);
 const sample={cpu:'Fixture',cpuLoad:100,cpuTemperature:70,ramTotal:16000000000,ramFree:8000000000,gpus:[{name:'GPU',driver:'1',temperature:70,load:100}],disks:[{name:'SSD',health:'Healthy',wear:10}],volumes:[{name:'C:',total:100*1073741824,free:50*1073741824}],warnings:[],detailedAt:stamp,monitors:[{model:'Test monitor',code:'DEL1234'}]};
 await call(s+'/hardware','POST',pc.serviceToken,{...sample,eventHealth:{at:stamp,groups:[]}},400);
 await call(s+'/hardware','POST',pc.serviceToken,sample,204);
 d=await call(path);assert.equal(d.health.score,100);assert.equal(d.health.coverage,67);assert.equal(d.history.at(-1).healthScore,100);assert.equal(d.history.at(-1).healthCoverage,67);assert.equal(d.history.at(-1).healthRevision,2);const fleet=await call('admin/agents');assert.equal(fleet.find(x=>x.id===pc.id).health.score,100);assert.equal(d.latest.sample.monitors[0].model,'Test monitor');assert.equal(d.inventory.devices[0].name,'Test keyboard');
 await call(path,'GET',pc.token,undefined,401);
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsHealthReady:true});
 const [job]=await call('admin/jobs/batch','POST',key,{agentIds:[pc.id],kind:'fix-windows-diagnose'});assert.equal(job.status,'queued');
 const poll=await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsHealthReady:true});assert.equal(poll.job.id,job.jobId);
 await call(s+'/jobs/'+job.jobId+'/result','POST',pc.serviceToken,{state:'completed',summary:'Fixture',findings:[{key:'arbitrary',state:'ok'}]},404);
 await call(s+'/jobs/'+job.jobId+'/result','POST',pc.serviceToken,{state:'completed',summary:'Fixture',findings:[{key:'filesystem',state:'attention'},{key:'update-services',state:'ok'},{key:'profile-markers',state:'ok'}]});
 d=await call(path);assert.equal(d.health.coverage,75);assert.equal(d.health.factors.find(f=>f.key==='windows').score,35);assert(d.health.score<100);assert.equal((await call('admin/agents')).find(x=>x.id===pc.id).health.score,d.health.score);assert.equal(d.history.at(-1).healthScore,100);
 console.log('PASS: display modes, EDID, peripherals, health coverage, gaming load and API role isolation');
}finally{await call('admin/agents/'+pc.id,'DELETE',key,undefined,204);}
