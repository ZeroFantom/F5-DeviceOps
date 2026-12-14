import assert from 'node:assert/strict';
import {randomBytes} from 'node:crypto';
const base=process.env.F5_TEST_URL||'http://127.0.0.1:5275';
const key=process.env.F5_ADMIN_KEY;
if(!key)throw Error('F5_ADMIN_KEY required');
async function call(path,method='GET',token=key,body,expected=200){
 const r=await fetch(base+'/api/v1/'+path,{method,headers:{Authorization:'Bearer '+token,'Content-Type':'application/json'},body:JSON.stringify(body)});
 assert.equal(r.status,expected,path+' HTTP status');
 if(expected===200)return r.json();
}
const pc=await call('admin/agents','POST',key,{name:'DOWNLOAD-'+Date.now(),club:'LAB'});
const route='agent/'+pc.id+'/download-alert',list='admin/download-alerts',admin='admin/agents/'+pc.id;
const report={key:randomBytes(32).toString('hex'),rule:'dota-umbrella',extension:'.exe',at:new Date().toISOString(),browserRename:true};
const send=(data,status=204)=>call(route,'POST',pc.token,data,status);
const alerts=async()=>(await call(list)).filter(a=>a.id===pc.id);
try{
 await call(route,'POST',pc.serviceToken,report,401);
 await call(list,'GET',pc.token,undefined,401);
 for(const invalid of [{rule:'custom name'},{extension:'.tmp'},{key:'invalid'},{at:'2020-01-01T00:00:00Z'}])
  await send({...report,...invalid},400);
 assert.equal((await alerts()).length,0);
 await send(report);
 await send(report);
 const [first]=await alerts();
 assert.equal(first.count,1);assert.equal(first.game,'Dota 2');assert.equal(first.reason,'Umbrella');
 assert.equal(first.browserRename,true);assert.ok(!('key' in first));
 await send({...report,key:randomBytes(32).toString('hex')});
 assert.equal((await alerts())[0].count,2);
 const dismiss=admin+'/download-alerts/dismiss';
 await call(dismiss,'POST',pc.token,{evidence:first.evidence},401);
 await call(dismiss,'POST',key,{evidence:first.evidence},204);
 await send(report);
 const [latest]=await alerts();
 assert.ok(latest.evidence>first.evidence);assert.equal(latest.count,1);
 await call(dismiss,'POST',key,{evidence:latest.evidence},204);
 await send(report);
 assert.equal((await alerts()).length,0);
 await send({...report,key:randomBytes(32).toString('hex'),rule:'neverlose',browserRename:false});
 assert.equal((await alerts())[0].game,'CS2');
 await send({...report,key:randomBytes(32).toString('hex'),rule:'umbrella-possible'});
 const remaining=await alerts();
 assert.equal(remaining.length,2);
 assert.match(remaining[0].reason,/неоднозначное имя/);
 await call(dismiss,'POST',key,{evidence:remaining[0].evidence},204);
 assert.deepEqual((await alerts()).map(a=>a.game),['CS2']);
 const events=await call(admin+'/events');
 assert.equal(events.filter(a=>a.code==='download-suspected-cheat').length,4);
 assert.equal(events.filter(a=>a.code==='download-alert-dismissed').length,3);
}finally{await call(admin,'DELETE',key,undefined,204);}
assert.equal((await alerts()).length,0);
console.log('PASS download alerts: authentication, validation, deduplication, concurrent dismiss and station deletion');
