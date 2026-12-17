<script setup lang="ts">
// 活动中心：每日一题 + 打卡日历 + 里程碑进度 + 荣誉目录一览。数据由 GET /api/activities 一次取全。
// 今日训练推荐：父组件传入题库与掌握数据，由 trainingPlan 纯函数在本地计算（同一天同一结果）。
import { computed, onMounted, ref } from 'vue';
import { CalendarDays, Flame, Target, Award, Play, RefreshCw, Medal, Compass } from 'lucide-vue-next';
import { api, features } from '../client';
import { modeInfo, ratingColor, type ActivityData, type ProblemSummary } from '../types';
import { trainingPlan, type PlanPick } from '../domain/trainingPlan';
import { siteDate, siteDay } from '../domain/siteClock';
const props = defineProps<{ problems?: Pick<ProblemSummary, 'id' | 'title' | 'rating' | 'tags'>[]; solvedIds?: string[]; reviewDueProblemId?: string }>();
const emit = defineEmits<{ (e: 'open-problem', id: string): void }>();
const data = ref<ActivityData>(), busy = ref(false), error = ref('');
async function load() {
  busy.value = true;
  try { data.value = await api<ActivityData>('/activities'); } catch (e) { error.value = e instanceof Error ? e.message : String(e); } finally { busy.value = false; }
}
onMounted(load);
const picks = computed<PlanPick[]>(() => props.problems?.length
  ? trainingPlan({ problems: props.problems, solvedIds: props.solvedIds ?? [], reviewProblemId: props.reviewDueProblemId, date: siteDate(new Date(), features.value.tzOffsetMinutes) })
  : []);
// 打卡日历：与 activity 端点同为站点时区的自然日（偏移量来自 /api/features），取最近 30 天升序。
const days = computed(() => {
  const out: { date: string; label: number }[] = [];
  for (let i = 29; i >= 0; i--) out.push(siteDay(new Date(), i, features.value.tzOffsetMinutes));
  return out;
});
const dayMap = computed(() => new Map((data.value?.activeDays ?? []).map(d => [d.date, d])));
const dayClass = (date: string) => { const d = dayMap.value.get(date); return !d || !d.submissions ? 'none' : d.accepted ? 'accepted' : 'submitted'; };
const statusText = (s: string) => ({ AC: '已完成', attempted: '今日已尝试', '': '未开始' } as Record<string, string>)[s] ?? s;
</script>

<template>
  <div class="activity-center">
    <div class="page-heading"><div><div class="eyebrow">ACTIVITY CENTER</div><h1>活动中心</h1><p class="muted">每日一题、连续打卡、里程碑与荣誉——把每一次 AC 变成看得见的成长。</p></div><button class="button secondary" :disabled="busy" @click="load"><RefreshCw :size="15" />刷新</button></div>
    <div v-if="error" class="alert" role="alert">{{ error }}</div>
    <div v-if="data" class="activity-grid">
      <section class="work-panel activity-daily">
        <div class="section-toolbar"><h3><CalendarDays :size="16" /> 今日一题 · {{ data.daily?.date }}</h3><span v-if="data.daily?.manual" class="chip">手动指定</span><span v-else class="chip">自动轮换</span></div>
        <template v-if="data.daily">
          <p class="activity-problem-title"><strong>{{ data.daily.title }}</strong>
            <span class="rating-chip" :style="{color:ratingColor(data.daily.rating),borderColor:ratingColor(data.daily.rating)}">{{ data.daily.rating || '未评级' }}</span>
            <span class="mode-badge" :style="{color:modeInfo(data.daily.mode).color,background:modeInfo(data.daily.mode).color+'12'}">{{ modeInfo(data.daily.mode).label }}</span>
          </p>
          <div class="activity-daily-actions">
            <span class="verdict" :class="data.daily.myStatus === 'AC' ? 'success' : data.daily.myStatus ? 'pending' : ''">{{ statusText(data.daily.myStatus) }}</span>
            <button class="button primary" @click="emit('open-problem', data.daily.problemId)"><Play :size="14" />去做题</button>
          </div>
          <p class="muted">每天一题，当天完成不计贡献值，但会计入连续打卡。</p>
        </template>
        <p v-else class="muted">题库中还没有已发布的题目，暂时无法生成每日一题。</p>
      </section>
      <section v-if="picks.length" class="work-panel activity-plan">
        <div class="section-toolbar"><h3><Compass :size="16" /> 今日训练推荐</h3><span class="chip">按技能树薄弱点</span></div>
        <div v-for="pick in picks" :key="pick.kind + pick.problemId" class="plan-row">
          <span class="chip" :class="{'plan-review': pick.kind==='review'}">{{ pick.kind==='review' ? '复习' : '新学' }}</span>
          <button class="plan-title" @click="emit('open-problem', pick.problemId)"><strong>{{ pick.title }}</strong><small class="muted">{{ pick.reason }}</small></button>
          <button class="button secondary" @click="emit('open-problem', pick.problemId)"><Play :size="14" />去做题</button>
        </div>
        <p class="muted">同一天推荐保持不变；知识点任一题 AC 即点亮，前置点亮后解锁后续。</p>
      </section>
      <section class="work-panel activity-streak">
        <div class="section-toolbar"><h3><Flame :size="16" /> 连续打卡</h3><span class="streak-count" :class="{lit: data.streak > 0}">🔥 {{ data.streak }} 天</span></div>
        <div class="calendar-grid">
          <span v-for="d in days" :key="d.date" class="calendar-cell" :class="dayClass(d.date)" :title="d.date + (dayMap.get(d.date)?.submissions ? ' · ' + dayMap.get(d.date)!.submissions + ' 次提交' : '')">{{ d.label }}</span>
        </div>
        <p class="muted">最近 30 天：<b>{{ (data.activeDays ?? []).filter(d => d.submissions > 0).length }}</b> 天有提交 · 连续 7/30/100 天可获打卡勋章。</p>
      </section>
      <section class="work-panel activity-milestones">
        <div class="section-toolbar"><h3><Target :size="16" /> 里程碑</h3></div>
        <div v-for="m in data.milestones" :key="m.name" class="milestone-row">
          <span class="milestone-name">{{ m.icon }} {{ m.name }}</span>
          <span class="milestone-bar"><span class="milestone-fill" :style="{width: Math.min(100, m.current * 100 / m.target) + '%', background: m.color}"></span></span>
          <span class="muted milestone-count">{{ m.current }} / {{ m.target }} <span v-if="m.earned" class="success-text">✓</span></span>
        </div>
      </section>
      <section class="work-panel activity-catalog">
        <div class="section-toolbar"><h3><Award :size="16" /> 荣誉目录</h3><span class="muted">已获 {{ data.catalog.filter(c => c.earned).length }} / {{ data.catalog.length }}</span></div>
        <div class="catalog-grid">
          <span v-for="c in data.catalog" :key="c.id" class="medal-item" :class="{earned: c.earned}" :style="{color: c.earned ? c.color : undefined, borderColor: (c.earned ? c.color : '#9aa5b1') + '55'}" :title="c.description">
            <span class="medal-icon">{{ c.icon }}</span><span>{{ c.name }}</span><small v-if="c.earnedCount > 1" class="muted">×{{ c.earnedCount }}</small>
          </span>
        </div>
        <p v-if="!data.catalog.length" class="muted">还没有荣誉目录。<Medal :size="13" /></p>
      </section>
    </div>
    <p v-else-if="busy" class="muted empty-small">正在载入活动数据…</p>
  </div>
</template>
<style scoped>
.plan-row { display: flex; align-items: center; gap: 10px; padding: 8px 0; }
.plan-title { flex: 1; min-width: 0; text-align: left; background: none; border: none; color: inherit; cursor: pointer; display: flex; flex-direction: column; gap: 2px; padding: 0; }
.plan-title strong:hover { text-decoration: underline; }
.plan-review { color: #d97a1a; border-color: #d97a1a55; }
</style>
