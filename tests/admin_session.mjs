import assert from 'node:assert/strict';
import {randomBytes} from 'node:crypto';
const base=(process.env.F5_TEST_URL||'http://127.0.0.1:5275')+'/api/v1/admin',key=process.env.F5_ADMIN_KEY;
async function req(path,method,headers,status){const r=await fetch(base+path,{method,headers});assert.equal(r.status,status,method+' '+path);return r;}
await req('/session','GET',{'X-F5-Session':'restore'},401);
await req('/session','POST',{Authorization:'Bearer invalid'},401);
const login=await req('/session','POST',{Authorization:'Bearer '+key},200),cookie=login.headers.get('set-cookie');
assert.match(cookie,/httponly/i);assert.match(cookie,/samesite=strict/i);assert.match(cookie,/max-age=1800/i);const jar=cookie.split(';')[0],s=await login.json();
assert(s.token.startsWith('f5-session:'));assert(!JSON.stringify(s).includes(key));assert(Math.abs(Date.parse(s.expiresAt)-Date.now()-1800000)<10000);
await req('/agents','GET',{Authorization:'Bearer '+s.token},401);
await req('/agents','GET',{Cookie:jar},401);
await req('/agents','GET',{Cookie:jar,Authorization:'Bearer '+s.token,Origin:'https://invalid.example'},401);
await req('/agents','GET',{Cookie:jar,Authorization:'Bearer '+s.token},200);
const restore=await req('/session','GET',{Cookie:jar,'X-F5-Session':'restore'},200);
assert.deepEqual(await restore.json(),s);
await req('/session','DELETE',{Cookie:jar,Authorization:'Bearer '+s.token},204);
await req('/session','GET',{Cookie:jar,'X-F5-Session':'restore'},401);
await req('/agents','GET',{Cookie:jar,Authorization:'Bearer '+s.token},401);
console.log('PASS: 30-minute cookie session, restore, CSRF header, logout and revocation');

// Named staff are deliberately unable to access general owner API or use the master key as a password.
const ownerHeaders={Authorization:'Bearer '+key,'Content-Type':'application/json'};
const loginName='test-'+Date.now().toString(36),password=randomBytes(24).toString('hex');
let response=await fetch(base+'/staff-accounts',{method:'POST',headers:ownerHeaders,body:JSON.stringify({login:loginName,name:'Test operator',role:'operator',password,confirmed:true})});
assert.equal(response.status,200);const account=await response.json();assert(!JSON.stringify(account).includes(password));assert(!('hash' in account));
for(const [attempt,origin] of [[{login:loginName,password:'wrong-password-123'},null],[{login:loginName,password},'https://invalid.example']]){
 const rejected=await fetch(base+'/session/staff',{method:'POST',headers:{'Content-Type':'application/json',...(origin?{Origin:origin}:{})},body:JSON.stringify(attempt)});assert.equal(rejected.status,401);
}
const staffLogin=await fetch(base+'/session/staff',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({login:loginName,password})});
assert.equal(staffLogin.status,200);const staff=await staffLogin.json(),staffCookie=staffLogin.headers.get('set-cookie').split(';')[0],staffHeaders={Cookie:staffCookie,Authorization:'Bearer '+staff.token};
assert.equal(staff.role,'operator');await req('/guest-tickets','GET',staffHeaders,200);await req('/agents','GET',staffHeaders,403);await req('/staff-accounts','GET',staffHeaders,403);await req('/guest-support/config','POST',staffHeaders,403);
const missing=await fetch(base+'/guest-tickets/'+'a'.repeat(32)+'/status',{method:'POST',headers:{...staffHeaders,'Content-Type':'application/json'},body:JSON.stringify({expected:'new',status:'accepted',confirmed:true})});assert.equal(missing.status,409);
await req('/guest-tickets','GET',{Authorization:'Bearer '+staff.token},401);
response=await fetch(base+'/staff-accounts/'+account.id,{method:'POST',headers:ownerHeaders,body:JSON.stringify({name:'Test viewer',role:'viewer',enabled:true,password:null,expectedRevision:account.revision,confirmed:true})});assert.equal(response.status,204);await req('/guest-tickets','GET',staffHeaders,401);
const viewerLogin=await fetch(base+'/session/staff',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({login:loginName,password})});assert.equal(viewerLogin.status,200);const viewer=await viewerLogin.json(),vh={Cookie:viewerLogin.headers.get('set-cookie').split(';')[0],Authorization:'Bearer '+viewer.token};assert.equal(viewer.role,'viewer');await req('/guest-tickets','GET',vh,200);await req('/guest-tickets/'+'a'.repeat(32)+'/status','POST',vh,403);
response=await fetch(base+'/staff-accounts/'+account.id,{method:'POST',headers:ownerHeaders,body:JSON.stringify({name:'Test viewer',role:'viewer',enabled:false,password:null,expectedRevision:account.revision+1,confirmed:true})});assert.equal(response.status,204);await req('/guest-tickets','GET',vh,401);
console.log('PASS: named staff accounts, limited API, role changes and session revocation');
