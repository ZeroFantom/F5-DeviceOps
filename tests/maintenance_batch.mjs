// Server-only integration. All identities and heartbeats are temporary fixtures. No OS commands run.
import assert from 'node:assert/strict';
import {randomUUID} from 'node:crypto';
import {readFileSync} from 'node:fs';

const version = readFileSync(new URL('../Directory.Build.props', import.meta.url), 'utf8').match(/<Version>(.*?)<\/Version>/)[1];
const uuid = () => randomUUID().replaceAll('-', '');

/** Checks receipt isolation, command authorization and downstream delivery using the real HTTP and SQLite stack. */
export async function testMaintenanceBatch(call, key) {
  const fixtures = [];
  const path = 'admin/jobs/batch';
  const send = (payload, status = 200, auth = key) => call(path, 'POST', auth, payload, status);
  const agent = (pc, fields = {}) => call('agent/' + pc.id + '/heartbeat', 'POST', pc.token, {
    stationTools: true, remoteCommands: true, pinProtection: true,
    snapshot: {machine: pc.name, os: 'Windows', devices: [], agentVersion: version,
      rgb: {at: new Date().toISOString(), setupAvailable: true,
        processes: ['ghub','msi','signalrgb','fury-ctrl','openrgb'].map(key => ({key, state:'not-observed'}))},
      ...fields}
  });
  const service = (pc, fields = {}) => call('service/' + pc.id + '/heartbeat', 'POST', pc.serviceToken, {
    version, restartConsentReady: true, firmwareRestartReady: true, automationStatus: 'on-demand',
    desktopAppsReady: true, launcherOpenReady: true, appsStatus: 'ready',
    fixesReady: true, windowsServicingReady: true, ...fields
  });
  const finish = (pc, job, endpoint) => call(endpoint + '/' + pc.id + '/jobs/' + job.id + '/result', 'POST',
    endpoint === 'service' ? pc.serviceToken : pc.token, {state:'completed',summary:'Synthetic fixture only'});
  try {
    for (const name of ['Batch-01', 'Batch-02', 'Batch-03']) {
      const pc = await call('admin/agents', 'POST', key, {name, club:'LAB'});
      fixtures.push({...pc, name});
    }
    const [a, b, offline] = fixtures;
    const ids = [a.id, offline.id, uuid(), b.id];
    const batch = (kind, fields = {}) => ({kind, agentIds: ids, ...fields});
    for (const pc of [a, b]) {
      await agent(pc);
      await service(pc);
    }

    // Global failures must not enqueue even the first station.
    const close = batch('app-close-ghub', {confirmServicing:true});
    for (const token of [a.token, a.serviceToken]) await send(close, 401, token);
    for (const invalid of [{confirmServicing:false}, {path:'program.exe'}, {pid:42}, {color:'#FF0000'},
        {confirmNetwork:true}, {agentIds:[a.id, a.id.toUpperCase()]}, {agentIds:[]}, {agentIds:Array.from({length:101}, uuid)},
        {kind:'app-close-chrome'}, {kind:'app-close-vodka'}, {kind:'app-open-msi'}])
      await send({...close, ...invalid}, 400);
    await call('service/' + a.id + '/local-job','POST',a.serviceToken,{kind:close.kind},400);
    for (const extras of [{confirmRestart:false}, {silentRestart:true}, {urgentRestart:true, restartReason:'\n'},
        {silentRestart:true, urgentRestart:true, restartReason:'conflict'}])
      await send(batch('restart-pc', {confirmRestart:true, ...extras}), 400);
    await send(batch('update-launcher-steam'), 400);
    assert.deepEqual((await send(batch('update-steam', {confirmInstallation:true}))).map(row=>row.status),
      ['not-ready','not-ready','not-found','not-ready']);

    const run = async (endpoint, payload) => {
      const rows = await send(payload);
      assert.deepEqual(rows.map(row=>row.id), ids);
      assert.deepEqual(rows.map(row=>row.status), ['queued', endpoint === 'service' ? 'service-offline' : 'offline', 'not-found', 'queued'], payload.kind);
      assert.equal(rows[1].jobId, null);
      assert.equal(rows[2].jobId, null);
      assert.notEqual(rows[0].jobId, rows[3].jobId);
      assert.deepEqual((await send(payload)).map(row=>row.status), ['busy',rows[1].status,'not-found','busy']);
      for (const [pc, row] of [[a, rows[0]], [b, rows[3]]]) {
        const {job} = await (endpoint === 'service' ? service(pc) : agent(pc));
        assert.equal(job.id, row.jobId);
        assert.equal(job.kind, payload.kind);
        if (payload.kind.startsWith('app-') || payload.kind.startsWith('rgb-setup-'))
          assert.equal(job.origin, 'admin-api');
        if (payload.kind.startsWith('restart-')) {
          assert.equal(job.restartConsent, payload.silentRestart ? 'silent' : payload.urgentRestart ? 'urgent' : 'ask');
          assert.equal(job.restartReason, payload.restartReason ?? null);
        }
        if (payload.confirmNvidiaAppTerms) assert.equal(job.confirmNvidiaAppTerms, true);
        await finish(pc, job, endpoint);
      }
    };
    for (const kind of ['rgb-setup-ghub','rgb-setup-msi']) await run('agent', batch(kind));
    await run('service', batch('app-open-roblox', {confirmInstallation:true}));
    for (const kind of ['app-open-ghub','app-open-msi','app-open-nvidia-app','app-open-steam'])
      await run('service', batch(kind));
    for (const kind of ['app-close-ghub','app-close-msi','app-close-steam','app-close-discord','app-close-nvidia-app',
        'usb-reconnect-keyboard','update-keyboard-check','fix-windows-sfc-verify'])
      await run('service', batch(kind, {confirmServicing:true}));
    for (const kind of ['update-rgb-sdk','update-ghub','update-nvidia-app'])
      await run('service', batch(kind, {confirmInstallation:true, confirmNvidiaAppTerms:kind==='update-nvidia-app'}));
    for (const option of [{}, {urgentRestart:true,restartReason:'fixture'}, {silentRestart:true,restartReason:'fixture'}])
      await run('service', batch('restart-pc',{confirmRestart:true,...option}));
    await run('service', batch('restart-firmware',{confirmRestart:true}));

    // Revoked Service support is enforced both at request time and immediately before dispatch.
    await service(a, {version:'1.1.0'});
    const result = await send(close);
    assert.equal(result[0].status, 'old-service');
    assert.equal(result[3].status, 'queued');
    assert.equal((await service(b, {appsStatus:'locked'})).job, null);
    const station = (await call('admin/agents')).find(row=>row.id===b.id);
    assert.equal(station.jobs.find(job=>job.id===result[3].jobId).state, 'declined');
    console.log('PASS: mixed station batches, retries, restarts, peripherals, servicing, vendor approvals, app lifecycle and dispatch revocation');
  } finally {
    for (const pc of fixtures) await call('admin/agents/'+pc.id,'DELETE',key,undefined,204);
  }
}
