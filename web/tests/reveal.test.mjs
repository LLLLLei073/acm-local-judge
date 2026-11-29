import test from 'node:test';
import assert from 'node:assert/strict';
import { revealSequence } from '../src/domain/reveal.ts';

const row = (userId, name, solved, penalty, cells = []) => ({ userId, name, solved, penalty, lastAcAt: penalty * 10 + '', cells });

test('no frozen gains: sequence ends in the same order', () => {
  const frozen = [row('a', '甲', 3, 100), row('b', '乙', 2, 80)];
  const final = [row('a', '甲', 3, 100), row('b', '乙', 2, 80)];
  const { moves, frames } = revealSequence(frozen, final);
  assert.equal(moves.length, 2);
  assert.deepEqual(moves.map(m => [m.from, m.to]), [[2, 2], [1, 1]]);
  assert.deepEqual(frames.at(-1).order, ['a', 'b']);
});

test('last-place team rises after reveal, processed from the bottom', () => {
  // 冻结榜：甲第一、乙最后（乙封榜后提交未计入）。揭榜后乙反超甲。
  const frozen = [row('a', '甲', 3, 100), row('b', '乙', 2, 80)];
  const final = [row('a', '甲', 3, 100), row('b', '乙', 3, 60)];
  const { moves, frames } = revealSequence(frozen, final);
  // 处理顺序从末位起：先乙（升到第 1），再甲（保持第 2）。
  assert.deepEqual(moves[0], { userId: 'b', name: '乙', from: 2, to: 1, gained: 1 });
  assert.deepEqual(moves[1], { userId: 'a', name: '甲', from: 2, to: 2, gained: 0 });
  assert.deepEqual(frames.at(-1).order, ['b', 'a']);
  assert.equal(moves[0].gained, 1);
});

test('mid-list team overtakes teams above that were frozen-pending', () => {
  // 冻结榜：甲(3) 乙(2) 丙(1)。丙封榜后解出 2 题反超甲乙。
  const frozen = [row('a', '甲', 3, 100), row('b', '乙', 2, 80), row('c', '丙', 1, 30)];
  const final = [row('a', '甲', 3, 100), row('b', '乙', 2, 80), row('c', '丙', 3, 60)];
  const { moves, frames } = revealSequence(frozen, final);
  // 丙从第 3 升到第 1。
  assert.deepEqual(moves[0], { userId: 'c', name: '丙', from: 3, to: 1, gained: 2 });
  assert.deepEqual(frames.at(-1).order, ['c', 'a', 'b']);
});

test('a team that solves more but stays in place records from == to', () => {
  // 乙封榜后过 1 题但罚时变差，仍在甲后面。
  const frozen = [row('a', '甲', 3, 100), row('b', '乙', 2, 80)];
  const final = [row('a', '甲', 3, 100), row('b', '乙', 3, 300)];
  const { moves } = revealSequence(frozen, final);
  assert.deepEqual(moves[0], { userId: 'b', name: '乙', from: 2, to: 2, gained: 1 });
});

test('anonymous rows keep their name through frames', () => {
  const frozen = [row('x', '', 1, 10)];
  const final = [row('x', '', 1, 10)];
  const { moves } = revealSequence(frozen, final);
  assert.equal(moves[0].name, '已匿名');
});
