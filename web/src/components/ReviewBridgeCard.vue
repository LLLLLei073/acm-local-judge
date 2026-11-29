<script setup lang="ts">
// 回解联动卡：本地自动探测状态 + 今日计划视图 + 手动立即同步。
// 功能分散原则：复习调度在回解，这里只呈现「今天做哪些题」并跳题；回解题不进 AcM 错题本。
import { onMounted, ref } from 'vue';
import { ExternalLink, Link2, Play, PlugZap, RefreshCw } from 'lucide-vue-next';
import { api } from '../client';
import { ratingColor, type BridgePlanView, type BridgeStatus } from '../types';
const emit = defineEmits<{ (e: 'open-problem', id: string): void; (e: 'open-lists'): void; (e: 'synced'): void }>();
const status = ref<BridgeStatus>(), plan = ref<BridgePlanView>(), busy = ref(false), error = ref('');
const kindLabel = (k: string) => ({ due: '到期复习', pending: '待重做', reflection: '待复盘', evaluation: '待评价', new: '新题' } as Record<string, string>)[k] ?? k;
async function load() {
  busy.value = true; error.value = '';
  try {
    status.value = await api<BridgeStatus>('/review-bridge/status');
    plan.value = status.value.configured ? await api<BridgePlanView>('/review-bridge/plan').catch(() => undefined) : undefined;
  } catch (e) { error.value = e instanceof Error ? e.message : String(e); } finally { busy.value = false; }
}
onMounted(load);
async function syncNow() {
  busy.value = true; error.value = '';
  try {
    const r = await api<{ result: string }>('/review-bridge/sync', { method: 'POST', body: JSON.stringify({}) });
    if (r.result === 'synced') { await load(); emit('synced'); }
    else if (r.result === 'already-synced') { await load(); }
    else if (r.result === 'unreachable') error.value = '回解未运行：请先启动回解（本地版默认 3210 端口），启动后约一分钟内自动连接';
    else if (r.result === 'not-configured') error.value = '未配置回解桥地址：管理端「运行环境」里填写';
  } catch (e) { error.value = e instanceof Error ? e.message : String(e); } finally { busy.value = false; }
}
</script>

<template>
  <section v-if="status?.configured" class="work-panel bridge-card">
    <div class="section-toolbar">
      <h3><Link2 :size="15" /> 回解联动</h3>
      <span class="chip" :class="status.connected ? 'bridge-on' : 'bridge-off'">{{ status.connected ? '已连接' : '未运行' }}</span>
      <span class="push"></span>
      <button class="button secondary" :disabled="busy" @click="syncNow"><PlugZap :size="14" />立即同步</button>
      <button class="button secondary" @click="emit('open-lists')">打开题单</button>
      <button class="icon-btn" aria-label="刷新回解状态" @click="load"><RefreshCw :size="14" /></button>
    </div>
    <p class="muted bridge-note">
      <template v-if="status.connected && plan?.items.length">今日计划（{{ plan.date }}）· 可练 {{ plan.items.filter(i => i.problemId).length }} 项 · 上次同步 {{ status.lastSyncAt ? new Date(status.lastSyncAt).toLocaleTimeString('zh-CN') : '—' }}</template>
      <template v-else-if="status.connected">已连接回解，等待每日计划数据。</template>
      <template v-else>回解未运行（{{ status.lastCheckAt ? '上次检查 ' + new Date(status.lastCheckAt).toLocaleTimeString('zh-CN') : '尚未检查' }}），启动后约一分钟内自动连接并同步每日计划。</template>
    </p>
    <div v-if="error" class="alert" role="alert">{{ error }}</div>
    <div v-if="plan?.items.length" class="bridge-items">
      <div v-for="item in plan.items" :key="item.key + item.kind" class="bridge-item">
        <span class="chip">{{ kindLabel(item.kind) }}</span>
        <template v-if="item.problemId">
          <button class="bridge-item-title" @click="emit('open-problem', item.problemId)"><strong>{{ item.name }}</strong><small class="muted">{{ item.reason || (item.completed ? '今日已完成' : item.attempted ? '已尝试未完成' : '') }}</small></button>
          <b class="rating-cell" :style="{color: ratingColor(item.rating)}">{{ item.rating || '—' }}</b>
          <button class="button secondary" @click="emit('open-problem', item.problemId)"><Play :size="13" />去做题</button>
        </template>
        <template v-else>
          <span class="bridge-item-title"><strong>{{ item.name }}</strong><small class="muted">{{ item.importable ? '待同步导入' : '非 CF 题，回解侧处理' }}</small></span>
          <b class="rating-cell" :style="{color: ratingColor(item.rating)}">{{ item.rating || '—' }}</b>
          <a v-if="item.url" class="button secondary" :href="item.url" target="_blank" rel="noreferrer"><ExternalLink :size="13" />原题</a>
        </template>
      </div>
    </div>
  </section>
</template>

<style scoped>
.bridge-card { margin-bottom: 14px; }
.bridge-note { margin: 6px 0 0; }
.bridge-items { margin-top: 8px; }
.bridge-item { display: flex; align-items: center; gap: 12px; padding: 8px 0; border-top: 1px solid #e6ebe2; }
.bridge-item:first-child { border-top: none; }
.bridge-item-title { flex: 1; min-width: 200px; text-align: left; background: none; border: none; color: inherit; cursor: pointer; display: flex; flex-direction: column; gap: 2px; padding: 0; }
span.bridge-item-title { cursor: default; }
.bridge-item-title strong:hover { text-decoration: underline; }
.bridge-on { color: #3c8a3c; border-color: #3c8a3c55; }
.bridge-off { color: #b3573a; border-color: #b3573a55; }
</style>
