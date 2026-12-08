// Isolated loopback API test: no actual desktop modification or network transfer to club PCs.
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
const base=process.env.F5_TEST_URL||'http://127.0.0.1:5275', key=process.env.F5_ADMIN_KEY;
if(!key)throw Error('F5_ADMIN_KEY required');
async function call(path,method='GET',token=key,body,expected=200){
 const r=await fetch(base+'/api/v1/'+path,{method,headers:{Authorization:'Bearer '+token,...(body===undefined?{}:{'Content-Type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body),redirect:'error'});
 assert.equal(r.status,expected,path+' status');const t=await r.text();return t&&r.ok?JSON.parse(t):null;
}
const peers=[];
async function create(name,club){
 const p=await call('admin/agents','POST',key,{name,club});peers.push(p);
 await call('admin/agents/admin-pin','POST',key,{agentIds:[p.id],pin:'654321'},204);
 await call('agent/'+p.id+'/heartbeat','POST',p.token,{snapshot:null,pinProtection:true,stationTools:true});
 p.session=(await call('agent/'+p.id+'/admin-pin/verify','POST',p.token,{pin:'654321'})).session;
 return p;
}
const work=(p,code=200)=>call('agent/'+p.id+'/desktop/work','GET',p.token,undefined,code);
const result=(p,body,code=204)=>call('agent/'+p.id+'/desktop/result','POST',p.token,body,code);
const tx=(p,op,body={},code=200,session=p.session)=>call('agent/'+p.id+'/transfer/'+op,'POST',p.token,{session,...body},code);
try{
 const a=await create('Layout-A','LAB-STATION'),b=await create('Layout-B','LAB-STATION'),c=await create('Layout-C','LAB-STATION'),d=await create('Layout-D','OTHER-STATION');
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
 const rgbAt=new Date().toISOString(),sdkDevices=[{name:'Logitech G502',vendor:'Logitech',type:5,leds:2,mode:'Direct',zones:['Logo','Wheel'],direct:true}],rgb={at:rgbAt,processes:['ghub','msi','signalrgb','fury-ctrl','openrgb'].map(key=>({key,state:key==='openrgb'?'observed':'not-observed'})),openRgb:sdkDevices},rgbSnapshot={machine:'Layout-A',os:'Windows',devices:[],inventoryAt:rgbAt,rgb};
 const hb='agent/'+a.id+'/heartbeat';
 await call(hb,'POST',a.token,{snapshot:{...rgbSnapshot,rgb:{...rgb,openRgb:[{...sdkDevices[0],leds:4097}]}},adminSession:a.session,pinProtection:true,stationTools:true},400);
 await call(hb,'POST',a.token,{snapshot:{...rgbSnapshot,rgb:{...rgb,openRgb:Array.from({length:32},()=>({...sdkDevices[0],zones:Array(64).fill('X'.repeat(160))}))}},adminSession:a.session,pinProtection:true,stationTools:true},400);
 await call(hb,'POST',a.token,{snapshot:rgbSnapshot,adminSession:a.session,pinProtection:true,stationTools:true});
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
 await call('admin/desktop/capture','POST',a.token,{sourceId:a.id},401);
 await call('admin/desktop/capture','POST',key,{sourceId:a.id},204);
 await work(b,204);
 const cap=await work(a);assert.equal(cap.kind,'capture');
 await result(b,{id:cap.id,success:true,summary:'Mock',grid},404);
 await result(a,{id:cap.id,success:true,summary:'Bad',grid:{...grid,width:0}},400);
 await result(a,{id:cap.id,success:true,summary:'Mock',grid});
 await result(a,{id:cap.id,success:true,summary:'Mock',grid});
 const dashboard=await call('admin/desktop/layouts');assert.deepEqual(dashboard.profiles.find(p=>p.sourceId===a.id).grid,grid);
 await call('admin/desktop/apply','POST',key,{sourceId:a.id,agentIds:[b.id],confirm:false},400);
 await call('admin/desktop/apply','POST',key,{sourceId:a.id,agentIds:[b.id,d.id],confirm:true},400);
 await work(b,204);
 await call('admin/desktop/apply','POST',key,{sourceId:a.id,agentIds:[b.id,c.id],confirm:true},204);
 for(const p of [b,c]){const task=await work(p);assert.equal(task.kind,'apply');assert.deepEqual(task.grid,grid);await result(p,{id:task.id,success:true,summary:'Mock only'});}
 await call('admin/desktop/repair','POST',key,{agentIds:[b.id],confirm:false},400);
 await call('admin/desktop/repair','POST',key,{agentIds:[b.id],confirm:true},204);const repair=await work(b);assert.equal(repair.kind,'repair');await result(b,{id:repair.id,success:true,summary:'Mock only'});
 const bytes=Buffer.from('F5 transfer mock'),sha=createHash('sha256').update(bytes).digest('hex');
 const offer={targetId:b.id,name:'sample.txt',size:bytes.length,sha256:sha};
 await tx(a,'list',{},403,'bad');await tx(a,'offer',{...offer,targetId:d.id},409);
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
