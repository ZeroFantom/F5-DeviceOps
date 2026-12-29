// Run against the isolated LAB smoke server. Heartbeats and results below are synthetic.
// Pass --offline to wait for both 45-second presence leases to expire before submitting a plan.
import assert from 'node:assert/strict';
import {randomBytes} from 'node:crypto';
import {setTimeout as delay} from 'node:timers/promises';
import {checkResponse} from './openapi_response.mjs';
import {ownerFixture} from './initialized_fixture.mjs';

const base = new URL(process.env.F5_TEST_URL || 'http://127.0.0.1:5275');
assert(['127.0.0.1','localhost','[::1]'].includes(base.hostname), 'Use a loopback test server');
const key = process.env.F5_ADMIN_KEY;
assert(key, 'F5_ADMIN_KEY required');
const path = 'admin/station-policies', peers = [];
const guid = () => randomBytes(16).toString('hex');

async function request(url, method='GET', auth=key, body, expected=200) {
  const headers = typeof auth === 'string' ? {Authorization:'Bearer '+auth} : {...auth};
  if (body !== undefined) headers['Content-Type'] = 'application/json';
  const r = await fetch(new URL('/api/v1/'+url,base), {method,headers,body:JSON.stringify(body),redirect:'error'});
  assert.equal(r.status,expected,method+' '+url+' status');
  return r;
}
async function call(...args) {
  const r = await request(...args), text = await r.text();
  const value = r.ok && text ? JSON.parse(text) : null;
  if (r.ok && args[0]===path) checkResponse((args[1]||'GET').toLowerCase(),'/api/v1/'+path,value);
  return value;
}
async function login(person) {
  const r = person
    ? await request('auth/session','POST',{}, {login:person.login,password:person.password})
    : await request('admin/session','POST');
  return {Authorization:'Bearer '+(await r.json()).token,Cookie:r.headers.get('set-cookie').split(';')[0]};
}
async function create() {
  const pc = await call('admin/agents','POST',key,{name:'Policy-'+guid().slice(0,8),club:'LAB'});
  peers.push(pc);
  return pc;
}
const version = '1.4.10';
const modes = ['edge','chrome','firefox','yandex'].map(key=>({key,state:'normal',clubState:'normal'}));
const snapshot = {machine:'TEST',os:'Windows fixture',devices:[],agentVersion:version,maintenanceAllowed:false,
  rgb:{at:new Date().toISOString(),setupAvailable:true,processes:['msi','ghub','signalrgb','fury-ctrl','openrgb'].map(key=>({key,state:'not-observed'}))}};
const agent = (p,extra={}) => call('agent/'+p.id+'/heartbeat','POST',p.token,{snapshot,remoteCommands:true,pinProtection:true,...extra});
const service = (p,extra={}) => call('service/'+p.id+'/heartbeat','POST',p.serviceToken,{version,browserModes:modes,...extra});
const result = (p,channel,job,state='completed',status=200) =>
  call(channel+'/'+p.id+'/jobs/'+job.id+'/result','POST',channel==='agent'?p.token:p.serviceToken,{state,summary:'Fixture '+state},status);
const view = async p => (await call('admin/agents')).find(row=>row.id===p.id);
const submit = (body,status=200,auth=key) => call(path,'POST',auth,body,status);
const rollout = (p,changes) => submit({confirm:true,agentIds:[p.id],...changes});
const cancel = (p,planId,status=204,confirm=true,auth=key) => call(path+'/cancel','POST',auth,{id:p.id,planId,confirm},status);
async function plan(p,auth=key) {
  const list = (await call(path,'GET',auth)).filter(row=>row.id===p.id);
  assert.equal(list.length,1,'one latest plan per station');
  return list[0];
}
function status(rows,p,expected) {
  const row = rows.find(row=>row.id===p.id);
  assert.equal(row?.status,expected,'policy result for '+p.id);
  if (expected==='accepted') assert.match(row.planId,/^[a-f0-9]{32}$/i);
  else assert.equal(row.planId,null);
  return row.planId;
}
async function deliver(p,channel,kind,color=null) {
  const poll = channel==='agent'?agent:service;
  const {job} = await poll(p);
  assert.equal(job?.kind,kind);
  assert.equal(job.state,'delivered');
  assert.equal(job.origin,'admin-api');
  assert.equal(job.color?.toUpperCase() ?? null,color);
  assert.equal(job.browserChanges,null,'the rollout must not write individual overrides');
  assert.equal((await poll(p)).job.id,job.id,'retry must return the same job');
  assert.equal((await (channel==='agent'?service:agent)(p)).job,null,'only one job in flight');
  const current = (await plan(p)).steps.filter(s=>s.state==='delivered');
  assert.equal(current.length,1);
  assert.equal(current[0].jobId,job.id);
  assert.equal(current[0].kind,kind==='rgb-msi-board'?'rgb-pc':kind);
  assert.equal(current[0].color,job.color);
  return job;
}

try {
  {
    const p=await create(), other=await create();
    const req={agentIds:[p.id,other.id],confirm:true,installUcal:true,confirmInstallation:true};
    for(const changes of [{confirmInstallation:false},{installUcal:false},{pcColor:'#FFFFFF'},{browsers:[{key:'edge',state:'normal'}]}])
      await submit({...req,...changes},400);
    const rows=await submit(req);
    status(rows,p,'accepted');
    await cancel(other,status(rows,other,'accepted'));
    const poll=()=>service(p,{appsStatus:'ready'});
    assert.equal((await poll()).job,null);
    const exact={class:'Keyboard',status:'OK',name:'Redragon Ucal Pro · K673RGB-PRO-MAX'};
    const report=devices=>agent(p,{snapshot:{...snapshot,devices}});
    await report([{...exact,name:'Gaming Keyboard'}]);
    assert.equal((await poll()).job,null);
    await report([exact,exact]);
    assert.equal((await poll()).job,null);
    await report([exact]);
    assert.equal((await service(p,{appsStatus:'game'})).job,null);
    assert.equal((await service(p,{version:'1.1.37',appsStatus:'ready'})).job,null);
    assert.equal((await plan(p)).steps[0].state,'waiting');
    const {job}=await poll();
    assert.equal(job?.kind,'update-keyboard-install');
    assert.equal(job.origin,'admin-api');
    await result(p,'service',job);
    assert.equal((await poll()).job,null);
    assert.equal((await plan(p)).steps[0].state,'completed');
    const single={agentIds:[p.id],kind:job.kind,confirmServicing:true,confirmInstallation:true};
    for(const changes of [{confirmInstallation:false},{confirmServicing:false},{color:'#123456'},{agentIds:[p.id,p.id]}])
      await call('admin/jobs/batch','POST',key,{...single,...changes},400);
    const [receipt, unavailable]=await call('admin/jobs/batch','POST',key,{...single,agentIds:req.agentIds});
    assert.equal(unavailable.status,'service-offline');
    assert.equal(receipt.status,'queued');
    await report([]);
    assert.equal((await poll()).job,null);
    assert.equal((await view(p)).jobs.find(j=>j.id===receipt.jobId).state,'declined');
    console.log('PASS: automatic keyboard setup checks, one-shot plan, exact model, no games and device-change refusal');
  }
  {
    const p = await create();
    const first = 'A'.repeat(64), second = 'B'.repeat(64);
    const keyboard = {class:'Keyboard', status:'OK', name:'Gaming Keyboard · USB 258A:0049 · проверить ELF K649'};
    const report = elfInstance => agent(p, {snapshot:{...snapshot, devices:[keyboard], elfInstance}});
    const poll = () => service(p, {appsStatus:'ready'});
    const queue = (elfStations, expected=200) => call('admin/jobs/batch','POST',key,{
      kind:'update-keyboard-install', confirmInstallation:true, confirmServicing:true, agentIds:[p.id], elfStations
    },expected);
    await report(first);
    await poll();
    assert.equal((await view(p)).snapshot.elfInstance, first);
    for(const invalid of [{}, {[p.id]:'bad'}, {[p.id]:null}, {[guid()]:first}]) await queue(invalid,400);
    assert.equal((await queue())[0].status,'not-ready');
    assert.equal((await queue({[p.id]:second}))[0].status,'not-ready');
    const [approved] = await queue({[p.id]:first});
    assert.equal(approved.status,'queued');
    await report(second);
    assert.equal((await poll()).job,null);
    assert.equal((await view(p)).jobs.find(j=>j.id===approved.jobId).state,'declined');
    assert.equal((await queue({[p.id]:second}))[0].status,'queued');
    const {job} = await poll();
    assert.equal(job.keyboardInstance, second);
    assert.equal(job.keyboardModel, keyboard.name);
    await result(p,'service',job);
    console.log('PASS: ELF installation requires a current station-specific USB observation through service dispatch');
  }
  const a=await create(), b=await create(), busy=await create(), unknown=await create();
  for (const p of [a,b,busy]) {
    await agent(p);
    await service(p);
  }
  assert.deepEqual((await view(unknown)).policyBrowsers,[]);
  assert.equal((await view(unknown)).policyRgbReady,false);
  const pcColor='#ff1234', mouseColor='#abcdef';
  const browsers=[{key:'edge',state:'forced'},{key:'chrome',state:'normal'}];
  const body={agentIds:[a.id],confirm:true,browsers,pcColor,mouseColor};
  for (const token of [a.token,a.serviceToken]) {
    await call(path,'GET',token,undefined,401);
    await submit(body,401,token);
  }
  const crossOrigin={Authorization:'Bearer '+key,Origin:'https://invalid.example'};
  await submit(body,401,crossOrigin);
  for (const change of [
    {kind:'restart-pc'},{confirm:false},{confirm:undefined},{agentIds:[]},{agentIds:undefined},{agentIds:[a.id,null]},
    {agentIds:[a.id,'invalid']},{agentIds:[a.id,a.id]},{agentIds:Array.from({length:101},guid)},
    {browsers:undefined,pcColor:undefined,mouseColor:undefined},
    {browsers:[]},{browsers:[null]},{browsers:[browsers[0],{key:'edge',state:'normal'}]},
    {browsers:[{key:'other',state:'forced'}]},{browsers:[{key:'chrome',state:'disabled'}]},
    {browsers:[{key:'edge',state:'inherit'}]},{pcColor:'#ff0'},{mouseColor:'#ffffff00'},{pcColor:'123456'},{mouseColor:'#zzzzzz'}
  ]) await submit({...body,...change},400);
  assert.equal((await call(path)).some(row=>row.id===a.id),false);
  assert.equal((await view(a)).jobs.length,0);

  const missing={id:guid()};
  const [inventory]=await call('admin/jobs/batch','POST',key,{agentIds:[busy.id],kind:'inventory'});
  assert.equal(inventory.status,'queued');
  status(await rollout(busy,{browsers:[browsers[0]]}),busy,'accepted');
  assert.equal((await service(busy)).job,null,'ordinary job retains priority');
  const first=await login(ownerFixture);
  const rows=await submit({...body,agentIds:[a.id,b.id,busy.id,unknown.id,missing.id]},200,first);
  assert.equal(rows.length,5);
  const aId=status(rows,a,'accepted'), bId=status(rows,b,'accepted');
  status(rows,busy,'busy');
  status(rows,unknown,'not-ready');
  status(rows,missing,'not-found');
  await call('admin/session','DELETE',first,undefined,204);
  await call(path,'GET',first,undefined,401);
  const next=await login();
  const pending=await plan(a,next);
  assert.equal(pending.planId,aId);
  assert.deepEqual(pending.steps.map(s=>s.kind).sort(),['browser-chrome-normal','browser-edge-force','rgb-mouse','rgb-pc']);
  assert(pending.steps.every(s=>s.state==='waiting' && s.jobId===null));
  await call('admin/session','DELETE',next,undefined,204);
  status(await submit(body),a,'busy');
  for (const command of [{kind:'browser-normal'},{kind:'browser-all-normal'},{kind:'rgb-pc',color:pcColor},{kind:'rgb-mouse',color:mouseColor}]) {
    const [conflict]=await call('admin/jobs/batch','POST',key,{agentIds:[a.id],...command});
    assert.equal(conflict.status,'busy');
  }
  await call('admin/agents/'+a.id+'/rgb-targets','DELETE',key,undefined,409);
  assert.equal((await plan(a)).planId,aId);
  assert.equal((await agent(busy)).job.id,inventory.jobId);
  await result(busy,'agent',{id:inventory.jobId});
  await result(busy,'service',await deliver(busy,'service','browser-edge-force'));
  assert.equal((await agent(busy)).job,null);
  const offlineSince = Date.now();
  console.log('PASS: policy validation, mixed fleet outcomes, unchanged busy jobs and admin session renewal');

  // A service poll can take a browser step first. An Agent poll takes RGB next even with a browser still waiting.
  assert.equal((await service(a,{maintenancePaused:true})).job,null);
  const edge=await deliver(a,'service','browser-edge-force');
  assert.equal(edge.actor,ownerFixture.id,'record the original operator after logout');
  await result(a,'agent',edge,'completed',404);
  await result(b,'service',edge,'completed',404);
  await result(a,'service',edge);
  await result(a,'service',edge);
  const pc=await deliver(a,'agent','rgb-msi-board','#FF1234');
  assert.equal(pc.actor,ownerFixture.id);
  assert.equal((await view(a)).desiredRgb,null);
  await result(a,'service',pc,'completed',404);
  assert.equal((await agent(a)).desiredRgb,null);
  await result(a,'agent',pc);
  assert.deepEqual((await view(a)).desiredRgb,{pc:pc.color,mouse:null});
  const chrome=await deliver(a,'service','browser-chrome-normal');
  await result(a,'service',chrome,'failed');
  const mouse=await deliver(a,'agent','rgb-mouse','#ABCDEF');
  await result(a,'agent',mouse);
  assert.deepEqual((await agent(a)).desiredRgb,{pc:pc.color,mouse:mouse.color});
  assert.equal((await service(a)).job,null);
  const final=await plan(a);
  assert.deepEqual(Object.fromEntries(final.steps.map(s=>[s.kind,s.state])),{
    'browser-edge-force':'completed','browser-chrome-normal':'failed','rgb-pc':'completed','rgb-mouse':'completed'
  });
  assert.equal(new Set(final.steps.map(s=>s.jobId)).size,4);
  assert.equal((await view(a)).jobs.length,4);
  console.log('PASS: one job at a time, channel isolation, retries, failed step and confirmed RGB targets');

  // B polls in the opposite order. Cancelling a plan leaves the job already on the station intact.
  const firstRgb=await deliver(b,'agent','rgb-msi-board','#FF1234');
  await result(b,'agent',firstRgb,'declined');
  const active=await deliver(b,'service','browser-edge-force');
  await cancel(b,bId,401,true,b.token);
  await cancel(b,bId,401,true,crossOrigin);
  await cancel(b,bId,400,false);
  await cancel(b,'invalid',400);
  await cancel(b,aId,409);
  await cancel(b,bId);
  assert.equal((await service(b)).job.id,active.id);
  status(await rollout(b,{mouseColor}),b,'busy');
  await result(b,'service',active);
  assert.equal((await service(b)).job,null);
  assert.equal((await agent(b)).job,null);
  assert.equal((await view(b)).desiredRgb,null);
  assert.deepEqual((await plan(b)).steps.map(s=>s.state).sort(),['cancelled','cancelled','completed','declined']);
  console.log('PASS: Agent-first polling, declined RGB, stale plan protection and cancellation of waiting steps only');

  // A new plan replaces only a finished plan. Concurrent submissions must not duplicate actions.
  const race=await Promise.all([rollout(a,{pcColor:'#123456'}),rollout(a,{pcColor:'#123456'})]);
  assert.deepEqual(race.flat().map(r=>r.status).sort(),['accepted','busy']);
  assert.notEqual((await plan(a)).planId,aId);
  await cancel(a,aId,409);
  const rejected=await deliver(a,'agent','rgb-msi-board','#123456');
  assert.equal(rejected.actor,'server-key');
  await result(a,'agent',rejected,'failed');
  await result(a,'agent',rejected,'completed',404);
  assert.deepEqual((await agent(a)).desiredRgb,{pc:pc.color,mouse:mouse.color});

  const forceAll={browsers:modes.map(({key})=>({key,state:'forced'}))};
  await service(unknown,{browserModes:modes.map(m=>m.key==='firefox'?{...m,state:'unknown'}:m)});
  status(await rollout(unknown,forceAll),unknown,'not-ready');
  status(await rollout(unknown,{browsers,pcColor}),unknown,'not-ready');
  for(const incompatible of [{...snapshot,agentVersion:'1.1.25'},{...snapshot,rgb:null}]){
    await agent(unknown,{snapshot:incompatible});
    status(await rollout(unknown,{pcColor}),unknown,'not-ready');
    status(await rollout(unknown,{dramColor:pcColor}),unknown,'not-ready');
  }
  await agent(unknown,{snapshot:{...snapshot,agentVersion:'0.2.0'}});
  status(await rollout(unknown,{pcColor}),unknown,'not-ready');
  await agent(unknown,{remoteCommands:false});
  status(await rollout(unknown,{mouseColor}),unknown,'not-ready');
  await service(unknown);
  status(await rollout(unknown,forceAll),unknown,'accepted');
  const all=await deliver(unknown,'service','browser-all-force');
  await result(unknown,'service',all);
  assert.equal((await plan(unknown)).steps.length,1);
  assert.equal((await service(unknown)).job,null);
  console.log('PASS: atomic plan reservation, application failures preserve prior colors, browser eligibility and grouping');

  // A station can withdraw support between assignment and delivery. Never create jobs on a stale capability.
  const before=(await view(b)).jobs.length;
  status(await rollout(b,{browsers:[browsers[0]],mouseColor}),b,'accepted');
  assert.equal((await service(b,{browserModes:null})).job,null);
  assert.equal((await agent(b,{remoteCommands:false})).job,null);
  assert((await plan(b)).steps.every(s=>s.state==='declined' && s.jobId===null));
  assert.equal((await view(b)).jobs.length,before);
  assert.equal((await agent(b)).job,null);
  assert.equal((await service(b)).job,null);

  // Simultaneous authenticated polls must not expose both jobs, whichever channel wins.
  status(await rollout(b,{browsers:[browsers[0]],mouseColor}),b,'accepted');
  const [desktop,system]=await Promise.all([agent(b),service(b)]);
  assert.equal([desktop.job,system.job].filter(Boolean).length,1);
  if (desktop.job) {
    assert.equal(desktop.job.kind,'rgb-mouse');
    await result(b,'agent',desktop.job);
    await result(b,'service',await deliver(b,'service','browser-edge-force'));
  } else {
    assert.equal(system.job.kind,'browser-edge-force');
    await result(b,'service',system.job);
    await result(b,'agent',await deliver(b,'agent','rgb-mouse','#ABCDEF'));
  }
  assert.equal((await view(b)).jobs.length,before+2);
  assert((await plan(b)).steps.every(s=>s.state==='completed'));
  console.log('PASS: dispatch rechecks live capabilities and serializes simultaneous Agent and Service polls');

  // Stop commands need no launch profile. Exercise only the LAB server's queue and synthetic heartbeats.
  const stop = (kind,confirmNetwork,expected=200) =>
    call('admin/jobs/batch','POST',key,{agentIds:[a.id],kind,confirmNetwork},expected);
  const oldService = {version:'1.1.16'};
  for (const kind of ['network-stop-zapret','network-stop-warp','network-stop-both']) {
    await stop(kind,false,400);
    await service(a,oldService);
    const [unsupported]=await stop(kind,true);
    assert.equal(unsupported.status,'old-service',kind);
    assert.equal(unsupported.jobId,null);
    assert.equal((await service(a)).job,null);
    const [accepted]=await stop(kind,true);
    assert.equal(accepted.status,'queued',kind);
    assert.equal((await agent(a)).job,null);
    const {job}=await service(a);
    assert.equal(job?.id,accepted.jobId);
    assert.equal(job.kind,kind);
    assert.equal(job.origin,'admin-api');
    assert.equal(job.state,'delivered');
    await result(a,'agent',job,'completed',404);
    await result(a,'service',job);
    assert.equal((await view(a)).jobs.find(j=>j.id===job.id).state,'completed');
    assert.equal((await service(a)).job,null);
  }
  const [stale]=await stop('network-stop-both',true);
  assert.equal(stale.status,'queued');
  assert.equal((await service(a,oldService)).job,null);
  assert.equal((await view(a)).jobs.find(j=>j.id===stale.jobId).state,'declined');
  assert.equal((await service(a)).job,null);
  console.log('PASS: confirmed network stops, service-only delivery, old service rejection and downgrade before dispatch');

  // Linux lighting is a narrow capability. Do not rely on Windows maintenance/PIN flags
  // or expose RGB to an older binary even when it sends a spurious capability.
  const linux=await create();
  const pollLinux=(agentVersion=version,linuxLightingCommands=true,os='Kubuntu · Linux 6.8 · без окна')=>
    agent(linux,{remoteCommands:false,pinProtection:false,snapshot:{...snapshot,agentVersion,os,linuxLightingCommands}});
  const light=()=>call('admin/jobs/batch','POST',key,{agentIds:[linux.id],kind:'rgb-pc',color:'#000000'});
  for(const args of [[version,false],['1.1.23',true],[version,true,'Windows fixture']]){
    await pollLinux(...args);
    assert.equal((await view(linux)).policyRgbReady,false);
    assert.equal((await light())[0].status,'not-ready');
    status(await rollout(linux,{mouseColor}),linux,'not-ready');
  }
  await pollLinux();
  const target=await view(linux);
  checkResponse('get','/api/v1/admin/agents',[target]);
  assert.equal(target.policyRgbReady,true);
  assert.equal(target.snapshot.linuxLightingCommands,true);
  assert.equal(target.snapshot.maintenanceAllowed,false);
  assert.equal(target.remoteCommands,false);
  status(await rollout(linux,{pcColor,browsers}),linux,'not-ready');
  assert.equal((await light())[0].status,'queued');
  const black=(await pollLinux()).job;
  assert.equal(black.kind,'rgb-pc');
  assert.equal(black.color,'#000000');
  await result(linux,'agent',black);
  assert.equal((await pollLinux()).desiredRgb,null,'Linux does not auto-restore colours');
  status(await rollout(linux,{mouseColor}),linux,'accepted');
  const logitech=(await pollLinux()).job;
  assert.equal(logitech.kind,'rgb-mouse');
  assert.equal(logitech.color.toLowerCase(),mouseColor);
  await result(linux,'agent',logitech);
  assert.equal((await plan(linux)).steps[0].state,'completed');
  const [pendingLight]=await light();
  assert.equal(pendingLight.status,'queued');
  assert.equal((await pollLinux('1.1.23',false)).job,null);
  assert.equal((await view(linux)).jobs.find(j=>j.id===pendingLight.jobId).state,'declined');
  console.log('PASS: Linux OpenRGB capability, manual commands, policy, downgrade and isolated permissions');

  const rgbPeers=[await create(),await create(),await create()];
  const expectedLights=new Map();
  const pollLights=p=>agent(p,{snapshot:{...snapshot,rgb:{at:new Date().toISOString(),setupAvailable:true,pcLighting:{mode:'openrgb',package:'failed'},
    processes:['msi','ghub','signalrgb','fury-ctrl','openrgb'].map(key=>({key,state:'not-observed'}))}}});
  for(const p of rgbPeers){await pollLights(p);expectedLights.set(p.id,{pc:null,mouse:null});}
  for(const size of [1,2,3])for(const mask of [1,2,3,4,8,15]){
    const chosen=rgbPeers.slice(0,size);
    const suffix=String(size)+mask.toString(16).toUpperCase();
    const pcColor=mask&1?'#BB00'+suffix:undefined,mouseColor=mask&2?'#FF00'+suffix:undefined;
    const dramColor=mask&4?'#22DD'+suffix:undefined,keyboardColor=mask&8?'#22CC'+suffix:undefined;
    const receipts=await submit({confirm:true,agentIds:chosen.map(p=>p.id),pcColor,mouseColor,dramColor,keyboardColor});
    for(const p of chosen){
      status(receipts,p,'accepted');
      for(const [kind,color,key] of [['rgb-msi-board',pcColor,'pc'],['rgb-msi-dram',dramColor,'dram'],['rgb-mouse',mouseColor,'mouse'],['rgb-keyboard-persist',keyboardColor,'keyboard']]){
        if(!color)continue;
        const {job}=await pollLights(p);
        assert.equal(job.kind,kind);assert.equal(job.color,color);
        await result(p,'agent',job);
        expectedLights.get(p.id)[key]=color;
      }
    }
    for(const p of rgbPeers){
      const state=await pollLights(p);assert.equal(state.job,null);
      const target=expectedLights.get(p.id);
      assert.deepEqual(state.desiredRgb,Object.values(target).some(Boolean)?target:null);
    }
  }
  console.log('PASS: individual, group and club colours for board, memory, mouse and keyboard, including replacement');

  const ids=rgbPeers.map(p=>p.id),color='#F01234',jobs='admin/jobs/batch';
  for(const field of ['dramColor','keyboardColor']){
    await submit({confirm:true,agentIds:ids,[field]:'invalid'},400);
    await submit({confirm:true,agentIds:ids,installUcal:true,confirmInstallation:true,[field]:color},400);
  }
  for(const body of [{kind:'rgb-keyboard',color},{kind:'rgb-keyboard-restore'}]){
    const rows=await call(jobs,'POST',key,{agentIds:ids,...body});
    assert.deepEqual(rows.map(row=>row.status),ids.map(()=>'queued'));
    for(const [index,p] of rgbPeers.entries()){
      const {job}=await pollLights(p);
      assert.equal(job.id,rows[index].jobId);
      assert.equal(job.kind,body.kind);
      await result(p,'agent',job);
      if(body.kind==='rgb-keyboard-restore')delete expectedLights.get(p.id).keyboard;
      assert.deepEqual((await pollLights(p)).desiredRgb,expectedLights.get(p.id));
    }
  }
  const batchResults=await call(jobs,'POST',key,{agentIds:ids,kind:'rgb-keyboard-persist',color});
  assert.equal(batchResults.length,ids.length);
  for(const [i,p] of rgbPeers.entries()){
    const {job}=await pollLights(p);
    assert.equal(job.kind,'rgb-keyboard-persist');
    assert.equal(job.color,color);
    await result(p,'agent',job,i?'completed':'failed');
    if(i)expectedLights.get(p.id).keyboard=color;
    assert.deepEqual((await pollLights(p)).desiredRgb,expectedLights.get(p.id));
  }
  console.log('PASS: bulk keyboard changes, restore, persistence and isolated failure');

  if (process.argv.includes('--offline')) {
    await delay(Math.max(0,offlineSince+46_000-Date.now()));
    const seen=await view(busy);
    assert(!seen.online && !seen.serviceOnline);
    assert.equal(seen.browserModes,null);
    assert(seen.policyBrowsers.includes('edge')&&seen.policyRgbReady);
    status(await rollout(busy,{mouseColor,browsers:[browsers[0]]}),busy,'accepted');
    const rgb=await deliver(busy,'agent','rgb-mouse','#ABCDEF');
    await result(busy,'agent',rgb);
    const policy=await deliver(busy,'service','browser-edge-force');
    await result(busy,'service',policy);
    assert.deepEqual((await agent(busy)).desiredRgb,{pc:null,mouse:rgb.color});
    console.log('PASS: previously seen offline station retains both channels until reconnect');
  }
} finally {
  for (const p of peers) await call('admin/agents/'+p.id,'DELETE',key,undefined,204);
}
