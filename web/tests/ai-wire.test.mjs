import test from 'node:test';
import assert from 'node:assert/strict';
import { toWireMessages, toWireRole } from '../src/domain/aiWire.ts';

test('maps the SDK human role to the wire user role', () => {
  assert.equal(toWireRole('human'), 'user');
  assert.equal(toWireRole('system'), 'system');
});

test('never emits a role outside the OpenAI compatible set', () => {
  const wire = toWireMessages([['system', '你是出题专家'], ['human', '题面']]);
  assert.deepEqual(wire, [{ role: 'system', content: '你是出题专家' }, { role: 'user', content: '题面' }]);
  assert.ok(wire.every(m => m.role === 'system' || m.role === 'user'));
});
