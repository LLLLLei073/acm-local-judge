import test from 'node:test';
import assert from 'node:assert/strict';
import { skillGroups, skillNodes, learningPath, isLocked, emptyMastery, nodeStats, nodeTag } from '../src/domain/skillTree.ts';

test('every node has a unique id with name and intro', () => {
  const ids = [];
  for (const g of skillGroups) {
    assert(g.nodes.length > 0, 'group ' + g.id + ' must not be empty');
    for (const n of g.nodes) {
      ids.push(n.id);
      assert(n.name.length > 0 && n.intro.length > 10, n.id + ' needs name and intro');
    }
  }
  assert(new Set(ids).size === ids.length, 'skill ids must be unique');
  assert(ids.length >= 120, 'the tree must stay comprehensive, got ' + ids.length);
});

test('all prereq references resolve to existing nodes', () => {
  for (const [, node] of skillNodes)
    for (const pre of node.prereq) assert(skillNodes.has(pre), node.id + ' references missing prereq ' + pre);
});

test('the dependency graph is acyclic (topological sort completes)', () => {
  const state = new Map();
  const visit = id => {
    if (state.get(id) === 2) return;
    assert(state.get(id) !== 1, 'cycle detected through ' + id);
    state.set(id, 1);
    for (const pre of skillNodes.get(id).prereq) visit(pre);
    state.set(id, 2);
  };
  for (const id of skillNodes.keys()) visit(id);
});

test('learning path lists every ancestor before the target', () => {
  const path = learningPath('hld'); // 树链剖分依赖 LCA+线段树，链较长
  assert(path[path.length - 1] === 'hld', 'the target must be last');
  assert(path.includes('lca-doubling') && path.indexOf('lca-doubling') < path.indexOf('hld'), 'LCA must come before HLD');
  assert(new Set(path).size === path.length, 'path must be deduplicated');
});

test('locked semantics follow prereq mastery', () => {
  const hld = skillNodes.get('hld');
  assert(isLocked(hld, emptyMastery()) === true, 'without mastery, prereq-bearing nodes are locked');
  const satisfied = new Set(hld.prereq);
  assert(isLocked(hld, satisfied) === false, 'with prereqs mastered, the node unlocks');
  const free = skillNodes.get('cpp-io');
  assert(isLocked(free, emptyMastery()) === false, 'prereq-free nodes are always learnable');
});

test('nodeTag squashes whitespace and caps length like the gen pipeline', () => {
  assert(nodeTag('C++ 与输入输出') === 'C++与输入输出', 'internal whitespace is removed');
  assert(nodeTag('DP 优化：前缀和与单调队列').length <= 16, 'tag is capped at 16 chars');
});

test('nodeStats aligns problems to nodes by tag and counts AC mastery', () => {
  const problems = [
    { id: 'p1', tags: [nodeTag('树链剖分')] },               // 直接命中
    { id: 'p2', tags: [nodeTag('LCA 倍增'), '构造'] },        // 命中 + 无关节点标签
    { id: 'p3', tags: ['完全不相关'] },
    { id: 'p4', tags: [] },
  ];
  const stats = nodeStats(problems, ['p2']);
  assert(stats.get('hld').total === 1 && stats.get('hld').solved === 0, 'HLD counts its tagged problem');
  assert(stats.get('lca-doubling').solved === 1, 'AC problem lights the node');
  assert(stats.get('cpp-io').total === 0, 'untagged problems are not attributed');
  assert.deepStrictEqual(stats.get('hld').problemIds, ['p1']);
  const sum = [...stats.values()].reduce((a, s) => a + s.total, 0);
  assert(sum === 2, 'each problem-tag pair counts once, got ' + sum);
});
