// 技能树题目批量生成器主脚本：数据定义（data-*.mjs）→ API 创建 → 标程回填答案 → verify → 发布。
// 用法：ACM_ADMIN_TOKEN=xxx ACM_AUTHOR_ID=xxx node gen.mjs --only=basics,search [--limit=5] [--force]
import { buildTests, statement, tagOf } from './factory.mjs';
import { problems as basics } from './data-basics.mjs';
import { problems as search } from './data-search.mjs';
import { problems as dp } from './data-dp.mjs';
import { problems as graphBasic } from './data-graph-basic.mjs';
import { problems as shortestPath } from './data-shortest-path.mjs';
import { problems as spanningLca } from './data-spanning-lca.mjs';
import { problems as connectivity } from './data-connectivity.mjs';
import { problems as flow } from './data-flow.mjs';
import { problems as ds } from './data-ds.mjs';
import { problems as string } from './data-string.mjs';
import { problems as mathFix } from './data-math-fix.mjs';
import { problems as math2 } from './data-math2.mjs';
import { problems as misc } from './data-misc.mjs';
import { problems as extra } from './data-extra.mjs';
import { problems as extra2 } from './data-extra2.mjs';

const BASE = 'http://127.0.0.1:27123/api';
const TOKEN = process.env.ACM_ADMIN_TOKEN ?? '';
const AUTHOR = process.env.ACM_AUTHOR_ID ?? '';
if (!TOKEN || !AUTHOR) { console.error('需要环境变量 ACM_ADMIN_TOKEN 与 ACM_AUTHOR_ID'); process.exit(1); }

const args = process.argv.slice(2);
const only = args.find(a => a.startsWith('--only='))?.slice(7)?.split(',') ?? null;
const limit = Number(args.find(a => a.startsWith('--limit='))?.slice(8) ?? Infinity);
const force = args.includes('--force');
const forceTitles = new Set((args.find(a => a.startsWith('--force-title='))?.slice(14) ?? '').split(',').filter(Boolean));

async function api(method, path, body) {
  const res = await fetch(BASE + path, { method, headers: { Authorization: 'Bearer ' + TOKEN, 'Content-Type': 'application/json' }, body: body ? JSON.stringify(body) : undefined });
  const text = await res.text();
  if (!res.ok) throw new Error(`${method} ${path}: ${res.status} ${text.slice(0, 300)}`);
  return text ? JSON.parse(text) : null;
}
const sleep = ms => new Promise(r => setTimeout(r, ms));

async function waitSubmission(id, timeoutMs = 240000) {
  const t0 = Date.now();
  while (Date.now() - t0 < timeoutMs) {
    const r = await api('GET', '/submissions/' + id);
    const status = r.submission.status;
    if (!['Queued', 'Compiling', 'Running'].includes(status)) return status;
    await sleep(800);
  }
  return 'Timeout';
}

// 题面样例区：factory.statement 模板自带 ```in/```out 围栏，这里只填内容，别再补围栏。
const SAMPLE_MARK = '（样例答案由评测机以标准答案计算生成）';
async function finishOne(def, pid) {
  const note = {};
  try {
    for (let attempt = 0; attempt < 2; attempt++) {
      try { await api('POST', `/problems/${pid}/answers`, {}); break; }
      catch (e) { if (attempt === 1 || !String(e).includes('运行超时')) throw e; await sleep(2500); }
    }
    // 展示型样例（01）被判题排除，答案需显式点名计算，题面样例区才有真实输出。
    try { await api('POST', `/problems/${pid}/answers`, { names: ['01'] }); }
    catch (e) { note.sampleError = String(e.message ?? e).slice(0, 200); }
    // 题目此刻仍是草稿：先验证，AC 之后才发布（与 README 的「verify 全 AC 后发布」一致），
    // 验证不过的题不会以已发布状态留在题库里。
    const verify = await api('POST', '/submissions', { problemId: pid, source: def.sol, purpose: 'verify' });
    const status = await waitSubmission(verify.id);
    if (status !== 'AC') return { title: def.t, id: pid, status: 'verify-' + status, ...note };
    const full = await api('GET', '/problems/' + pid);
    let stmt = full.statement;
    if (stmt.includes(SAMPLE_MARK)) stmt = stmt.replace(SAMPLE_MARK, (full.tests[0].answer || '').replace(/\n$/, ''));
    await api('PUT', '/problems/' + pid, { ...full, statement: stmt, published: true });
    return { title: def.t, id: pid, status: 'ok', ...note };
  } catch (e) {
    return { title: def.t, id: pid, status: 'error', error: String(e.message ?? e).slice(0, 300), ...note };
  }
}

async function createOne(def) {
  try {
    const existing = (await api('GET', '/problems')).find(p => p.title === def.t);
    const recreate = force || forceTitles.has(def.t);
    if (existing && !recreate) return existing.published ? { title: def.t, status: 'skipped' } : finishOne(def, existing.id);
    if (existing && recreate) await api('DELETE', '/problems/' + existing.id).catch(() => {});

    const tests = buildTests(def);
    const sample = tests[0];
    const body = {
      id: '', title: def.t, mode: 'Standard',
      statement: statement(def).replace('{{SAMPLE_IN}}', sample.input).replace('{{SAMPLE_OUT}}', SAMPLE_MARK),
      limits: { cpuMs: def.cpuMs ?? 2000, wallMs: (def.cpuMs ?? 2000) * 5, memoryMiB: 256, outputKiB: 16384 },
      judgeLimits: { cpuMs: 10000, wallMs: 60000, memoryMiB: 512, outputKiB: 16384 },
      checker: '', interactor: '', manager: '', managedCommunication: false, firstMarker: 'first', secondMarker: 'second',
      processCount: 2, protocol: '', revealExpected: false, editorial: def.editorial ?? '', editorialPublic: false,
      tests, exampleSource: def.sol, rating: def.rating, authorId: AUTHOR, published: false,
      tags: [tagOf(def.sk)],
    };
    const created = await api('POST', '/problems', body);
    return finishOne(def, created.id);
  } catch (e) {
    return { title: def.t, status: 'error', error: String(e.message ?? e).slice(0, 300) };
  }
}

const all = [
  ['basics', basics], ['search', search], ['dp', dp], ['graph-basic', graphBasic], ['shortest-path', shortestPath],
  ['spanning-lca', spanningLca], ['connectivity', connectivity], ['flow', flow], ['ds', ds], ['string', string],
  ['math-fix', mathFix], ['math2', math2], ['misc', misc], ['extra', extra], ['extra2', extra2],
];
const report = [];
for (const [name, list] of all) {
  if (only && !only.includes(name)) continue;
  let done = 0;
  for (const def of list) {
    if (done >= limit) break;
    const r = await createOne(def);
    report.push({ group: name, ...r });
    console.log(`[${name}] ${r.status.padEnd(9)} ${r.title}${r.error ? ' — ' + r.error : ''}${r.sampleError ? '（样例答案计算失败：' + r.sampleError + '）' : ''}`);
    done++;
    await sleep(300);
  }
}
const fs = await import('node:fs');
fs.mkdirSync('artifacts/skill-gen', { recursive: true });
fs.writeFileSync('artifacts/skill-gen/report.json', JSON.stringify(report, null, 2));
const ok = report.filter(r => r.status === 'ok').length;
const bad = report.filter(r => r.status.startsWith('verify') || r.status === 'error');
console.log(`\n完成：${ok} ok / ${report.filter(r => r.status === 'skipped').length} skipped / ${bad.length} failed`);
if (bad.length) { console.log('失败清单：'); for (const b of bad) console.log(' -', b.group, b.title, b.status, b.error ?? ''); }
