<script setup lang="ts">
// 错题本：今日到期 / 稍后复习 / 建议加入 / 已掌握存档 + 全部题目笔记。
// 复习数据来自 GET /api/review（父组件持有并触发刷新）；笔记来自 GET /api/notes，本组件自取。
import { computed, ref, watch } from 'vue';
import { BookOpen, NotebookPen, Play, RefreshCw, Check, X, Plus, Archive, ChevronDown, ChevronRight } from 'lucide-vue-next';
import { api } from '../client';
import { marked } from 'marked';
import DOMPurify from 'dompurify';
import { normalizeMathDelimiters } from '../domain/mathText';
import { ratingColor, type NoteView, type ReviewData, type ReviewItemView, type ReviewSuggestion } from '../types';
const props = defineProps<{ data?: ReviewData; loading?: boolean }>();
const emit = defineEmits<{ (e: 'open-problem', id: string): void; (e: 'refresh'): void }>();
const tab = ref<'review' | 'notes'>('review');
// —— 笔记页签：首次进入才拉取，之后沿用并手动刷新 ——
const notes = ref<NoteView[]>([]), notesBusy = ref(false), notesError = ref(''), notesLoaded = ref(false);
const openNote = ref<string>();
async function loadNotes() {
  notesBusy.value = true; notesError.value = '';
  try { notes.value = await api<NoteView[]>('/notes'); notesLoaded.value = true; } catch (e) { notesError.value = e instanceof Error ? e.message : String(e); } finally { notesBusy.value = false; }
}
watch(tab, v => { if (v === 'notes' && !notesLoaded.value) loadNotes(); });
const renderedNote = (n: NoteView) => DOMPurify.sanitize(marked.parse(normalizeMathDelimiters(n.body)) as string);
// —— 复习动作 ——
const expanded = ref<string>();
// 错因标注草稿（按条目暂存，登记时随 AC/WA 一起提交）。
const reasonDraft = ref<Record<string, string[]>>({});
const errorReasons = computed(() => props.data?.errorReasons ?? ['看错题意', '贪快没想清', '算法不会', '实现bug', '边界没卡', '其他']);
const toggleReason = (id: string, reason: string) => {
  const picked = reasonDraft.value[id] ?? [];
  reasonDraft.value[id] = picked.includes(reason) ? picked.filter(r => r !== reason) : [...picked, reason];
};
const dueLabel = (item: ReviewItemView) => {
  const days = Math.floor((Date.now() - new Date(item.nextDueAt).getTime()) / 86400000);
  return days >= 1 ? `逾期 ${days} 天` : '今日到期';
};
const lastResultChip = (item: ReviewItemView) => item.lastResult === 'AC' ? { text: '上次 AC', cls: 'success' } : item.lastResult === 'WA' ? { text: '上次 WA', cls: 'failed' } : { text: '未登记', cls: '' };
async function register(item: ReviewItemView, result: 'AC' | 'WA') {
  await api(`/review/${item.id}/review`, { method: 'POST', body: JSON.stringify({ result, reasons: reasonDraft.value[item.id] ?? item.reasons ?? [] }) });
  emit('refresh');
}
async function removeItem(item: ReviewItemView) {
  if (!confirm('把「' + item.title + '」移出错题本？')) return;
  await api(`/review/${item.id}`, { method: 'DELETE' });
  emit('refresh');
}
async function addSuggestion(s: ReviewSuggestion) {
  await api('/review', { method: 'POST', body: JSON.stringify({ problemId: s.problemId }) });
  emit('refresh');
}
const stageRate = (stage: number) => props.data?.stats.passRateByStage.find(p => p.stage === stage);
</script>

<template>
  <div class="review-notebook">
    <div class="page-heading"><div><div class="eyebrow">NOTEBOOK</div><h1>错题本</h1><p class="muted">做错的题隔天重推：复习时 AC 推进间隔（1/2/4/7/15 天），走完即掌握并转入存档。解题思路记在笔记里，复习时随时回看。</p></div><button class="button secondary" @click="emit('refresh'); loadNotes()"><RefreshCw :size="15" />刷新</button></div>
    <div class="panel-tabs">
      <button :class="{active: tab==='review'}" @click="tab='review'"><RefreshCw :size="15" />复习 <span class="muted">{{ data?.due.length ?? 0 }}</span></button>
      <button :class="{active: tab==='notes'}" @click="tab='notes'"><NotebookPen :size="15" />笔记 <span class="muted">{{ notes.length }}</span></button>
    </div>

    <template v-if="tab==='review'">
      <section v-if="data" class="work-panel review-section review-stats">
        <div class="review-stat"><b>{{ data.stats.activeCount }}</b><span>在学</span></div>
        <div class="review-stat"><b>{{ data.stats.masteredCount }}</b><span>已掌握</span></div>
        <div class="review-stat"><b>{{ data.stats.totalReviews }}</b><span>总复习次数</span></div>
        <div class="review-stat review-funnel"><span class="muted">阶段分布</span><span v-for="(n, i) in data.stats.stageCounts" :key="i" class="chip" :title="'第 ' + (i + 1) + ' 轮间隔 · 通过率 ' + (stageRate(i)?.rate ?? 0) + '%'">第 {{ i + 1 }} 轮 {{ n }}</span></div>
        <div v-if="data.stats.reasonCounts && Object.keys(data.stats.reasonCounts).length" class="review-reason-stats">
          <div v-for="(count, reason) in data.stats.reasonCounts" :key="reason" class="stat-row">
            <span class="stat-label">{{ reason }}</span>
            <span class="stat-bar"><span class="stat-fill" :style="{width: count * 100 / Math.max(1, ...Object.values(data.stats.reasonCounts)) + '%', background: '#b3573a'}"></span></span>
            <b class="stat-count">{{ count }}</b>
          </div>
        </div>
      </section>
      <section class="work-panel review-section">
        <div class="section-toolbar"><h3><RefreshCw :size="15" /> 今日到期 · {{ data?.due.length ?? 0 }}</h3><span class="chip">间隔 1 / 2 / 4 / 7 / 15 天</span></div>
        <div v-for="item in (data?.due ?? [])" :key="item.id" class="review-row" :class="{expanded: expanded === item.id}">
          <span class="chip due-chip">{{ dueLabel(item) }}</span>
          <button class="review-title" @click="emit('open-problem', item.problemId)"><strong>{{ item.title }}</strong><small class="muted">第 {{ item.stageIndex + 1 }} 轮 / 5 · 复习 {{ item.reviewCount }} 次 · {{ lastResultChip(item).text }}</small><span v-if="item.reasons?.length" class="muted">错因：{{ item.reasons.join('、') }}</span></button>
          <b class="rating-cell" :style="{color: ratingColor(item.rating)}">{{ item.rating || '—' }}</b>
          <div class="review-actions">
            <button class="button primary" @click="emit('open-problem', item.problemId)"><Play :size="13" />去做题</button>
            <button class="button secondary" title="我在纸上做出来了，直接登记" @click="register(item, 'AC')"><Check :size="13" />AC</button>
            <button class="button secondary" title="还没做出来，保持逾期" @click="register(item, 'WA')"><X :size="13" />WA</button>
            <button class="icon-btn" :aria-label="'展开复习历史 ' + item.title" @click="expanded = expanded === item.id ? undefined : item.id"><ChevronDown v-if="expanded === item.id" :size="15" /><ChevronRight v-else :size="15" /></button>
            <button class="icon-btn" aria-label="移出错题本" @click="removeItem(item)"><X :size="15" /></button>
          </div>
          <div v-if="expanded === item.id" class="review-log"><span class="muted">复习历史：</span><span v-for="(l, i) in (item.log ?? [])" :key="i" class="chip" :class="l.result === 'AC' ? 'log-ac' : 'log-wa'">{{ new Date(l.at).toLocaleDateString('zh-CN') }} 第 {{ l.stage + 1 }} 轮 {{ l.result }}</span><span v-if="!(item.log ?? []).length" class="muted">暂无记录</span></div>
          <div v-if="expanded === item.id" class="review-reasons"><span class="muted">错因（可多选，随下次登记提交）：</span><button v-for="r in errorReasons" :key="r" class="chip reason-chip" :class="{on: (reasonDraft[item.id] ?? item.reasons ?? []).includes(r)}" @click.stop="toggleReason(item.id, r)">{{ r }}</button></div>
        </div>
        <p v-if="data && !data.due.length" class="muted empty-small">今天没有到期的复习。做完 AC 的题会自动顺延。</p>
        <p v-else-if="!data && loading" class="muted empty-small"><RefreshCw :size="14" class="spin" /> 正在载入错题本…</p>
      </section>
      <section class="work-panel review-section">
        <div class="section-toolbar"><h3><BookOpen :size="15" /> 稍后复习 · {{ data?.upcoming.length ?? 0 }}</h3></div>
        <div v-for="item in (data?.upcoming ?? [])" :key="item.id" class="review-row">
          <span class="chip">{{ new Date(item.nextDueAt).toLocaleDateString('zh-CN', { month: 'numeric', day: 'numeric' }) }} 到期</span>
          <button class="review-title" @click="emit('open-problem', item.problemId)"><strong>{{ item.title }}</strong><small class="muted">第 {{ item.stageIndex + 1 }} 轮 / 5 · 复习 {{ item.reviewCount }} 次 · {{ lastResultChip(item).text }}</small></button>
          <b class="rating-cell" :style="{color: ratingColor(item.rating)}">{{ item.rating || '—' }}</b>
          <div class="review-actions">
            <button class="button secondary" @click="emit('open-problem', item.problemId)"><Play :size="13" />提前做</button>
            <button class="icon-btn" aria-label="移出错题本" @click="removeItem(item)"><X :size="15" /></button>
          </div>
        </div>
        <p v-if="data && !data.upcoming.length" class="muted empty-small">没有排队中的复习。把做错的题加入错题本（题目页右上角）就会出现在这里。</p>
      </section>
      <section class="work-panel review-section">
        <div class="section-toolbar"><h3><Plus :size="15" /> 建议加入 · {{ data?.suggestions.length ?? 0 }}</h3><span class="muted">试过但还没做出，错得越多越靠前</span></div>
        <div v-for="s in (data?.suggestions ?? [])" :key="s.problemId" class="review-row">
          <span class="verdict failed">{{ s.lastStatus }}</span>
          <button class="review-title" @click="emit('open-problem', s.problemId)"><strong>{{ s.title }}</strong><small class="muted">提交 {{ s.attempts }} 次，尚未通过</small></button>
          <b class="rating-cell" :style="{color: ratingColor(s.rating)}">{{ s.rating || '—' }}</b>
          <div class="review-actions"><button class="button secondary" @click="addSuggestion(s)"><Plus :size="13" />加入错题本</button></div>
        </div>
        <p v-if="data && !data.suggestions.length" class="muted empty-small">暂无建议：试过未做出的题都会出现在这里，一键入本。</p>
      </section>
      <section class="work-panel review-section">
        <div class="section-toolbar"><h3><Archive :size="15" /> 已掌握存档 · {{ data?.mastered.length ?? 0 }}</h3><span class="muted">走完 5 轮间隔的题（最近 20 条）</span></div>
        <div v-for="item in (data?.mastered ?? [])" :key="item.id" class="review-row">
          <span class="chip mastered-chip">{{ new Date(item.masteredAt ?? item.nextDueAt).toLocaleDateString('zh-CN') }} 掌握</span>
          <button class="review-title" @click="emit('open-problem', item.problemId)"><strong>{{ item.title }}</strong><small class="muted">共复习 {{ item.reviewCount }} 次 · 最后 {{ lastResultChip(item).text }}</small></button>
          <b class="rating-cell" :style="{color: ratingColor(item.rating)}">{{ item.rating || '—' }}</b>
          <div class="review-actions"><button class="icon-btn" aria-label="移出存档" @click="removeItem(item)"><X :size="15" /></button></div>
        </div>
        <p v-if="data && !data.mastered.length" class="muted empty-small">还没有掌握的题。坚持复习，走完五轮间隔就是你的了。</p>
      </section>
    </template>

    <template v-else>
      <section class="work-panel review-section">
        <div class="section-toolbar"><h3><NotebookPen :size="15" /> 全部笔记 · {{ notes.length }}</h3><button class="button secondary" :disabled="notesBusy" @click="loadNotes"><RefreshCw :size="14" />刷新</button></div>
        <div v-if="notesError" class="alert" role="alert">{{ notesError }}</div>
        <div v-for="n in notes" :key="n.id" class="note-card">
          <button class="note-head" @click="openNote = openNote === n.id ? undefined : n.id">
            <strong>{{ n.title }}</strong>
            <span class="muted">更新于 {{ new Date(n.updatedAt).toLocaleString('zh-CN') }}</span>
            <span class="muted note-length">{{ n.body.length }} 字符</span>
          </button>
          <article v-if="openNote === n.id" class="markdown note-body" v-html="renderedNote(n)"></article>
        </div>
        <p v-if="notesBusy && !notesLoaded" class="muted empty-small"><RefreshCw :size="14" class="spin" /> 正在载入笔记…</p>
        <p v-else-if="notesLoaded && !notes.length" class="muted empty-small">还没有笔记。在题目工作台的「笔记」页签记录解题思路与坑点。</p>
      </section>
    </template>
  </div>
</template>

<style scoped>
.review-section { margin-bottom: 14px; }
.review-stats { display: flex; gap: 22px; align-items: center; flex-wrap: wrap; }
.review-stat { display: flex; flex-direction: column; }
.review-stat b { font-size: 20px; }
.review-stat span { color: #829087; font-size: 12px; }
.review-funnel { flex-direction: row; align-items: center; gap: 6px; }
.review-row { display: flex; align-items: center; gap: 12px; padding: 10px 0; border-top: 1px solid #e6ebe2; flex-wrap: wrap; }
.review-row:first-of-type { border-top: none; }
.review-title { flex: 1; min-width: 200px; text-align: left; background: none; border: none; color: inherit; cursor: pointer; display: flex; flex-direction: column; gap: 2px; padding: 0; }
.review-title strong:hover { text-decoration: underline; }
.review-actions { display: flex; align-items: center; gap: 6px; }
.review-log { width: 100%; display: flex; gap: 6px; flex-wrap: wrap; align-items: center; font-size: 12px; }
.log-ac { color: #3c8a3c; border-color: #3c8a3c55; }
.log-wa { color: #b3573a; border-color: #b3573a55; }
.due-chip { color: #d97a1a; border-color: #d97a1a55; }
.mastered-chip { color: #3c8a3c; border-color: #3c8a3c55; }
.review-reasons { width: 100%; display: flex; gap: 6px; flex-wrap: wrap; align-items: center; font-size: 12px; }
.reason-chip { cursor: pointer; color: #829087; }
.reason-chip.on { color: #1e5ea8; border-color: #1e5ea866; background: #e8f0fa; }
.review-reason-stats { width: 100%; display: flex; flex-direction: column; gap: 2px; }
.note-card { border-top: 1px solid #e6ebe2; padding: 10px 0; }
.note-card:first-of-type { border-top: none; }
.note-head { width: 100%; display: flex; align-items: baseline; gap: 12px; background: none; border: none; color: inherit; cursor: pointer; padding: 0; text-align: left; }
.note-head strong { font-size: 15px; }
.note-length { margin-left: auto; }
.note-body { margin-top: 10px; padding: 12px 14px; border-radius: 10px; background: #f4f7f0; }
</style>
