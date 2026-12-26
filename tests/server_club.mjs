import {checkResponse} from './openapi_response.mjs';
import assert from 'node:assert/strict';
const base=process.env.F5_TEST_URL||'http://127.0.0.1:5275',key=process.env.F5_ADMIN_KEY;
if(!key)throw Error('Missing CI administrator key');
async function call(path,method='GET',body,status=200,token=key){
 const r=await fetch(base+'/api/v1/admin/'+path,{method,headers:{Authorization:'Bearer '+token,...(body===undefined?{}:{'Content-Type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body)});
 assert.equal(r.status,status,path);const t=await r.text(), value=t?JSON.parse(t):null;
 if(status===200&&['server-club','station-groups','website-rules','website-rules/status'].includes(path))checkResponse(method.toLowerCase(),'/api/v1/admin/'+path,value);
 return value;
}
assert.equal((await call('server-club')).name,null);
await call('network-setup','GET',undefined,401,'invalid');
const setup=await call('network-setup');assert(Array.isArray(setup.interfaces));assert(Array.isArray(setup.listeners));assert.equal(typeof setup.requestHttps,'boolean');
assert.equal(typeof setup.interfacesComplete,'boolean');assert(setup.interfaces.length<=64);
await call('server-club','POST',{name:'LAB',confirm:true},401,'invalid');
await call('agents','POST',{name:'BEFORE-SETUP'},409);
await call('server-club','POST',{name:'LAB',confirm:false},400);
assert.equal((await call('server-club','POST',{name:'LAB',confirm:true})).name,'LAB');
await call('server-club','POST',{name:'OTHER',confirm:true},409);
await call('agents','POST',{name:'WRONG-CLUB',club:'OTHER'},409);
await call('deployment/enroll','POST',[{machine:'WRONG-PC',name:'WRONG-PC',club:'OTHER'}],409);
const pc=await call('agents','POST',{name:'INHERITED-CLUB'});
try{
 const fleet=await call('agents');
 const vpn=await call('langame-vpn');assert.equal(vpn.configured,false);assert.equal(vpn.canChange,false);
 await call('langame-vpn','GET',undefined,401,'invalid');
 const vpnReq={requestId:'a'.repeat(32),agentIds:[pc.id],confirm:true};
 await call('langame-vpn/toggle','POST',{...vpnReq,confirm:false},400);
 await call('langame-vpn/toggle','POST',vpnReq,409);
 await call('langame-vpn/config','POST',{token:'synthetic-fixture-token',confirm:true},403);
 assert.equal((await call('langame-vpn')).configured,false);
 console.log('PASS: LANChat VPN route authentication, confirmation and missing-key refusal (no external call)');
 const beforeRules=await call('website-rules');
 const assigned=beforeRules.categories.map(c=>c.id==='casino'?{...c,enabled:true,agentIds:[pc.id],domains:['example.org']}:c);
 const appliedRules=await call('website-rules','POST',{confirm:true,revision:beforeRules.revision,categories:assigned});
 async function policyHeartbeat(report){const response=await fetch(base+'/api/v1/service/'+pc.id+'/heartbeat',{method:'POST',headers:{Authorization:'Bearer '+pc.serviceToken,'Content-Type':'application/json'},body:JSON.stringify({version:'1.0.0',websitePolicyReport:report})});assert.equal(response.status,200);return response.json();}
 const policy=await policyHeartbeat(null);assert.deepEqual(policy.websitePolicy.domains,['example.org']);assert.equal(policy.websitePolicy.revision,appliedRules.revision);
 await policyHeartbeat({revision:appliedRules.revision,state:'applied'});
 assert.equal((await call('website-rules/status')).find(a=>a.id===pc.id).state,'applied');
 const reverted=await call('website-rules','POST',{confirm:true,revision:appliedRules.revision,categories:beforeRules.categories});
 assert.deepEqual((await policyHeartbeat(null)).websitePolicy.domains,[]);assert.equal((await call('website-rules/status')).find(a=>a.id===pc.id).state,'pending');
 const network=await call('network-traffic/'+pc.id);assert.equal(network.fresh,false);assert.equal(network.latest,null);
 const flow={adapter:'Ethernet',localIp:'192.168.1.4',prefix:24,gateway:'192.168.1.1',linkMbps:1000,downloadMbps:100,uploadMbps:20};
 const record=flows=>fetch(base+'/api/v1/service/'+pc.id+'/network-traffic',{method:'POST',headers:{Authorization:'Bearer '+pc.serviceToken,'Content-Type':'application/json'},body:JSON.stringify({localIps:['192.168.1.4'],downloadMbps:100,uploadMbps:20,applications:[{name:'steam',downloadMbps:90,uploadMbps:2,routing:false}],applicationState:'estimated',flows})});
 for(const bad of [[flow,flow],[{...flow,prefix:33}],[{...flow,localIp:'192.168.1.5'}],[{...flow,gateway:'invalid'}],[{...flow,linkMbps:-1}]]){
   assert.equal((await record(bad)).status,400);
 }
 assert.equal((await record([flow])).status,204);
 const overview=await call('analytics?days=7');assert(overview.games instanceof Array);assert(overview.traffic instanceof Array);assert.equal((await call('analytics?id='+pc.id+'&days=30')).stations,1);await call('analytics?id=missing', 'GET',undefined,404);await call('analytics','GET',undefined,401,'invalid');
 const measured=await call('network-traffic/'+pc.id);assert.equal(measured.latest.sample.downloadMbps,100);assert.equal(measured.history.length,1);assert.deepEqual(measured.latest.sample.flows,[flow]);
 await call('network-traffic/'+pc.id+'/limit','POST',{mbps:-1,confirm:true},400);
 await call('network-traffic/'+pc.id+'/limit','POST',{mbps:100,confirm:false},400);
 const cap=await call('network-traffic/'+pc.id+'/limit');assert.equal(cap.available,false);
 await call('network-traffic/'+pc.id+'/limit','POST',{mbps:100,confirm:true},409);assert.equal(fleet.find(x=>x.id===pc.id).club,'LAB');
 await call('station-groups','POST',{confirm:true,revision:0,groups:[{id:'a'.repeat(32),name:'Wrong',club:'OTHER',agentIds:[pc.id]}]},400);
}finally{await call('agents/'+pc.id,'DELETE',undefined,204);}
assert.equal((await call('server-club')).name,'LAB');
const rules=await call('website-rules');assert.equal(rules.categories.length,2);assert(rules.categories.every(c=>!c.enabled));
await call('website-rules','POST',{confirm:true,revision:rules.revision,categories:[{id:'casino',name:'Test',domains:['https://example.com'],enabled:true,agentIds:[]}]},400);
const saved=await call('website-rules','POST',{confirm:true,revision:rules.revision,categories:rules.categories});assert.equal(saved.revision,rules.revision+1);
await call('website-rules','POST',{confirm:true,revision:rules.revision,categories:rules.categories},409);
await call('website-rules','GET',undefined,401,'invalid');
console.log('PASS: setup required, immutable single club, inherited enrollment, foreign club rejected');
