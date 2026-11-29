// 数据工厂与题面/测试点组装（gen.mjs 与 data-*.mjs 共用，避免循环依赖）。
import { skillGroups } from '../../web/src/domain/skillTree.ts';

// —— 知识点索引：id → 中文名（去空白，作题目 tag，≤16 字符） ——
export const nodeById = new Map(skillGroups.flatMap(g => g.nodes.map(n => [n.id, { ...n, group: g.name }])));
export const tagOf = id => {
  const n = nodeById.get(id);
  if (!n) throw new Error('未知知识点 ' + id);
  return n.name.replace(/\s+/g, '').slice(0, 16);
};

// —— 可复现随机数 ——
export function rng(seed) { let a = seed >>> 0; return () => { a |= 0; a = (a + 0x6D2B79F5) | 0; let t = Math.imul(a ^ (a >>> 15), 1 | a); t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t; return (t ^ (t >>> 14)) >>> 0; }; }
export const ri = (r, lo, hi) => lo + r() % (hi - lo + 1);

// 统一约定：gen(seed, n, size)——seed 为整数；数据内部 rng(seed) 造可复现随机源。
// G 工厂封装此约定；G.raw 数据兼容历史签名（fn 收到 rng 函数或整数种子均可）。
export const G = {
  ints: (lo, hi) => (seed, n) => { const r = rng(seed); return n + '\n' + Array.from({ length: n }, () => lo + r() % (hi - lo + 1)).join(' '); },
  posInts: hi => G.ints(1, hi),
  tree: (w = 0) => (seed, n) => { const r = rng(seed); const l = [String(n)]; for (let i = 2; i <= n; i++) l.push(w ? i + ' ' + (1 + r() % (i - 1)) + ' ' + (1 + r() % w) : i + ' ' + (1 + r() % (i - 1))); return l.join('\n'); },
  grid: ch => (seed, n) => { const r = rng(seed); const rows = []; for (let i = 0; i < n; i++) rows.push(Array.from({ length: n }, () => ch(r)).join('')); return n + '\n' + rows.join('\n'); },
  pairs: (selfOk = false) => (seed, n) => { const r = rng(seed); const m = Math.max(1, n * 2); const l = [n + ' ' + m]; for (let i = 0; i < m; i++) { const u = 1 + r() % n; l.push(u + ' ' + (selfOk ? 1 + r() % n : u + 1 + r() % (n - u))); } return l.join('\n'); },
  raw: fn => (arg, n, size) => fn(typeof arg === 'function' ? arg : rng(arg), n, size),
};

// 组装测试点：样例(1, sampleOnly) + 边界小(2) + 随机小中(8) + 随机中大(4) + 最大(3) = 18 点。
// 尺寸阶梯避免单题测试包超过服务端 64 MiB 上限（Packages.MaxBytes）与 Kestrel 90 MB 请求体限制；
// 超限时按比例缩小 scale 重造（出题标准：总测试数据 ≤ 60 MiB 留余量）。
export function buildTests(def) {
  let scale = def.scale;
  let points = assemble(def, scale);
  for (let attempt = 0; attempt < 3; attempt++) {
    const total = points.reduce((s, t) => s + t.input.length, 0);
    if (total <= 30 * 1024 * 1024) return points;
    scale = Math.max(1000, Math.floor(scale * (30 * 1024 * 1024) / total));
    points = assemble(def, scale);
  }
  return points;
}
function assemble(def, scale) {
  const points = [];
  const push = (name, input, sampleOnly = false) => points.push({ name, input: input.replace(/\n+$/, '') + '\n', answer: '', sampleOnly });
  const sizes = [
    { name: '01', size: 0, seed: 1, sampleOnly: true },
    { name: '02', size: 0, seed: 2 },
    { name: '03', size: 1, seed: 3 },
    ...Array.from({ length: 8 }, (_, i) => ({ name: String(4 + i).padStart(2, '0'), size: 0.02 + 0.008 * i, seed: 100 + i })),
    { name: '12', size: 0.25, seed: 200 }, { name: '13', size: 0.35, seed: 201 },
    { name: '14', size: 0.45, seed: 202 }, { name: '15', size: 0.55, seed: 203 },
    { name: '16', size: 0.7, seed: 301 }, { name: '17', size: 0.85, seed: 302 }, { name: '18', size: 1, seed: 303 },
  ];
  for (const p of sizes) {
    const n = Math.max(1, Math.round(scale * p.size));
    push(p.name, def.gen(ri(rng(p.seed), 1, 2147483647), n, p.size), p.sampleOnly);
  }
  return points;
}

export function statement(def) {
  const node = nodeById.get(def.sk);
  return `## 题目描述\n\n${def.story}\n\n## 输入格式\n\n${def.fin}\n\n## 输出格式\n\n${def.fout}\n\n## 样例\n\n\`\`\`in\n{{SAMPLE_IN}}\`\`\`\n\n\`\`\`out\n{{SAMPLE_OUT}}\`\`\`\n\n## 数据范围\n\n${def.range}\n\n---\n\n*来源：${def.src ?? '原创（校内教材）'} · 知识点「${node.name}」 · 数据为本机自造*`;
}
