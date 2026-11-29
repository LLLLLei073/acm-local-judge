<script setup lang="ts">
// AI 学习助手面板：三种模式——点拨（递进揭示）/ 诊断（失败归因）/ 复盘（并入笔记）。
// AI 配置存 localStorage（与管理端共用 acm-ai-* 键）；未配置时给引导而非报错。
import { computed, ref } from 'vue';
import { Bot, NotebookPen, RefreshCw, Sparkles, Check } from 'lucide-vue-next';
import { aiReady, loadAiConfig, tutorHints, diagnoseFailure, reviewRecap } from '../ai';
import { appendRecap, normalizeHints, type Diagnosis } from '../domain/aiTutor';
import { marked } from 'marked';
import DOMPurify from 'dompurify';
import { normalizeMathDelimiters } from '../domain/mathText';
import type { Problem } from '../types';

const props = defineProps<{ mode: 'hints' | 'diagnosis' | 'recap'; problem: Problem; source?: string; verdictSummary?: string; attempts?: number; lastStatus?: string }>();
const emit = defineEmits<{ (e: 'append-note', markdown: string): void }>();
const configured = computed(() => aiReady(loadAiConfig()));
const busy = ref(false), error = ref(''), started = ref(false);
const hints = ref<string[]>([]), revealed = ref(0);
const diagnosis = ref<Diagnosis>(), recap = ref('');
const renderedRecap = computed(() => DOMPurify.sanitize(marked.parse(normalizeMathDelimiters(recap.value)) as string));
const modeLabel = computed(() => ({ hints: 'AI 点拨', diagnosis: 'AI 诊断', recap: 'AI 复盘' } as Record<string, string>)[props.mode]);
const runHint = async () => {
  busy.value = true; error.value = ''; started.value = true;
  try {
    const ctx = { attempts: props.attempts, lastStatus: props.lastStatus };
    if (props.mode === 'hints') { hints.value = normalizeHints((await tutorHints(props.problem, ctx)).hints); revealed.value = 1; }
    else if (props.mode === 'diagnosis') diagnosis.value = await diagnoseFailure(props.problem, props.source ?? '', props.verdictSummary ?? '', ctx);
    else { recap.value = (await reviewRecap(props.problem, ctx, props.source)).markdown; }
  } catch (e) { error.value = e instanceof Error ? e.message : String(e); } finally { busy.value = false; }
};
</script>

<template>
  <section class="ai-tutor" :class="'ai-tutor-' + mode">
    <div class="ai-tutor-head">
      <h4><Sparkles v-if="mode==='hints'" :size="15" /><Bot v-else-if="mode==='diagnosis'" :size="15" /><NotebookPen v-else :size="15" /> {{ modeLabel }}</h4>
      <button v-if="!started" class="button secondary" :disabled="busy || !configured" @click="runHint"><RefreshCw :size="14" />{{ busy ? 'AI 思考中…' : configured ? (mode==='hints' ? '要一点提示' : mode==='diagnosis' ? '帮我诊断' : '生成复盘草稿') : '先配置 AI' }}</button>
      <button v-else-if="mode==='hints' && revealed < hints.length" class="button secondary" @click="revealed++">再看一条提示</button>
    </div>
    <p v-if="!configured" class="muted">还没配置 AI：在右上角 个人设置 → AI 助手 填入 Base URL / API Key / 模型（与管理端共用配置）。</p>
    <p v-else-if="mode==='hints' && !started" class="muted">先自己想 10 分钟再看提示——提示按「方向 → 算法 → 坑点」递进，不会直接给答案。</p>
    <div v-if="error" class="alert" role="alert">{{ error }}</div>
    <ol v-if="hints.length" class="hint-list">
      <li v-for="(h, i) in hints.slice(0, revealed)" :key="i"><span class="chip">提示 {{ i + 1 }}</span>{{ h }}</li>
    </ol>
    <template v-if="diagnosis">
      <p class="diagnosis-summary"><b>{{ diagnosis.summary }}</b></p>
      <ul v-if="diagnosis.causes.length" class="diagnosis-list"><li v-for="(c, i) in diagnosis.causes" :key="'c'+i">{{ c }}</li></ul>
      <ul v-if="diagnosis.advice.length" class="diagnosis-list diagnosis-advice"><li v-for="(a, i) in diagnosis.advice" :key="'a'+i">{{ a }}</li></ul>
    </template>
    <template v-if="recap">
      <article class="markdown ai-recap-preview" v-html="renderedRecap"></article>
      <div class="ai-recap-actions"><button class="button primary" @click="emit('append-note', appendRecap('', recap))"><Check :size="14" />并入笔记（稍后自行保存）</button></div>
    </template>
  </section>
</template>

<style scoped>
.ai-tutor { margin-top: 12px; padding: 14px 16px; border: 1px solid #dce2d9; border-radius: 10px; background: #f7faf4; }
.ai-tutor-head { display: flex; align-items: center; gap: 10px; justify-content: space-between; }
.ai-tutor-head h4 { margin: 0; display: flex; align-items: center; gap: 6px; }
.hint-list { margin: 10px 0 0; padding-left: 4px; list-style: none; display: flex; flex-direction: column; gap: 8px; }
.hint-list li { display: flex; gap: 8px; align-items: baseline; }
.diagnosis-summary { margin: 10px 0 6px; }
.diagnosis-list { margin: 4px 0; padding-left: 20px; }
.diagnosis-advice li::marker { content: '→ '; }
.ai-recap-preview { margin-top: 10px; padding: 12px 14px; border-radius: 10px; background: white; border: 1px solid #dce2d9; }
.ai-recap-actions { margin-top: 10px; display: flex; justify-content: flex-end; }
</style>
