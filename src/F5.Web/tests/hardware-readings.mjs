import test from 'node:test';
import assert from 'node:assert/strict';
import { audioIdentity, audioVerdict, availableAudio, diskWear } from '../src/features/hardware/readings.ts';

test('SMART separates provider zeros from absent and indirect wear readings', () => {
  for (const bus of ['iSCSI', 'Virtual', 'File Backed Virtual', 'FileBackedVirtual', '9', '14', '15', null]) {
    assert.equal(diskWear(0, bus), null);
    assert.equal(diskWear(7, bus), 7);
  }
  assert.equal(diskWear(0, 'NVMe'), 0);
  assert.equal(diskWear(null, 'NVMe'), null);
});
test('headset check needs two distinct active endpoints and explicit operator responses', () => {
  const output = { instance: 'out', kind: 'audio-endpoint', name: 'Audio', errorCode: 0 };
  const input = { ...output, instance: 'in' };
  const p = { state: 'observed', devices: [output, input], changes: [] };
  const heard = { id: 'out', verdict: 'pass' };
  const spoken = { id: 'in', verdict: 'pass' };
  assert.equal(audioVerdict(p, heard, spoken), 'pass');
  assert.equal(audioVerdict(p, heard, { ...spoken, verdict: '' }), '');
  assert.equal(audioVerdict(p, heard, { ...spoken, verdict: 'fail' }), 'fail');
  assert.equal(audioVerdict(p, heard, heard), '');
  assert.equal(audioVerdict({ ...p, state: 'stale' }, heard, spoken), '');
  for (const errorCode of [null, 14]) {
    const partial = { ...p, devices: [output, { ...input, errorCode }] };
    assert.deepEqual(availableAudio(partial), [output]);
    assert.notEqual(audioIdentity(partial), audioIdentity(p));
    assert.equal(audioVerdict(partial, heard, spoken), '');
  }
  assert.notEqual(audioIdentity({ ...p, changes: [{ at: 'later', device: input }] }), audioIdentity(p));
  assert.equal(audioIdentity({ ...p, at: 'later' }), audioIdentity(p));
});
