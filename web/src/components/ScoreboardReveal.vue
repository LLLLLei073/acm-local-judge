<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue';
import { ArrowDown, ArrowUp, Minus, Play, Pause, X } from 'lucide-vue-next';
import { revealSequence, type RevealMove, type RevealRow } from '../domain/reveal';

const props = defineProps<{ frozenRows: RevealRow[]; finalRows: RevealRow[] }>();
const emit = defineEmits<{ (e: 'close'): void }>();

// props 在模态打开期间不变，序列一次性计算。
const { moves, frames } = revealSequence(props.frozenRows, props.finalRows);
const cursor = ref(0); // frames 游标：0 = 初始冻结榜
const playing = ref(false);
let timer: number | undefined;

const currentMove = computed<RevealMove | null>(() => frames[cursor.value]?.move ?? null);
const order = computed(() => frames[Math.min(cursor.value, frames.length - 1)]?.order ?? []);
const rowByUser = computed(() => new Map(props.finalRows.map(r => [r.userId, r])));
const done = computed(() => cursor.value >= frames.length - 1);

function next() {
  if (cursor.value < frames.length - 1) cursor.value++;
  stopPlay();
}
function play() {
  if (done.value) cursor.value = 0;
  playing.value = true;
  timer = window.setInterval(() => {
    if (cursor.value >= frames.length - 1) { stopPlay(); return; }
    cursor.value++;
  }, 1600);
}
function stopPlay() { playing.value = false; if (timer) { window.clearInterval(timer); timer = undefined; } }
onBeforeUnmount(stopPlay);
</script>
<template>
  <div class="modal-backdrop"><section class="modal reveal-modal" role="dialog" aria-modal="true" aria-label="滚榜">
    <header class="modal-header"><div><span class="eyebrow">AWARD CEREMONY</span><h2>滚榜 · 揭晓排名</h2></div><button class="icon-btn" aria-label="关闭滚榜" @click="emit('close')"><X :size="20" /></button></header>
    <div class="modal-body">
      <div class="reveal-status">
        <template v-if="currentMove">
          <span class="reveal-move"><b>{{ currentMove.name }}</b>
            <span class="muted"><ArrowDown :size="14" />第 {{ currentMove.from }} 位</span>
            <span :class="currentMove.to < currentMove.from ? 'success-text' : 'muted'"><ArrowUp v-if="currentMove.to < currentMove.from" :size="14" /><Minus v-else :size="14" />第 {{ currentMove.to }} 位</span>
            <span v-if="currentMove.gained" class="success-text">封榜后新解 {{ currentMove.gained }} 题</span>
          </span>
          <span class="muted">第 {{ cursor }} / {{ moves.length }} 步</span>
        </template>
        <template v-else><span class="muted">初始榜单（封榜时排名）——点击「下一个」或「自动播放」逐队揭晓</span></template>
      </div>
      <TransitionGroup name="reveal" tag="ol" class="reveal-list">
        <li v-for="(userId, index) in order" :key="userId" class="reveal-row" :class="{ moving: currentMove?.userId === userId }">
          <b class="reveal-rank">{{ index + 1 }}</b>
          <span class="reveal-name">{{ rowByUser.get(userId)?.name || '已匿名' }}</span>
          <span class="muted">{{ rowByUser.get(userId)?.solved }} 题 / 罚时 {{ rowByUser.get(userId)?.penalty }}</span>
          <span v-if="currentMove?.userId === userId && currentMove.to < currentMove.from" class="rise-badge">↑ 上升</span>
        </li>
      </TransitionGroup>
    </div>
    <footer class="modal-footer">
      <button class="button secondary" :disabled="cursor === 0" @click="cursor--; stopPlay()">上一步</button>
      <button v-if="!playing" class="button primary" @click="play"><Play :size="15" />{{ done ? '重新播放' : '自动播放' }}</button>
      <button v-else class="button secondary" @click="stopPlay"><Pause :size="15" />暂停</button>
      <button class="button secondary" :disabled="done" @click="next()">下一个<ArrowUp :size="14" /></button>
      <span class="muted">{{ done ? '揭榜完成：最终排名如上' : `剩余 ${moves.length - cursor} 队待揭晓` }}</span>
      <button class="button secondary" @click="emit('close')">关闭</button>
    </footer>
  </section></div>
</template>
