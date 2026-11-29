<script setup lang="ts">
// 算法学习技能树：分类侧栏 + 知识点卡片流 + 前置跳转 + 学习路径弹窗。
// 掌握判定：知识点下任一题目 AC（solvedIds）即点亮；题数/通过数来自题库 tags ↔ 知识点名对齐。
// 「练习」按钮跳到题库并按知识点标签过滤，由 OjPage 处理跳转。
import { computed, ref, watch } from 'vue';
import { Search, Route, GraduationCap, X, ChevronRight, BookOpen, Dumbbell } from 'lucide-vue-next';
import { skillGroups, skillNodes, learningPath, isLocked, nodeStats, nodeTag, skillNodeByTag } from '../domain/skillTree';
import { useModalAccessibility } from '../composables/useModalAccessibility';

const props = defineProps<{ problems?: { id: string; tags?: string[] }[]; solvedIds?: readonly string[]; focus?: string; loading?: boolean }>();
const emit = defineEmits<{ practice: [tag: string] }>();

// 学习路径弹窗独立计数：纳入焦点圈闭与 ESC 关闭（OjPage 的计数不含本组件）。
const pathFor = ref<{ id: string; name: string }>();
useModalAccessibility(computed(() => (pathFor.value ? 1 : 0)), () => { pathFor.value = undefined; });

const activeGroup = ref(skillGroups[0]!.id);
const keyword = ref('');
const highlightId = ref('');           // 从前置 chip 跳转时高亮的目标知识点

const totalNodes = computed(() => skillNodes.size);
const currentGroup = computed(() => skillGroups.find(g => g.id === activeGroup.value) ?? skillGroups[0]!);
// 搜索跨分类过滤：有关键词时展示所有分类中命中的知识点。
const filteredGroups = computed(() => {
  const kw = keyword.value.trim().toLowerCase();
  return skillGroups
    .map(g => ({ ...g, nodes: g.nodes.filter(n => !kw || n.name.toLowerCase().includes(kw) || n.intro.toLowerCase().includes(kw)) }))
    .filter(g => g.nodes.length);
});
const shownGroups = computed(() => keyword.value.trim() ? filteredGroups.value : [currentGroup.value]);
const groupOf = (id: string) => skillGroups.find(g => g.nodes.some(n => n.id === id));

// 知识点 ↔ 题目统计与掌握状态（题库为空时全部显示「可学习」，锁定语义不生效）。
const stats = computed(() => nodeStats(props.problems ?? [], props.solvedIds ?? []));
const mastery = computed(() => new Set([...stats.value].filter(([, s]) => s.solved > 0).map(([id]) => id)));
const masteryActive = computed(() => mastery.value.size > 0);
const masteredCount = computed(() => mastery.value.size);
const totalProblems = computed(() => [...stats.value.values()].reduce((a, s) => a + s.total, 0));
const stateOf = (nodeId: string, prereq: string[]) =>
  masteryActive.value ? (mastery.value.has(nodeId) ? 'mastered' : prereq.some(p => !mastery.value.has(p)) ? 'locked' : 'learnable') : 'learnable';
function practice(id: string) {
  const node = skillNodes.get(id);
  if (node && (stats.value.get(id)?.total ?? 0) > 0) emit('practice', nodeTag(node.name));
}
function jumpTo(id: string) {
  keyword.value = '';
  const g = groupOf(id);
  if (g) activeGroup.value = g.id;
  highlightId.value = id;
  const smooth = !window.matchMedia('(prefers-reduced-motion: reduce)').matches;
  requestAnimationFrame(() => document.getElementById('skill-' + id)?.scrollIntoView({ behavior: smooth ? 'smooth' : 'auto', block: 'center' }));
}
// 外部联动入口：题库标签 / AC 结果面板携带知识点标签跳进来，直接定位到对应知识点卡片。
// immediate：openSkill 在组件挂载前就设置好 focus（组件随导航才创建），挂载时立即应用；
// 放在 jumpTo/状态声明之后，避免 immediate 回调踩到声明前的 TDZ。
watch(() => props.focus, tag => {
  if (!tag) return;
  const node = skillNodeByTag(tag);
  if (node) jumpTo(node.id);
}, { immediate: true });
function showPath(id: string, name: string) { pathFor.value = { id, name }; }
const pathNodes = computed(() => pathFor.value ? learningPath(pathFor.value.id).map(id => skillNodes.get(id)!).filter(Boolean) : []);
</script>

<template>
  <div class="skills-page">
    <div class="page-heading"><div><div class="eyebrow">SKILL TREE</div><h1>算法学习技能树</h1><p class="muted">{{ totalNodes }} 个知识点 · 已挂 {{ totalProblems }} 道练习题 · 做过该知识点下的任意一题即点亮掌握。点击「学习路径」查看完整前置链。</p></div><div class="heading-actions"><div class="search-box"><Search :size="15" /><input v-model="keyword" autocomplete="off" placeholder="搜索知识点…" aria-label="搜索知识点" /></div></div></div>
    <div class="skills-layout">
      <aside class="skills-side">
        <button v-for="g in skillGroups" :key="g.id" class="skill-group-btn" :class="{selected: !keyword.trim() && g.id === activeGroup}" @click="activeGroup = g.id; keyword = ''">
          <span class="skill-group-icon" :style="{background: g.color + '18', color: g.color}">{{ g.icon }}</span>
          <span class="skill-group-name">{{ g.name }}</span>
          <span class="muted">{{ g.nodes.length }}</span>
        </button>
        <div class="skills-progress"><GraduationCap :size="15" /><span>已掌握 {{ masteredCount }} / {{ totalNodes }}</span></div>
      </aside>
      <section class="skills-main">
        <section v-for="g in shownGroups" :key="g.id" class="skill-category">
          <div class="skill-category-head"><h2><span :style="{color: g.color}">{{ g.icon }}</span> {{ g.name }}</h2><p class="muted">{{ g.blurb }}</p></div>
          <div class="skill-cards">
            <article v-for="node in g.nodes" :id="'skill-' + node.id" :key="node.id" class="skill-card" :class="{highlight: highlightId === node.id, locked: stateOf(node.id, node.prereq) === 'locked'}">
              <div class="skill-card-head">
                <h3>{{ node.name }}</h3>
                <span class="skill-state" :class="{'skill-state-mastered': stateOf(node.id, node.prereq) === 'mastered'}">{{ stateOf(node.id, node.prereq) === 'mastered' ? '✓ 已掌握' : stateOf(node.id, node.prereq) === 'locked' ? '🔒 未解锁' : '可学习' }}</span>
              </div>
              <p class="skill-intro">{{ node.intro }}</p>
              <div v-if="node.prereq.length" class="skill-prereq">
                <span class="muted">前置：</span>
                <button v-for="p in node.prereq" :key="p" class="skill-chip" @click="jumpTo(p)">{{ skillNodes.get(p)?.name ?? p }}<ChevronRight :size="12" /></button>
              </div>
              <div v-else class="skill-prereq"><span class="muted">无前置，可直接开始</span></div>
              <div class="skill-card-foot">
                <span class="muted skill-count" v-if="loading">题目加载中…</span>
                <span class="muted skill-count" v-else-if="(stats.get(node.id)?.total ?? 0) > 0">练习题 {{ stats.get(node.id)!.total }} 道 · 已通过 {{ stats.get(node.id)!.solved }}</span>
                <span class="muted skill-count" v-else>暂无练习题</span>
                <button v-if="(stats.get(node.id)?.total ?? 0) > 0" class="button secondary skill-path-btn" @click="practice(node.id)"><Dumbbell :size="14" />去做题</button>
                <button class="button secondary skill-path-btn" @click="showPath(node.id, node.name)"><Route :size="14" />学习路径</button>
              </div>
            </article>
          </div>
        </section>
        <div v-if="!shownGroups.length" class="empty-state">没有匹配的知识点。</div>
      </section>
    </div>

    <div v-if="pathFor" class="modal-backdrop"><section class="modal small-modal" role="dialog" aria-modal="true" aria-label="学习路径"><header class="modal-header"><div><span class="eyebrow">LEARNING PATH</span><h2>学习路径 · {{ pathFor.name }}</h2></div><button class="icon-btn" aria-label="关闭学习路径" @click="pathFor=undefined"><X :size="20" /></button></header><div class="modal-body">
      <p class="muted">按依赖顺序从基础学到目标，共 {{ pathNodes.length }} 步（含目标本身）。建议每一步都先看说明、再练对应题目。</p>
      <ol class="path-list">
        <li v-for="(n, i) in pathNodes" :key="n.id" class="path-step" :class="{goal: i === pathNodes.length - 1}">
          <span class="path-index">{{ i + 1 }}</span>
          <span class="path-main"><b>{{ n.name }}</b><small class="muted">{{ n.intro }}</small></span>
          <span class="muted">{{ (stats.get(n.id)?.total ?? 0) > 0 ? `${stats.get(n.id)!.solved}/${stats.get(n.id)!.total} 通过` : '暂无练习题' }}</span>
        </li>
      </ol>
    </div><footer class="modal-footer"><span class="muted"><BookOpen :size="13" /> 按顺序学习；每一步可点击卡片上的「去做题」进入对应练习。</span><button class="button primary" @click="pathFor=undefined">完成</button></footer></section></div>
  </div>
</template>
