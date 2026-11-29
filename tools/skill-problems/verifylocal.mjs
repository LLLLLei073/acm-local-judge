// 本地全量验证：所有修复过的题，在每个测试点上跑标程（限时按 def.cpuMs 或 2s）。
import { execFileSync, spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import { buildTests } from './factory.mjs';

const GXX = 'D:/mingw64/bin/g++.exe';
const cases = [
  ['data-ds.mjs', '动态直线最值查询', 0], ['data-ds.mjs', '三维偏序（陌上花开）', 0],
  ['data-ds.mjs', '整体二分第 k 小', 0], ['data-ds.mjs', '矩形内点数查询', 0],
  ['data-ds.mjs', '区间第 k 小', 0], ['data-ds.mjs', '区间第 k 小', 1],
  ['data-string.mjs', '多串最长公共子串', 0], ['data-string.mjs', '多串公共子串位置', 0],
  ['data-math2.mjs', '约数个数', 0], ['data-math2.mjs', '杜教筛 μ 前缀和', 0],
  ['data-math2.mjs', 'φ 前缀和杜教筛', 0], ['data-math2.mjs', '半平面交可行域', 0],
  ['data-misc.mjs', '随机排序检测', 0],
  ['data-extra.mjs', '恰好 K 段的最小最大段和', 0], ['data-extra.mjs', '多项式乘法取模', 0],
  ['data-extra.mjs', '大数高精度乘法', 0],
];
const work = fs.mkdtempSync(path.join(os.tmpdir(), 'vlocal-'));
let fails = 0;
for (const [file, title, idx] of cases) {
  const { problems } = await import('./' + file);
  const def = problems.filter(p => p.t === title)[idx];
  const limitMs = def.cpuMs ?? 2000;
  const exe = path.join(work, 'sol.exe');
  fs.writeFileSync(path.join(work, 'sol.cpp'), def.sol);
  try { execFileSync(GXX, ['-O2', '-std=c++17', '-o', exe, path.join(work, 'sol.cpp')], { stdio: 'pipe', timeout: 60000 }); }
  catch (e) { console.log('COMPILE-FAIL', title); fails++; continue; }
  let worst = 0, bad = '';
  for (const t of buildTests(def)) {
    const r = spawnSync(exe, { input: t.input, timeout: limitMs + 1500, maxBuffer: 128e6 });
    const ms = r.error?.code === 'ETIMEDOUT' ? 999999 : Date.now();
    if (r.status !== 0) { bad += ' ' + t.name + ':exit' + r.status; continue; }
    if (ms === 999999) bad += ' ' + t.name + ':TLE';
  }
  if (bad) { console.log('FAIL', file, title, bad.slice(0, 120)); fails++; }
  else console.log('ok  ', title);
}
fs.rmSync(work, { recursive: true, force: true });
console.log('fails:', fails);
