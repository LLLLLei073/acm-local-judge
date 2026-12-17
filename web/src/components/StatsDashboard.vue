<script setup lang="ts">
// 个人统计面板：自拉 /api/training（支持 ?days 时间窗口）——难度/判定分布、月度节奏、年热力图、
// AC 成长曲线、周目标进度、技能树分组覆盖与 XP 等级。OjPage 的 training 副本仍供技能树/推荐使用。
import { computed, onMounted, ref, watch } from 'vue';
import { Activity, BarChart3, Flame, RefreshCw, Sparkles, Target, TrendingUp } from 'lucide-vue-next';
import { renderMarkdown } from '../markdown';
import { api, features } from '../client';
import { completeText } from '../ai';
import { siteDate } from '../domain/siteClock';
import { ratingColor, statusLabel, type ProblemSummary, type ReviewData, type TrainingData } from '../types';
import { curvePoints, heatmapColumns, xpLevel } from '../domain/stats';
import { nodeStats, skillGroups } from '../domain/skillTree';
const props = defineProps<{ problems: ProblemSummary[]; solvedIds: string[]; name: string }>();
const data = ref<TrainingData>(), busy = ref(false), error = ref('');
const range = ref<'all' | '30' | '90' | '365'>('all');
async function load() {
  busy.value = true; error.value = '';
  try { data.value = await api<TrainingData>('/training' + (range.value === 'all' ? '' : '?days=' + range.value)); } catch (e) { error.value = e instanceof Error ? e.message : String(e); } finally { busy.value = false; }
}
onMounted(load);
watch(range, load);
// 难度分桶标签/颜色与后端 BucketOf、题库 ratingBands 一致。
const buckets = [
  { label: '未评级', color: '#a2ada2' }, { label: '入门 <1200', color: '#808080' }, { label: '简单 1200–1599', color: '#03a89d' },
  { label: '基础 1600–1899', color: '#0000ff' }, { label: '进阶 1900–2399', color: '#aa00aa' }, { label: '困难 2400+', color: '#ff0000' },
];
const difficulty = computed(() => (data.value?.difficultyBuckets ?? []).map((count, i) => ({ ...buckets[i], count })));
const difficultyMax = computed(() => Math.max(1, ...difficulty.value.map(b => b.count)));
const verdicts = computed(() => Object.entries(data.value?.window?.verdictCounts ?? data.value?.verdictCounts ?? {}).sort((a, b) => b[1] - a[1]));
const verdictMax = computed(() => Math.max(1, ...verdicts.value.map(v => v[1])));
const monthlyMax = computed(() => Math.max(1, ...(data.value?.monthly ?? []).map(m => m.submissions)));
const acceptanceRate = computed(() => data.value && data.value.submissionCount > 0 ? Math.round(data.value.acceptedSubmissionCount * 100 / data.value.submissionCount) : 0);
// —— 年热力图 / 成长曲线 / XP / 周目标 / 技能树分组覆盖 ——
const heat = computed(() => heatmapColumns(data.value?.yearActivity ?? []));
const heatClass = (c: { submissions: number; accepted: number; empty: boolean }) => c.empty ? 'empty' : c.accepted ? 'accepted' : c.submissions ? 'submitted' : 'none';
const curve = computed(() => curvePoints((data.value?.ratingTimeline ?? []).map(p => ({ rating: p.rating })), 640, 120));
const curveSpan = computed(() => { const rs = (data.value?.ratingTimeline ?? []).filter(p => p.rating > 0).map(p => p.rating); return rs.length ? { min: Math.min(...rs), max: Math.max(...rs) } : null; });
const curveStart = computed(() => data.value?.ratingTimeline?.[0]?.firstAcAt ?? '');
const curveEnd = computed(() => data.value?.ratingTimeline?.at(-1)?.firstAcAt ?? '');
const level = computed(() => xpLevel(data.value?.xp ?? 0));
const goal = computed(() => ({ target: data.value?.goal?.target ?? 0, thisWeek: data.value?.goal?.thisWeek ?? 0, weeks: data.value?.weekly ?? [] }));
const weeklyMax = computed(() => Math.max(1, ...goal.value.weeks.map(w => w.accepted)));
const goalDraft = ref<number>();
const goalEditing = ref(false);
async function saveGoal() {
  if (goalDraft.value === undefined) return;
  await perform(async () => { await api('/users/me', { method: 'PUT', body: JSON.stringify({ weeklyGoalAc: Math.max(0, Math.min(100, Math.round(goalDraft.value!))) }) }); goalEditing.value = false; await load(); });
}
async function perform(fn: () => Promise<void>) { busy.value = true; error.value = ''; try { await fn(); } catch (e) { error.value = e instanceof Error ? e.message : String(e); } finally { busy.value = false; } }
// 技能树分组覆盖：任一题 AC 即点亮知识点（与 SkillTree 同口径）。
const groupCoverage = computed(() => {
  const stats = nodeStats(props.problems, props.solvedIds);
  return skillGroups.map(g => ({ name: g.name, icon: g.icon, color: g.color, lit: g.nodes.filter(n => (stats.get(n.id)?.solved ?? 0) > 0).length, total: g.nodes.length }));
});
const rangeLabel = computed(() => range.value === 'all' ? '全部时间' : `最近 ${range.value} 天`);
// —— AI 周报：聚合本周训练 + 错题本数据 → AI 点评 → 存进笔记（weekly- 伪题目，错题本笔记页可回看） ——
const weeklyBusy = ref(false), weeklyText = ref('');
const renderedWeekly = computed(() => renderMarkdown(weeklyText.value));
async function generateWeeklyReport() {
  weeklyBusy.value = true; weeklyText.value = 'AI 教练点评生成中…';
  try {
    const review = await api<ReviewData>('/review');
    const d = data.value;
    const week = d?.weekly?.[0];
    const facts = [
      `本周（${week?.weekStart ?? '本周'}）去重 AC：${week?.accepted ?? 0} 道，周目标 ${d?.goal?.target ?? 0} 道`,
      `累计：已解决 ${d?.solvedProblemIds.length ?? 0} · 提交 ${d?.submissionCount ?? 0} · 连击 ${d?.streak ?? 0} 天（最长 ${d?.longestStreak ?? 0}）`,
      `错题本：在学 ${review.stats.activeCount} · 已掌握 ${review.stats.masteredCount} · 总复习 ${review.stats.totalReviews} 次`,
      `间隔阶段分布：${review.stats.stageCounts.join(' / ')}`,
      review.stats.reasonCounts && Object.keys(review.stats.reasonCounts).length ? `错因分布：${Object.entries(review.stats.reasonCounts).map(([k, v]) => `${k}×${v}`).join('、')}` : '暂无错因标注',
      `难度分布（未评级/<1200/1200-1599/1600-1899/1900-2399/2400+）：${(d?.difficultyBuckets ?? []).join(' / ')}`,
    ].join('\n');
    const markdown = await completeText(0.4,
      '你是算法竞赛私人教练。根据学员本周训练数据写一篇简短周报：先用 2-3 句点评整体状态与节奏，再给出 2-3 条下周具体可执行的建议（结合错因与难度分布，不空谈）。用简体中文，Markdown 输出，总长不超过 300 字，不要复述原始数据。',
      facts);
    // 周报笔记的伪题目 id 用站点时区的日期键，与服务端「训练周报 日期」的标题投影同口径。
    await api('/notes', { method: 'POST', body: JSON.stringify({ problemId: 'weekly-' + siteDate(new Date(), features.value.tzOffsetMinutes), body: markdown }) });
    weeklyText.value = markdown;
  } catch (e) { weeklyText.value = ''; error.value = e instanceof Error ? e.message : String(e); } finally { weeklyBusy.value = false; }
}
</script>

<template>
  <div class="stats-dashboard">
    <div class="page-heading"><div><div class="eyebrow">TRAINING STATS</div><h1>训练统计</h1><p class="muted">{{ name }}的做题全景：难度分布、判定构成、月度节奏、成长曲线与连续投入。</p></div><div class="heading-actions">
      <div class="panel-tabs range-tabs"><button v-for="r in ['all', '30', '90', '365'] as const" :key="r" :class="{active: range === r}" @click="range = r">{{ r === 'all' ? '全部' : r + ' 天' }}</button></div>
      <button class="button secondary" :disabled="weeklyBusy" title="用 AI 点评本周训练并生成周报（存入笔记）" @click="generateWeeklyReport"><Sparkles :size="15" />AI 周报</button>
      <button class="button secondary" :disabled="busy" @click="load"><RefreshCw :size="15" />刷新</button>
    </div></div>
    <section v-if="weeklyText" class="work-panel stats-wide"><div class="section-toolbar"><h3><Sparkles :size="15" /> {{ weeklyBusy ? '周报生成中…' : '本周周报' }}</h3></div>
      <article v-if="weeklyText && !weeklyBusy" class="markdown" v-html="renderedWeekly"></article>
      <p v-else class="muted">{{ weeklyText }}</p>
    </section>
    <div v-if="error" class="alert" role="alert">{{ error }}</div>
    <div class="stats-cards">
      <div class="work-panel stat-card"><Target :size="17" /><b>{{ data?.solvedProblemIds.length ?? 0 }}</b><span>已解决题目</span></div>
      <div class="work-panel stat-card"><Activity :size="17" /><b>{{ data?.window?.submissionCount ?? data?.submissionCount ?? 0 }}</b><span>{{ rangeLabel }}提交 · AC 率 {{ acceptanceRate }}%</span></div>
      <div class="work-panel stat-card"><Flame :size="17" /><b>🔥 {{ data?.streak ?? 0 }}</b><span>当前连击 · 最长 {{ data?.longestStreak ?? 0 }} 天</span></div>
      <div class="work-panel stat-card"><TrendingUp :size="17" /><b>{{ data?.window?.activeDays ?? data?.activeDays ?? 0 }}</b><span>{{ rangeLabel }}活跃天数</span></div>
      <div class="work-panel stat-card stat-level"><b>{{ level.name }}</b><span>成长值 {{ data?.xp ?? 0 }} · Lv.{{ level.level }}<template v-if="level.next != null"> · 距下级 {{ level.next - (data?.xp ?? 0) }}</template></span></div>
    </div>
    <div class="stats-grid">
      <section class="work-panel">
        <div class="section-toolbar"><h3><Target :size="15" /> 周目标</h3><button v-if="!goalEditing" class="text-link" @click="goalEditing = true; goalDraft = goal.target">设定</button></div>
        <template v-if="!goalEditing">
          <p v-if="goal.target > 0" class="goal-line">本周 <b>{{ goal.thisWeek }}</b> / {{ goal.target }} 道 <span v-if="goal.thisWeek >= goal.target" class="success-text">✓ 已达成</span></p>
          <p v-else class="muted">未设定周目标。设一个（如每周 5 道），把训练变成节奏。</p>
          <span class="milestone-bar"><span class="milestone-fill" :style="{width: goal.target ? Math.min(100, goal.thisWeek * 100 / goal.target) + '%' : '0%', background: goal.thisWeek >= goal.target && goal.target > 0 ? '#3c8a3c' : '#3267cd'}"></span></span>
        </template>
        <form v-else class="goal-edit" @submit.prevent="saveGoal">
          <input v-model.number="goalDraft" type="number" min="0" max="100" aria-label="每周目标 AC 数" /><span class="muted">道/周</span>
          <button class="button secondary" type="submit" :disabled="busy">保存</button><button class="text-link" type="button" @click="goalEditing = false">取消</button>
        </form>
        <div class="activity-bars goal-weeks"><div v-for="w in goal.weeks" :key="w.weekStart" :title="`${w.weekStart} 那周：${w.accepted} 道`"><i :style="{height: Math.max(3, w.accepted / weeklyMax * 40) + 'px'}" :class="{accepted: w.accepted >= goal.target && goal.target > 0}"></i><small>{{ w.weekStart.slice(5) }}</small></div></div>
        <p class="muted">近 8 周（周一为界），亮色 = 达标周。</p>
      </section>
      <section class="work-panel">
        <div class="section-toolbar"><h3><BarChart3 :size="15" /> 难度分布</h3><span class="muted">按已解决的题目</span></div>
        <div v-for="b in difficulty" :key="b.label" class="stat-row">
          <span class="stat-label">{{ b.label }}</span>
          <span class="stat-bar"><span class="stat-fill" :style="{width: b.count * 100 / difficultyMax + '%', background: b.color}"></span></span>
          <b class="stat-count" :style="{color: b.color}">{{ b.count }}</b>
        </div>
      </section>
      <section class="work-panel">
        <div class="section-toolbar"><h3><Activity :size="15" /> 判定构成</h3><span class="muted">{{ rangeLabel }}</span></div>
        <div v-for="[status, count] in verdicts" :key="status" class="stat-row">
          <span class="stat-label"><span class="verdict" :class="status==='AC'?'success':status==='CE'||status==='Judge Error'?'pending':'failed'">{{ status }}</span> {{ statusLabel(status) }}</span>
          <span class="stat-bar"><span class="stat-fill" :style="{width: count * 100 / verdictMax + '%', background: status==='AC' ? '#3c8a3c' : '#b3573a'}"></span></span>
          <b class="stat-count">{{ count }}</b>
        </div>
        <p v-if="!verdicts.length" class="muted empty-small">该时间范围内还没有提交。</p>
      </section>
    </div>
    <section class="work-panel stats-wide">
      <div class="section-toolbar"><h3><TrendingUp :size="15" /> AC 难度成长曲线</h3><span v-if="curveSpan" class="muted">{{ curveSpan.min }} → {{ curveSpan.max }} · {{ (data?.ratingTimeline ?? []).length }} 题首次 AC</span></div>
      <svg v-if="curve.length" class="curve-svg" viewBox="0 0 640 120" preserveAspectRatio="none" role="img" aria-label="AC 难度成长曲线">
        <polyline :points="curve.map(p => p.x + ',' + p.y).join(' ')" fill="none" stroke="#3267cd" stroke-width="2" />
        <circle v-for="(p, i) in curve" :key="i" :cx="p.x" :cy="p.y" r="2.5" :fill="ratingColor(p.rating)" />
      </svg>
      <p v-else class="muted empty-small">还没有 AC 记录，做出第一题后曲线会出现。</p>
      <p v-if="curve.length" class="muted curve-axis"><span>{{ new Date(curveStart).toLocaleDateString('zh-CN') }}</span><span>难度 rating</span><span>{{ new Date(curveEnd).toLocaleDateString('zh-CN') }}</span></p>
    </section>
    <section class="work-panel stats-wide">
      <div class="section-toolbar"><h3><Flame :size="15" /> 年度热力图</h3><span class="muted">最近 365 天 · 亮色 = 当天有 AC</span></div>
      <div class="heatmap"><div v-for="(col, ci) in heat" :key="ci" class="heat-col">
        <span v-for="cell in col" :key="cell.date" class="heat-cell" :class="heatClass(cell)" :title="cell.date + (cell.submissions ? ' · ' + cell.submissions + ' 次提交' + (cell.accepted ? '，' + cell.accepted + ' AC' : '') : '')"></span>
      </div></div>
    </section>
    <div class="stats-grid">
      <section class="work-panel">
        <div class="section-toolbar"><h3><TrendingUp :size="15" /> 月度节奏</h3><span class="muted">最近 12 个月</span></div>
        <div class="activity-bars stats-month-bars">
          <div v-for="m in (data?.monthly ?? [])" :key="m.month" :title="`${m.month}：${m.submissions} 次提交，${m.accepted} 次 AC`">
            <i :style="{height: Math.max(3, m.submissions / monthlyMax * 64) + 'px'}" :class="{accepted: m.accepted > 0}"></i>
            <small>{{ m.month.slice(2) }}</small>
          </div>
        </div>
        <p class="muted">柱高为提交量，亮色表示当月有 AC。</p>
      </section>
      <section class="work-panel">
        <div class="section-toolbar"><h3><Target :size="15" /> 技能树分组覆盖</h3><span class="muted">点亮知识点 / 总数</span></div>
        <div v-for="g in groupCoverage" :key="g.name" class="stat-row">
          <span class="stat-label">{{ g.icon }} {{ g.name }}</span>
          <span class="stat-bar"><span class="stat-fill" :style="{width: g.lit * 100 / Math.max(1, g.total) + '%', background: g.color}"></span></span>
          <b class="stat-count">{{ g.lit }}/{{ g.total }}</b>
        </div>
      </section>
    </div>
    <p v-if="!data && busy" class="muted empty-small"><RefreshCw :size="14" class="spin" /> 正在载入统计…</p>
  </div>
</template>

<style scoped>
.stats-cards { display: grid; grid-template-columns: repeat(auto-fit, minmax(180px, 1fr)); gap: 14px; margin-top: 14px; }
.stat-card { display: flex; flex-direction: column; gap: 4px; padding: 16px 18px; }
.stat-card b { font-size: 24px; }
.stat-card span { color: #829087; font-size: 12px; }
.stat-level b { font-size: 20px; }
.stats-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(320px, 1fr)); gap: 14px; margin-top: 14px; }
.stats-wide { margin-top: 14px; }
.stats-grid .work-panel, .stats-wide { padding: 16px 18px; }
.stat-row { display: flex; align-items: center; gap: 10px; padding: 7px 0; }
.stat-label { width: 150px; flex: none; font-size: 13px; color: #63705f; display: flex; align-items: center; gap: 6px; }
.stat-bar { flex: 1; height: 10px; border-radius: 5px; background: #eef2e8; overflow: hidden; }
.stat-fill { display: block; height: 100%; border-radius: 5px; }
.stat-count { width: 60px; text-align: right; }
.goal-line { margin: 6px 0; }
.goal-edit { display: flex; align-items: center; gap: 8px; }
.goal-weeks i { min-width: 20px; }
.range-tabs button { padding: 5px 10px; font-size: 13px; }
.curve-svg { width: 100%; height: 120px; }
.curve-axis { display: flex; justify-content: space-between; margin-top: 4px; }
.heatmap { display: flex; gap: 3px; overflow-x: auto; padding-bottom: 4px; }
.heat-col { display: flex; flex-direction: column; gap: 3px; }
.heat-cell { width: 11px; height: 11px; border-radius: 3px; background: #eef2e8; }
.heat-cell.submitted { background: #9dbf86; }
.heat-cell.accepted { background: #3c8a3c; }
</style>
