<script setup lang="ts">
import { computed, ref } from 'vue';
import { Check, CircleAlert, LoaderCircle, Play, Square, Sparkles, X } from 'lucide-vue-next';
import type { Problem } from '../types';
import { api } from '../client';
import { draftSolution, fixSolution, generateHarshTests, suggestRating } from '../ai';
import {
  abort, fallbackToSolution, initialPipeline, markDone, markFailed, markFinished, markRunning,
  markSkipped, nextRunnable, verifyFailedRound, type PipelineState, type PipelineStepId,
} from '../domain/pipeline';

const props = defineProps<{ problem: Problem; aiConfigured: boolean }>();
const emit = defineEmits<{
  (e: 'apply-source', source: string): void;
  (e: 'apply-tests', tests: { input: string }[]): void;
  (e: 'apply-rating', rating: number): void;
  (e: 'close'): void;
}>();

const state = ref<PipelineState>(initialPipeline(2));
const running = ref(false);
const ratingSuggestion = ref<number>();
const stepState = (id: PipelineStepId) => state.value.steps.find(s => s.id === id)!;

// 验证提交轮询：每 1.5s 查一次，最多 100 次（约 150s，覆盖墙钟上限内的题目）。
async function runVerify(problemId: string, source: string): Promise<{ ok: boolean; firstFailure?: string }> {
  const sub = await api<{ id: string }>('/submissions', { method: 'POST', body: JSON.stringify({ problemId, source, purpose: 'verify' }) });
  for (let i = 0; i < 100; i++) {
    await new Promise(r => setTimeout(r, 1500));
    const d = await api<{ submission: { status: string }; result: { status: string; cases: { name: string; verdict: string }[] } }>('/submissions/' + sub.id);
    const status = d.submission.status;
    if (status === 'Queued' || status === 'Compiling' || status === 'Running') continue;
    if (d.result.status === 'AC') return { ok: true };
    const bad = d.result.cases.find(c => c.verdict !== 'AC');
    return { ok: false, firstFailure: bad ? `测试点 ${bad.name}：${bad.verdict}` : d.result.status };
  }
  return { ok: false, firstFailure: '验证轮询超时' };
}

let abortedFlag = false;
function stop() { abortedFlag = true; running.value = false; }

async function run() {
  if (running.value) return;
  abortedFlag = false;
  running.value = true;
  const problem = props.problem;
  try {
    let source = problem.exampleSource;
    // 主循环：由状态机决定下一步，最多 maxRounds 轮起草/修正 + 一次验证 + 后续步骤。
    for (;;) {
      if (abortedFlag) return;
      const step: PipelineStepId | null = nextRunnable(state.value);
      if (step === null) { state.value = markFinished(state.value); break; }

      if (step === 'solution') {
        state.value = markRunning(state.value, 'solution');
        try {
          const isDraft = (state.value.steps.find(s => s.id === 'solution')!.rounds ?? 0) === 0 && problem.exampleSource.trim();
          source = isDraft ? problem.exampleSource : await draftSolution({ ...problem, exampleSource: source || problem.exampleSource });
          emit('apply-source', source);
          state.value = markDone(state.value, 'solution', isDraft ? '采用题目已有标程' : 'AI 草稿');
        }
        catch (e) { state.value = markFailed(state.value, 'solution', e instanceof Error ? e.message : String(e)); return; }
      }
      else if (step === 'verify') {
        state.value = markRunning(state.value, 'verify');
        const v = await runVerify(problem.id, source);
        if (v.ok) {
          state.value = markDone(state.value, 'verify', '全部测试点通过');
          continue;
        }
        const round = verifyFailedRound(state.value);
        if (round === null) {
          state.value = markFailed(state.value, 'verify', v.firstFailure ?? '验证未通过');
          state.value = markFinished(state.value);
          return;
        }
        // 验证失败 → AI 修正标程 → 回退等待下一轮执行。
        try {
          source = await fixSolution(problem, source, v.firstFailure ?? '验证未通过', round);
          emit('apply-source', source);
          state.value = fallbackToSolution(state.value, `第 ${round} 轮修正：${v.firstFailure ?? ''}`);
        }
        catch (e) {
          state.value = markFailed(state.value, 'verify', e instanceof Error ? e.message : String(e));
          state.value = markFinished(state.value);
          return;
        }
      }
      else if (step === 'harden') {
        state.value = markRunning(state.value, 'harden');
        try {
          const harsh = await generateHarshTests({ ...problem, exampleSource: source });
          if (harsh.tests.length) {
            const saved = await api<Problem>('/problems/' + problem.id + '/harden', { method: 'POST', body: JSON.stringify({ tests: harsh.tests, source }) });
            emit('apply-tests', saved.tests.map(t => ({ input: t.input })));
            state.value = markDone(state.value, 'harden', `追加 ${harsh.tests.length} 个强化测试点`);
          }
          else {
            state.value = markSkipped(state.value, 'harden', 'AI 未能依据题面约束给出可靠输入');
          }
        }
        catch (e) { state.value = markSkipped(state.value, 'harden', e instanceof Error ? e.message : String(e)); }
      }
      else if (step === 'rating') {
        state.value = markRunning(state.value, 'rating');
        try {
          const sug = await suggestRating({ ...problem, exampleSource: source });
          ratingSuggestion.value = sug.rating;
          emit('apply-rating', sug.rating);
          state.value = markDone(state.value, 'rating', `${sug.rating} · ${sug.reason}`);
        }
        catch (e) { state.value = markSkipped(state.value, 'rating', e instanceof Error ? e.message : String(e)); }
      }
    }
  }
  finally { running.value = false; }
}
</script>
<template>
  <div class="pipeline-panel" role="region" aria-label="AI 出题流水线">
    <div class="pipeline-head">
      <b><Sparkles :size="15" /> AI 出题流水线</b>
      <span class="muted">起草标程 → 验证（失败自动修正，最多 2 轮）→ 强化数据 → 评级建议；关键结果需人工确认后保存。</span>
      <span style="flex:1"></span>
      <button v-if="!running && !state.finished" class="button primary" :disabled="!aiConfigured" @click="run"><Play :size="14" />开始</button>
      <button v-if="running" class="button secondary" @click="stop"><Square :size="14" />中止</button>
      <button class="icon-btn" aria-label="关闭流水线" @click="emit('close')"><X :size="18" /></button>
    </div>
    <p v-if="!aiConfigured" class="muted">请先在「运行环境」中配置 AI（Base URL / API Key / 模型）。</p>
    <ol class="pipeline-steps">
      <li v-for="st in state.steps" :key="st.id" class="pipeline-step" :class="st.state">
        <span class="step-icon">
          <LoaderCircle v-if="st.state === 'running'" :size="15" class="spin" />
          <Check v-else-if="st.state === 'done'" :size="15" class="success-text" />
          <CircleAlert v-else-if="st.state === 'failed'" :size="15" class="danger-text" />
          <Check v-else-if="st.state === 'skipped'" :size="15" class="muted" />
          <span v-else class="step-dot"></span>
        </span>
        <span class="step-label"><b>{{ st.label }}</b><small v-if="st.detail" class="muted">{{ st.detail }}</small></span>
      </li>
    </ol>
    <div v-if="state.finished && ratingSuggestion" class="section-toolbar"><b>AI 建议 rating：{{ ratingSuggestion }}</b><span class="muted">已写入草稿的评级输入框，可在「题面与限制」中确认或修改后保存。</span></div>
  </div>
</template>
