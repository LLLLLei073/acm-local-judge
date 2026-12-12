// AI 助手：难度评级建议、强化数据生成、题面起草、CF 题面翻译、标程起草。
// 客户端层为 Vercel AI SDK（ai + @ai-sdk/openai-compatible）——模型抽象与未来 agent 循环（工具调用 / 多步）
// 由 SDK 承担；兼容性边缘（response_format 降级链）由本文件的薄 fetch 显式控制，杜绝框架隐式行为。
// 配置存本浏览器 localStorage。
import { z } from 'zod';
import { generateText } from 'ai';
import { createOpenAICompatible } from '@ai-sdk/openai-compatible';
import { modeInfo, type Problem } from './types';
import { extractJson } from './domain/aiJson';
import { hintSystem, hintPrompt, normalizeHints, diagnosisSystem, diagnosisPrompt, normalizeDiagnosis, recapSystem, recapPrompt, type Diagnosis, type TutorContext } from './domain/aiTutor';

export interface AiConfig { base: string; key: string; model: string }
const KEY_BASE = 'acm-ai-base', KEY_KEY = 'acm-ai-key', KEY_MODEL = 'acm-ai-model';

export function loadAiConfig(): AiConfig {
  return { base: localStorage.getItem(KEY_BASE) ?? '', key: localStorage.getItem(KEY_KEY) ?? '', model: localStorage.getItem(KEY_MODEL) ?? '' };
}
export function saveAiConfig(c: AiConfig) {
  localStorage.setItem(KEY_BASE, c.base.trim());
  localStorage.setItem(KEY_KEY, c.key.trim());
  localStorage.setItem(KEY_MODEL, c.model.trim());
}
export const aiReady = (c: AiConfig) => !!(c.base.trim() && c.key.trim() && c.model.trim());

function requireConfig(): AiConfig {
  const c = loadAiConfig();
  if (!aiReady(c)) throw new Error('请先在「运行环境」中配置 AI（Base URL / API Key / 模型），输入后自动保存');
  return c;
}
// AI SDK 的 OpenAI 兼容模型实例（浏览器直连，Authorization 由 provider 注入）。
function getModel(temperature = 0, maxOutputTokens?: number) {
  const c = requireConfig();
  const provider = createOpenAICompatible({ baseURL: c.base.trim(), apiKey: c.key.trim(), name: 'acm-ai' });
  return provider.languageModel(c.model.trim());
}

// 薄 fetch：直接调 OpenAI 兼容 /chat/completions。响应格式完全显式，用于兼容性降级与 JSON 模式。
async function chatCompletionRaw(messages: { role: 'system' | 'user'; content: string }[], temperature: number, extraBody?: Record<string, unknown>): Promise<string> {
  const c = requireConfig();
  const url = c.base.trim().replace(/\/+$/, '') + '/chat/completions';
  let res: Response;
  try {
    res = await fetch(url, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', Authorization: 'Bearer ' + c.key.trim() },
      body: JSON.stringify({ model: c.model.trim(), messages, temperature, max_tokens: 8192, ...(extraBody ?? {}) }),
    });
  }
  catch { throw new Error('无法连接 AI 服务：请检查 Base URL 是否正确、网络是否可达；浏览器直连要求服务支持跨域（CORS），DeepSeek / Kimi / 通义官方接口均可直连'); }
  if (res.status === 401 || res.status === 403) throw new Error('AI 服务拒绝了 API Key：请检查 Key 是否正确、账户是否有额度');
  if (res.status === 404) throw new Error('AI 服务返回 404：Base URL 路径不对，通常应以 /v1 结尾（如 https://api.deepseek.com/v1）');
  if (res.status === 429) throw new Error('AI 服务限流（429）：请稍后再试或检查账户额度');
  if (!res.ok) {
    const detail = (await res.text().catch(() => '')).slice(0, 300);
    throw new Error('AI 服务返回 HTTP ' + res.status + (detail ? '：' + detail : ''));
  }
  const data = await res.json().catch(() => null);
  const content = data?.choices?.[0]?.message?.content;
  if (typeof content !== 'string') throw new Error('AI 服务响应缺少 choices[0].message.content');
  return content;
}
function toMessages(messages: ChatMessages) {
  return messages.map(([role, content]) => ({ role: role as 'system' | 'user', content }));
}

// 结构化输出三级降级，规避部分 OpenAI 兼容服务不支持 response_format json_schema 的 400：
// 1) AI SDK generateObject（JSON 模式）；2) response_format json_object + 提示词约束（薄 fetch）；
// 3) 纯文本补全 + 本地提取 JSON 并用 zod 校验（薄 fetch）。三级都失败才抛首个错误。
type ChatMessages = [string, string][];
function parseSchemaText<T>(text: string, schema: z.ZodType<T>): T | null {
  const json = extractJson(text);
  if (!json) return null;
  try { const parsed = schema.safeParse(JSON.parse(json)); return parsed.success ? parsed.data : null; }
  catch { return null; }
}
async function structuredCall<T>(temperature: number, schema: z.ZodType<T>, shapeHint: string, messages: ChatMessages): Promise<T> {
  const model = getModel(temperature);
  const jsonPrompt: ChatMessages = [
    ['system', String(messages[0][1]) + '\n\n只输出一个 JSON 对象（不要解释文字、不要代码围栏）。JSON 字段：' + shapeHint],
    ['human', String(messages[1][1])],
  ];
  const attempts: (() => Promise<T>)[] = [
    // response_format json_object（多数兼容服务支持；响应由本地 zod 校验，不依赖 SDK 的解析器）。
    async () => {
      const content = await chatCompletionRaw(toMessages(jsonPrompt), temperature, { response_format: { type: 'json_object' } });
      const out = parseSchemaText(content, schema);
      if (out === null) throw new Error('json_object 模式下模型输出无法通过 schema 校验');
      return out;
    },
    // 纯文本补全 + 本地提取 JSON（任何 OpenAI 兼容服务都支持）。
    async () => {
      const content = await chatCompletionRaw(toMessages(jsonPrompt), temperature);
      const out = parseSchemaText(content, schema);
      if (out === null) throw new Error('纯文本模式下模型输出无法通过 schema 校验');
      return out;
    },
  ];
  let firstError: unknown;
  for (const attempt of attempts) {
    try { return await attempt(); }
    catch (e) { firstError ??= e; }
  }
  throw firstError;
}

// 把底层网络/SDK 错误翻译成可操作的中文提示。
function friendly(e: unknown): never {
  const msg = e instanceof Error ? e.message : String(e);
  if (/Failed to fetch|NetworkError|Load failed|fetch failed|Connection error|ECONNREFUSED|ETIMEDOUT|ENOTFOUND/i.test(msg)) throw new Error('无法连接 AI 服务：请检查 Base URL 是否正确、网络是否可达；浏览器直连要求服务支持跨域（CORS），DeepSeek / Kimi / 通义官方接口均可直连');
  if (/\b401\b|\b403\b|invalid[ _-]api[ _-]?key|unauthorized/i.test(msg)) throw new Error('AI 服务拒绝了 API Key：请检查 Key 是否正确、账户是否有额度');
  if (/\b404\b/i.test(msg)) throw new Error('AI 服务返回 404：Base URL 路径不对，通常应以 /v1 结尾（如 https://api.deepseek.com/v1）');
  if (/response_format|json[ _-]?schema/i.test(msg)) throw new Error('AI 服务不支持结构化输出格式（已自动降级重试仍失败）：请更换支持 function calling 的模型，或检查服务文档');
  if (/\b429\b|rate[ _-]?limit|too many requests/i.test(msg)) throw new Error('AI 服务限流（429）：请稍后再试或检查账户额度');
  if (/model.{0,20}(not|does not).{0,20}exist|invalid model|does not exist/i.test(msg)) throw new Error('AI 服务不认识该模型名：请检查模型 ID（如 deepseek-chat）');
  throw new Error('AI 调用失败：' + msg);
}

function describe(p: Problem): string {
  const info = modeInfo(p.mode);
  return [
    `题目标题：${p.title}`,
    `评测类型：${info.label}（${info.description}）`,
    `题面：\n${p.statement}`,
    p.protocol ? `读写协议：${p.protocol}` : '',
    `测试点数量：${p.tests.length}`,
    `资源限制：CPU ${p.limits.cpuMs}ms / 墙钟 ${p.limits.wallMs}ms / 内存 ${p.limits.memoryMiB}MiB / 输出 ${p.limits.outputKiB}KiB`,
    p.mode === 'Multiprocess' ? `进程数：${p.processCount}` : '',
  ].filter(Boolean).join('\n');
}

// 纯文本补全：结构化之外的通用出口（翻译 / 标程起草 / 测试连接 / AI 周报）。
export async function completeText(temperature: number, system: string, prompt: string, maxOutputTokens = 8192): Promise<string> {
  const model = getModel(temperature, maxOutputTokens);
  const res = await generateText({ model, system, prompt, temperature, maxOutputTokens });
  return res.text.trim();
}

const RatingSuggestion = z.object({ rating: z.number().int(), reason: z.string().describe('一句话理由，中文，不超过 60 字') });
export async function suggestRating(p: Problem): Promise<{ rating: number; reason: string }> {
  try {
    const out = await structuredCall(0, RatingSuggestion, 'rating: number（100–3500 的整数）；reason: string（一句话理由）', [
      ['system', '你是算法竞赛出题专家，熟悉 Codeforces 难度体系。根据题面、评测类型、算法难度和实现量，评估这道题的难度 rating：100–3500 之间、按 100 取整（800≈入门，1200≈简单，1600≈需基础算法，2000≈需较熟练算法，2600≈难题，3200≈极难）。只依据题目本身，不要臆造不存在的约束。'],
      ['human', describe(p)],
    ]);
    const rating = Math.min(3500, Math.max(100, Math.round(out.rating / 100) * 100));
    return { rating, reason: out.reason };
  } catch (e) { friendly(e); }
}

const HarshTests = z.object({ tests: z.array(z.object({ input: z.string().describe('完整测试输入，严格符合输入格式，以换行结尾') })).max(8).describe('最多 8 条极端测试输入') });
export async function generateHarshTests(p: Problem, source?: string): Promise<{ tests: { input: string }[] }> {
  try {
    const out = await structuredCall(0.3, HarshTests, 'tests: array（每项 {input: string}，完整测试输入文本）', [
      ['system', '你是算法竞赛的 hack 数据专家。任务：为这道题生成最多 8 条「条件范围内最严苛」的测试输入，用于卡掉复杂度过高或边界处理不当的提交：\n' +
        '1. 先从题面提取输入约束（数据范围、变量类型）；不得仅凭时间限制臆造未写明的数据范围；约束不足时只生成明确合法的小规模输入，无法确定合法性时返回空 tests。\n' +
        '2. 每条输入都要顶格或贴边：最大规模、最大值/最小值、全相同/全逆序/严格递增等最坏构造；至少一条覆盖边界（最小 n、零、负数、重复极值）。\n' +
        '3. 输入必须严格符合题面输入格式（行数、分隔、顺序），以换行结尾，不含任何解释文字。\n' +
        '4. 针对性构造：n 取最大时配合最坏取值分布，让 O(n²) 或常数大的做法超时。'],
      ['human', describe(p) + `\n时间限制：${p.limits.cpuMs}ms（目标：让复杂度不达标的做法在此限制内超时）`],
    ]);
    return { tests: out.tests.map(t => ({ input: t.input })) };
  } catch (e) { friendly(e); }
}

// 出题第一步最费时的是写题面：按主题起草一版结构完整的 Markdown 题面（描述/输入/输出/样例/提示）。
const StatementDraft = z.object({ statement: z.string().describe('完整 Markdown 题面，以 ## 题目描述 开头') });
export async function draftStatement(topic: string, modeLabel: string, modeDescription: string): Promise<string> {
  try {
    const out = await structuredCall(0.4, StatementDraft, 'statement: string（完整 Markdown 题面）', [
      ['system', '你是算法竞赛出题专家，为校内 OJ（C++23）起草题面草稿。结构固定：## 题目描述（背景清晰、无歧义）→ ## 输入格式（逐项列出，数据范围具体且与 1000–2000ms 时限匹配）→ ## 输出格式 → ## 样例（1–2 组，用 ```text 代码块分别给出输入与输出，样例必须严格符合你写的格式与约束）→ ## 提示（可选，算法方向或注意点，不直接给做法）。评测类型：' + modeLabel + '（' + modeDescription + '）；若为交互/通信类，题面需写清交互协议与 flush 要求。'],
      ['human', '题目主题与要求：' + topic],
    ]);
    return out.statement.trim();
  } catch (e) { friendly(e); }
}

// CF 抓取后的题面翻译与排版。
export async function translateStatement(statement: string): Promise<string> {
  return completeText(0.2,
    '你是算法竞赛题面编辑。把给定的 Codeforces 题面翻译成简体中文并整理为 Markdown，规则：\n' +
    '1. 节标题固定用：## 题目描述 / ## 输入格式 / ## 输出格式 / ## 说明；原文其它小节标题也翻译成对应中文 ## 标题。\n' +
    '2. 所有 LaTeX 公式（$…$、$$…$$、\\(…\\)、\\[…\\] 等各种写法）原样保留，绝不翻译或改写公式内容；输出统一使用 $…$（行内）与 $$…$$（行间）。\n' +
    '3. 代码块与样例数据逐字保留，不得增删字符。\n' +
    '4. 题面本身已是中文时只做排版整理，不改动措辞。\n' +
    '5. 只输出 Markdown 正文，不要任何额外说明、前后缀或代码围栏包裹整体。',
    statement);
}

// AI 起草标准答案：按题面生成一份完整的 C++23 解法草稿。草稿性质——必须用「验证」跑通全部测试点后才可信。
export async function draftSolution(p: Problem): Promise<string> {
  const info = modeInfo(p.mode);
  const text = await completeText(0.2,
    '你是算法竞赛顶尖选手。根据题面写一份 C++23 标准答案程序，要求：\n' +
    '1. 完整可编译的单个源文件（可用 #include <bits/stdc++.h>），从 stdin 读、stdout 写，不访问文件与网络。\n' +
    '2. 算法必须满足题面的时间与内存限制，优先选择正确的标准做法而非投机取巧。\n' +
    '3. 若是交互题：严格按题面交互协议逐条问答，每次输出后刷新缓冲区（endl 或 cout.flush()）；读到 -1 立即正常退出。\n' +
    '4. 多组测试数据时按题面循环处理。\n' +
    '5. 只输出 C++ 源代码本身，用 ```cpp 代码围栏包裹，不要任何解释文字。',
    '评测类型：' + info.label + '（' + info.description + '）\n\n题面：\n' + p.statement);
  // 剥掉可能的 ```cpp 围栏，只留代码本体。
  const fenced = text.match(/```(?:cpp|c\+\+)?\s*\n([\s\S]*?)```/i);
  return (fenced ? fenced[1] : text).trim() + '\n';
}

// 出题流水线：验证失败后按失败摘要修正标程（喂回失败信息 + 当前程序，输出修正版完整源码）。
export async function fixSolution(p: Problem, source: string, failure: string, round: number): Promise<string> {
  const text = await completeText(0.2,
    '你在修正一份 C++23 竞赛题标准答案程序。根据失败信息修改程序：保持正确算法思路或更换为更稳妥的实现；' +
    '若是编译错误，修正语法与类型问题。只输出修正后的完整 C++ 源代码（用 ```cpp 围栏包裹），不要解释文字。',
    `题面：\n${p.statement}\n\n当前程序：\n\`\`\`cpp\n${source}\n\`\`\`\n\n第 ${round} 轮验证失败信息：${failure}\n请输出修正后的完整程序。`);
  const fenced = text.match(/```(?:cpp|c\+\+)?\s*\n([\s\S]*?)```/i);
  return (fenced ? fenced[1] : text).trim() + '\n';
}

// 拉取服务端可用模型列表（OpenAI 兼容的 GET /models）。
export async function fetchModels(): Promise<string[]> {
  const c = loadAiConfig();
  if (!c.base.trim() || !c.key.trim()) throw new Error('请先填写 Base URL 与 API Key，再获取模型列表');
  const url = c.base.trim().replace(/\/+$/, '') + '/models';
  let res: Response;
  try { res = await fetch(url, { headers: { Authorization: 'Bearer ' + c.key.trim() } }); }
  catch { throw new Error('无法连接 AI 服务：请检查 Base URL 与网络；浏览器直连要求服务支持跨域（CORS）'); }
  if (res.status === 401 || res.status === 403) throw new Error('获取模型列表被拒绝（' + res.status + '）：请检查 API Key');
  if (!res.ok) throw new Error('获取模型列表失败（HTTP ' + res.status + '）：该服务可能不支持 /models 接口，可手动填写模型名');
  const data = await res.json().catch(() => null);
  const ids: string[] = Array.isArray(data?.data) ? data.data.map((m: { id?: string }) => m.id).filter((x: unknown): x is string => typeof x === 'string' && x.length > 0) : [];
  if (!ids.length) throw new Error('服务返回了空的模型列表，可手动填写模型名');
  return [...new Set(ids)].sort();
}

// 测试连接：发一条极小的补全请求，验证 Base URL / Key / 模型与跨域是否可用。
export async function testConnection(): Promise<string> {
  try {
    await completeText(0, '只回复 ok，不要任何其它内容。', 'ping', 16);
    return loadAiConfig().model.trim();
  } catch (e) { friendly(e); }
}

// —— 个人训练 · AI 学习助手（点拨 / 诊断 / 复盘）。纯逻辑在 domain/aiTutor.ts，这里只做传输与 schema。 ——

// AI 点拨：递进式提示（方向 → 算法 → 实现坑点），绝不直接给答案。
const TutorHints = z.object({ hints: z.array(z.string()).min(2).max(4).describe('2–4 条递进提示，每条一句话') });
export async function tutorHints(p: Problem, context?: TutorContext): Promise<{ hints: string[] }> {
  try {
    const out = await structuredCall(0.3, TutorHints, 'hints: string[]（2–4 条，按「方向→算法→实现坑点」递进，不给出完整做法或代码）',
      [['system', hintSystem()], ['human', hintPrompt(p, context)]]);
    return { hints: normalizeHints(out.hints) };
  } catch (e) { friendly(e); }
}

// AI 诊断：失败提交归因（分析源码 + 判定摘要，给出原因与可执行建议）。
const FailureDiagnosis = z.object({ summary: z.string(), causes: z.array(z.string()).max(5), advice: z.array(z.string()).max(5) });
export async function diagnoseFailure(p: Problem, source: string, verdictSummary: string, context?: TutorContext): Promise<Diagnosis> {
  try {
    const out = await structuredCall(0.2, FailureDiagnosis, 'summary: string（一句话结论）；causes: string[]（可能原因 ≤5 条，按可能性排序）；advice: string[]（可执行建议 ≤5 条）',
      [['system', diagnosisSystem()], ['human', diagnosisPrompt(p, source, verdictSummary, context)]]);
    return normalizeDiagnosis(out);
  } catch (e) { friendly(e); }
}

// AI 复盘：把一段挣扎整理成可并入笔记的 Markdown 复盘。
const Recap = z.object({ markdown: z.string().describe('Markdown 复盘笔记') });
export async function reviewRecap(p: Problem, context?: TutorContext, source?: string): Promise<{ markdown: string }> {
  try {
    const out = await structuredCall(0.3, Recap, 'markdown: string（Markdown 复盘笔记，含 思路/坑点/复杂度/下次怎么秒 小节）',
      [['system', recapSystem()], ['human', recapPrompt(p, context, source)]]);
    return { markdown: out.markdown.trim() };
  } catch (e) { friendly(e); }
}
