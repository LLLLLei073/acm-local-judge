// 题面样例回流：从 Markdown 题面的样例区提取输入/输出代码块，配对成测试点草稿。
// 兼容三类写法：```in/```out 或 ```input/```output 语言标注、
// 「### 输入样例 / ### 输出样例」成对标题下各一个围栏、「## 样例」标题下顺序成对的围栏块。
// 代码围栏内容逐字保留（仅统一 CRLF 与去首尾换行）；找不到样例返回空数组。

interface Fence { lang: string; text: string; heading: string }

function collectFences(statement: string): Fence[] {
  const lines = statement.replace(/\r\n?/g, "\n").split("\n");
  const fences: Fence[] = [];
  let heading = "", currentLang = "", buf: string[] | null = null;
  for (const line of lines) {
    const head = line.match(/^#{1,4}\s+(.*)$/);
    if (head && !buf) { heading = head[1]; continue; }
    const open = line.match(/^```\s*([A-Za-z0-9+-]*)\s*$/);
    if (open && !buf) { buf = []; currentLang = open[1].toLowerCase(); continue; }
    if (buf && /^```\s*$/.test(line)) { fences.push({ lang: currentLang, text: buf.join("\n").replace(/\n+$/, ""), heading }); buf = null; currentLang = ""; continue; }
    if (buf) buf.push(line);
  }
  return fences;
}

export interface SamplePair { input: string; answer: string }

export function parseStatementSamples(statement: string): SamplePair[] {
  const fences = collectFences(statement ?? "");
  if (!fences.length) return [];
  // 语言标注形态：in/input → 输入，out/output/ans/answer → 输出，顺序配对。
  const byLang = fences.filter(f => ["in", "input", "out", "output", "ans", "answer"].includes(f.lang));
  if (byLang.length >= 2) {
    const pairs: SamplePair[] = [];
    for (let i = 0; i + 1 < byLang.length; i++) {
      const isInput = ["in", "input"].includes(byLang[i].lang);
      const nextIsOutput = ["out", "output", "ans", "answer"].includes(byLang[i + 1].lang);
      if (isInput && nextIsOutput) { pairs.push({ input: byLang[i].text, answer: byLang[i + 1].text }); i++; }
    }
    if (pairs.length) return pairs;
  }
  // 标题形态：成对的「输入样例/输出样例」标题各一块，或「样例」下顺序 in/out 交替。
  const pairs: SamplePair[] = [];
  let pendingInput: string | null = null;
  for (const f of fences) {
    const h = f.heading;
    if (/输入样例|样例输入|input/i.test(h)) { pendingInput = f.text; continue; }
    if (/输出样例|样例输出|output/i.test(h)) { pairs.push({ input: pendingInput ?? "", answer: f.text }); pendingInput = null; continue; }
    if (/样例/.test(h)) {
      if (pendingInput === null) pendingInput = f.text;
      else { pairs.push({ input: pendingInput, answer: f.text }); pendingInput = null; }
    }
  }
  return pairs;
}

// 把提取的样例转为测试点名称序列（s01、s02…，跳过已占用名）。
export function sampleTestNames(existing: string[], count: number): string[] {
  const used = new Set(existing.map(n => n.toLowerCase()));
  const names: string[] = [];
  let n = 0;
  while (names.length < count) {
    n++;
    const name = "s" + String(n).padStart(2, "0");
    if (!used.has(name)) names.push(name);
  }
  return names;
}
