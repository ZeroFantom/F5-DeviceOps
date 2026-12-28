// Test data only. Never imported by F5.Server, never packaged in the installer.
// Creates an already-initialized synthetic installation, not a way to initialize a real club.
import {mkdir,writeFile,lstat,realpath} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {resolve,relative,isAbsolute,sep,join,basename} from 'node:path';
import {randomBytes,pbkdf2Sync,randomUUID} from 'node:crypto';
import {pathToFileURL} from 'node:url';
import assert from 'node:assert/strict';
export const ownerFixture={id:'11111111111111111111111111111111',login:'fixture-owner',password:'Fixture-owner-password-123',name:'Fixture owner',telegramId:123456};
export const staffFixture={id:'22222222222222222222222222222222',login:'fixture-staff',password:'Fixture-staff-password-123',name:'Fixture staff',telegramId:123457};
// Keep an older receipt and legacy IDs here to verify upgrades while exercising the local account flow.
function row(a){const salt=randomBytes(32);return {Id:a.id,Login:a.login,Name:a.name,Salt:salt.toString('hex'),Hash:pbkdf2Sync(a.password,salt,600000,32,'sha256').toString('hex'),TelegramId:a.telegramId,Disabled:false};}
export async function initializedFixture(path,club='LAB'){
 const root=resolve(path),parent=process.env.RUNNER_TEMP?resolve(process.env.RUNNER_TEMP):null;
 const inside=(p,r)=>{const rel=relative(r,p);return rel.length>0&&rel!=='..'&&!rel.startsWith('..'+sep)&&!isAbsolute(rel);};
 assert([resolve(tmpdir()),parent].filter(Boolean).some(r=>inside(root,r)),'Fixture must be in an isolated temporary directory');
 assert(root.split(sep).some(x=>x.startsWith('f5-')),'Fixture directory requires f5- prefix');
 await mkdir(root,{recursive:true});
 assert(!(await lstat(root)).isSymbolicLink(),'Fixture path is a link');
 // Windows temp paths may use 8.3 aliases. Compare canonical paths against the
 // corresponding canonical temp root, preserving the relative path check.
 const canonical=await realpath(root);
 const roots=[resolve(tmpdir()),parent].filter(Boolean).filter(r=>inside(root,r));
 let safe=false;
 for(const r of roots){
   const expected=resolve(await realpath(r),relative(r,root));
   if(process.platform==='win32'?expected.toLowerCase()===canonical.toLowerCase():expected===canonical)safe=true;
 }
 assert(safe,'Fixture directory resolves elsewhere');
 // Exclusive creation: existing receipts/accounts must never be replaced.
 await writeFile(join(root,'admin-accounts.json'),JSON.stringify([row(ownerFixture),row(staffFixture)]),{flag:'wx'});
 await writeFile(join(root,'server-initialization.json'),JSON.stringify({Schema:2,Club:club,OwnerId:ownerFixture.id,BotId:123455,TelegramId:ownerFixture.telegramId,TlsFingerprint:'A'.repeat(64),SshFingerprint:'B'.repeat(64),StorageRevision:'isolated-test-fixture',CompletedUtc:new Date().toISOString(),PinRevision:randomUUID().replaceAll('-','')}),{flag:'wx'});
}
if(process.argv[1]&&import.meta.url===pathToFileURL(resolve(process.argv[1])).href){
 assert(process.argv[2],'Fixture temporary directory is required');
 await initializedFixture(process.argv[2],process.argv[3]||'LAB');
}
