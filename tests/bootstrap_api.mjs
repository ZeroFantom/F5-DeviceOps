// Isolated HTTP localhost test: bootstrap cannot enroll over HTTP even with valid public inputs.
import assert from 'node:assert/strict';
import {generateKeyPairSync,randomBytes,createHash} from 'node:crypto';
const base=process.env.F5_TEST_URL||'http://127.0.0.1:5275',key=process.env.F5_ADMIN_KEY;
async function req(path,method='GET',body,token=key,status=200){
 const r=await fetch(base+path,{method,headers:{...(token?{Authorization:'Bearer '+token}:{}),...(body?{'Content-Type':'application/json'}:{})},body:body?JSON.stringify(body):undefined});assert.equal(r.status,status,path);const t=await r.text();return t&&r.ok?JSON.parse(t):null;
}
const {publicKey}=generateKeyPairSync('rsa',{modulusLength:3072});const jwk=publicKey.export({format:'jwk'});const b64=x=>Buffer.from(x,'base64url').toString('base64');
const blob=Buffer.alloc(51);blob.writeUInt32BE(11,0);blob.write('ssh-ed25519',4);blob.writeUInt32BE(32,15);randomBytes(32).copy(blob,19);
const d={club:'LAB',agentUser:'gamer',releasePublicKey:'<RSAKeyValue><Modulus>'+b64(jwk.n)+'</Modulus><Exponent>'+b64(jwk.e)+'</Exponent></RSAKeyValue>',ssh:{adminUser:'admin',publicKey:'ssh-ed25519 '+blob.toString('base64'),allowPreviewMsi:true}};
await req('/api/v1/admin/bootstrap','GET',undefined,'bad',401);
const before=await req('/api/v1/admin/bootstrap');assert(['ready','missing','unsupported','unknown'].includes(before.sshSetup.client));assert(['available','missing','review'].includes(before.sshSetup.identity));assert(['configured','empty','missing','review'].includes(before.sshSetup.hostTrust));assert.deepEqual(Object.keys(before.sshSetup).sort(),['client','hostTrust','identity','reason']);if(!before.defaults){assert.equal(typeof before.suggestions.agentUser,'string');assert(!Object.hasOwn(before.suggestions,'password'));assert(!JSON.stringify(before.suggestions).includes('PRIVATE KEY'));}
await req('/api/v1/admin/bootstrap/defaults','POST',d,'bad',401);
await req('/api/v1/admin/bootstrap/ssh-identity','POST',{confirm:true},'bad',401);
await req('/api/v1/admin/bootstrap/ssh-identity','POST',{confirm:false},key,400);
await req('/api/v1/admin/bootstrap/defaults','POST',{...d,agentUser:'admin'},key,400);
await req('/api/v1/admin/bootstrap/defaults','POST',{...d,releasePublicKey:null},key,204);
const sshOnly=await req('/api/v1/admin/bootstrap');assert.equal(sshOnly.defaults.releasePublicKey,null);assert.equal(sshOnly.ready,false);assert.equal(sshOnly.defaults.autoRefreshSshLogin,true);assert.equal(sshOnly.defaults.autoLegacyMigration,true);
await req('/api/v1/admin/bootstrap/defaults','POST',{...d,autoRefreshSshLogin:true},key,204);
assert.equal((await req('/api/v1/admin/bootstrap')).defaults.autoRefreshSshLogin,true);
await req('/api/v1/admin/bootstrap/defaults','POST',{...d,autoRefreshSshLogin:false,autoLegacyMigration:false},key,204);
assert.equal((await req('/api/v1/admin/bootstrap')).defaults.autoRefreshSshLogin,false);
await req('/api/v1/admin/bootstrap/defaults','POST',{...d,releasePublicKey:'invalid'},key,400);
await req('/api/v1/admin/bootstrap/defaults','POST',d,key,204);
await req('/api/v1/admin/bootstrap/defaults','POST',{...d,releasePublicKey:null},key,204);
const s=await req('/api/v1/admin/bootstrap');assert.equal(s.defaults.autoRefreshSshLogin,false);assert.equal(s.defaults.autoLegacyMigration,false);assert.equal(s.ready,false);assert.equal(s.origin,null);assert.equal(s.automaticReady,false);assert.equal(s.defaults.club,d.club);assert.equal(s.defaults.releasePublicKey,d.releasePublicKey);assert.equal(s.suggestions,null);assert.deepEqual(s.pending,[]);
const code=randomBytes(16).toString('hex'),id=createHash('sha256').update(Buffer.from(code,'hex')).digest('hex').toUpperCase();
await req('/api/bootstrap/hello','POST',{id,machine:'PC-BOOT',version:'0.9.9'},'',403);
await req('/api/v1/admin/bootstrap/approve','POST',{id,code},key,409);
await req('/api/v1/admin/bootstrap/approve','POST',{id,code},'bad',401);
const remote=await req('/api/v1/admin/deployment/remote');assert.equal(remote.sshReady,false);assert.deepEqual(remote.sshTrusted,[]);
await req('/api/v1/admin/deployment/remote','GET',undefined,'bad',401);
await req('/api/v1/admin/deployment/preflight','POST',{ip:'192.168.10.1',hostname:'PC01',confirmed:true},'bad',401);
await req('/api/v1/admin/deployment/preflight','POST',{ip:'192.168.10.1',hostname:'PC01',confirmed:true},key,400);
await req('/api/v1/admin/deployment/remote/execute','POST',{ip:'192.168.10.1',club:'LAB',channel:'SSH',request:{hostname:'PC01',confirmed:true}},'bad',401);
await req('/api/v1/admin/deployment/remote/execute','POST',{ip:'192.168.10.1',club:'LAB',channel:'SSH',request:{hostname:'PC01',confirmed:true}},key,400);
await req('/api/v1/admin/bootstrap/bundle','POST',{},'bad',401);
await req('/api/v1/admin/bootstrap/bundle','POST',{},key,409);
await req('/api/v1/admin/bootstrap/bundle/revoke','POST',{},key,204);
await req('/api/bootstrap/auto','POST',{ticket:'A'.repeat(64),nonce:'B'.repeat(64),machine:'PC-BOOT',version:'1.1.0',agentUser:'USER'},'',403);
await req('/api/bootstrap/kit/'+'a'.repeat(32),'GET',undefined,'bad',403);
const legacyPc=await req('/api/v1/admin/agents','POST',{name:'LEGACY-FIXTURE'});
try {
  const view=await req('/api/v1/admin/agents/'+legacyPc.id+'/legacy-transition');
  assert.equal(view.failures,0);assert.equal(view.canReset,false);assert.equal(view.state,'disabled');
  await req('/api/v1/admin/bootstrap/defaults','POST',{...d,autoLegacyMigration:true},key,204);
  // Old online Service can lack a fresh compatibility observation; that is waiting, not "not required".
  await req('/api/v1/service/'+legacyPc.id+'/heartbeat','POST',{version:'1.2.2'},legacyPc.serviceToken);
  const missing=await req('/api/v1/admin/agents/'+legacyPc.id+'/legacy-transition');
  assert.equal(missing.state,'waiting');assert.match(missing.detail,/свежий полный отчёт Service/);assert.equal(missing.failures,0);
  await req('/api/v1/admin/bootstrap/defaults','POST',{...d,autoLegacyMigration:false},key,204);
  await req('/api/v1/admin/agents/'+legacyPc.id+'/legacy-transition','GET',undefined,'bad',401);
  await req('/api/v1/admin/agents/'+legacyPc.id+'/legacy-transition','POST',{confirm:true},key,403);
  const c={bootId:'b'.repeat(32),volumes:['C:']};
  const h={state:'likely-unprotected',bootId:c.bootId,observedAt:new Date().toISOString(),bootAt:new Date(Date.now()-30000).toISOString(),transitionAt:new Date(Date.now()-60000).toISOString()};
  const admission={attempt:'a'.repeat(32),phase:'prepare',previous:'1.2.2',previousUpdater:'1.2.1',version:view.target,kitSha256:'c'.repeat(64),context:c,history:h,noUser:true};
  await req('/api/v1/service/'+legacyPc.id+'/legacy-transition/admission','POST',admission,legacyPc.serviceToken,401);
  await req('/api/v1/service/'+legacyPc.id+'/legacy-transition/admission','POST',admission,legacyPc.token,401);
}finally{await req('/api/v1/admin/agents/'+legacyPc.id,'DELETE',undefined,key,204);}
console.log('PASS: legacy migration status, owner-only reset and HTTPS service admission fail closed');
console.log('PASS: bootstrap settings admin authorization, HTTP denial, no grant without pending request and SSH readiness fail-closed');
