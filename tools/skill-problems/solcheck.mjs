// 全量标程编译检查：把 data-*.mjs 的 sol 逐个写盘并用 g++ 编译，报告编译失败的定义。
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';

const GXX = process.env.GXX ?? 'D:/mingw64/bin/g++.exe';
const mods = ['data-basics','data-search','data-dp','data-graph-basic','data-shortest-path','data-spanning-lca','data-connectivity','data-flow','data-ds','data-string','data-math-fix','data-math2','data-misc','data-extra'];
const work = fs.mkdtempSync(path.join(os.tmpdir(), 'solcheck-'));
let bad = 0, total = 0;
for (const m of mods) {
  const { problems } = await import('./' + m + '.mjs');
  for (const def of problems) {
    total++;
    const file = path.join(work, 'sol.cpp');
    fs.writeFileSync(file, def.sol);
    try {
      execFileSync(GXX, ['-O2', '-std=c++17', '-o', path.join(work, 'sol.exe'), file], { stdio: 'pipe', timeout: 60000 });
    } catch (e) {
      bad++;
      const msg = String(e.stderr ?? e.message).split('\n').filter(l => l.includes('error')).slice(0, 3).join(' | ');
      console.log('COMPILE-FAIL', m, '::', def.t, '::', msg.slice(0, 400));
    }
  }
}
fs.rmSync(work, { recursive: true, force: true });
console.log('total', total, 'compile-fail', bad);
