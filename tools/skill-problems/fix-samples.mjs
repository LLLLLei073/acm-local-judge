// 样例修复：为全部技能树题重算展示型样例（01）的答案，并按模板重建题面样例区
// （修复历史管线的双围栏 + 空样例输出两处缺陷）。
import fs from 'node:fs';
import { statement } from './factory.mjs';

const BASE = 'http://127.0.0.1:27123/api';
const TOKEN = process.env.ACM_ADMIN_TOKEN ?? '';
if (!TOKEN) { console.error('需要 ACM_ADMIN_TOKEN'); process.exit(1); }

const mods = ['data-basics','data-search','data-dp','data-graph-basic','data-shortest-path','data-spanning-lca','data-connectivity','data-flow','data-ds','data-string','data-math-fix','data-math2','data-misc','data-extra','data-extra2'];
const defs = [];
for (const m of mods) { const { problems } = await import('./' + m + '.mjs'); for (const d of problems) defs.push(d); }
// 去重（同名 def 只处理一次）
const byTitle = new Map(defs.map(d => [d.t, d]));

async function api(method, path, body) {
  const res = await fetch(BASE + path, { method, headers: { Authorization: 'Bearer ' + TOKEN, 'Content-Type': 'application/json' }, body: body ? JSON.stringify(body) : undefined });
  const text = await res.text();
  if (!res.ok) throw new Error(`${method} ${path}: ${res.status} ${text.slice(0, 200)}`);
  return text ? JSON.parse(text) : null;
}
const sleep = ms => new Promise(r => setTimeout(r, ms));

const list = await api('GET', '/problems');
let fixed = 0, skipped = 0, failed = 0;
for (const [title, def] of byTitle) {
  const p = list.find(x => x.title === title);
  if (!p) { console.log('MISSING', title); failed++; continue; }
  try {
    const full = await api('GET', '/problems/' + p.id);
    const sample = full.tests?.[0];
    if (!sample) { console.log('NO-TESTS', title); failed++; continue; }
    const needAnswer = !sample.answer || sample.answer.trim().length === 0;
    if (needAnswer) {
      await api('POST', `/problems/${p.id}/answers`, { names: ['01'] });
      await sleep(200);
    }
    const fresh = await api('GET', '/problems/' + p.id);
    const ans = (fresh.tests[0].answer || '').replace(/\n$/, '');
    const input = fresh.tests[0].input.replace(/\n+$/, '');
    const stmt = statement(def)
      .replace('{{SAMPLE_IN}}', input + '\n')
      .replace('{{SAMPLE_OUT}}', (ans || '（本样例无输出）') + '\n');
    // 仅当题面确实变化时才 PUT，避免无谓的大写库
    if (stmt === fresh.statement) { skipped++; continue; }
    await api('PUT', '/problems/' + p.id, { ...fresh, statement: stmt, published: true });
    fixed++;
    console.log('fixed', title, '| 样例输出:', JSON.stringify(ans.slice(0, 40)));
  } catch (e) {
    failed++;
    console.log('ERROR', title, String(e.message ?? e).slice(0, 160));
  }
}
console.log(`\n完成：fixed=${fixed} skipped=${skipped} failed=${failed}`);
