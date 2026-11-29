<script setup lang="ts">
import { computed, defineAsyncComponent, ref, watch } from 'vue';
import type { Problem } from '../types';
import { judgeTools, toolTemplates, type JudgeTool } from '../domain/judge-tools';
import { draftSolution } from '../ai';
const problem=defineModel<Problem>({required:true});
const props=defineProps<{ aiConfigured?: boolean; aiBusy?: boolean }>();
const emit=defineEmits<{ (e:'ai-error', message:string): void }>();
const aiDrafting=ref(false);
// AI 起草标准答案：草稿性质，必须验证通过后才可信。
async function aiDraft() {
  if (aiDrafting.value) return;
  aiDrafting.value=true;
  try { problem.value.exampleSource = await draftSolution(problem.value); }
  catch (e) { emit('ai-error', e instanceof Error ? e.message : String(e)); }
  finally { aiDrafting.value=false; }
}
// 槽位为空时插入对应最小模板；已有代码不覆盖。
function insertTemplate(tool: JudgeTool) {
  if (!problem.value[tool].trim()) problem.value[tool] = toolTemplates[tool];
}
const CodeEditor=defineAsyncComponent(()=>import('../CodeEditor.vue'));
const selected=ref<JudgeTool>('checker'),showInactive=ref(false);
const config=computed(()=>judgeTools(problem.value));
const tools=computed<JudgeTool[]>(()=>showInactive.value?['checker','interactor','manager']:[...config.value.required,...config.value.optional]);
watch(tools, list=>{if(!list.includes(selected.value)&&list[0])selected.value=list[0];},{immediate:true});
</script>
<template><section class="judge-tool-editor"><div class="protocol-note"><strong>本题的执行方式</strong><p>{{ config.guide }}</p><p v-if="config.required.length">必须配置：{{ config.required.map(t=>t+'.cpp').join('、') }}。工具的 CPU、内存和输出使用独立限额。</p></div><div class="judge-toolbar"><div><h3>判题源码</h3><p class="muted">testlib.h · acm_manager.hpp 已内置；不会计入选手资源。</p></div><label class="checkbox"><input type="checkbox" v-model="showInactive" />查看全部工具</label><select v-if="tools.length" v-model="selected" aria-label="判题工具选择"><option v-for="tool in tools" :key="tool" :value="tool">{{ tool }}.cpp · {{ config.required.includes(tool)?'必需':config.optional.includes(tool)?'可选':'当前不执行' }}</option></select><button v-if="tools.length && !problem[selected].trim() && toolTemplates[selected]" class="button secondary" :title="'插入 '+selected+'.cpp 最小模板'" @click="insertTemplate(selected)">插入模板</button></div><div v-if="tools.length" class="judge-editor"><CodeEditor v-model="problem[selected]" /></div><p v-else class="muted">此模式无需额外工具；已有源码仍保留，可勾选「查看全部工具」查看。</p><div class="verify-examples"><h3>标准答案</h3><p class="muted">用于真实验题与强化数据的答案计算。交互、通信和多进程程序按协议输出后需 flush。</p><div class="section-toolbar"><label style="flex:1">标准答案源码（C++23，stdin → stdout）</label><button v-if="aiConfigured" class="button secondary" :disabled="aiBusy || aiDrafting" title="按题面生成 C++23 解法草稿；仅为草稿，必须验证通过后才可信" @click="aiDraft"><Sparkles :size="14" />{{ aiDrafting ? 'AI 起草中…' : 'AI 起草标程' }}</button></div><textarea v-model="problem.exampleSource" rows="10" spellcheck="false"></textarea><p v-if="problem.exampleSource && aiConfigured" class="muted">AI 生成的标程仅为草稿，必须验证通过后才可信。</p><label class="checkbox"><input type="checkbox" v-model="problem.revealExpected" />WA 回显期望答案（仅建议用于未发布题目的定位）</label><details class="judge-advanced"><summary>判题程序独立资源限额</summary><div class="form-grid"><label>判题 CPU / ms<input type="number" v-model.number="problem.judgeLimits.cpuMs" min="50" max="300000" /></label><label>判题墙钟 / ms<input type="number" v-model.number="problem.judgeLimits.wallMs" min="50" max="600000" /></label><label>判题内存 / MiB<input type="number" v-model.number="problem.judgeLimits.memoryMiB" min="8" max="8192" /></label><label>判题输出 / KiB<input type="number" v-model.number="problem.judgeLimits.outputKiB" min="1" max="65536" /></label></div></details></div></section></template>
