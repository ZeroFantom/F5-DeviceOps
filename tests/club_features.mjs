// Real isolated HTTP/SQLite integration: no real router, PC, browser policy or external network.
import assert from 'node:assert/strict';
import {mkdtemp,rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join,resolve,dirname} from 'node:path';
import {randomBytes,randomUUID} from 'node:crypto';
import {spawn} from 'node:child_process';
import {once} from 'node:events';
import {createServer} from 'node:net';
const exe=resolve(process.argv[2]||'out/server/F5.Server.exe');
const root=await mkdtemp(join(tmpdir(),'f5-club-features-'));
const key=randomBytes(32).toString('hex'), uuid=()=>randomUUID().replaceAll('-','');
const listener=createServer();listener.listen(0,'127.0.0.1');await once(listener,'listening');const port=listener.address().port;await new Promise(r=>listener.close(r));
const base='http://127.0.0.1:'+port, sleep=ms=>new Promise(r=>setTimeout(r,ms));
let child;
async function start(){
    child=spawn(exe,['--urls',base],{cwd:dirname(exe),env:{...process.env,F5_DATA_DIR:root,F5_ADMIN_KEY:key,F5_LAN_DISCOVERY:'false',F5_VENDOR_CATALOG:'false',F5_NETWORK_GEO:'false',F5_ROUTEROS_URL:'',F5_ROUTEROS_USER:'',F5_ROUTEROS_PASSWORD:'',Logging__LogLevel__Default:'Warning'},stdio:'inherit'});
    let failure;child.on('error',e=>failure=e);
    for(let i=0;i<80;i++){if(failure)throw failure;if(child.exitCode!==null)throw Error('server exited');try{if((await (await fetch(base+'/api/health',{signal:AbortSignal.timeout(1000)})).json()).status==='ok')return;}catch{}await sleep(250);}
    throw Error('server start timeout');
}
async function stop(){if(!child)return;const p=child;child=null;if(p.exitCode!==null||p.signalCode!==null||!p.pid)return;const ended=once(p,'exit');p.kill();await ended;}
async function call(path,method='GET',auth=key,body,expected=200){
    const res=await fetch(base+'/api/v1/'+path,{method,signal:AbortSignal.timeout(10000),headers:{Authorization:'Bearer '+auth,...(body===undefined?{}:{'Content-Type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body)});
    const raw=await res.text();assert.equal(res.status,expected,method+' '+path+' '+raw.slice(0,500));
    return raw&&res.headers.get('content-type')?.includes('json')?JSON.parse(raw):null;
}
try{
    await start();
    await call('admin/server-club','POST',key,{name:'LAB',confirm:true});
    const a=await call('admin/agents','POST',key,{name:'LAB-01',club:'LAB'}),b=await call('admin/agents','POST',key,{name:'LAB-02',club:'LAB'});
    const agent=(pc,body,token=pc.token,code=200)=>call('agent/'+pc.id+'/heartbeat','POST',token,body,code);
    const service=(pc,body={version:'1.0.0'},token=pc.serviceToken,code=200)=>call('service/'+pc.id+'/heartbeat','POST',token,body,code);
    const uiPolicy={agentIds:[a.id],enabled:true,confirmed:true};
    assert.equal((await agent(a,{})).guest.uiAutomation,false);
    await call('admin/guest-support/ui-automation','POST',key,uiPolicy,400);
    await call('admin/guest-support/config','POST',key,uiPolicy,204);
    await call('admin/guest-support/ui-automation','POST',a.token,uiPolicy,401);
    await call('admin/guest-support/ui-automation','POST',key,{...uiPolicy,confirmed:false},400);
    await call('admin/guest-support/ui-automation','POST',key,uiPolicy,204);
    assert.equal((await agent(a,{})).guest.uiAutomation,true);
    assert.equal((await agent(b,{})).guest.uiAutomation,false);
    assert.equal((await call('admin/guest-support/'+a.id)).uiAutomation,true);
    assert.equal((await agent(a,{})).guest.displayChanges,false);
    await call('admin/guest-support/display-changes','POST',a.token,uiPolicy,401);
    await call('admin/guest-support/display-changes','POST',key,{...uiPolicy,confirmed:false},400);
    await call('admin/guest-support/display-changes','POST',key,{...uiPolicy,agentIds:[b.id]},400);
    await call('admin/guest-support/display-changes','POST',key,uiPolicy,204);
    assert.equal((await agent(a,{})).guest.displayChanges,true);
    assert.equal((await agent(b,{})).guest.displayChanges,false);
    await call('admin/guest-support/display-changes','POST',key,{...uiPolicy,enabled:false},204);
    assert.equal((await agent(a,{})).guest.displayChanges,false);
    await call('admin/guest-support/ui-automation','POST',key,{...uiPolicy,enabled:false},204);
    assert.equal((await agent(a,{})).guest.uiAutomation,false);
    await call('admin/guest-support/config','POST',key,{...uiPolicy,enabled:false},204);
    const g=await call('admin/station-groups'), group={id:uuid(),name:'VIP',club:'LAB',agentIds:[a.id,b.id]};
    await call('admin/station-groups','POST',key,{confirm:false,revision:g.revision,groups:[group]},400);
    const saved=await call('admin/station-groups','POST',key,{confirm:true,revision:g.revision,groups:[group]});
    assert.equal(saved.revision,g.revision+1);
    await call('admin/station-groups','POST',key,{confirm:true,revision:g.revision,groups:[]},409);
    await call('admin/station-groups','POST',key,{confirm:true,revision:saved.revision,groups:[group,{...group,id:uuid(),name:'Other'}]},400);
    const w=await call('admin/website-rules'), rule={id:uuid(),name:'Test',domains:['example.org'],enabled:true,agentIds:[a.id]};
    await call('admin/website-rules','POST',key,{confirm:true,revision:w.revision,categories:[{...rule,domains:['https://example.org']}]},400);
    const rules=await call('admin/website-rules','POST',key,{confirm:true,revision:w.revision,categories:[rule]});
    await call('admin/website-rules','POST',key,{confirm:true,revision:w.revision,categories:[]},409);
    assert.deepEqual((await service(a)).websitePolicy.domains,['example.org']);
    assert.deepEqual((await service(b)).websitePolicy.domains,[]);
    await service(a,{version:'1.0.0',websitePolicyReport:{revision:rules.revision,state:'applied'}},b.serviceToken,401);
    await service(a,{version:'1.0.0',websitePolicyReport:{revision:rules.revision,state:'applied'}});
    assert.equal((await call('admin/website-rules/status')).find(x=>x.id===a.id).state,'applied');
    assert.equal((await call('admin/website-rules/status')).find(x=>x.id===b.id).state,'pending');
    const run=uuid(),sample=sequence=>({runId:run,sequence,running:['cs2','steam','F5.Agent','warp-svc'],foreground:'cs2',idle:false});
    await agent(a,{snapshot:{machine:'LAB-01',os:'Windows fixture',devices:[],agentVersion:'1.0.0'},usage:sample(1)});
    const traffic={localIps:['192.168.10.11'],downloadMbps:1,uploadMbps:.5,applications:[{name:'warp-svc',downloadMbps:.2,uploadMbps:.1,routing:false}],applicationState:'estimated',downloadBytes:1250000,uploadBytes:625000,intervalSeconds:10};
    const trafficPath='service/'+a.id+'/network-traffic';
    await call(trafficPath,'POST',a.token,traffic,401);
    await call(trafficPath,'POST',a.serviceToken,{...traffic,downloadBytes:1},400);
    await call(trafficPath,'POST',a.serviceToken,traffic,204);
    await call(trafficPath,'POST',a.serviceToken,traffic,429);
    const detail=await call('admin/network-traffic/'+a.id);
    assert(detail.fresh);assert.equal(detail.latest.sample.applications[0].routing,true);assert.equal(detail.history.length,1);
    const list=await call('admin/network-traffic');
    assert.equal(list.length,2);assert.equal(list.find(x=>x.id===a.id).latest.sample.applications.length,0);
    await call('admin/network-traffic/'+a.id+'/limit','POST',key,{confirm:true,mbps:10},409);
    await call('admin/analytics','GET',a.token,undefined,401);
    await sleep(5500);
    await agent(a,{usage:sample(2)});
    await call(trafficPath,'POST',a.serviceToken,traffic,204);
    const report=await call('admin/analytics?days=7');
    assert.equal(report.stations,2);assert.equal(report.games.length,1);assert.equal(report.games[0].name,'Counter-Strike 2');assert.equal(report.games[0].observedStarts,1);
    assert(report.games[0].activeSeconds>=5);assert.equal(report.applications.length,1);assert.equal(report.applications[0].name,'steam');
    assert.equal(report.traffic[0].downloadBytes,2500000);assert.equal(report.traffic[0].uploadBytes,1250000);assert.equal(report.traffic[0].measuredSeconds,20);
    assert.equal((await call('admin/analytics?id='+b.id)).games.length,0);
    await stop();await start();
    assert.deepEqual((await call('admin/station-groups')).groups,[group]);
    assert.deepEqual((await call('admin/website-rules')).categories,[rule]);
    assert.equal((await call('admin/website-rules/status')).find(x=>x.id===a.id).state,'pending');
    assert.equal((await call('admin/network-traffic/'+a.id)).history.length,2);
    assert.equal((await call('admin/network-traffic/'+a.id)).fresh,false);
    await agent(a,{usage:sample(2)}); // duplicate must not increment starts or time, even across a server restart
    const persisted=await call('admin/analytics?days=7');
    assert.deepEqual(persisted.games,report.games);assert.deepEqual(persisted.traffic,report.traffic);
    await call('admin/agents/'+a.id,'DELETE',key,undefined,204);
    assert.deepEqual((await call('admin/station-groups')).groups[0].agentIds,[b.id]);
    assert.deepEqual((await call('admin/website-rules')).categories[0].agentIds,[]);
    assert.equal((await call('admin/analytics')).games.length,0);
    await call('admin/analytics?id='+a.id,'GET',key,undefined,404);
    console.log('PASS: real API groups, optimistic revisions, website policy isolation, traffic validation, analytics, authorization and SQLite restart');
}finally{await stop();await rm(root,{recursive:true,force:true});}
