import test from 'node:test';
import assert from 'node:assert/strict';
import { parseStatementSamples, sampleTestNames } from '../src/domain/authoring.ts';

test('extracts in/out fenced pairs by language tag', () => {
  const st = '## 输入格式\n一行两个整数。\n\n## 样例\n\n```in\n1 2\n```\n\n```out\n3\n```\n\n```in\n5 7\n```\n\n```out\n12\n```';
  assert.deepEqual(parseStatementSamples(st), [
    { input: '1 2', answer: '3' },
    { input: '5 7', answer: '12' },
  ]);
});

test('extracts paired sample headings (PTA style)', () => {
  const st = '### 输入样例\n\n```\n2 3\n```\n\n### 输出样例\n\n```\n5\n```\n\n正文。\n\n### 输入样例 2\n\n```\n4 6\n```\n\n### 输出样例 2\n\n```\n10\n```';
  assert.deepEqual(parseStatementSamples(st), [
    { input: '2 3', answer: '5' },
    { input: '4 6', answer: '10' },
  ]);
});

test('extracts alternating fences under a single 样例 heading', () => {
  const st = '## 样例\n\n```text\n1 2\n```\n\n```text\n3\n```\n\n```text\n4 5\n```\n\n```text\n9\n```';
  assert.deepEqual(parseStatementSamples(st), [
    { input: '1 2', answer: '3' },
    { input: '4 5', answer: '9' },
  ]);
});

test('normalizes CRLF and keeps interior blank lines', () => {
  const st = '## 输入样例\r\n\r\n```\r\n3\r\n\r\n4 5\r\n```\r\n\r\n## 输出样例\r\n\r\n```\r\n9\r\n```';
  assert.deepEqual(parseStatementSamples(st), [{ input: '3\n\n4 5', answer: '9' }]);
});

test('returns empty when no sample fences exist', () => {
  assert.deepEqual(parseStatementSamples('## 题目描述\n\n只有正文，没有样例。\n\n```cpp\nint main(){}\n```'), []);
  // cpp 围栏不在样例语义内（无 in/out 标注、无样例标题）→ 不回流
  assert.deepEqual(parseStatementSamples('## 样例\n\n见题面图片。'), []);
});

test('sampleTestNames skips occupied names', () => {
  assert.deepEqual(sampleTestNames(['s01', '01'], 2), ['s02', 's03']);
  assert.deepEqual(sampleTestNames([], 3), ['s01', 's02', 's03']);
});
