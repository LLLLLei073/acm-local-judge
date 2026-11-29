// 状态脚本：对比服务器题库与 data-*.mjs 定义，统计已入库/缺失情况。
const fs = await import('node:fs/promises');
const list = JSON.parse(await fs.readFile(new URL('./_server-problems.json', import.meta.url), 'utf8'));
const byId = new Map(list.map(p => [p.title, p]));
const mods = ['data-basics','data-search','data-dp','data-graph-basic','data-shortest-path','data-spanning-lca','data-connectivity','data-flow','data-ds','data-string','data-math-fix','data-math2','data-misc','data-extra'];
let imported = 0, total = 0;
const missing = [];
for (const m of mods) {
  const { problems } = await import('./' + m + '.mjs');
  total += problems.length;
  let have = 0;
  for (const p of problems) { if (byId.has(p.t)) have++; else missing.push(m + ' :: ' + p.t); }
  imported += have;
  console.log(m.padEnd(20), have + '/' + problems.length);
}
console.log('服务器总题数:', list.length, ' 技能树已入库:', imported, '/', total, ' 缺失:', missing.length);
if (missing.length) console.log(missing.join('\n'));
