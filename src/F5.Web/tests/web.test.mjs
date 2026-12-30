import './hardware-readings.mjs';
import test from 'node:test';
import './updateDiagnosis.test.mjs';
import './stationCheckup.test.mjs';
import { readFileSync, readdirSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { join, sep } from 'node:path';
import ts from 'typescript';
import assert from 'node:assert/strict';
import { commandId } from '../src/config/commands.ts';
import { elevatedUpdates, scenarioUpdates } from '../src/config/updateKinds.ts';
import { releaseVersion } from '../src/config/release.ts';
import { compareVersions, minimum, supportsLighting, supportsVersion } from '../src/config/compatibility.ts';
import { hubEvents, routes } from '../src/config/protocol.ts';
import { limits, timing } from '../src/config/runtime.ts';
import { readings } from '../src/features/stations/lighting/readings.ts';
import { zapretChecks } from '../src/features/stations/commands/zapretChecks.ts';
import { shortcutOptions, backgroundTitle } from '../src/features/desktop/desktopTasks.ts';
import { submitBatch } from '../src/features/stations/commands/batch.ts';
import { jsonResponse } from '../src/shared/api/http.ts';
import {
  ApiError,
  login,
  readAdmin,
  restore,
  writeAdmin,
  deleteAdmin,
  adminTransfer,
} from '../src/shared/api/api.ts';
import { SignalFrames, encode } from '../src/shared/realtime/protocol.ts';
import { resourcePolicy } from '../src/shared/realtime/resourcePolicy.ts';
import { RealtimeConnection } from '../src/shared/realtime/connection.ts';

const complete = encode({ type: 3, invocationId: 'subscribe', result: true });
const event = (target) => encode({ type: 1, target });

test('desktop and policy requests reserve extras only in exact mode', () => {
  assert.deepEqual(shortcutOptions('exact'), { includeContent: true, exact: true });
  assert.deepEqual(shortcutOptions('copy'), { includeContent: true });
  assert.deepEqual(shortcutOptions('positions'), { includeContent: false });
});

test('the wallpaper choice distinguishes a slideshow cover from a standalone picture', () => {
  const mixed = { desktopSlideCount: 0, lockSlideCount: 17 };
  assert.equal(backgroundTitle('both'), 'Оба экрана');
  assert.equal(backgroundTitle('desktop', mixed), 'Рабочий стол');
  assert.match(backgroundTitle('lock', mixed), /Экран блокировки .*слайд-шоу целиком .*17/);
  assert.match(backgroundTitle('both', mixed), /Рабочий стол, Экран блокировки .*17/);
});

test('release checks use all three version components', () => {
  assert.ok(compareVersions('1.2.1', '1.1.43') > 0);
  assert.ok(compareVersions('1.2.9', '1.2.10') < 0);
  assert.equal(compareVersions('1.1.26', '1.1.26'), 0);
  assert.equal(supportsVersion('1.1.18.0', minimum.noticeDuration, true), true);
  assert.equal(supportsLighting(releaseVersion, releaseVersion), true);
  assert.equal(supportsLighting('1.1.43', releaseVersion), true);
  assert.equal(supportsLighting('1.1.25', releaseVersion), false);
  assert.equal(supportsLighting('1.1.99', releaseVersion), false);
  assert.equal(supportsLighting(releaseVersion, '1.1.43'), false);
  assert.equal(supportsLighting('99.9.9', releaseVersion), false);
  for (const version of [null, undefined, '', '1.02.1', '1.2', '1.2.1.3', '1.2.1-beta', '1.1.28bad']) {
    assert.equal(supportsVersion(version, minimum.rgbSdk), false);
    assert.equal(supportsLighting(version, releaseVersion), false);
  }
});

test('scenario updates do not imply an elevated installer for Steam', () => {
  for (const kind of [commandId.UpdateGhub, commandId.UpdateNvidiaDriver, commandId.UpdateNvidiaApp]) {
    assert.ok(elevatedUpdates.has(kind) && scenarioUpdates.has(kind));
  }
  assert.ok(scenarioUpdates.has(commandId.UpdateSteam));
  assert.equal(elevatedUpdates.has(commandId.UpdateSteam), false);
  assert.equal(scenarioUpdates.has(commandId.AppDiscord), false);
});

test('mixed fleets warn for older services only', () => {
  const status = (versions) => zapretChecks(versions.map((serviceVersion) => ({ serviceVersion })));
  assert.match(status(['1.1.33']), /только по Discord/);
  assert.match(status(['1.1.42']), /без подтверждения ответа/);
  assert.doesNotMatch(status(['1.1.43', releaseVersion]), /обновите службу/);
  const mixed = status([releaseVersion, null, '1.1.43', '1.1.42']);
  assert.match(mixed, /2 из 4 ПК · На одном ALT/);
  assert.match(mixed, /1 из 4 ПК · Версия службы неизвестна/);
});

test('fragmented SignalR handshake, subscription, multiple frames and event allowlist', () => {
  const reader = new SignalFrames();
  assert.deepEqual([...reader.receive('{')], []);
  assert.deepEqual([...reader.receive('}\x1e' + event(hubEvents.events))], ['subscribe']);
  const frames =
    complete + event(hubEvents.job) + event(hubEvents.fleet) + event(hubEvents.events) + encode({ type: 6 });
  assert.deepEqual([...reader.receive(frames)], ['ready', hubEvents.fleet, hubEvents.events]);
  assert.equal(reader.ready, true);
  assert.deepEqual([...reader.receive(complete)], ['close']);
});

test('invalid SignalR data and refused subscriptions close the socket', () => {
  for (const data of [
    'bad\x1e',
    '[]\x1e',
    null,
    'x'.repeat(limits.hubBuffer + 1),
    encode({ error: 'denied' }),
    complete,
  ]) {
    assert.deepEqual([...new SignalFrames().receive(data)], ['close']);
  }
  const refused = encode({ type: 3, invocationId: 'subscribe', result: false });
  assert.deepEqual(
    [...new SignalFrames().receive(encode({}) + refused + event(hubEvents.fleet))],
    ['subscribe', 'close'],
  );
});

test('hub hints only refresh matching projections', () => {
  const fleet = resourcePolicy('/agents?club=test');
  assert.equal(fleet.matches(hubEvents.fleet), true);
  assert.equal(fleet.matches(hubEvents.events), false);
  assert.equal(fleet.throttle, timing.refresh.urgent);
  const log = resourcePolicy('/agents/1/events');
  assert.ok(log.matches(hubEvents.fleet) && log.matches(hubEvents.events));
  assert.equal(resourcePolicy('/my-account').matches(hubEvents.fleet), false);
  assert.equal(resourcePolicy('/guest-tickets').throttle, timing.refresh.normal);
});

test('a reconnect refreshes projections and retired sockets cannot receive hints', (t) => {
  const old = { window: globalThis.window, location: globalThis.location, WebSocket: globalThis.WebSocket };
  t.after(() => Object.assign(globalThis, old));
  let socket;
  const send = [],
    events = [],
    ready = [],
    timers = new Set();
  globalThis.window = {
    setInterval: (timer) => timers.add(timer) && timer,
    clearInterval: (id) => timers.delete(id),
    setTimeout: (timer) => timers.add(timer) && timer,
    clearTimeout: (id) => timers.delete(id),
  };
  globalThis.location = { protocol: 'https:', host: 'test.invalid' };
  globalThis.WebSocket = class {
    static OPEN = 1;
    readyState = 1;
    constructor(url) {
      this.url = url;
      socket = this;
    }
    send(frame) {
      send.push(JSON.parse(frame.slice(0, -1)));
    }
    close() {
      this.onclose?.();
    }
  };
  const connection = new RealtimeConnection(
    'test-only',
    (hint) => events.push(hint),
    (state) => ready.push(state),
  );
  assert.equal(socket.url, 'wss://test.invalid' + routes.hub);
  socket.onopen();
  socket.onmessage({ data: encode({}) });
  assert.equal(send[0].protocol, 'json');
  assert.deepEqual(send[1].arguments, ['test-only']);
  socket.onmessage({ data: complete });
  assert.deepEqual(ready, [true]);
  assert.deepEqual(events, [hubEvents.fleet, hubEvents.events]);
  const previous = socket;
  previous.onerror();
  assert.deepEqual(ready, [true, false]);
  assert.equal(timers.size, 1);
  const retry = [...timers][0];
  timers.delete(retry);
  retry();
  assert.notEqual(socket, previous);
  socket.onopen();
  socket.onmessage({ data: encode({}) + complete });
  previous.onmessage({ data: event(hubEvents.fleet) });
  previous.onclose();
  assert.deepEqual(ready, [true, false, true]);
  assert.deepEqual(events, [hubEvents.fleet, hubEvents.events, hubEvents.fleet, hubEvents.events]);
  connection.stop();
  socket.onmessage({ data: event(hubEvents.fleet) });
  assert.equal(events.length, 4);
  assert.equal(timers.size, 0);
});

test('admin, setup and file requests share transport, preserve payload and never replay writes', async (t) => {
  const session = { token: 'f5-session:unit', role: 'admin', expiresAt: null };
  const responses = [
    Response.json(session),
    Response.json([]),
    Response.json({ error: 'blocked', code: 'denied' }, { status: 403 }),
    new Response('body'),
    new Response('', { status: 401 }),
    Response.json({ ...session, expiresAt: '2000-01-01' }),
    Response.json({ missing: ['storage'] }, { status: 409 }),
    new Response(null, { status: 204 }),
  ];
  const calls = [];
  t.mock.method(globalThis, 'fetch', async (path, options) => {
    calls.push({ path, options });
    assert.equal(options.credentials, 'same-origin');
    assert.equal(options.cache, 'no-store');
    assert.equal(options.redirect, 'error');
    return responses.shift();
  });
  assert.deepEqual(await login('user', 'test-only'), session);
  assert.equal(calls[0].path, routes.auth + '/session');
  assert.deepEqual(await readAdmin('/agents', session), []);
  assert.equal(calls[1].options.headers.get('Authorization'), 'Bearer ' + session.token);
  await assert.rejects(
    writeAdmin('/jobs/batch', session, { kind: 'example' }),
    (error) => error instanceof ApiError && error.status === 403 && error.code === 'denied',
  );
  assert.equal(calls.length, 3);
  assert.equal(calls[2].options.body, '{"kind":"example"}');
  const upload = new Blob(['exact']);
  assert.equal(
    await (await adminTransfer('/storage/upload', session.token, { method: 'POST', body: upload })).text(),
    'body',
  );
  assert.equal(calls[3].options.body, upload);
  const signal = new AbortController().signal;
  assert.equal(await restore(signal), null);
  assert.equal(calls[4].options.signal, signal);
  assert.equal(calls[4].options.headers.get('X-F5-Session'), 'restore');
  await assert.rejects(restore(signal), /Некорректная сессия/);
  const setup = await jsonResponse(routes.setup + '/validate', { method: 'POST', body: { storage: null } });
  assert.equal(setup.status, 409);
  assert.deepEqual(await setup.json(), { missing: ['storage'] });
  assert.equal(calls[6].options.headers.get('Authorization'), null);
  assert.equal(calls[6].options.headers.get('Content-Type'), 'application/json');
  assert.equal(await deleteAdmin('/example', session), null);
  assert.equal(calls[7].options.method, 'DELETE');
});

test('batch commands validate targets, keep explicit consent and reject partial responses', async (t) => {
  const session = { token: 'f5-session:unit', role: 'admin', expiresAt: null };
  const command = { agentIds: ['one', 'two'], kind: commandId.Inventory };
  const responses = [
    [
      { id: 'two', status: 'blocked', jobId: null },
      { id: 'one', status: 'queued', jobId: 'job-1' },
    ],
    [{ id: 'one', status: 'queued' }],
    [
      { id: 'one', status: 'offline' },
      { id: 'one', status: 'offline' },
    ],
    [
      { id: 'one', status: 'offline' },
      { id: 'other', status: 'queued' },
    ],
  ];
  const mock = t.mock.method(globalThis, 'fetch', async (path, options) => {
    assert.equal(path, routes.admin + '/jobs/batch');
    assert.deepEqual(JSON.parse(options.body), command);
    return Response.json(responses.shift());
  });
  await assert.rejects(submitBatch(session, { ...command, agentIds: ['one', 'one'] }));
  await assert.rejects(submitBatch(session, { ...command, agentIds: [] }));
  const overflow = Array.from({ length: limits.stationBatch + 1 }, (_, index) => String(index));
  await assert.rejects(submitBatch(session, { ...command, agentIds: overflow }));
  assert.equal(mock.mock.callCount(), 0);
  assert.equal((await submitBatch(session, command))[1].jobId, 'job-1');
  for (let i = 0; i < 3; i++) await assert.rejects(submitBatch(session, command), /Ответ неполный/);
  assert.equal(mock.mock.callCount(), 4);
});

test('station and policy modules refer to generated command IDs', () => {
  const root = fileURLToPath(new URL('../src/', import.meta.url));
  const names = new Map(Object.entries(commandId).map(([field, value]) => [value, field]));
  const duplicates = [];
  for (const folder of ['features/stations', 'features/policies', 'shared/stations']) {
    const dir = join(root, folder);
    for (const file of readdirSync(dir, { recursive: true })) {
      if (!/\.tsx?$/.test(file)) continue;
      const text = readFileSync(join(dir, file), 'utf8');
      const source = ts.createSourceFile(file, text, ts.ScriptTarget.Latest);
      function check(node) {
        if (ts.isStringLiteralLike(node) && names.has(node.text)) {
          const { line } = source.getLineAndCharacterOfPosition(node.getStart(source));
          duplicates.push(`${folder}/${file}:${line + 1} -> commandId.${names.get(node.text)}`);
        }
        ts.forEachChild(node, check);
      }
      check(source);
    }
  }
  assert.deepEqual(duplicates, []);
});

test('shared modules do not import application pages or features', () => {
  const dir = fileURLToPath(new URL('../src/shared/', import.meta.url));
  const violations = [];
  for (const file of readdirSync(dir, { recursive: true })) {
    if (!/\.tsx?$/.test(file)) continue;
    const source = readFileSync(join(dir, file), 'utf8');
    for (const { fileName } of ts.preProcessFile(source).importedFiles) {
      if (fileName.split('/').some((part) => part === 'features' || part === 'app')) {
        violations.push(`${file.split(sep).join('/')} -> ${fileName}`);
      }
    }
  }
  assert.deepEqual(violations, []);
});

test('ranges are resolved by station name and ambiguous matches are rejected', async () => {
  const { matchNumbers } = await import('../src/shared/stations/ranges.ts');
  const pcs = Array.from({length:20}, (_,i)=>({id:String(i+1),name:'PC'+String(i+1).padStart(2,'0')}));
  assert.equal(matchNumbers('PC01–PC20', pcs).items.length,20);
  assert.deepEqual(matchNumbers('1-5, 7, 12, 3',pcs).items.map(p=>p.id),['1','2','3','4','5','7','12']);
  for (const invalid of ['2-1','1-101','PC01–VIP02','21','1,']) assert.ok(matchNumbers(invalid,pcs).error);
  assert.ok(matchNumbers('1',[...pcs,{id:'vip',name:'VIP01'}]).error);
});

test('batch skips offline recipients, preserves order and counts individual results', async () => {
  const { prepareTargets, batchProgress } = await import('../src/features/stations/commands/targets.ts');
  const pcs = ['a','b'].map(id=>({id,name:id}));
  const result = prepareTargets(['a','a','b','c'],pcs,pc=>pc.id==='b'?'offline':null);
  assert.deepEqual(result.ids,['a']);
  assert.deepEqual(result.skipped.map(x=>x.status),['skipped','not-found']);
  assert.deepEqual(batchProgress(['completed','skipped','not-found','failed','delivered']),{total:5,done:1,pending:1,skipped:2,errors:1,unconfirmed:0});
});

test('batch summary keeps missing evidence out of both success and failure counts', async () => {
  const { batchGroup, batchProgress } = await import('../src/features/stations/commands/targets.ts');
  const states = ['delivered','completed','busy','offline','not-found','skipped','queued','sending',
    'sent','uncertain','unknown','stale','future-status','declined','failed','cancelled','expired'];
  assert.deepEqual(batchProgress(states), {total:17,done:1,pending:3,skipped:2,errors:6,unconfirmed:5});
  const contract = JSON.parse(readFileSync(new URL('../../F5.Server/wwwroot/openapi.json', import.meta.url), 'utf8'));
  for (const status of contract.components.schemas.BatchJobStatus.properties.status.enum) {
    assert.equal(batchGroup(status), status === 'queued' ? 'pending' : status === 'not-found' ? 'skipped' : 'errors', status);
  }
  assert.equal(batchGroup('constructor'), 'unconfirmed');
});

test('batch rows require a fresh matching job, including the second step of G HUB', async () => {
  const { resolveOutcome } = await import('../src/features/stations/commands/outcomes.ts');
  const { commandId } = await import('../src/config/commands.ts');
  const kind = commandId.RgbMouse;
  const receipt = {id:'one',jobId:'first',status:'queued'};
  const first = {id:'first',kind:commandId.UpdateGhub,state:'completed',mouseAfterGHub:{jobId:'second',color:'#abcdef'}};
  const second = {id:'second',kind,state:'completed'};
  const read = (jobs, fresh=true, awaiting=false) => resolveOutcome(receipt, kind, jobs, fresh, awaiting);
  assert.equal(read([],true,true).state,'queued');
  assert.equal(read([]).state,'unknown');
  assert.equal(read([{...first,mouseAfterGHub:null}]).state,'unknown');
  assert.equal(read([first]).state,'unknown');
  assert.equal(read([first,{...second,kind:'other'}]).state,'unknown');
  assert.equal(read([first,{...second,id:'old'}]).state,'unknown');
  assert.equal(read([{...first,state:'failed'},second]).state,'failed');
  assert.equal(read([first,{...second,state:'delivered'}]).state,'delivered');
  assert.equal(read([first,second]).job,second);
  assert.equal(read([first,second]).state,'completed');
  assert.equal(read([first,second],false).state,'stale');
  assert.equal(read([first,second],false).job,undefined);
  assert.equal(resolveOutcome({...receipt,status:'busy'},kind,[first,second],false).state,'busy');
  assert.equal(resolveOutcome({...receipt,status:'skipped'},kind,[first,second],true).state,'skipped');
});

test('contextual learning covers every canonical section without exposing station IDs', async () => {
  const { getRoute, fragment, searchIndex, descriptions, helpTarget } = await import('../src/app/navigation/routeCatalog.ts');
  const { topics, walkthroughs } = await import('../src/features/help/helpContent.ts');
  const entries = searchIndex(descriptions);
  assert.equal(new Set(entries.map(row => row.id)).size, entries.length);
  assert.deepEqual(topics.map(topic => topic.target).sort(), entries.map(row => row.id).sort());
  for (const { id } of entries) {
    assert.ok(topics.some(t => t.target === id && t.steps.length && t.caution && t.access), id);
    assert.ok(entries.some(row => row.id === id));
    assert.notEqual(getRoute('#' + id), undefined);
  }
  assert.equal(fragment('commands'), 'stations?view=commands');
  for (const removed of ['langame-vpn', 'telegram']) {
    assert.equal(getRoute('#' + removed), 'stations');
    assert.ok(!entries.some(row => row.id === removed));
  }
  assert.equal(getRoute('#assets'), 'studio');
  assert.equal(getRoute('#releases'), 'releases');
  assert.equal(getRoute('#deployment?pc=example'), 'remote');
  assert.equal(helpTarget('#stations?pc=private-pc&tab=jobs'), 'stations');
  assert.equal(helpTarget('#stations?pc=private-pc&view=policies&policy=check'), 'stations?view=policies&policy=check');
  assert.equal(helpTarget('#stations?view=policies&policy=downloads'), 'stations?view=policies&policy=downloads');
  assert.equal(helpTarget('#stations?view=policies&policy=sites'), 'webrules');
  assert.equal(helpTarget('#unknown?token=private'), 'stations');
  const targets = new Set(entries.map(row => row.id));
  for (const guide of walkthroughs)
    for (const step of guide.steps)
      if (step.target) assert.ok(targets.has(step.target), step.target);
});

test('operator help search accepts natural Russian questions, never executes a command', async () => {
  const { findHelp } = await import('../src/features/help/helpSearch.ts');
  assert.equal(findHelp('Как отправить сообщение гостю?')[0]?.id, 'guide-notices');
  assert.ok(!findHelp('').some(row => ['guide-vpn', 'langame-vpn', 'telegram'].includes(row.id)));
  assert.ok(findHelp('нет связи со станцией').some(row => row.id === 'guide-diagnostics'));
  assert.ok(findHelp('журнал событий').some(row => row.id === 'events'));
  assert.equal(findHelp('zzzzzzzyyy').length, 0);
  assert.equal(new Set(findHelp('').map(row => row.id)).size, findHelp('').length);
});

test('fleet failure indicator expires without changing job history', async () => {
  const { recentFailure, failureLifetimeMs, seenAge } = await import('../src/features/stations/fleet/fleetSignals.ts');
  const now = Date.parse('2026-03-01T12:00:00Z');
  const at = ms => new Date(now + ms).toISOString();
  const fail = { id: 'one', kind: 'inventory', state: 'failed', created: at(-60000), updated: at(-1000) };
  assert.equal(failureLifetimeMs, 30000);
  assert.equal(recentFailure([fail], now)?.job, fail);
  assert.equal(recentFailure([fail], now)?.expiresAt, now + 29000);
  assert.equal(recentFailure([fail], now + 28999)?.job, fail);
  assert.equal(recentFailure([fail], now + 29000), null);
  assert.equal(recentFailure([{ ...fail, updated: at(-30001) }], now), null);
  assert.equal(recentFailure([{ ...fail, updated: at(1) }], now), null);
  assert.equal(recentFailure([{ ...fail, updated: 'wrong', created: at(-1) }], now), null);
  assert.equal(recentFailure([{ ...fail, updated: '', created: at(-1) }], now), null);
  assert.equal(recentFailure([{ ...fail, updated: undefined, created: at(-1) }], now)?.job.state, 'failed');
  assert.equal(recentFailure([{ ...fail, updated: undefined, created: '' }], now), null);
  for (const state of ['queued', 'delivered', 'done', 'cancelled']) {
    const next = { ...fail, id: 'next', state };
    assert.equal(recentFailure([fail, next], now), null);
    if (state === 'queued' || state === 'delivered') assert.equal(recentFailure([next, fail], now), null);
  }
  assert.equal(recentFailure([], now), null);
  assert.equal(fail.state, 'failed');
  assert.equal(seenAge(at(-90000), now), '1 мин назад');
  assert.equal(seenAge(at(-1000), now), '1 с назад');
  assert.equal(seenAge(at(1), now), null);
  assert.equal(seenAge(null, now), null);
});

import { gameEvidenceLabel, maySuggestSteamShortcut } from '../src/features/stations/software/GameInventoryLabels.ts';
test('game evidence distinguishes incomplete or candidate installations from registered shortcuts', () => {
  const game = { launcher: 'Steam', productId: '730' };
  assert.equal(maySuggestSteamShortcut(game), true);
  assert.equal(maySuggestSteamShortcut({ ...game, evidence: 'manifest' }), true);
  assert.equal(maySuggestSteamShortcut({ ...game, evidence: 'manifest', drive: 'E:' }), false);
  assert.equal(maySuggestSteamShortcut({ ...game, evidence: 'manifest', drive: 'D:' }), true);
  for (const evidence of ['partial', 'files', 'folder', 'unknown', 'invalid']) {
    assert.equal(maySuggestSteamShortcut({ ...game, evidence }), false);
  }
  assert.equal(maySuggestSteamShortcut({ ...game, productId: null, evidence: 'manifest' }), false);
  assert.equal(gameEvidenceLabel('partial'), 'Неполная установка');
  assert.equal(gameEvidenceLabel(null), 'Старый отчёт · не уточнено');
});

test('seat preferences keep unknown candidates and use current mode, not rated maximum', async () => {
  const { seatMatch, emptyPreferences } = await import('../src/features/hardware/seatMatch.ts');
  const seat = {online:true, approxClass:'24', width:1920,height:1080,hertz:144,ramBytes:32*1024**3,passport:{diagonal:24.5,curvature:'flat',maxHz:240,nativeWidth:2560,nativeHeight:1440}};
  assert.equal(seatMatch(seat,emptyPreferences).rank,0);
  assert.equal(seatMatch(seat,{...emptyPreferences,diagonal:'24',curvature:'flat',hertz:'144'}).rank,0);
  assert.equal(seatMatch(seat,{...emptyPreferences,hertz:'240',resolution:'2560×1440'}).rank,2);
  assert.equal(seatMatch({...seat,passport:null},{...emptyPreferences,curvature:'curved'}).rank,1);
  assert.equal(seatMatch({...seat,online:false},emptyPreferences).rank,1);
});

test('seat selection joins observations by station, retains unknowns and never claims free places', async()=>{
  const {combinedMatch,activityState,adjacentGroup,clubGroup,collectPages}=await import('../src/features/hardware/seatSelection.ts');
  const {emptyPreferences}=await import('../src/features/hardware/seatMatch.ts');
  const seat={id:'a',club:'lab',online:true,approxClass:'24',width:1920,height:1080,hertz:144};
  const game={id:'a',fresh:true,serviceOnline:true,game:{evidence:'manifest'}};
  assert.equal(combinedMatch(seat,emptyPreferences,'',[],false).rank,0);
  assert.equal(combinedMatch(seat,emptyPreferences,'CS2',[game],true).rank,0);
  for(const observations of [[],[{...game,fresh:false}],[{...game,serviceOnline:false}],[{...game,game:{evidence:'partial'}}]])assert.equal(combinedMatch(seat,emptyPreferences,'CS2',observations,true).rank,1);
  assert.equal(combinedMatch(seat,emptyPreferences,'CS2',[game],false).rank,1);
  assert.equal(combinedMatch(seat,{...emptyPreferences,hertz:'240'},'CS2',[game],true).rank,2);
  const hint={observation:{state:'likely-idle',validUntil:'2026-03-01T00:00:10Z'},serverAt:'2026-03-01T00:00:00Z',receipt:100};
  assert.equal(activityState(hint,100),'likely-idle');assert.equal(activityState(hint,8101),'unknown');assert.equal(activityState(hint,99),'unknown');
  const rows=['a','b','c'].map(id=>({id,club:'lab'}));const points=[{stationId:'a',x:1,y:1},{stationId:'b',x:2,y:1},{stationId:'c',x:4,y:1}];
  assert.deepEqual(adjacentGroup(rows,points,2).map(x=>x.id),['a','b']);assert.deepEqual(adjacentGroup(rows,points,3),[]);assert.deepEqual(adjacentGroup(rows,[],2),[]);
  assert.deepEqual(adjacentGroup([rows[0],{...rows[1],club:'different'}],points,2),[]);
  assert.deepEqual(clubGroup([rows[0],{...rows[1],club:'different'}],2),[]);
  assert.deepEqual(clubGroup(rows,2).map(x=>x.id),['a','b']);
  assert.deepEqual(await collectPages(async page=>({page,total:3,size:2,rows:page?[3]:[1,2]})),{rows:[1,2,3],complete:true});
  assert.deepEqual(await collectPages(async page=>({page,total:3,size:2,rows:[1,2]}),1),{rows:[1,2],complete:false});
  assert.equal((await collectPages(async page=>({page:0,total:3,size:2,rows:[1,2]}))).complete,false);
});

test('rollout progress separates terminal report, post-terminal component versions and failed-only retry',async()=>{
  const {completionProof,evidenceSteps,connectionEvidence,retryEligible}=await import('../src/features/deployment/rolloutEvidence.ts');
  const target={id:'fx',version:releaseVersion,state:'completed',detail:'fixture',updated:'2026-01-01T10:00:00Z',milestone:'started',attemptId:'e'.repeat(32),attemptConfirmed:true};
  const station={id:'fx',online:true,serviceOnline:true,lastSeen:'2026-01-01T10:00:01Z',serviceLastSeen:'2026-01-01T10:00:01Z',snapshot:{agentVersion:releaseVersion},serviceVersion:releaseVersion};
  assert.equal(completionProof(target,station,false).status,'confirmed');
  assert.equal(completionProof(target,{...station,lastSeen:target.updated},false).status,'unknown');
  assert.equal(completionProof(target,{...station,serviceVersion:'1.3.1'},false).status,'different');
  assert.equal(completionProof(target,station,true).status,'unknown');
  assert.deepEqual(evidenceSteps({...target,milestone:null},false).map(x=>x.confirmed),[false,false,false,false]);
  assert.deepEqual(evidenceSteps({...target,milestone:'verified'},false).map(x=>x.confirmed),[true,true,false,false]);
  assert.match(connectionEvidence({...station,online:false},false),/Service на связи/);
  assert.match(connectionEvidence({...station,serviceOnline:false,serviceScmState:'stopped'},false),/служба остановлена/);
  assert.match(connectionEvidence({...station,online:false,agentImageState:'present'},false),/режим и связь не подтверждены/);
  assert.match(connectionEvidence({...station,online:false,agentImageState:'not-observed'},false),/возможен выход пользователя/);
  assert.match(connectionEvidence({...station,serviceOnline:false,online:false},false),/причина неизвестна/);
  assert.equal(retryEligible({...target,state:'failed'},station,[releaseVersion],false),true);
  assert.equal(retryEligible({...target,state:'failed',attemptConfirmed:false},station,[releaseVersion],false),false);
  assert.equal(retryEligible({...target,state:'failed',attemptId:'bad'},station,[releaseVersion],false),false);
  assert.equal(retryEligible({...target,state:'failed'},{...station,jobs:[{state:'delivered'}]},[releaseVersion],false),false);
  assert.equal(retryEligible({...target,state:'failed',repairId:'x'},station,[releaseVersion],false),false);
  assert.equal(retryEligible(target,station,[releaseVersion],false),false);
});

test('AI progress reports verified phase time and only measured transfer bytes', async () => {
  const { modelProgressView } = await import('../src/features/ai/LocalAi.ts');
  const at='2026-12-27T02:00:12Z', startedAt='2026-12-27T02:00:00Z';
  const measured=modelProgressView({phase:'runtime-download',startedAt,bytesReceived:25*1024**2,totalBytes:100*1024**2},at);
  assert.deepEqual(measured,{label:'Скачиваем LM Studio',time:'12 с',percent:25,bytes:'25 / 100 МиБ'});
  assert.equal(modelProgressView({phase:'model-download',startedAt},at).percent,null);
  assert.equal(modelProgressView({phase:'loading',startedAt,bytesReceived:10,totalBytes:100},at).percent,null);
  assert.equal(modelProgressView({phase:'runtime-download',startedAt,bytesReceived:101,totalBytes:100},at).percent,null);
  assert.equal(modelProgressView({phase:'runtime-download',startedAt,bytesReceived:10},at).percent,null);
  assert.equal(modelProgressView({phase:'loading',startedAt:'2026-12-27T02:01:00Z'},at),null);
  assert.equal(modelProgressView({phase:'toString',startedAt},at),null);
  assert.equal(modelProgressView({phase:{toString:1},startedAt},at),null);
  assert.equal(modelProgressView({phase:'loading',startedAt:{toString:1}},at),null);
  assert.equal(modelProgressView({phase:'loading',startedAt:1},at),null);
  assert.equal(modelProgressView({phase:'loading',startedAt},{toString:1}),null);
  assert.equal(modelProgressView({phase:'loading',startedAt},42),null);
  assert.equal(modelProgressView(undefined,at),null);
});


test('bulk guest policy never repeats an uncertain request and reports distinct outcomes',async()=>{
  const {saveGuestPolicy}=await import('../src/features/ai/GuestPolicyBatch.ts');
  const ids=Array.from({length:301},(_,i)=>i.toString(16).padStart(32,'0')); const sent=[];let results;let expired=0;
  await saveGuestPolicy(ids,async chunk=>{sent.push(chunk);if(sent.length===2)throw new ApiError(400);if(sent.length===3)throw new Error('timeout');},r=>results=r,()=>expired++);
  assert.deepEqual(sent.map(c=>c.length),[100,100,100]);assert.deepEqual(results.map(r=>[r.state,r.ids.length]),[['saved',100],['rejected',100],['unknown',100],['not-sent',1]]);
  assert.deepEqual(results.flatMap(r=>r.ids),ids);assert.equal(expired,0);
  sent.length=0;await saveGuestPolicy(ids,async chunk=>{sent.push(chunk);throw new ApiError(401);},r=>results=r,()=>expired++);
  assert.equal(sent.length,1);assert.deepEqual(results.map(r=>[r.state,r.ids.length]),[['rejected',100],['not-sent',201]]);assert.equal(expired,1);
});

test('RGB reports distinguish accepted zones, active streams and mixed Direct readings from saved targets', () => {
  const at = '2026-01-02T12:00:00Z';
  const rgb = { at };
  const pc = {
    online: true, serviceOnline: true, lastSeen: at, snapshot: { rgb },
    desiredRgb: { keyboard: '#AAAAAA', mouse: '#BBBBBB' },
  };
  const sample = () => readings(pc, true).map((row) => row.value?.color);
  assert.deepEqual(sample(), [undefined, undefined]);
  rgb.mouse = { source: 'ghub', color: '#c0ffee', acceptedAt: at, zones: 2 };
  rgb.keyboard = { source: 'ucal', color: '#000000' };
  assert.deepEqual(sample(), ['#C0FFEE', '#000000']);
  assert.match(readings(pc, true)[0].value.detail, /Принял G HUB · 2\/3/);
  assert.ok(readings(pc, true)[0].value.historical);
  assert.ok(readings(pc, false).every((row) => !row.value));
  pc.online = false;
  assert.deepEqual(sample(), [undefined, undefined]);
  pc.online = true;
  pc.peripheralLinks = { devices: [{ kind: 'mouse', connected: false }] };
  assert.deepEqual(sample(), [undefined, '#000000']);
  pc.peripheralLinks = null;
  rgb.mouse = { source: 'openrgb', color: null };
  rgb.keyboard = { source: 'openrgb', color: '#AABBCC' };
  assert.deepEqual(sample(), [null, '#AABBCC']);
  rgb.at = '2026-01-02T11:50:00Z';
  assert.deepEqual(sample(), [undefined, undefined]);
  rgb.at = at;
  rgb.mouse = { source: 'ucal', color: '#AABBCC' };
  rgb.keyboard = { source: 'openrgb', color: 'url(#invalid)' };
  assert.deepEqual(sample(), [undefined, undefined]);
});
