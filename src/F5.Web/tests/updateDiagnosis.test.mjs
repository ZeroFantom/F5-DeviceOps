import test from 'node:test';
import assert from 'node:assert/strict';
import { releaseVersion } from '../src/config/release.ts';
import { updateDiagnosis } from '../src/features/deployment/updateDiagnosis.ts';

const now = Date.parse('2026-03-20T08:30:00Z');
const at = (age) => new Date(now - age).toISOString();
const station = {
  id: 'a'.repeat(32), online: true, serviceOnline: true,
  serviceVersion: '1.2.2', snapshot: { agentVersion: '1.2.2' },
  lastSeen: at(1500), serviceLastSeen: at(1000), jobs: [],
};
const target = { id: station.id, state: 'queued', version: releaseVersion, updated: at(10_000), detail: '' };
const releases = { versions: [releaseVersion], targets: [] };
const check = (args = {}) => updateDiagnosis({ station, releases, now, stale: false, ...args });
const withTarget = (patch, args) => check({ releases: { ...releases, targets: [{ ...target, ...patch }] }, ...args });
const current = { ...station, serviceVersion: releaseVersion, snapshot: { agentVersion: releaseVersion } };

test('release diagnosis distinguishes no assignment, pilot restrictions and unverified versions', () => {
  assert.match(check().title, /Назначения нет/);
  assert.match(check().next, /HTTPS/);
  assert.match(check({ releases: { ...releases, pilotStationId: 'invalid' } }).title, /пилот/i);
  assert.match(check({ releases: { ...releases, pilotStationId: 'b'.repeat(32) } }).title, /пилот/i);
  assert.match(check({ releases: { ...releases, pilotStationId: station.id.toUpperCase() } }).title, /Назначения нет/);
  assert.match(check({ releases: { ...releases, versions: [] } }).title, /пакет/i);
  assert.match(check({ station: { ...station, serviceVersion: '1.2.99' } }).title, /совместимость/i);
  assert.match(check({ station: { ...station, serviceVersion: '1.2' } }).title, /версия Service/i);
  assert.match(check({ station: { ...station, online: false, snapshot: { agentVersion: '1.2.1' } } }).title, /расходятся/);
  assert.match(check({ station: { ...station, online: false, snapshot: null } }).title, /Назначения нет/);
});

test('release diagnosis scopes evidence to one station and never confirms stale or partial reports', () => {
  const unrelated = { ...target, id: 'b'.repeat(32), state: 'applying' };
  assert.deepEqual(check({ releases: { ...releases, targets: [unrelated] } }), check());
  assert.equal(check({ station: current, stale: true }).level, 'unknown');
  assert.equal(check({ station: current, releases: null }).level, 'unknown');
  assert.equal(check({ station: null }).level, 'unknown');
  assert.match(check({ station: { ...station, serviceOnline: false } }).title, /Service/);
  assert.notEqual(check({ station: { ...current, online: false } }).level, 'ok');
  assert.notEqual(check({ station: { ...current, updater: { state: 'missing' } } }).level, 'ok');
  assert.notEqual(check({ station: { ...current, updater: { state: 'idle', version: '1.2.2' } } }).level, 'ok');
});

test('release diagnosis distinguishes HTTPS and the optional SSH transition without overriding disk policy', () => {
  const decision = { allowed: false, state: 'service-history-unsupported' };
  const disabled = { state: 'disabled', target: releaseVersion };
  assert.match(check({ decision, transition: disabled }).title, /Service не передаёт историю UWF/);
  assert.match(check({ decision, transition: disabled }).next, /ZIP/);
  assert.match(check({ station: current, decision, transition: disabled }).title, /Service не передаёт историю UWF/);
  assert.equal(check({ station: current, decision: { allowed: false, state: 'waiting-evidence' } }).level, 'ok');
  assert.match(check({ transition: disabled }).title, /Назначения нет/);
  assert.match(check({ transition: { state: 'quarantined' } }).next, /ZIP/);
  assert.match(check({ decision, transition: { state: 'running' } }).title, /SSH/);
  assert.match(check({ decision: { allowed: false, state: 'event-history-unconfirmed' } }).title, /История UWF не подтверждена/);
  assert.match(check({ decision: { allowed: false, state: 'event-protection-warning' } }).title, /Допуск отозван/);
  assert.match(check({ decision: { allowed: false, state: 'diskless' } }).title, /бездисков/i);
});

test('waiting-evidence describes only an active assignment on a protected station', () => {
  const decision = { allowed: false, state: 'waiting-evidence' };
  const waiting = { decision };
  assert.match(check(waiting).title, /Назначения нет/);
  assert.match(withTarget({ state: 'cancelled' }, waiting).title, /Назначение отменено/);
  assert.match(withTarget({ state: 'failed' }, waiting).title, /Установка не выполнена/);
  assert.match(withTarget({ state: 'rolled-back' }, waiting).title, /откат/);
  assert.match(withTarget({ state: 'failed', version: '1.2.2' }, waiting).title, /Назначения нет/);
  for (const state of ['queued', 'waiting', 'downloading'])
    assert.match(withTarget({ state }, waiting).title, /Ожидается сверка допуска/);
  assert.match(withTarget({ state: 'applying' }, waiting).next, /Не выключайте/);
  assert.match(withTarget({ state: 'failed' }, { ...waiting, transition: { state: 'quarantined' } }).next, /ZIP/);
  assert.match(withTarget({ state: 'failed' }, { decision: { allowed: false, state: 'reported-frozen' } }).title, /Допуск отозван/);
});

test('release diagnosis distinguishes assignment age, busy station, active write and terminal evidence', () => {
  const delayed = { updated: at(605_000) };
  assert.match(withTarget(delayed).next, /F5DeviceOpsUpdater/);
  assert.doesNotMatch(withTarget({ updated: 'invalid' }).title, /10 минут/);
  assert.match(withTarget({}, { station: { ...station, jobs: [{ state: 'delivered' }] } }).title, /задани/i);
  assert.match(withTarget({ state: 'applying' }, { station: { ...station, serviceOnline: false } }).next, /Не выключайте/);
  assert.match(withTarget({ state: 'waiting', detail: 'Agent is active, a game or local maintenance is running' }).next, /Worker/);
  assert.match(withTarget({ state: 'failed' }).next, /журнал/i);
  assert.notEqual(withTarget({ state: 'completed' }, { station: { ...current, lastSeen: target.updated } }).level, 'ok');
  assert.match(withTarget({ state: 'completed' }).title, /расходятся/);
  assert.equal(withTarget({ state: 'completed' }, { station: current }).level, 'ok');
  assert.notEqual(withTarget({ state: 'cancelled' }).level, 'ok');
});
