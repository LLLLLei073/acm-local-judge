import test from 'node:test';
import assert from 'node:assert/strict';
import { statementExcerpt, normalizeHints, normalizeDiagnosis, appendRecap, hintPrompt, diagnosisPrompt } from '../src/domain/aiTutor.ts';

const problem = { title: 'A + B', statement: '## 题目描述\n输入两个整数。', tags: ['枚举与模拟'], mode: 'Standard' };

test('statementExcerpt truncates long statements from the tail and keeps the header', () => {
  const short = statementExcerpt(problem);
  assert.ok(short.includes('题目标题：A + B'), 'header always present');
  assert.ok(short.includes('标签：枚举与模拟'), 'tags present');
  assert.ok(short.includes('评测类型'), 'mode label present');
  const long = { ...problem, statement: 'x'.repeat(8000) };
  const cut = statementExcerpt(long, 6000);
  assert.ok(cut.length < 6100, 'excerpt respects the cap: ' + cut.length);
  assert.ok(cut.endsWith('（题面过长已截断）'), 'truncation marker appended');
});

test('normalizeHints trims, drops empties and caps at 4', () => {
  assert.deepEqual(normalizeHints(['  方向：枚举 ', '', '   ', '算法：前缀和', '坑点：负数取模', '多余的一条', '再多的一条']), ['方向：枚举', '算法：前缀和', '坑点：负数取模', '多余的一条']);
  assert.deepEqual(normalizeHints('not-an-array'), []);
  assert.deepEqual(normalizeHints([42, null]), []);
});

test('normalizeDiagnosis tolerates malformed AI output with safe defaults', () => {
  const ok = normalizeDiagnosis({ summary: ' 溢出 ', causes: [' int 求和 ', '', 7], advice: [] });
  assert.equal(ok.summary, '溢出');
  assert.deepEqual(ok.causes, ['int 求和']);
  assert.deepEqual(ok.advice, []);
  const empty = normalizeDiagnosis(null);
  assert.equal(empty.summary, 'AI 未给出结论');
  assert.deepEqual(empty.causes, []);
});

test('prompts embed the verdict summary and cap oversized source code', () => {
  const prompt = diagnosisPrompt(problem, 'int main(){}', 'WA · 3/10 个测试点未通过（首个失败点 07：答案错误）', { attempts: 4, lastStatus: 'WA' });
  assert.ok(prompt.includes('WA · 3/10 个测试点未通过'), 'verdict summary included');
  assert.ok(prompt.includes('共提交 4 次'), 'attempt context included');
  assert.ok(prompt.includes('```cpp'), 'source fenced');
  const huge = diagnosisPrompt(problem, 'y'.repeat(20000), 'WA');
  assert.ok(huge.length < 22000, 'oversized source is truncated');
  const hint = hintPrompt(problem, { attempts: 2, lastStatus: 'TLE' });
  assert.ok(hint.includes('TLE'), 'last status reaches the hint prompt');
});

test('appendRecap joins with a single blank line and handles empty notes', () => {
  assert.equal(appendRecap('', '# 复盘'), '# 复盘');
  assert.equal(appendRecap('已有内容', '# 复盘'), '已有内容\n\n# 复盘');
  assert.equal(appendRecap('已有内容\n\n\n', '\n# 复盘\n'), '已有内容\n\n# 复盘');
});
