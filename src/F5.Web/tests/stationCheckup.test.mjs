import test from 'node:test';
import assert from 'node:assert/strict';
import { inspectStation, stationFindings, evidenceTimes } from '../src/features/stations/checkup/checkup.ts';
import { recoveryHistory } from '../src/features/diagnostics/recoveryEvents.ts';

const id = 'a'.repeat(32);
const at = '2026-03-20T14:00:00Z';
const pc = { id, online: true, serviceOnline: true, jobs: [], peripheralLinks: { at,
  devices: [{kind:'mouse',connected:false}, {kind:'headset',connected:null}, {kind:'keyboard',connected:true}] } };
const report = { stationId: id, evaluatedAt: at, networkAt: at, hardwareAt: at,
  recommendations: [{ code:'software-stale', severity:'info' }, { code:'health-disk', severity:'error' }] };

test('station check prioritizes disk errors, distinguishes disconnected and unknown, and suppresses stale links', () => {
  const found = stationFindings(pc, report);
  assert.deepEqual(found.map(r => r.code), ['health-disk','disconnected','software-stale']);
  assert.match(found[1].evidence, /мышь/);
  assert.doesNotMatch(found[1].evidence, /наушники/);
  assert.equal(evidenceTimes(pc, report)[2].state, 'Нет замера');
  assert.equal(evidenceTimes(pc, report)[3].state,'На связи 1 из 4 · неизвестно 2');
  const offline = {...pc, serviceOnline:false, serviceScmState:'stopped'};
  const noService = stationFindings(offline, {...report,recommendations:[{code:'service-offline',severity:'warning'}]});
  assert.equal(noService.length,1);
  assert.match(noService[0].action,/остановлена/);
  assert.equal(evidenceTimes(offline, report)[0].state,'Архив');
  assert.equal(evidenceTimes(offline, report)[3].state,'Нет отчёта');
  const stale = {...report,recommendations:[{code:'network-stale',severity:'info'}]};
  assert.equal(evidenceTimes(pc,stale)[1].state,'Архив');
});

test('one bounded read set for the selected station, no writes, cross-station or failed reports are discarded', async (t) => {
  const endpoints = [];
  let status = 200;
  t.mock.method(globalThis,'fetch',async (path,options) => {
    assert.equal(options.method,'GET');
    assert.equal(options.redirect,'error');
    endpoints.push(path);
    if (path.endsWith('/releases')) return new Response(null,{status:503});
    assert.ok(path.includes(id));
    return Response.json({...report,stationId:'b'.repeat(32)}, {status});
  });
  const session={token:'synthetic'};
  const data = await inspectStation(id,session,new AbortController().signal);
  assert.equal(data.report,null);
  assert.equal(data.releases,null);
  assert.equal(endpoints.length,5);
  status = 401;
  await assert.rejects(inspectStation(id,session,new AbortController().signal), {status:401});
});

test('journal hides routine inventory, retains timestamps in server order and never infers job completion', () => {
  const history = ['software-completed','server-address-recovered','software-completed','software-failed','result-delivery-failed']
    .map((code,index) => ({code,id:index,source:'service'}));
  assert.deepEqual(recoveryHistory(history).map(r=>r.id), [1,2,3,4]);
  assert.deepEqual(recoveryHistory(history.slice(0,1)), []);
  assert.deepEqual(recoveryHistory([history[0],history[1],history[3]]).map(r=>r.id), [0,1,3]);
  assert.deepEqual(recoveryHistory([{...history[0], source:'agent'}, history[3]]).map(r=>r.id), [3]);
  assert.deepEqual(recoveryHistory(history.slice(3).reverse()).map(r=>r.code),['result-delivery-failed','software-failed']);
});
