// PIN checks against disposable CI server. No local Windows actions.
import assert from 'node:assert/strict';
const base=process.env.F5_TEST_URL||'http://127.0.0.1:5275',key=process.env.F5_ADMIN_KEY;
if(!key)throw Error('F5_ADMIN_KEY required');
async function call(path,method='GET',token=key,body,expected=200){
 const r=await fetch(base+'/api/v1/'+path,{method,headers:{Authorization:'Bearer '+token,...(body===undefined?{}:{'Content-Type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body)});
 assert.equal(r.status,expected,path+' status');const t=await r.text();return t&&r.ok?JSON.parse(t):null;
}
const a=await call('admin/agents','POST',key,{name:'PIN-A',club:'LAB'}),b=await call('admin/agents','POST',key,{name:'PIN-B',club:'LAB'});const pin='017392',next='839205';
const route=pc=>'agent/'+pc.id+'/admin-pin/verify',set=(pin,ids=[a.id,b.id])=>({agentIds:ids,pin});
const heartbeat=(pc,session=null,snapshot=null)=>call('agent/'+pc.id+'/heartbeat','POST',pc.token,{snapshot,adminSession:session,pinProtection:true});
const verify=(pc,code,expected=200)=>call(route(pc),'POST',pc.token,{pin:code},expected);
try{
 assert.deepEqual((await heartbeat(a)).adminPin,{configured:false,sessionValid:false});
 await verify(a,pin,403);
 await call('admin/agents/admin-pin','POST',a.token,set(pin),401);
 await call('admin/agents/admin-pin','POST',key,set('123'),400);
 await call('admin/agents/admin-pin','POST',key,set(pin,[a.id,'0'.repeat(32)]),404);
 assert.equal((await heartbeat(a)).adminPin.configured,false);
 await call('admin/agents/admin-pin','POST',key,set(pin),204);
 const views=await call('admin/agents');for(const pc of [a,b]){let v=views.find(x=>x.id===pc.id);assert.equal(v.adminPinConfigured,true);if(pc===a)assert.equal(v.adminPinReady,true);else assert.equal(v.adminPinReady,false);assert(!('adminPin' in v));assert(!JSON.stringify(v).includes(pin));}
 await call(route(a),'POST',a.serviceToken,{pin},401);
 await call(route(a),'POST',b.token,{pin},401);
 const grant=await verify(a,pin);assert.match(grant.session,/^[A-F0-9]{64}$/);assert(Date.parse(grant.expiresAt)>Date.now());
 assert.equal((await heartbeat(a,grant.session)).adminPin.sessionValid,true);
 assert.equal((await heartbeat(b,grant.session)).adminPin.sessionValid,false);
 await call('agent/'+a.id+'/software','GET',a.token,undefined,403);
 await call('agent/'+a.id+'/admin-pin/software','POST',a.token,{session:grant.session});
 const snapshot={machine:'PIN-A',os:'Windows fixture',devices:[],agentVersion:'0.9.9',maintenanceAllowed:true,elevated:false};
 await heartbeat(a,grant.session,snapshot);
 assert.equal((await call('admin/agents')).find(x=>x.id===a.id).snapshot.maintenanceAllowed,true);
 await heartbeat(a,null);
 assert.equal((await call('admin/agents')).find(x=>x.id===a.id).snapshot.maintenanceAllowed,false);
 for(let i=0;i<7;i++)await verify(b,'999999',403);
 assert((await verify(b,pin)).session);
 await call('admin/agents/admin-pin','POST',key,set(next),204);
 assert.equal((await heartbeat(a,grant.session)).adminPin.sessionValid,false);
 await call('agent/'+a.id+'/admin-pin/software','POST',a.token,{session:grant.session},403);
 await verify(a,pin,403);const g=await verify(a,next);assert.equal((await heartbeat(a,g.session)).adminPin.sessionValid,true);
 const ready={...snapshot,peripheralHealthReady:true};
 await heartbeat(a,g.session,ready);
 const queued=await call('admin/jobs/batch','POST',key,{agentIds:[a.id],kind:'device-test-local'});
 assert.equal(queued[0].status,'queued');
 const poll=await heartbeat(a,g.session,ready);assert.equal(poll.job.kind,'device-test-local');
 const result='agent/'+a.id+'/jobs/'+poll.job.id+'/result';
 const summary='Локальный тест периферии: оператор отметил замечания. Требуется проверка. Нажатия и аудио не сохранены.';
 const findings=[{key:'audio-right',state:'attention'},{key:'keyboard-input',state:'unknown'},{key:'wheel-up',state:'ok'}];
 await call(result,'POST',a.token,{state:'completed',summary,findings:[{key:'KeyW',state:'ok'}]},404);
 await call(result,'POST',a.token,{state:'completed',summary:'Локальный тест периферии: оператор не отметил замечаний.',findings},404);
 await call(result,'POST',a.token,{state:'completed',summary,findings:[findings[0],findings[0]]},404);
 await call(result,'POST',a.token,{state:'completed',summary,findings});
 const report=await call('admin/peripheral-incidents?id='+a.id);
 assert.deepEqual(report.rows.find(x=>x.evidence.jobId===poll.job.id).evidence.findings,findings);
 const other=await verify(b,next);
 const logout=(pc,session,token=pc.token,expected=204)=>call('agent/'+pc.id+'/admin-pin/logout','POST',token,{session},expected);
 await logout(a,g.session,b.token,401);
 await logout(b,g.session);
 assert.equal((await heartbeat(b,other.session)).adminPin.sessionValid,true);
 await logout(a,g.session);
 assert.equal((await heartbeat(a,g.session)).adminPin.sessionValid,false);
 const replacement=await verify(a,next);
 await logout(a,g.session);
 assert.equal((await heartbeat(a,replacement.session)).adminPin.sessionValid,true);
 await logout(a,replacement.session);
 await call('agent/'+a.id+'/admin-pin/software','POST',a.token,{session:replacement.session},403);
 console.log('PASS: administrator PIN assignment, role isolation, batch atomicity, immediate retry, session revocation and software authorization');
}finally{for(const pc of [a,b])await call('admin/agents/'+pc.id,'DELETE',key,undefined,204);}
