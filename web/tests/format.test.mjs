import test from 'node:test';
import assert from 'node:assert/strict';
import { fmtTime } from '../src/domain/format.ts';

test('a missing time renders as a dash instead of throwing or showing "Invalid Date"', () => {
  assert.equal(fmtTime(null), '—');
  assert.equal(fmtTime(undefined), '—');
});

test('a real time renders as a short month/day + hour:minute string', () => {
  const text = fmtTime('2026-12-13T01:00:00Z');
  assert.notEqual(text, '—');
  assert.doesNotMatch(text, /Invalid|undefined/);
  // 具体数值随运行机器的时区变化，这里只约束形态：月/日 与 时:分 两段。
  assert.match(text, /^\d{1,2}\/\d{1,2} \d{2}:\d{2}$/);
});
