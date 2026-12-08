import assert from 'node:assert/strict';
import {randomUUID} from 'node:crypto';
const base=(process.env.F5_TEST_URL||'http://127.0.0.1:5275')+'/api/v1';
const key=process.env.F5_ADMIN_KEY;
assert(key);
const admin={Authorization:'Bearer '+key};
const suffix=randomUUID().slice(0,8),login='test-'+suffix,password='Test-'+randomUUID();
const creds={login,password,name:'Test administrator'};
async function req(path,method,status,headers={},body){
 const r=await fetch(base+path,{method,headers:{...headers,...(body?{'Content-Type':'application/json'}:{})},body:body?JSON.stringify(body):undefined});
 assert.equal(r.status,status,method+' '+path+' '+(r.status!==status?await r.text():''));
 return r;
}
await req('/admin/accounts','GET',401);
await req('/admin/accounts','POST',401,{},creds);
const created=await (await req('/admin/accounts','POST',200,admin,creds)).json();
assert.equal(created.role,'admin');
const id=created.id;
try{
 await req('/auth/session','POST',401,{}, {...creds,password:'bad-password-123'});
 const session=await req('/auth/session','POST',200,{},creds);
 const cookie=session.headers.get('set-cookie').split(';')[0],s=await session.json();
 const auth={Cookie:cookie,Authorization:'Bearer '+s.token};
 assert.equal(s.accountId,id);
 const list=await (await req('/admin/accounts','GET',200,auth)).json();
 const row=list.find(x=>x.id===id);
 assert.equal(row.role,'admin');assert.equal(row.enabled,true);
 assert(!JSON.stringify(list).includes(password));assert(!('hash' in row));assert(!('salt' in row));
 await req('/admin/accounts/'+id,'DELETE',204,admin);
 await req('/admin/accounts','GET',401,auth);
 await req('/auth/session','POST',401,{},creds);
 await req('/admin/accounts/'+id+'/enable','POST',204,admin);
 await req('/admin/accounts','GET',401,auth);
 const next=await req('/auth/session','POST',200,{},creds);
 const nextSession=await next.json();assert.equal(nextSession.accountId,id);
 const nextAuth={Cookie:next.headers.get('set-cookie').split(';')[0],Authorization:'Bearer '+nextSession.token};
 const profile=await (await req('/admin/accounts/me','GET',200,nextAuth)).json();assert.equal(profile.login,login);
 const newPassword='New-'+randomUUID();
 await req('/admin/accounts/me/password','POST',400,nextAuth,{currentPassword:'Wrong-password-123',newPassword});
 await req('/admin/accounts/me/password','POST',204,nextAuth,{currentPassword:password,newPassword});
 await req('/admin/accounts/me','GET',401,nextAuth);
 await req('/auth/session','POST',401,{},creds);
 const changed=await req('/auth/session','POST',200,{}, {...creds,password:newPassword});
 const changedSession=await changed.json();
 const changedAuth={Cookie:changed.headers.get('set-cookie').split(';')[0],Authorization:'Bearer '+changedSession.token};
 await req('/admin/accounts/'+id+'/reset-password','POST',204,admin,{newPassword:'Reset-'+randomUUID(),confirm:true});
 await req('/admin/accounts/me','GET',401,changedAuth);
}finally{await req('/admin/accounts/'+id,'DELETE',204,admin);}
console.log('PASS: personal account, admin role, credential privacy, revocation and reactivation');
