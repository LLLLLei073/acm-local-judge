import test from 'node:test';
import assert from 'node:assert/strict';
import {
  initialPipeline, nextRunnable, markRunning, markDone, markFailed, markSkipped,
  verifyFailedRound, fallbackToSolution, markFinished, abort, stepOf,
} from '../src/domain/pipeline.ts';

const start = () => initialPipeline(2);

test('initial pipeline: solution is the first runnable step', () => {
  const st = start();
  assert.equal(nextRunnable(st), 'solution');
  assert.equal(stepOf(st, 'solution').state, 'pending');
});

test('happy path: solution -> verify -> harden -> rating -> finished', () => {
  let st = start();
  st = markRunning(st, 'solution'); st = markDone(st, 'solution');
  assert.equal(nextRunnable(st), 'verify');
  st = markRunning(st, 'verify'); st = markDone(st, 'verify');
  assert.equal(nextRunnable(st), 'harden');
  st = markRunning(st, 'harden'); st = markDone(st, 'harden');
  assert.equal(nextRunnable(st), 'rating');
  st = markRunning(st, 'rating'); st = markDone(st, 'rating');
  st = markFinished(st);
  assert.equal(nextRunnable(st), null);
  assert.equal(st.finished, true);
});

test('verify failure within rounds falls back to solution with incremented round', () => {
  let st = start();
  st = markRunning(st, 'solution'); st = markDone(st, 'solution', 'draft v1');
  st = markRunning(st, 'verify'); st = markFailed(st, 'verify', 'WA on 01');
  assert.equal(verifyFailedRound(st), 1);
  st = fallbackToSolution(st, 'WA on 01');
  assert.equal(stepOf(st, 'solution').state, 'pending');
  assert.equal(stepOf(st, 'solution').rounds, 1);
  assert.equal(stepOf(st, 'verify').state, 'pending');
  assert.equal(nextRunnable(st), 'solution');
});

const setRound = (st, n) => ({ ...st, steps: st.steps.map(s => (s.id === 'solution' ? { ...s, rounds: n } : s)) });

test('verify failure beyond max rounds terminates with null', () => {
  let st = start();
  st = markRunning(st, 'solution');
  // rounds 直接顶满（模拟两轮修正已用完）
  st = markDone(st, 'solution', 'v3'); st = setRound(st, 2);
  st = markRunning(st, 'verify'); st = markFailed(st, 'verify');
  assert.equal(verifyFailedRound(st), null);
  assert.equal(nextRunnable(st), null);
});

test('hardened step failure stays retryable and does not fall back to solution', () => {
  let st = start();
  st = markRunning(st, 'solution'); st = markDone(st, 'solution');
  st = markRunning(st, 'verify'); st = markDone(st, 'verify');
  st = markRunning(st, 'harden'); st = markFailed(st, 'harden', '限流');
  assert.equal(verifyFailedRound(st), null); // verify 并未失败，不触发回退
  assert.equal(nextRunnable(st), 'harden');
});

test('abort marks the running step as failed', () => {
  let st = start();
  st = markRunning(st, 'solution');
  st = abort(st, '用户中止');
  assert.equal(stepOf(st, 'solution').state, 'failed');
  assert.equal(st.finished, true);
});

test('skipped steps do not block the pipeline', () => {
  let st = start();
  st = markRunning(st, 'solution'); st = markDone(st, 'solution');
  st = markRunning(st, 'verify'); st = markDone(st, 'verify');
  st = markSkipped(st, 'harden', 'AI 未返回可靠输入');
  assert.equal(nextRunnable(st), 'rating');
});
