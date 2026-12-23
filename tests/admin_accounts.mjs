// Synthetic initialized club: a personal owner session is required for staff changes.
import assert from 'node:assert/strict';
import {checkResponse} from './openapi_response.mjs';
import {randomUUID} from 'node:crypto';
import {ownerFixture,staffFixture} from './initialized_fixture.mjs';
const base=(process.env.F5_TEST_URL||'http://127.0.0.1:5275')+'/api/v1';
const key=process.env.F5_ADMIN_KEY;assert(key);
const emergency={Authorization:'Bearer '+key};
const creds={login:staffFixture.login,password:staffFixture.password};
const id=staffFixture.id;
async function req(path,method,status,headers={},body){
 const r=await fetch(base+path,{method,headers:{...headers,...(body?{'Content-Type':'application/json'}:{})},body:body?JSON.stringify(body):undefined});
 assert.equal(r.status,status,method+' '+path+' '+(r.status!==status?await r.text():''));return r;
}
async function login(credentials,id){
 const r=await req('/auth/session','POST',200,{},credentials),session=await r.json();
 assert.equal(session.accountId,id);assert.equal(session.role,'admin');
 return {Cookie:r.headers.get('set-cookie').split(';')[0],Authorization:'Bearer '+session.token};
}
const owner=await login({login:ownerFixture.login,password:ownerFixture.password},ownerFixture.id);
await req('/admin/accounts','GET',401);
const unlinked={login:'unlinked-'+randomUUID().slice(0,8),password:randomUUID().slice(0,6),name:'Unlinked'};
await req('/admin/accounts','POST',401,{},unlinked);
await req('/admin/accounts','POST',403,emergency,unlinked);
const invitation={...unlinked,login:'invite-'+randomUUID().slice(0,8),target:'@fixture_staff',confirm:true};
const invitePath='/admin/accounts/invitations';
const missingInvite=invitePath+'/'+randomUUID().replaceAll('-','');
await req(invitePath,'GET',401);
await req(invitePath,'GET',403,emergency);
await req(invitePath,'POST',403,emergency,invitation);
await req(invitePath,'GET',200,owner);
await req(invitePath,'POST',409,owner,invitation); // no live bot in this isolated installation
await req(missingInvite+'/confirm','POST',409,owner,{userId:123459,confirm:true});
await req(missingInvite,'DELETE',404,owner);
await req('/auth/session','POST',401,{}, {...creds,password:'bad-password-123'});
const auth=await login(creds,id);
const workspacePath='/admin/accounts/me/workspace';
const prefs={layout:'hall',simpleLayout:'duty',simple:true,cards:true,order:[randomUUID().replaceAll('-','')]};
const restored=async headers=>(await (await req('/admin/session','GET',200,{...headers,'X-F5-Session':'restore'})).json()).workspace;
await req(workspacePath,'POST',401,emergency,prefs);
await req(workspacePath,'POST',401,{...auth,Origin:'https://invalid.example'},prefs);
await req(workspacePath,'POST',400,auth,{...prefs,layout:'unknown'});
await req(workspacePath,'POST',400,auth,{...prefs,order:[...prefs.order,...prefs.order]});
await req(workspacePath,'POST',400,auth,{...prefs,order:['invalid']});
await req(workspacePath,'POST',204,auth,{...prefs,accountId:ownerFixture.id});
assert.deepEqual(await restored(auth),prefs);
assert.equal(await restored(owner),null);
const personal={...prefs,layout:'overview',simple:false,order:[]};
await req(workspacePath,'POST',204,owner,personal);
assert.deepEqual(await restored(owner),personal);
assert.deepEqual(await restored(auth),prefs);
const aiSettings='/admin/diagnostics/ai-settings';
const initialAi=await (await req(aiSettings,'GET',200,owner)).json();
assert.equal(initialAi.enabled,false);assert.equal(initialAi.canChange,true);assert.equal(initialAi.provider,'local');
const modelPath='/admin/diagnostics/ai-models';
await req(modelPath,'GET',401);
await req(modelPath,'GET',403,auth);
await req(modelPath,'GET',403,emergency);
await req(modelPath+'?url=https://invalid.example/','GET',400,owner);
const modelReply=await req(modelPath,'GET',200,owner);
assert.equal(modelReply.headers.get('cache-control'),'no-store');
const ownerModels=await modelReply.json();
checkResponse('get','/api/v1'+modelPath,ownerModels);
assert.deepEqual(Object.keys(ownerModels).sort(),['models','state']);
assert.ok(['ok','busy','timeout','unavailable','invalid-response'].includes(ownerModels.state));
assert.ok(ownerModels.models.every(id=>typeof id==='string'&&id.length>0&&id.length<=160));
await req('/admin/diagnostics/ai-readiness','GET',401);
await req('/admin/diagnostics/ai-readiness','GET',403,owner);
const ordinaryAi=await (await req(aiSettings,'GET',200,auth)).json();assert.equal(ordinaryAi.canChange,false);
await req(aiSettings,'POST',401,{}, {revision:initialAi.revision,enabled:true,confirm:true});
await req(aiSettings,'POST',403,auth,{revision:initialAi.revision,enabled:true,confirm:true});
await req(aiSettings,'POST',403,emergency,{revision:initialAi.revision,enabled:true,confirm:true});
await req(aiSettings,'POST',400,owner,{revision:initialAi.revision,enabled:true,confirm:false});
const activeAi=await (await req(aiSettings,'POST',200,owner,{revision:initialAi.revision,enabled:true,confirm:true})).json();
assert.equal(activeAi.enabled,true);assert.equal(activeAi.revision,initialAi.revision+1);
await req(aiSettings,'POST',409,owner,{revision:initialAi.revision,enabled:false,confirm:true});
assert.equal((await (await req(aiSettings,'GET',200,auth)).json()).enabled,true);
const params={model:'local-test',style:'brief',outputTokens:192,timeoutSeconds:20};
const editAi={revision:activeAi.revision,enabled:true,confirm:true,settings:params};
for(const invalid of [{model:'https://remote.invalid'},{timeoutSeconds:9},{outputTokens:513},{style:'unknown'}])
 await req(aiSettings,'POST',400,owner,{...editAi,settings:{...params,...invalid}});
await req(aiSettings,'POST',403,auth,editAi);
const tuned=await (await req(aiSettings,'POST',200,owner,editAi)).json();
assert.deepEqual(tuned.settings,params);
assert.equal(tuned.configured,true);
assert.equal((await (await req(aiSettings,'GET',200,auth)).json()).settings??null,null);
const inactiveAi=await (await req(aiSettings,'POST',200,owner,{revision:tuned.revision,enabled:false,confirm:true})).json();
assert.deepEqual(inactiveAi.settings,params);
assert.equal(inactiveAi.enabled,false);
await req('/admin/diagnostics/ai-readiness','GET',403,auth);
await req('/admin/diagnostics/ai-ask','POST',403,auth,{question:'Проверить парк',confirmLocal:true});

await req('/admin/agents','GET',200,auth);
const guestStations=await (await req('/admin/agents','GET',200,auth)).json();
if(guestStations.length){
 const stationId=guestStations[0].id,guestPath='/admin/guest-support/'+stationId,config='/admin/guest-support/config';
 const original=await (await req(guestPath,'GET',200,auth)).json();
 try{
  await req(config,'POST',401,{}, {agentIds:[stationId],enabled:true,confirmed:true});
  await req(config,'POST',400,auth,{agentIds:[stationId],enabled:true,confirmed:false});
  await req(config,'POST',204,auth,{agentIds:[stationId],enabled:true,confirmed:true});
  assert.equal((await (await req(guestPath,'GET',200,auth)).json()).enabled,true);
  await req(config,'POST',204,auth,{agentIds:[stationId],enabled:false,confirmed:true});
  assert.equal((await (await req(guestPath,'GET',200,auth)).json()).enabled,false);
 }finally{await req(config,'POST',204,auth,{agentIds:[stationId],enabled:original.enabled,confirmed:true});}
}

await req('/admin/guest-tickets','GET',200,auth);
await req('/admin/guest-scenarios','GET',401);
const catalog=await (await req('/admin/guest-scenarios','GET',200,auth)).json();
assert.equal(catalog.source,'built-in');assert.equal(catalog.guestConfirmationRequired,true);assert.equal(catalog.maxSteps,4);assert.deepEqual(catalog.dialogs.map(d=>d.id),['sound','mouse']);
await req('/admin/guest-scenarios','POST',405,auth,{id:'arbitrary'});
const list=await (await req('/admin/accounts','GET',200,auth)).json();
const row=list.find(x=>x.id===id);assert.equal(row.role,'admin');assert.equal(row.enabled,true);
assert(!JSON.stringify(list).includes(creds.password));assert(!('hash' in row));assert(!('salt' in row));
await req('/admin/accounts','POST',403,auth,unlinked);
await req(invitePath,'GET',403,auth);
await req(invitePath,'POST',403,auth,invitation);
await req(missingInvite+'/confirm','POST',403,auth,{userId:123459,confirm:true});
await req(missingInvite,'DELETE',403,auth);
await req('/admin/accounts/'+id,'DELETE',403,auth);
await req('/admin/accounts/'+id,'DELETE',403,emergency);
await req('/admin/accounts/'+ownerFixture.id,'DELETE',403,owner);
await req('/admin/accounts/'+id,'DELETE',204,owner);
await req('/admin/accounts','GET',401,auth);
await req('/auth/session','POST',401,{},creds);
await req('/admin/accounts/'+id+'/enable','POST',403,emergency);
await req('/admin/accounts/'+id+'/enable','POST',204,owner);
await req('/admin/accounts','GET',401,auth);
const nextAuth=await login(creds,id);
const profile=await (await req('/admin/accounts/me','GET',200,nextAuth)).json();assert.equal(profile.login,creds.login);
const newPassword=randomUUID().slice(0,6);
await req('/admin/accounts/me/password','POST',400,nextAuth,{currentPassword:'Wrong-password-123',newPassword});
await req('/admin/accounts/me/password','POST',204,nextAuth,{currentPassword:creds.password,newPassword});
await req('/admin/accounts/me','GET',401,nextAuth);
await req('/auth/session','POST',401,{},creds);
const changedAuth=await login({...creds,password:newPassword},id);
await req('/admin/accounts/'+id+'/reset-password','POST',403,changedAuth,{newPassword:'Reset-'+randomUUID(),confirm:true});
await req('/admin/accounts/'+id+'/reset-password','POST',204,owner,{newPassword:randomUUID().slice(0,6),confirm:true});
await req('/admin/accounts/me','GET',401,changedAuth);
await req('/admin/accounts/'+id,'DELETE',204,owner);
// The existing password/session checks deliberately consume the ten-attempt
// per-IP window. Let it expire before exercising the additional local account
// workflow. This runs against the isolated CI server with the real production
// limiter enabled; no special test bypass or reduced security is required.
await new Promise(resolve=>setTimeout(resolve,61000));
for(const password of ['short','x'.repeat(129)]){
 const rejected=await req('/admin/accounts','POST',400,owner,{...unlinked,password});
 assert.match((await rejected.json()).error,/6–128/);
}
const local=await (await req('/admin/accounts','POST',200,owner,unlinked)).json();
assert(local.id);const localAuth=await login({login:unlinked.login,password:unlinked.password},local.id);
await req('/admin/agents','GET',200,localAuth);
await req('/admin/accounts','POST',403,localAuth,{...unlinked,login:'denied-'+randomUUID().slice(0,8)});
await req('/admin/telegram/owner/link','POST',403,localAuth,{target:''});
await req('/admin/telegram/owner/link','GET',403,emergency);
await req('/admin/telegram/owner/link','POST',409,owner,{target:''});
await req('/admin/accounts/'+local.id,'DELETE',204,owner);
await req('/admin/accounts','GET',401,localAuth);
console.log('PASS: initialized owner policy, staff equality, owner-only local account creation, credential privacy and session revocation');
