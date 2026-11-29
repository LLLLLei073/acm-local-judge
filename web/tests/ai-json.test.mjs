import test from 'node:test';
import assert from 'node:assert/strict';
import { extractJson } from '../src/domain/aiJson.ts';

test('extracts plain JSON object', () => {
  assert.equal(extractJson('{"rating":1200,"reason":"ok"}'), '{"rating":1200,"reason":"ok"}');
});

test('strips code fences and surrounding noise', () => {
  const text = '好的，结果如下：\n```json\n{"tests":[{"input":"1 2\\n"}]}\n```\n以上。';
  assert.equal(extractJson(text), '{"tests":[{"input":"1 2\\n"}]}');
});

test('keeps braces inside strings balanced', () => {
  const text = '{"statement":"包含 { 与 } 的文本，还有 \\"引号\\""} tail';
  assert.equal(extractJson(text), '{"statement":"包含 { 与 } 的文本，还有 \\"引号\\""}');
});

test('returns null when no object present', () => {
  assert.equal(extractJson('没有任何 JSON'), null);
  assert.equal(extractJson(''), null);
});

test('returns the first object when multiple exist', () => {
  assert.equal(extractJson('前置 {"a":1} 后置 {"b":2}'), '{"a":1}');
});
