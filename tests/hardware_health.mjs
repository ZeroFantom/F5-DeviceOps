import assert from 'node:assert/strict';
const base=process.env.F5_TEST_URL||'http://127.0.0.1:5275',key=process.env.F5_ADMIN_KEY;
async function call(path,method='GET',token=key,body,expected=200){const r=await fetch(base+'/api/v1/'+path,{method,headers:{Authorization:'Bearer '+token,...(body===undefined?{}:{'Content-Type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body)});assert.equal(r.status,expected,path);const t=await r.text();return t&&r.ok?JSON.parse(t):null;}
const pc=await call('admin/agents','POST',key,{name:'HEALTH-MOCK-'+Date.now(),club:'LAB'});const a='agent/'+pc.id,s='service/'+pc.id,path='admin/agents/'+pc.id+'/hardware';
try{
 const policy={enabled:true,threshold:60,minimumCoverage:60,cooldownMinutes:360,recipients:[123]};
 await call('admin/telegram/missing/health-alerts','POST',pc.token,policy,401);
 await call('admin/telegram/missing/health-alerts','POST',key,{...policy,cooldownMinutes:1},400);
 await call('admin/telegram/missing/health-alerts','POST',key,policy,404);
 const stamp=new Date().toISOString(),snapshot={machine:'PC',os:'Windows fixture',devices:[{class:'Keyboard',name:'Test keyboard',status:'OK'},{class:'Mouse',name:'Test mouse',status:'OK'}],inventoryAt:stamp,displays:[{name:'Generic PnP',code:'DEL1234',width:2560,height:1440,hertz:165,primary:true}]};
 await call(a+'/heartbeat','POST',pc.token,{snapshot:{...snapshot,displays:[{...snapshot.displays[0],hertz:1001}]}},400);
 await call(a+'/heartbeat','POST',pc.token,{snapshot});
 let d=await call(path);assert.equal(d.inventory.displays[0].hertz,165);assert.equal(d.health.score,null);
 const capture=path+'/peripheral-baseline',confirm={confirm:true,inventoryAt:stamp};
 assert.equal(d.peripheralBaseline.state,'not-configured');
 await call(capture,'POST',pc.token,confirm,401);
 await call(capture,'POST',key,{...confirm,confirm:false},400);
 await call(capture,'POST',key,{...confirm,inventoryAt:new Date(Date.parse(stamp)-1000).toISOString()},409);
 await call(capture,'POST',key,confirm,204);
 d=await call(path);assert.equal(d.peripheralBaseline.state,'match');assert.equal(d.peripheralBaseline.expected.length,2);
 const modified={...snapshot,inventoryAt:new Date(Date.parse(stamp)+1000).toISOString(),devices:[snapshot.devices[0],{class:'Mouse',name:'Replacement mouse',status:'OK'}]};
 await call(a+'/heartbeat','POST',pc.token,{snapshot:modified});
 d=await call(path);assert.equal(d.peripheralBaseline.state,'changed');assert.equal(d.peripheralBaseline.missing[0].name,'Test mouse');assert.equal(d.peripheralBaseline.added[0].name,'Replacement mouse');assert.deepEqual(d.equipmentHistory.map(e=>e.kind),['baseline-set','changed']);
 await call(a+'/heartbeat','POST',pc.token,{snapshot:modified});assert.equal((await call(path)).equipmentHistory.length,2);
 await call(a+'/heartbeat','POST',pc.token,{snapshot:{...snapshot,inventoryError:'Fixture error'}});
 d=await call(path);assert.equal(d.peripheralBaseline.state,'unknown');assert.equal(d.peripheralBaseline.missing.length,0);assert.equal(d.equipmentHistory.length,2);
 await call(capture,'POST',key,confirm,409);
 await call(a+'/heartbeat','POST',pc.token,{snapshot:{...snapshot,inventoryAt:new Date(Date.parse(stamp)+2000).toISOString()}});d=await call(path);assert.equal(d.peripheralBaseline.state,'match');assert.deepEqual(d.equipmentHistory.map(e=>e.kind),['baseline-set','changed','restored']);
 const sample={cpu:'Fixture',board:'Test board',cpuLoad:100,cpuTemperature:70,ramTotal:16000000000,ramFree:8000000000,gpus:[{name:'GPU',driver:'1',temperature:70,load:100}],disks:[{name:'SSD',health:'Healthy',wear:10}],volumes:[{name:'C:',total:100*1073741824,free:50*1073741824}],warnings:[],detailedAt:stamp,monitors:[{model:'Test monitor',code:'DEL1234'}]};
 await call(s+'/hardware','POST',pc.serviceToken,{...sample,eventHealth:{at:stamp,groups:[]}},400);
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsHealthReady:true});
 await call(s+'/hardware','POST',pc.serviceToken,sample,204);
 d=await call(path);assert.equal(d.health.score,100);assert.equal(d.health.coverage,67);assert.equal(d.history.at(-1).healthScore,100);assert.equal(d.history.at(-1).healthCoverage,67);assert.equal(d.history.at(-1).healthRevision,2);const fleet=await call('admin/agents');assert.equal(fleet.find(x=>x.id===pc.id).health.score,100);assert.equal(d.latest.sample.monitors[0].model,'Test monitor');assert.equal(d.inventory.devices[0].name,'Test keyboard');
 const cc=path+'/component-baseline',creq={confirm:true,readingAt:d.latest.at};
 assert.equal(d.componentBaseline.state,'not-configured');
 await call(cc,'POST',pc.token,creq,401);
 await call(cc,'POST',key,{...creq,confirm:false},400);
 await call(cc,'POST',key,{...creq,readingAt:new Date(Date.parse(d.latest.at)-3600000).toISOString()},409);
 await call(cc,'POST',key,creq,204);
 d=await call(path);assert.equal(d.componentBaseline.state,'match');assert.equal(d.componentBaseline.categories.length,5);assert.equal(d.health.score,100);assert.equal(d.equipmentHistory.at(-1).scope,'components');assert.equal(d.equipmentHistory.at(-1).kind,'baseline-set');
 await call(path,'GET',pc.token,undefined,401);
 await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsHealthReady:true});
 const [job]=await call('admin/jobs/batch','POST',key,{agentIds:[pc.id],kind:'fix-windows-diagnose'});assert.equal(job.status,'queued');
 const poll=await call(s+'/heartbeat','POST',pc.serviceToken,{version:'0.9.9',fixesReady:true,windowsHealthReady:true});assert.equal(poll.job.id,job.jobId);
 await call(s+'/jobs/'+job.jobId+'/result','POST',pc.serviceToken,{state:'completed',summary:'Fixture',findings:[{key:'arbitrary',state:'ok'}]},404);
 await call(s+'/jobs/'+job.jobId+'/result','POST',pc.serviceToken,{state:'completed',summary:'Fixture',findings:[{key:'filesystem',state:'attention'},{key:'update-services',state:'ok'},{key:'profile-markers',state:'ok'}]});
 d=await call(path);assert.equal(d.health.coverage,75);assert.equal(d.health.factors.find(f=>f.key==='windows').score,35);assert(d.health.score<100);assert.equal((await call('admin/agents')).find(x=>x.id===pc.id).health.score,d.health.score);assert.equal(d.history.at(-1).healthScore,100);
 const eventPc=await call('admin/agents','POST',key,{name:'EVENT-MOCK-'+Date.now(),club:'LAB'});
 try{
  const path2='admin/agents/'+eventPc.id+'/hardware',s2='service/'+eventPc.id;
  const report={at:stamp,oldest:new Date(Date.parse(stamp)-8*86400000).toISOString(),groups:['whea','display','storage','controller','restart'].map(k=>({key:k,count24h:k==='whea'?3:0,count7d:k==='whea'?3:0,latest:k==='whea'?stamp:null,capped:false}))};
  await call(s2+'/hardware','POST',eventPc.serviceToken,{...sample,eventHealth:{...report,groups:report.groups.map(g=>g.key==='whea'?{...g,count24h:4}:g)}},400);
  await call(s2+'/hardware','POST',eventPc.serviceToken,{...sample,eventHealth:report},204);
  const eventData=await call(path2);assert.equal(eventData.health.factors.find(f=>f.key==='events').score,25);assert.equal(eventData.health.coverage,72);assert(eventData.health.score<100);assert.equal(eventData.latest.sample.eventHealth.groups[0].count24h,3);assert.equal(eventData.history.at(-1).healthScore,eventData.health.score);
  await call(path2,'GET',pc.token,undefined,401);
 }finally{await call('admin/agents/'+eventPc.id,'DELETE',key,undefined,204);}
 console.log('PASS: display modes, EDID, peripherals, health coverage, gaming load and API role isolation');
}finally{await call('admin/agents/'+pc.id,'DELETE',key,undefined,204);}
