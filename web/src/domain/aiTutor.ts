// AI 学习助手的纯逻辑：prompt 组装、上下文裁剪、输出规整——不碰网络（ai.ts 负责传输与 zod 校验）。
// 被 node --test 直接加载：运行时导入必须带 .ts 扩展名，纯类型导入不受影响（同 trainingPlan.ts 约定）。
import { modeInfo } from '../types.ts';
import type { Problem } from '../types';

export interface TutorContext { attempts?: number; lastStatus?: string }
export interface Diagnosis { summary: string; causes: string[]; advice: string[] }

// 题面头部（标题/标签/评测类型），题面正文超长时从尾部截断——样例区在题面尾部，截断优先丢它。
export function statementExcerpt(p: Pick<Problem, 'title' | 'statement' | 'tags' | 'mode'>, max = 6000): string {
  const tags = (p.tags ?? []).join('、');
  const head = `题目标题：${p.title}\n评测类型：${modeInfo(p.mode).label}\n${tags ? `标签：${tags}\n` : ''}\n题面：\n${p.statement}`;
  return head.length <= max ? head : head.slice(0, max) + '…（题面过长已截断）';
}

// —— AI 点拨：递进式提示，绝不直接给答案 ——
export function hintSystem(): string {
  return '你是耐心的算法竞赛教练。给出一组递进式提示，规则：\n' +
    '1. 每条提示一句话，按「方向（这题像哪类问题）→ 算法（用什么思想/数据结构）→ 实现坑点（复杂度、边界、易错处）」递进，2–4 条。\n' +
    '2. 绝不直接给出完整做法、伪代码或代码；不要剧透最终答案公式。\n' +
    '3. 用简体中文，语气鼓励但不啰嗦，不复述题面。';
}
export function hintPrompt(p: Pick<Problem, 'title' | 'statement' | 'tags' | 'mode'>, context?: TutorContext): string {
  const ctx = context?.attempts ? `\n选手已尝试 ${context.attempts} 次${context.lastStatus ? `（最近判定 ${context.lastStatus}）` : ''}。` : '';
  return statementExcerpt(p) + ctx + '\n请给出递进提示。';
}
export function normalizeHints(hints: unknown): string[] {
  if (!Array.isArray(hints)) return [];
  return hints.filter((h): h is string => typeof h === 'string' && h.trim().length > 0).map(h => h.trim()).slice(0, 4);
}

// —— AI 诊断：失败提交归因 ——
export function diagnosisSystem(): string {
  return '你是算法竞赛调试专家。分析一份未通过的提交，规则：\n' +
    '1. summary 用一句话给结论（错在算法、实现还是理解）。\n' +
    '2. causes 列最可能的原因（≤5 条，按可能性排序，具体到代码行为，如「未开 long long」「二分边界含/excl 判反」）。\n' +
    '3. advice 给可执行的修改建议（≤5 条，能直接照着改）。\n' +
    '4. 不确定时明确说「无法从现有信息确定」，不要编造。简体中文。';
}
export function diagnosisPrompt(p: Pick<Problem, 'title' | 'statement' | 'tags' | 'mode'>, source: string, verdictSummary: string, context?: TutorContext): string {
  const code = source.length > 12000 ? source.slice(0, 12000) + '\n…（代码过长已截断）' : source;
  const ctx = context?.attempts ? `\n选手共提交 ${context.attempts} 次${context.lastStatus ? `，最近判定 ${context.lastStatus}` : ''}。` : '';
  return statementExcerpt(p) + ctx + `\n\n评测结论：${verdictSummary}\n\n我的提交：\n\`\`\`cpp\n${code}\n\`\`\`\n请诊断失败原因。`;
}
export function normalizeDiagnosis(out: unknown): Diagnosis {
  const o = (out ?? {}) as { summary?: unknown; causes?: unknown; advice?: unknown };
  const list = (v: unknown) => Array.isArray(v) ? v.filter((x): x is string => typeof x === 'string' && x.trim().length > 0).map(x => x.trim()).slice(0, 5) : [];
  return {
    summary: typeof o.summary === 'string' && o.summary.trim() ? o.summary.trim() : 'AI 未给出结论',
    causes: list(o.causes),
    advice: list(o.advice),
  };
}

// —— AI 复盘：把一段挣扎整理成可存档的笔记 ——
export function recapSystem(): string {
  return '你是算法竞赛教练。把选手在这道题上的经历整理成一篇 Markdown 复盘笔记，结构：\n' +
    '## 思路（选手实际走的路 + 正确方向）\n## 坑点（这次踩到的或容易踩的）\n## 复杂度（时间/空间，一句话）\n## 下次遇到怎么秒（辨识特征）\n' +
    '规则：基于提供的真实经历与代码写，不编造未发生的过程；简体中文；总长不超过 500 字；只输出 Markdown 正文。';
}
export function recapPrompt(p: Pick<Problem, 'title' | 'statement' | 'tags' | 'mode'>, context?: TutorContext, source?: string): string {
  const ctx = context?.attempts ? `选手共提交 ${context.attempts} 次${context.lastStatus ? `，最近判定 ${context.lastStatus}` : ''}。` : '选手刚通过或仍在挣扎。';
  const code = source ? `\n\n最终提交（可能未通过）：\n\`\`\`cpp\n${source.length > 8000 ? source.slice(0, 8000) + '\n…（已截断）' : source}\n\`\`\`` : '';
  return statementExcerpt(p) + `\n\n${ctx}${code}\n请生成复盘笔记。`;
}
// 复盘并入既有笔记：中间空行分隔，避免出现三连空行。
export function appendRecap(existing: string, recap: string): string {
  const left = existing.trimEnd();
  return (left ? left + '\n\n' : '') + recap.trim();
}
