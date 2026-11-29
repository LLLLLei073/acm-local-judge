// 训练计划推荐：按技能树「已解锁未点亮」的知识点挑题，输出确定性的今日推荐（同一天同一结果）。
// 纯前端计算：题库 + 掌握数据 + 静态技能树，无需后端；与每日一题（服务端日期哈希轮换）互补。
// 推荐顺序：复习位（错题本今日到期）优先，其余按技能树声明顺序轮换，每点取难度最低的未解题。
// 注意：本模块被 node --test 直接加载（web/tests/trainingPlan.test.mjs），运行时导入必须带 .ts 扩展名
// （Node ESM 不做扩展名推断；纯类型导入会被 strip-types 擦除所以不受影响）。vite 侧由
// tsconfig 的 allowImportingTsExtensions 放行。
import { skillGroups, skillNodes, nodeStats } from './skillTree.ts';
import type { ProblemSummary } from '../types';

export interface PlanPick { kind: 'review' | 'new'; problemId: string; title: string; rating: number; reason: string }

// 与服务端 ResolveDaily 同风格的日期稳定哈希（31 进制溢出取绝对值），保证一天内推荐不漂移。
export function dayHash(date: string): number {
  let hash = 0;
  for (let i = 0; i < date.length; i++) hash = (hash * 31 + date.charCodeAt(i)) | 0;
  return Math.abs(hash);
}

export interface TrainingPlanInput {
  problems: Pick<ProblemSummary, 'id' | 'title' | 'rating' | 'tags'>[];
  solvedIds: readonly string[];
  // 错题本今日到期的第一题（如有）：占据「复习位」。
  reviewProblemId?: string;
  date: string;
  // 新学位数量，默认 2（复习位之外）。
  count?: number;
}

export function trainingPlan(input: TrainingPlanInput): PlanPick[] {
  const solved = new Set(input.solvedIds);
  const picks: PlanPick[] = [];
  const used = new Set<string>();
  // —— 复习位：错题本到期且还没做出来的题 ——
  const reviewId = input.reviewProblemId && !solved.has(input.reviewProblemId) ? input.reviewProblemId : undefined;
  const reviewProblem = reviewId ? input.problems.find(p => p.id === reviewId) : undefined;
  if (reviewProblem) {
    used.add(reviewProblem.id);
    picks.push({ kind: 'review', problemId: reviewProblem.id, title: reviewProblem.title, rating: reviewProblem.rating, reason: '错题本今日到期 · 隔天重推' });
  }
  // —— 新学位：已解锁未点亮优先；全部点亮/解锁路径为空时回退到所有未点亮知识点 ——
  const stats = nodeStats(input.problems, input.solvedIds);
  const lit = (id: string) => (stats.get(id)?.solved ?? 0) > 0;
  const unlocked = (id: string) => (skillNodes.get(id)?.prereq ?? []).every(lit);
  const withProblems = [...skillNodes.values()].filter(n => (stats.get(n.id)?.total ?? 0) > 0);
  const primary = withProblems.filter(n => !lit(n.id) && unlocked(n.id));
  const pool = primary.length ? primary : withProblems.filter(n => !lit(n.id));
  const rotate = pool.length ? dayHash(input.date) % pool.length : 0;
  const ordered = [...pool.slice(rotate), ...pool.slice(0, rotate)];
  for (const node of ordered) {
    if (picks.filter(p => p.kind === 'new').length >= (input.count ?? 2)) break;
    const stat = stats.get(node.id);
    if (!stat) continue;
    const candidate = stat.problemIds
      .map(id => input.problems.find(p => p.id === id))
      .filter((p): p is Pick<ProblemSummary, 'id' | 'title' | 'rating' | 'tags'> => !!p && !solved.has(p.id) && !used.has(p.id))
      .sort((a, b) => (a.rating || 9999) - (b.rating || 9999) || a.id.localeCompare(b.id))[0];
    if (!candidate) continue;
    used.add(candidate.id);
    const group = skillGroups.find(g => g.id === node.groupId);
    picks.push({ kind: 'new', problemId: candidate.id, title: candidate.title, rating: candidate.rating, reason: `点亮「${node.name}」（${group?.name ?? ''} · ${stat.solved}/${stat.total}）` });
  }
  return picks;
}
