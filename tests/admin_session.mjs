import assert from 'node:assert/strict';
import {checkResponse} from './openapi_response.mjs';
const base=(process.env.F5_TEST_URL||'http://127.0.0.1:5275')+'/api/v1/admin',key=process.env.F5_ADMIN_KEY;
async function req(path,method,headers,status){const r=await fetch(base+path,{method,headers});assert.equal(r.status,status,method+' '+path);return r;}
assert.equal(await (await req('/session','GET',{'X-F5-Session':'restore'},204)).text(),'');
await req('/session','GET',{},401);
await req('/session','GET',{'X-F5-Session':'restore',Origin:'https://invalid.example'},401);
await req('/session','POST',{Authorization:'Bearer invalid'},401);
const login=await req('/session','POST',{Authorization:'Bearer '+key},200),cookie=login.headers.get('set-cookie');
assert.match(cookie,/httponly/i);assert.match(cookie,/samesite=strict/i);assert.doesNotMatch(cookie,/max-age=|expires=/i);const jar=cookie.split(';')[0],s=await login.json();
assert(s.token.startsWith('f5-session:'));assert(!JSON.stringify(s).includes(key));assert(s.expiresAt==null);
await req('/agents','GET',{Authorization:'Bearer '+s.token},401);
await req('/agents','GET',{Cookie:jar},401);
await req('/agents','GET',{Cookie:jar,Authorization:'Bearer '+s.token,Origin:'https://invalid.example'},401);
await req('/agents','GET',{Cookie:jar,Authorization:'Bearer '+s.token},200);
await req('/diagnostics/ai-context','GET',{},401);
await req('/diagnostics/ai-context','GET',{Authorization:'Bearer '+s.token},401);
const aiResponse=await req('/diagnostics/ai-context','GET',{Cookie:jar,Authorization:'Bearer '+s.token},200);
assert.match(aiResponse.headers.get('cache-control'),/no-store/);
const aiContext=await aiResponse.json();
checkResponse('get','/api/v1/admin/diagnostics/ai-context',aiContext);
const aiHeaders={Cookie:jar,Authorization:'Bearer '+s.token};
await req('/diagnostics/ai-settings','GET',{},401);
const aiSettings=await (await req('/diagnostics/ai-settings','GET',aiHeaders,200)).json();
checkResponse('get','/api/v1/admin/diagnostics/ai-settings',aiSettings);
assert.equal(aiSettings.enabled,false);assert.equal(aiSettings.canChange,false);assert.equal(aiSettings.provider,'local');

async function aiAsk(body,headers,status){
 const r=await fetch(base+'/diagnostics/ai-ask',{method:'POST',headers:{...headers,'Content-Type':'application/json'},body:JSON.stringify(body)});
 assert.equal(r.status,status,'Admin AI request boundary');return r;
}
await aiAsk({question:'Проверить парк',confirmLocal:true},{},401);
await aiAsk({question:'Проверить парк',confirmLocal:true},{...aiHeaders,Origin:'https://invalid.example'},401);
await aiAsk({question:'Проверить парк'},aiHeaders,400);
await aiAsk({question:'x'.repeat(601),confirmLocal:true},aiHeaders,400);
await aiAsk({question:'Проверить парк',gameKey:'cs2',confirmLocal:true},aiHeaders,400);
await aiAsk({question:'Проверить ПК',stationId:'invalid',confirmLocal:true},aiHeaders,400);
await aiAsk({question:'Проверить ПК',stationId:'0'.repeat(32),confirmLocal:true},aiHeaders,404);

await req('/diagnostics/ai-station/'+'0'.repeat(32),'GET',{},401);
await req('/diagnostics/ai-station/invalid','GET',aiHeaders,400);
await req('/diagnostics/ai-station/'+'A'.repeat(32),'GET',aiHeaders,400);
await req('/diagnostics/ai-station/'+'0'.repeat(32)+'?command=restart','GET',aiHeaders,400);
await req('/diagnostics/ai-station/'+'0'.repeat(32),'GET',aiHeaders,404);
await req('/diagnostics/ai-performance/'+'0'.repeat(32)+'/cs2','GET',{},401);
await req('/diagnostics/ai-performance/invalid/cs2','GET',aiHeaders,400);
await req('/diagnostics/ai-performance/'+'0'.repeat(32)+'/unknown-game','GET',aiHeaders,400);
await req('/diagnostics/ai-performance/'+'0'.repeat(32)+'/cs2?command=restart','GET',aiHeaders,400);
await req('/diagnostics/ai-performance/'+'0'.repeat(32)+'/cs2','GET',aiHeaders,404);
const aiStations=await (await req('/agents','GET',aiHeaders,200)).json();
if(aiStations.length){
 const performance=await (await req('/diagnostics/ai-performance/'+aiStations[0].id+'/cs2','GET',aiHeaders,200)).json();
 checkResponse('get','/api/v1/admin/diagnostics/ai-performance/{id}/{gameKey}',performance);
 assert.equal(performance.game,'Counter-Strike 2');
 assert.equal(performance.minimumSamples,5);
 assert.equal(performance.frameMetrics.samples,performance.frameMetrics.recentSamples+performance.frameMetrics.baselineSamples);
 if(!performance.network.fresh)assert.equal(performance.network.downloadMbps,null);
 if(!performance.hardware.fresh)assert.equal(performance.hardware.cpuPercent,null);
}
if(aiStations.length){
 const station=await (await req('/diagnostics/ai-station/'+aiStations[0].id,'GET',aiHeaders,200)).json();
 checkResponse('get','/api/v1/admin/diagnostics/ai-station/{id}',station);
 assert(station.restarts.sampled<=200&&station.restarts.sampled<=station.restarts.totalRetained);
 assert.equal(station.restarts.mayBeIncomplete,true);
 assert.equal(station.games.length,5);
}
await req('/diagnostics/ai-tools','GET',{},401);
await req('/diagnostics/ai-tools/f5_admin_workers','GET',{},401);
await req('/diagnostics/ai-tools/f5_admin_workers?command=restart','GET',aiHeaders,400);
await req('/diagnostics/ai-tools/restart','GET',aiHeaders,404);
const tools=await (await req('/diagnostics/ai-tools','GET',aiHeaders,200)).json();
checkResponse('get','/api/v1/admin/diagnostics/ai-tools',tools);
assert.deepEqual(tools.map(t=>t.name),['f5_admin_fleet_health','f5_admin_workers','f5_admin_diagnostics']);
for(const tool of tools){
 const data=await (await req('/diagnostics/ai-tools/'+tool.name,'GET',aiHeaders,200)).json();
 checkResponse('get','/api/v1/admin/diagnostics/ai-tools/{name}',data);
 assert(!JSON.stringify(data).includes(key));
 if(tool.name==='f5_admin_workers')assert.equal(data.total,data.running+data.registered+data.failed+data.stopped+data.unknown);
 if(tool.name==='f5_admin_diagnostics'){assert(data.sampled<=200);assert.equal(data.sampled,data.errors+data.warnings+data.unknown);assert.equal(data.mayBeIncomplete,true);}
}
const ai=aiContext.stations;
assert.equal(ai.total,ai.bothOnline+ai.agentOnly+ai.serviceOnly+ai.neitherOnline);
assert.equal(ai.total,ai.healthGood+ai.healthAttention+ai.healthPoor+ai.healthUnknown);
assert(!JSON.stringify(aiContext).includes(key));
await req('/diagnostics/workers','GET',{},401);
const diagnostics=await req('/diagnostics/workers','GET',{Cookie:jar,Authorization:'Bearer '+s.token},200);
checkResponse('get','/api/v1/admin/events',await (await req('/events?limit=1','GET',{Cookie:jar,Authorization:'Bearer '+s.token},200)).json());
checkResponse('get','/api/v1/admin/releases',await (await req('/releases','GET',{Cookie:jar,Authorization:'Bearer '+s.token},200)).json());
const workers=await diagnostics.json();checkResponse('get','/api/v1/admin/diagnostics/workers',workers);
assert.deepEqual(workers.map(x=>x.name).sort(),['ai-profile','device-use-cleanup','download-alert-cleanup','download-feeds','guest-club-cleanup','guest-knowledge','initialization-console','station-pool-cleanup','station-transfer-cleanup','telegram-equipment','telegram-guest','telegram-health','telegram-local-polling','telegram-notices','website-feeds'].sort());
assert(workers.every(x=>['registered','running','failed','stopped'].includes(x.state)&&Number.isSafeInteger(x.failureCount)));
assert.equal(workers.find(x=>x.name==='guest-club-cleanup').failureCount,0);
assert(!JSON.stringify(workers).includes(key));
await req('/diagnostics/errors','GET',{},401);
const history=await req('/diagnostics/errors?limit=1','GET',{Cookie:jar,Authorization:'Bearer '+s.token},200);
const log=await history.json();checkResponse('get','/api/v1/admin/diagnostics/errors',log);assert(Array.isArray(log.entries)&&log.entries.length<=1);assert.equal(log.retentionDays,7);assert.equal(log.maxEntries,5000);
await req('/diagnostics/errors?errorId=invalid','GET',{Cookie:jar,Authorization:'Bearer '+s.token},400);
await req('/diagnostics/errors?severity=invalid','GET',{Cookie:jar,Authorization:'Bearer '+s.token},400);
await req('/diagnostics/stations?stationId=invalid','GET',{Cookie:jar,Authorization:'Bearer '+s.token},400);
await req('/diagnostics/stations?severity=invalid','GET',{Cookie:jar,Authorization:'Bearer '+s.token},400);
await req('/network-traffic','GET',{},401);
checkResponse('get','/api/v1/admin/network-traffic',await (await req('/network-traffic','GET',{Cookie:jar,Authorization:'Bearer '+s.token},200)).json());
await req('/software/baselines','GET',{},401);
checkResponse('get','/api/v1/admin/software/baselines',await (await req('/software/baselines','GET',{Cookie:jar,Authorization:'Bearer '+s.token},200)).json());
await req('/diagnostics/stations','GET',{},401);
const stationDiagnostics=await req('/diagnostics/stations?component=service&severity=warning&limit=1','GET',{Cookie:jar,Authorization:'Bearer '+s.token},200);
const stationEntries=await stationDiagnostics.json();checkResponse('get','/api/v1/admin/diagnostics/stations',stationEntries);assert(Array.isArray(stationEntries));
await req('/diagnostics/stations?component=server','GET',{Cookie:jar,Authorization:'Bearer '+s.token},400);
await req('/diagnostics/recommendations/'+'0'.repeat(32),'GET',{},401);
await req('/diagnostics/recommendations/invalid','GET',{Cookie:jar,Authorization:'Bearer '+s.token},400);
await req('/diagnostics/recommendations/'+'0'.repeat(32),'GET',{Cookie:jar,Authorization:'Bearer '+s.token},404);
const restore=await req('/session','GET',{Cookie:jar,'X-F5-Session':'restore'},200);
assert.deepEqual(await restore.json(),s);
await req('/session','DELETE',{Cookie:jar,Authorization:'Bearer '+s.token},204);
assert.equal(await (await req('/session','GET',{Cookie:jar,'X-F5-Session':'restore'},204)).text(),'');
await req('/agents','GET',{Cookie:jar,Authorization:'Bearer '+s.token},401);
console.log('PASS: browser cookie without fixed expiration, restore, CSRF header, logout and revocation');
