// 给已入库的技能树题目补知识点标签（gen.mjs 早期创建的题没有 tags）。
// 匹配规则：题目标题在 data-*.mjs 定义中 → tag = tagOf(def.sk)。
import { tagOf } from './factory.mjs';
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
if (!TOKEN) { console.error('需要 ACM_ADMIN_TOKEN'); process.exit(1); }

async function api(method, path, body) {
  const res = await fetch(BASE + path, { method, headers: { Authorization: 'Bearer ' + TOKEN, 'Content-Type': 'application/json' }, body: body ? JSON.stringify(body) : undefined });
  const text = await res.text();
  if (!res.ok) throw new Error(`${method} ${path}: ${res.status} ${text.slice(0, 200)}`);
  return text ? JSON.parse(text) : null;
}

const titleToTag = new Map();
for (const list of [basics, search, dp, graphBasic, shortestPath, spanningLca, connectivity, flow, ds, string, mathFix, math2, misc, extra, extra2])
  for (const def of list) titleToTag.set(def.t, tagOf(def.sk));

const list = await api('GET', '/problems');
let done = 0, missing = 0;
for (const p of list) {
  const tag = titleToTag.get(p.title);
  if (!tag) continue;
  const full = await api('GET', '/problems/' + p.id);
  if ((full.tags ?? []).some(t => t.replace(/\s+/g, '') === tag.replace(/\s+/g, ''))) continue;
  await api('PUT', '/problems/' + p.id, { ...full, tags: [...(full.tags ?? []), tag] });
  done++; missing++;
  console.log('tagged', p.title, '→', tag);
}
console.log(`完成：补标签 ${done} 道`);
