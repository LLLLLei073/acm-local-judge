// AI 出题流水线的纯函数状态机：步骤推进、失败回退（验证失败 → 修正标程再验证，有限轮次）、中止。
// 不含 Vue / AI / 网络依赖，便于单测；执行由 AiPipelinePanel 驱动。
export type PipelineStepId = 'solution' | 'verify' | 'harden' | 'rating';
export type StepState = 'pending' | 'running' | 'done' | 'failed' | 'skipped';

export interface PipelineStep {
  id: PipelineStepId;
  label: string;
  state: StepState;
  detail?: string;
  // solution 步骤已被执行（起草+修正）的轮次；verify 失败回退时递增，超过 maxRounds 不再修正。
  rounds?: number;
}

export interface PipelineState {
  steps: PipelineStep[];
  maxRounds: number;
  finished: boolean;
}

export function initialPipeline(maxRounds = 2): PipelineState {
  const labels: [PipelineStepId, string][] = [
    ['solution', 'AI 起草 / 修正标程'],
    ['verify', '标准答案验证'],
    ['harden', 'AI 强化数据 + 标程补答案'],
    ['rating', 'AI 建议评级'],
  ];
  return {
    steps: labels.map(([id, label]) => ({ id, label, state: 'pending' as StepState })),
    maxRounds,
    finished: false,
  };
}

export function stepOf(state: PipelineState, id: PipelineStepId): PipelineStep {
  return state.steps.find(s => s.id === id)!;
}

// 当前应执行的步骤；null = 流水线已结束或被中止。
export function nextRunnable(state: PipelineState): PipelineStepId | null {
  if (state.finished) return null;
  const sol = stepOf(state, 'solution');
  const ver = stepOf(state, 'verify');
  // 标程未就绪，或验证失败但修正轮次未用完 → 回到标程步（修正）。
  if (sol.state === 'pending' || sol.state === 'failed') return 'solution';
  if (ver.state === 'pending') return 'verify';
  if (ver.state === 'failed' && (sol.rounds ?? 0) < state.maxRounds) return 'solution';
  if (ver.state === 'done') {
    const harden = stepOf(state, 'harden');
    if (harden.state === 'pending' || harden.state === 'failed') return 'harden';
    const rating = stepOf(state, 'rating');
    if (rating.state === 'pending' || rating.state === 'failed') return 'rating';
  }
  return null;
}

// 不可变更新：设置某步状态；verify 失败回退时给 solution 轮次 +1 并把 verify 重置为 pending。
export function updateStep(state: PipelineState, id: PipelineStepId, patch: Partial<PipelineStep>): PipelineState {
  const steps = state.steps.map(s => (s.id === id ? { ...s, ...patch } : s));
  return { ...state, steps };
}

export function markRunning(state: PipelineState, id: PipelineStepId): PipelineState {
  return updateStep(state, id, { state: 'running', detail: undefined });
}
export function markDone(state: PipelineState, id: PipelineStepId, detail?: string): PipelineState {
  return updateStep(state, id, { state: 'done', detail });
}
export function markFailed(state: PipelineState, id: PipelineStepId, detail?: string): PipelineState {
  return updateStep(state, id, { state: 'failed', detail });
}
export function markSkipped(state: PipelineState, id: PipelineStepId, detail?: string): PipelineState {
  return updateStep(state, id, { state: 'skipped', detail });
}

// 验证失败后的回退判定：仅当 verify 确实处于失败态时给出修正轮次序号（1 起）；
// 轮次耗尽或 verify 并未失败（如后续步骤失败）返回 null。
export function verifyFailedRound(state: PipelineState): number | null {
  const ver = stepOf(state, 'verify');
  if (ver.state !== 'failed') return null;
  const sol = stepOf(state, 'solution');
  const rounds = (sol.rounds ?? 0) + 1;
  if (rounds > state.maxRounds) return null;
  return rounds;
}

// 回退：verify 标记失败，solution 轮次 +1 并重置回 pending（等待修正执行），verify 重置为 pending。
export function fallbackToSolution(state: PipelineState, detail: string): PipelineState {
  const sol = stepOf(state, 'solution');
  const round = (sol.rounds ?? 0) + 1;
  return {
    ...state,
    steps: state.steps.map(s => {
      if (s.id === 'solution') return { ...s, state: 'pending' as StepState, rounds: round, detail };
      if (s.id === 'verify') return { ...s, state: 'pending' as StepState, detail: undefined };
      return s;
    }),
  };
}

export function markFinished(state: PipelineState): PipelineState {
  return { ...state, finished: true };
}
export function abort(state: PipelineState, detail: string): PipelineState {
  return {
    ...state,
    finished: true,
    steps: state.steps.map(s => (s.state === 'running' ? { ...s, state: 'failed' as StepState, detail } : s)),
  };
}
