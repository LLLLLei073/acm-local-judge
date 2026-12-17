import test from 'node:test';
import assert from 'node:assert/strict';
import { useActionState } from '../src/composables/useActionState.ts';

test('an operation reports busy while running and hands its result back', async () => {
  const { busy, error, perform } = useActionState();
  assert.equal(busy.value, false);
  const value = await perform(async () => { assert.equal(busy.value, true); return 42; });
  assert.equal(value, 42);
  assert.equal(busy.value, false);
  assert.equal(error.value, '');
});

test('a failure lands in error instead of propagating, and the next operation clears it', async () => {
  const { busy, error, perform } = useActionState();
  const outcome = await perform(async () => { throw new Error('网络断了'); });
  assert.equal(outcome, undefined);
  assert.equal(error.value, '网络断了');
  assert.equal(busy.value, false);
  await perform(async () => 'ok');
  assert.equal(error.value, '');
  // 抛出的不是 Error（例如字符串）时也不能显示成 “undefined”。
  await perform(async () => { throw '裸字符串'; });
  assert.equal(error.value, '裸字符串');
});

test('overlapping operations keep busy until the last one settles', async () => {
  const { busy, perform } = useActionState();
  let release;
  const gate = new Promise(resolve => { release = resolve; });
  const first = perform(() => gate);
  await perform(async () => 'quick');
  // 第一个操作还没结束：页面仍然显示忙碌，不能因为后发起的操作先完成就落回 false。
  assert.equal(busy.value, true);
  release();
  await first;
  assert.equal(busy.value, false);
});
