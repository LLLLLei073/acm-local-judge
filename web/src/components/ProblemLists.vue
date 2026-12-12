<script setup lang="ts">
// 题单/收藏夹：个人自建练习清单。勾题进度由提交状态实时推导，不落库。
import { computed, onMounted, ref } from 'vue';
import { ChevronLeft, ChevronRight, ListChecks, Plus, RefreshCw, Timer, Trash2 } from 'lucide-vue-next';
import { api } from '../client';
import { modeInfo, ratingColor, type ListInfo, type ProblemSummary } from '../types';
const props = defineProps<{ problems: ProblemSummary[]; solvedIds: string[]; attemptedIds?: string[]; loading?: boolean }>();
const emit = defineEmits<{ (e: 'open-problem', id: string): void; (e: 'start-mock', list: { title: string; problemIds: string[] }): void }>();
const lists = ref<ListInfo[]>([]), busy = ref(false), error = ref('');
const current = ref<ListInfo>(), creating = ref(false), draftTitle = ref(''), draftDesc = ref('');
const solved = computed(() => new Set(props.solvedIds));
const attempted = computed(() => new Set(props.attemptedIds ?? []));
async function load() {
  busy.value = true; error.value = '';
  try { lists.value = await api<ListInfo[]>('/lists'); } catch (e) { error.value = e instanceof Error ? e.message : String(e); } finally { busy.value = false; }
}
onMounted(load);
const progressOf = (l: ListInfo) => l.problemIds.filter(id => solved.value.has(id)).length;
async function create() {
  if (!draftTitle.value.trim()) return;
  await perform(async () => {
    const l = await api<ListInfo>('/lists', { method: 'POST', body: JSON.stringify({ title: draftTitle.value.trim(), description: draftDesc.value.trim() }) });
    lists.value.unshift(l); creating.value = false; draftTitle.value = ''; draftDesc.value = '';
  });
}
async function remove(l: ListInfo) {
  if (!confirm('删除题单「' + l.title + '」？')) return;
  await perform(async () => { await api('/lists/' + l.id, { method: 'DELETE' }); lists.value = lists.value.filter(x => x.id !== l.id); if (current.value?.id === l.id) current.value = undefined; });
}
async function removeFromList(l: ListInfo, pid: string) {
  await perform(async () => {
    const updated = await api<ListInfo>('/lists/' + l.id, { method: 'PUT', body: JSON.stringify({ problemIds: l.problemIds.filter(x => x !== pid) }) });
    lists.value = lists.value.map(x => x.id === updated.id ? updated : x);
    if (current.value?.id === updated.id) current.value = updated;
  });
}
async function perform(fn: () => Promise<void>) { busy.value = true; error.value = ''; try { await fn(); } catch (e) { error.value = e instanceof Error ? e.message : String(e); } finally { busy.value = false; } }
// 当前题单的题目行（保持清单内顺序；题目被删除时跳过）。
const rows = computed(() => (current.value?.problemIds ?? []).map(id => props.problems.find(p => p.id === id)).filter((p): p is ProblemSummary => !!p));
const statusOf = (p: ProblemSummary) => solved.value.has(p.id) ? 'AC' : attempted.value.has(p.id) ? '尝试过' : '';
</script>

<template>
  <div class="problem-lists">
    <div class="page-heading"><div><div class="eyebrow">PROBLEM LISTS</div><h1>题单</h1><p class="muted">自建练习清单：按专题、难度或目标组织题目，勾题进度实时来自你的提交记录。</p></div><button class="button secondary" :disabled="busy" @click="load"><RefreshCw :size="15" />刷新</button></div>
    <div v-if="error" class="alert" role="alert">{{ error }}</div>

    <template v-if="!current">
      <div class="set-bar"><button class="button primary" @click="creating = true"><Plus :size="15" />新建题单</button><span class="muted">{{ lists.length }} 个题单</span></div>
      <form v-if="creating" class="list-create" @submit.prevent="create">
        <input v-model="draftTitle" placeholder="题单标题（必填，≤60 字）" maxlength="60" aria-label="题单标题" />
        <input v-model="draftDesc" placeholder="一句话说明（可选，≤500 字）" maxlength="500" aria-label="题单说明" />
        <div class="list-create-actions"><button class="button primary" type="submit" :disabled="busy || !draftTitle.trim()"><Plus :size="14" />创建</button><button class="button secondary" type="button" @click="creating = false">取消</button></div>
      </form>
      <div class="list-grid">
        <button v-for="l in lists" :key="l.id" class="work-panel list-card" @click="current = l">
          <span class="list-card-head"><ListChecks :size="16" /><strong>{{ l.title }}</strong><ChevronRight :size="15" class="push" /></span>
          <span v-if="l.description" class="muted list-desc">{{ l.description }}</span>
          <span class="list-progress"><span class="milestone-bar"><span class="milestone-fill" :style="{width: Math.min(100, progressOf(l) * 100 / Math.max(1, l.count)) + '%'}"></span></span><span class="muted">{{ progressOf(l) }} / {{ l.count }}</span></span>
          <span class="text-link danger-text" @click.stop="remove(l)"><Trash2 :size="13" />删除</span>
        </button>
        <p v-if="!lists.length && !busy" class="muted empty-small">还没有题单。新建一个，再从题目页右上角「加入题单」把题收进来。</p>
      </div>
    </template>

    <template v-else>
      <div class="page-heading"><div><div class="eyebrow">PROBLEM LIST</div><h1>{{ current.title }}</h1><p class="muted">{{ current.description || '自建题单' }} · {{ progressOf(current) }} / {{ current.count }} 已通过</p></div><div class="heading-actions"><button v-if="current.problemIds.length" class="button primary" :title="'把整个题单带进模拟赛考场（' + current.problemIds.length + ' 题）'" @click="emit('start-mock', { title: current.title, problemIds: current.problemIds })"><Timer :size="15" />开模拟赛</button><button class="button secondary" @click="current = undefined"><ChevronLeft :size="15" />返回题单列表</button><button class="button secondary" @click="remove(current)"><Trash2 :size="15" />删除题单</button></div></div>
      <div class="table-wrap compact"><table><thead><tr><th>#</th><th>题目</th><th>难度</th><th>类型</th><th>状态</th><th></th></tr></thead><tbody>
        <tr v-for="(p, i) in rows" :key="p.id" tabindex="0" @keydown.enter="emit('open-problem', p.id)" @click="emit('open-problem', p.id)">
          <td><span class="problem-index">{{ String(i + 1).padStart(2, '0') }}</span></td>
          <td class="set-title"><strong>{{ p.title }}</strong></td>
          <td><b class="rating-cell" :style="{color: ratingColor(p.rating)}">{{ p.rating || '—' }}</b></td>
          <td><span class="mode-badge" :style="{color: modeInfo(p.mode).color, background: modeInfo(p.mode).color + '12'}">{{ modeInfo(p.mode).label }}</span></td>
          <td><span v-if="statusOf(p)" class="verdict" :class="statusOf(p)==='AC' ? 'success' : 'failed'">{{ statusOf(p)==='AC' ? '已解决' : statusOf(p) }}</span><span v-else class="muted">未做</span></td>
          <td><button class="icon-btn" :aria-label="'从题单移除 ' + p.title" @click.stop="removeFromList(current!, p.id)"><Trash2 :size="14" /></button></td>
        </tr>
      </tbody></table><div v-if="!rows.length" class="empty-state">题单还是空的。打开题目后用右上角「加入题单」收进来。</div></div>
    </template>
  </div>
</template>

<style scoped>
.list-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(280px, 1fr)); gap: 14px; margin-top: 14px; }
.list-card { display: flex; flex-direction: column; gap: 8px; text-align: left; cursor: pointer; padding: 16px 18px; }
.list-card-head { display: flex; align-items: center; gap: 8px; }
.list-desc { font-size: 13px; }
.list-progress { display: flex; align-items: center; gap: 10px; }
.list-progress .milestone-bar { flex: 1; }
.list-create { display: flex; flex-direction: column; gap: 8px; margin-top: 12px; }
.list-create-actions { display: flex; gap: 8px; }
</style>
