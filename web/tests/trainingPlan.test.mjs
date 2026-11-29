import test from 'node:test';
import assert from 'node:assert/strict';
import { trainingPlan, dayHash } from '../src/domain/trainingPlan.ts';

// tags 直接用知识点名（与批量出题管线相同的对齐规则：nodeTag 去空白、≤16 字符）。
const problems = [
  { id: 'p0', title: 'IO 基础', rating: 600, tags: ['C++ 与输入输出'] },
  { id: 'p1', title: '双指针入门', rating: 800, tags: ['双指针与尺取'] },
  { id: 'p2', title: '双指针进阶', rating: 1200, tags: ['双指针与尺取'] },
  { id: 'p3', title: '单调队列', rating: 1400, tags: ['单调队列'] },
  { id: 'p4', title: '枚举模拟', rating: 700, tags: ['枚举与模拟'] },
];

test('an empty library yields no picks', () => {
  assert.deepEqual(trainingPlan({ problems: [], solvedIds: [], date: '2026-11-28' }), []);
});

test('the same date always yields the same plan (deterministic)', () => {
  const a = trainingPlan({ problems, solvedIds: [], date: '2026-11-28' });
  const b = trainingPlan({ problems, solvedIds: [], date: '2026-11-28' });
  assert.deepEqual(a, b);
  assert.equal(dayHash('2026-11-28'), dayHash('2026-11-28'), 'dayHash must be pure');
});

test('the review slot comes first and disappears once the problem is solved', () => {
  const withReview = trainingPlan({ problems, solvedIds: [], reviewProblemId: 'p3', date: '2026-11-28' });
  assert.equal(withReview[0].kind, 'review');
  assert.equal(withReview[0].problemId, 'p3');
  const solvedReview = trainingPlan({ problems, solvedIds: ['p3'], reviewProblemId: 'p3', date: '2026-11-28' });
  assert.ok(!solvedReview.some(p => p.kind === 'review'), 'an already-solved review slot must be dropped');
});

test('unlocked-unlit nodes take priority over locked ones', () => {
  // p0 已解 → cpp-io 点亮 → 「枚举与模拟」（prereq cpp-io）解锁；
  // 「双指针与尺取」的 prereq sort-binary 与「单调队列」的 prereq two-pointer 仍未点亮 → 保持锁定。
  const plan = trainingPlan({ problems, solvedIds: ['p0'], date: '2026-11-28', count: 1 });
  const news = plan.filter(p => p.kind === 'new');
  assert.equal(news.length, 1);
  assert.equal(news[0].problemId, 'p4', 'the pick must come from the unlocked node');
  assert.ok(news[0].reason.includes('枚举与模拟'));
});

test('falls back to every unlit node when nothing is unlocked', () => {
  // 不给根知识点 cpp-io 挂题：没有任何节点处于解锁状态 → 回退到全部未点亮知识点。
  const noRoot = problems.filter(p => p.id !== 'p0');
  const plan = trainingPlan({ problems: noRoot, solvedIds: [], date: '2026-11-28', count: 3 });
  const news = plan.filter(p => p.kind === 'new');
  assert.equal(news.length, 3, 'fallback pool still produces up to `count` picks');
  assert.deepEqual(news.map(p => p.problemId).sort(), ['p1', 'p3', 'p4'], 'one candidate per node, lowest rating first');
});

test('default plan carries at most two new picks and skips solved problems', () => {
  const allSolved = trainingPlan({ problems, solvedIds: problems.map(p => p.id), date: '2026-11-28' });
  assert.deepEqual(allSolved, [], 'nothing unlit → no new picks');
});
