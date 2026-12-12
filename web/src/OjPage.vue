<script setup lang="ts">
import { computed, defineAsyncComponent, onMounted, onBeforeUnmount, ref, watch } from 'vue';
import { Search, ChevronRight, ChevronLeft, Code2, BookOpen, History, Check, X, Terminal, ArrowUpRight, RefreshCw, Play, Square, Upload, Layers, AlertCircle, ChevronDown, Trophy, Filter, Medal, Settings, LogOut, Clock, Copy, BarChart3, Users, MessageSquare, Send, Download, CalendarDays, Bell, GraduationCap, NotebookPen, Sparkles, Bot, ListChecks, Plus, Link2, Timer, GitCompare, Globe } from 'lucide-vue-next';
import { skillNodeByTag } from './domain/skillTree';
import { CodeEditor as AsyncCodeEditor } from './components/AsyncEditor';
import { marked } from 'marked';
import DOMPurify from 'dompurify';
import { normalizeMathDelimiters } from './domain/mathText';
import { appendRecap } from './domain/aiTutor';
import { bruteAssessment } from './domain/judge-tools';
import { aiReady, completeText, loadAiConfig, saveAiConfig, fetchModels, testConnection, type AiConfig } from './ai';
import { api, currentUser, needsAuth, needsToken, loadMe, loadFeatures, features, registerUser, userLogin, userLogout, myHonors, myWarnings } from './client';
import { modes, modeInfo, statusLabel, active, blankProblem, cfRankColor, ratingColor, phaseLabel, siteTier, type Problem, type ProblemSummary, type Submission, type Result, type UserInfo, type LeaderboardEntry, type SiteLeaderboardEntry, type ContestInfo, type ContestDetail, type StandingsData, type StandingsCell, type ClarificationView, type ClarificationCommentView, type ContestKind, type UserHonorRow, type NotificationItem, type ReviewData, type ReviewItemView, type NoteView, type ListInfo, type MockInfo, type MockSummary, type CfHistoryData, type CfContestPreview, type CfContestPreviewProblem } from './types';
import { kindLabel } from './types';
import JudgeResult from './components/JudgeResult.vue';
import CaseInspector from './components/CaseInspector.vue';
import PublicFlowPreview from './components/PublicFlowPreview.vue';
import TrainingOverview from './components/TrainingOverview.vue';
import ActivityCenter from './components/ActivityCenter.vue';
import SkillTree from './components/SkillTree.vue';
import ScoreboardReveal from './components/ScoreboardReveal.vue';
import ReviewNotebook from './components/ReviewNotebook.vue';
import StatsDashboard from './components/StatsDashboard.vue';
import AiTutorPanel from './components/AiTutorPanel.vue';
import ProblemLists from './components/ProblemLists.vue';
import ReviewBridgeCard from './components/ReviewBridgeCard.vue';
import { vMath } from './composables/mathRender';
import EnvironmentStatus from './components/EnvironmentStatus.vue';
import { draftKey, saveLocal } from './domain/workbench';
import type { TrainingData } from './types';
import type { SubmissionContext } from './types';
import { useSubmissionFeed } from './composables/useSubmissionFeed';
import { useModalAccessibility } from './composables/useModalAccessibility';
const CodeEditor = AsyncCodeEditor;

// 选手 OJ 端：题库（CF 式紧凑表格）/ 比赛 / 排行榜 / 提交 / 结果。全站需注册登录；管理功能在独立的 /admin。
const problems = ref<ProblemSummary[]>([]), selected = ref<Problem>(), search = ref('');
const filter = ref('all'), contestFilter = ref('all'), statusFilter = ref('all'), tagFilter = ref('all');
const contestKindFilter = ref('all');
const source = ref('// C++23\n#include <bits/stdc++.h>\nusing namespace std;\n\nint main() {\n    ios::sync_with_stdio(false);\n    cin.tie(nullptr);\n\n    return 0;\n}\n');
const tab = ref('statement'), history = ref<Submission[]>([]), submission = ref<Submission>(), result = ref<Result>();
const submissionContext=ref<SubmissionContext>();
const busy = ref(false), error = ref(''), notice = ref(''), expanded = ref<string>();
const snapshotSource = ref(''), showSnapshot = ref(false), canViewSource = ref(false);
const training = ref<TrainingData>();
const sortBy = ref('default'), contestPhase = ref('all'), leaderboardSearch = ref('');
const draftSaved = ref('尚未编辑');
const nav = ref<'set' | 'contests' | 'history' | 'leaderboard' | 'activity' | 'skills' | 'stats' | 'review' | 'lists' | 'mock'>('set');
const contests = ref<ContestInfo[]>([]);
const standings = ref<StandingsData>();
// 滚榜：封榜赛结束后可从末位往上逐队揭晓排名变化（frozenRows 来自 standings 响应）。
const revealOpen = ref(false);
// 比赛主页：简介、出题 / 内测人员名单与带编号的题目表（未开赛时题目列表为空）。
const contestHome = ref<ContestDetail>();
// 比赛公告与提问：公告全可见；选手可在进行中提问，看到自己的问答与公开问答。
const contestClarifications = ref<ClarificationView[]>();
const askOpen = ref(false), askBusy = ref(false), askDraft = ref({ problemId: '', question: '' });
const contestDescription = computed(() => DOMPurify.sanitize(marked.parse(normalizeMathDelimiters(contestHome.value?.description || '')) as string));
const renderedEditorial = computed(() => DOMPurify.sanitize(marked.parse(normalizeMathDelimiters(selected.value?.editorial || '')) as string));
// 每秒走动的时钟，给比赛卡片提供「距开赛 / 剩余时间」倒计时。
const nowMs = ref(Date.now());
const copiedSample = ref('');
const environment = ref<{ os: string; memoryMetric: string; workerReady: boolean; parallelism: number; judging: number; queued: number }>();
const { connect, close: closeFeed, connection } = useSubmissionFeed(submission, result, () => { loadHistory().catch(() => {}); loadMyHistory().catch(() => {}); loadTraining().catch(() => {}); loadReview().catch(() => {}); }, submissionContext);
const info = computed(() => selected.value ? modeInfo(selected.value.mode) : modes[0]);
const rendered = computed(() => DOMPurify.sanitize(marked.parse(normalizeMathDelimiters(selected.value?.statement || '')) as string));
const running = computed(() => submission.value && active(submission.value.status));
const latest = computed(() => selected.value ? lastOf.value.get(selected.value.id) : undefined);
const currentCase = computed(() => result.value?.cases.find(c => c.name === expanded.value));
const platformTag = computed(() => environment.value ? environment.value.os.split(' ')[0] : '在线评测');
// 题库状态列只看「我的」最近提交（CF 语义）；未登录的管理员令牌访问则不显示状态。
const myHistory = ref<Submission[]>([]);
async function loadTraining() { training.value = await api('/training'); }
// 回到学习页时刷新掌握数据：提交 AC 后不整页刷新也要能点亮知识点。
watch(nav, v => { if (v === 'skills' && me.value) loadTraining(); });
async function loadMyHistory() { if (me.value) myHistory.value = await api('/submissions?mine=1'); else myHistory.value = []; }
// —— 错题本与复习：数据来自 GET /api/review；到期数进侧栏徽标，提交 AC 后由评测流回调刷新 ——
const review = ref<ReviewData>();
const reviewDue = computed(() => review.value?.due.length ?? 0);
const reviewByProblem = computed(() => { const m = new Map<string, ReviewItemView>(); for (const i of [...(review.value?.due ?? []), ...(review.value?.upcoming ?? [])]) m.set(i.problemId, i); return m; });
const inNotebook = computed(() => !!selected.value && reviewByProblem.value.has(selected.value.id));
async function loadReview() {
  if (!me.value) { review.value = undefined; return; }
  try { review.value = await api<ReviewData>('/review'); } catch { /* 静默：错题本失败不打扰做题主流程 */ }
}
async function addToNotebook() {
  if (!selected.value) return;
  await perform(async () => { await api('/review', { method: 'POST', body: JSON.stringify({ problemId: selected.value!.id }) }); notice.value = '已加入错题本，明天起按间隔复习'; await loadReview(); });
}
async function removeFromNotebook() {
  const item = selected.value ? reviewByProblem.value.get(selected.value.id) : undefined;
  if (!item) return;
  await perform(async () => { await api('/review/' + item.id, { method: 'DELETE' }); notice.value = '已移出错题本'; await loadReview(); });
}
// —— 题目笔记：一人一题一条，Markdown；随题目加载，清空保存即删除 ——
const noteText = ref('');
const renderedNoteHtml = computed(() => DOMPurify.sanitize(marked.parse(normalizeMathDelimiters(noteText.value)) as string));
async function loadNote() {
  if (!selected.value) { noteText.value = ''; return; }
  try { const n = await api<NoteView | null>('/problems/' + selected.value.id + '/note'); noteText.value = n?.body ?? ''; } catch { noteText.value = ''; }
}
async function saveNote() {
  if (!selected.value) return;
  await perform(async () => {
    await api('/problems/' + selected.value!.id + '/note', { method: 'PUT', body: JSON.stringify({ body: noteText.value }) });
    noteText.value = noteText.value.trim();
    notice.value = noteText.value ? '笔记已保存' : '笔记已清空';
  });
}
// —— AI 学习助手：配置与管理端共用 localStorage（acm-ai-*），输入即存；面板按模式挂在工作台 ——
const aiForm = ref<AiConfig>(loadAiConfig());
watch(aiForm, v => saveAiConfig(v), { deep: true });
const aiConfigured = computed(() => aiReady(aiForm.value));
const aiModels = ref<string[]>([]), aiTestNote = ref('');
async function aiLoadModels() { await perform(async () => { aiModels.value = await fetchModels(); notice.value = '已获取 ' + aiModels.value.length + ' 个模型'; }); }
async function aiTest() { await perform(async () => { aiTestNote.value = await testConnection(); notice.value = 'AI 连接成功，当前模型 ' + aiTestNote.value; }); }
const aiHintsOpen = ref(false), aiDiagnosisOpen = ref(false), aiRecapOpen = ref(false);
const aiAttempts = computed(() => selected.value ? myHistory.value.filter(s => s.problemId === selected.value!.id).length : 0);
const aiLastStatus = computed(() => selected.value ? lastOf.value.get(selected.value.id)?.status : undefined);
// 判定摘要：喂给 AI 诊断的失败上下文（总判定 + 未通过点计数 + 首个失败点信息）。
const aiVerdictSummary = computed(() => {
  if (!result.value) return '';
  const failed = result.value.cases.filter(c => c.verdict !== 'AC');
  const first = failed[0];
  return `${result.value.status} · ${failed.length}/${result.value.cases.length} 个测试点未通过${first ? `（首个失败点 ${first.name}：${first.message || first.verdict}）` : ''}`;
});
// —— 题单：工作台「题单」弹窗（勾选加入/移除、就地新建）与独立题单页共用 /api/lists ——
const listPickerOpen = ref(false), myLists = ref<ListInfo[]>([]), listDraft = ref('');
const inList = (l: ListInfo) => !!selected.value && l.problemIds.includes(selected.value.id);
async function openListPicker() {
  listPickerOpen.value = true;
  await perform(async () => { myLists.value = await api<ListInfo[]>('/lists'); });
}
async function toggleList(l: ListInfo) {
  if (!selected.value) return;
  await perform(async () => {
    const adding = !inList(l);
    const ids = adding ? [...l.problemIds, selected.value!.id] : l.problemIds.filter(x => x !== selected.value!.id);
    const updated = await api<ListInfo>('/lists/' + l.id, { method: 'PUT', body: JSON.stringify({ problemIds: ids }) });
    myLists.value = myLists.value.map(x => x.id === updated.id ? updated : x);
    notice.value = (adding ? '已加入题单「' : '已从题单「') + updated.title + (adding ? '」' : '」移除');
  });
}
async function createListAndAdd() {
  if (!selected.value) return;
  await perform(async () => {
    const l = await api<ListInfo>('/lists', { method: 'POST', body: JSON.stringify({ title: (listDraft.value || '我的题单').trim() }) });
    const updated = await api<ListInfo>('/lists/' + l.id, { method: 'PUT', body: JSON.stringify({ problemIds: [selected.value!.id] }) });
    myLists.value.unshift(updated);
    notice.value = '已创建题单「' + updated.title + '」并加入本题';
    listDraft.value = '';
  });
}
// —— 个人模拟赛（VP，赛后总结制）：选题组+定时长 → 计时考场 → 赛后总结（时间线/罚时） ——
const mocks = ref<MockInfo[]>(), mockSummary = ref<MockSummary>();
const mockCreating = ref(false), mockBusy = ref(false);
const mockPicked = ref<string[]>([]), mockDuration = ref(120), mockTitle = ref('');
const mockSearch = ref('');
const mockCandidates = computed(() => problems.value.filter(p => (p.title + p.id).toLowerCase().includes(mockSearch.value.toLowerCase())).slice(0, 8));
async function loadMocks() { mocks.value = await api<MockInfo[]>('/mock-contests').catch(() => []); }
async function createMock() {
  await perform(async () => {
    if (!mockPicked.value.length) throw new Error('请先从题库挑选至少一道题');
    await api('/mock-contests', { method: 'POST', body: JSON.stringify({ title: mockTitle.value.trim(), problemIds: mockPicked.value, durationMinutes: mockDuration.value }) });
    notice.value = '模拟赛开始，计时已启动——加油！';
    mockCreating.value = false; mockPicked.value = []; mockTitle.value = '';
    await loadMocks(); await loadContests(); await loadList();
  });
}
async function abandonMock(m: MockInfo) {
  if (!confirm('放弃这场模拟赛？题目保留在题库，本场记录删除。')) return;
  await perform(async () => { await api('/mock-contests/' + m.id, { method: 'DELETE' }); await loadMocks(); await loadContests(); });
}
// 赛后总结：打开排行榜（单行成绩）+ 拉逐题时间线。
async function openMockSummary(m: MockInfo | { id: string }) {
  await perform(async () => {
    mockSummary.value = await api<MockSummary>('/mock-contests/' + m.id + '/summary');
    await openStandings(m.id);
  });
}
function backFromContestViews() {
  contestHome.value = undefined; standings.value = undefined; mockSummary.value = undefined; discussionHome.value = undefined; selected.value = undefined;
  nav.value = 'mock'; loadMocks();
}
// 模拟赛 AI 复盘：逐题判定时间线喂给 AI 教练，建议存成 mock- 伪题目笔记（错题本笔记页可回看）。
const mockAiBusy = ref(false), mockAiText = ref('');
const renderedMockAi = computed(() => DOMPurify.sanitize(marked.parse(normalizeMathDelimiters(mockAiText.value)) as string));
async function generateMockReview() {
  const ms = mockSummary.value;
  if (!ms || mockAiBusy.value) return;
  mockAiBusy.value = true; mockAiText.value = 'AI 教练复盘生成中…';
  try {
    const facts = [
      `本场 ${ms.durationMinutes} 分钟，通过 ${ms.solved}/${ms.problemCount}，罚时 ${ms.penalty}。`,
      ...ms.perProblem.map(p => p.accepted
        ? `${p.label} ${p.title}（rating ${p.rating || '?'}）：第 ${p.acMinute} 分钟 AC，共 ${p.attempts} 次提交，判定序列 ${p.verdicts.join('→')}`
        : p.attempts
          ? `${p.label} ${p.title}（rating ${p.rating || '?'}）：未通过，${p.attempts} 次提交，判定序列 ${p.verdicts.join('→')}`
          : `${p.label} ${p.title}（rating ${p.rating || '?'}）：未提交`),
    ].join('\n');
    const markdown = await completeText(0.4,
      '你是算法竞赛教练。根据学员一场模拟赛的逐题判定时间线写复盘：先用 2-3 句总评开题节奏与策略（顺序选择、卡点处理），再给 2-3 条具体可执行的改进建议（结合卡题时长与错误类型，不空谈）。用简体中文 Markdown 输出，总长不超过 250 字，不要复述原始数据。',
      facts);
    await api('/notes', { method: 'POST', body: JSON.stringify({ problemId: 'mock-' + ms.id, body: markdown }) });
    mockAiText.value = markdown;
    notice.value = '复盘已生成，并存入笔记（错题本 · 笔记页可回看）';
  } catch (e) { mockAiText.value = ''; error.value = e instanceof Error ? e.message : String(e); } finally { mockAiBusy.value = false; }
}
// —— CF 真赛一键 VP：拉官方题集（已入库/已刷自动标记），逐题导入后组装模拟赛立即开考 ——
const vpOpen = ref(false), vpQuery = ref(''), vpPreview = ref<CfContestPreview>(), vpDuration = ref(120), vpIncludeSolved = ref(false);
const vpImporting = ref(false), vpDone = ref(0), vpTotal = ref(0);
const vpLog = ref<string[]>([]), vpPicked = ref<string[]>([]);
async function fetchVpPreview() {
  await perform(async () => {
    const m = vpQuery.value.match(/(\d{3,7})/);
    if (!m) throw new Error('请输入 CF 比赛 ID（如 2280）或比赛链接');
    vpPreview.value = await api<CfContestPreview>('/cf-contests/' + m[1] + '/preview');
    vpDuration.value = vpPreview.value.durationMinutes;
    // 默认勾选「没刷过且不在题库」的题；已刷题默认排除（做过再 VP 会虚高），需要可勾上。
    vpPicked.value = vpPreview.value.problems.filter(p => !p.inLibrary && !p.solved).map(p => p.key);
    vpLog.value = [];
  });
}
function toggleVpPick(key: string) { vpPicked.value = vpPicked.value.includes(key) ? vpPicked.value.filter(x => x !== key) : [...vpPicked.value, key]; }
function vpIncludeSolvedToggle() {
  const pv = vpPreview.value;
  if (!pv) return;
  vpPicked.value = pv.problems.filter(p => !p.inLibrary && (!p.solved || vpIncludeSolved.value)).map(p => p.key);
}
async function launchVp() {
  const pv = vpPreview.value;
  if (!pv || vpImporting.value) return;
  const keys = vpPicked.value.filter(k => !pv.problems.find(p => p.key === k)?.inLibrary);
  if (!keys.length) return;
  vpImporting.value = true; vpDone.value = 0; vpTotal.value = keys.length; vpLog.value = [];
  try {
    const ids: string[] = [];
    for (const key of keys) {
      try {
        const r = await api<{ status: string; problemId?: string }>('/cf-history/import', { method: 'POST', body: JSON.stringify({ key }) });
        if (r.problemId && (r.status === 'imported' || r.status === 'exists')) { ids.push(r.problemId); vpLog.value.unshift(`${key} · ${r.status === 'imported' ? '已导入' : '题库已有'}`); }
        else vpLog.value.unshift(`${key} · ${r.status === 'interactive' ? '交互题跳过' : r.status === 'unrated' ? '无评级跳过' : r.status}`);
      } catch (e) { vpLog.value.unshift(`${key} · 失败：${e instanceof Error ? e.message : String(e)}`); }
      vpDone.value++;
      await loadList(); loadCfHistory();
    }
    if (!ids.length) { error.value = '没有题目成功入库，模拟赛未创建——可换一场比赛或稍后再试（CF 挑战日抓取会失败）。'; return; }
    const mock = await api<MockInfo>('/mock-contests', { method: 'POST', body: JSON.stringify({ title: 'VP · ' + pv.name, problemIds: ids, durationMinutes: vpDuration.value }) });
    notice.value = `VP 模拟赛已开赛：${pv.name}（${ids.length} 题 · ${vpDuration.value} 分钟）`;
    vpOpen.value = false; vpPreview.value = undefined; vpPicked.value = [];
    await loadMocks(); await loadContests();
    await openContestHome(mock.id);
  } finally { vpImporting.value = false; }
}
// 题单一键转模拟赛：整单题目进考场，时长按题量给默认值（每题约 45 分钟，收在 60–300）。
function startMockFromList(l: { title: string; problemIds: string[] }) {
  if (!l.problemIds.length) return;
  mockPicked.value = [...l.problemIds];
  mockTitle.value = l.title;
  mockDuration.value = Math.min(300, Math.max(60, l.problemIds.length * 45));
  selected.value = undefined; standings.value = undefined; contestHome.value = undefined; discussionHome.value = undefined; mockSummary.value = undefined;
  nav.value = 'mock'; mockCreating.value = true;
}
// —— CF AC 历史导入（先清单后导入）：同步已刷清单防重复刷，勾选批量抓题入库 ——
const cfHistoryOpen = ref(false), cfHistory = ref<CfHistoryData>(), cfBusy = ref(false), cfNotice = ref('');
const cfImporting = ref(false), cfImportDone = ref(0), cfImportTotal = ref(0), cfImportLog = ref<string[]>([]);
const cfPicked = ref<string[]>([]);
async function openCfHistory() {
  cfHistoryOpen.value = true; cfNotice.value = '';
  cfHandleInput.value = me.value?.cfHandle || cfHandleInput.value;
  await loadCfHistory();
}
async function loadCfHistory() {
  await perform(async () => { cfHistory.value = await api<CfHistoryData>('/cf-history'); });
}
async function syncCfHistory() {
  await perform(async () => {
    const r = await api<{ count: number }>('/cf-history/sync', { method: 'POST', body: JSON.stringify({ handle: cfHandleInput.value.trim() }) });
    cfNotice.value = `已同步 ${r.count} 道 CF 已刷题`;
    await loadCfHistory();
  });
}
const cfInLibrary = (key: string) => cfHistory.value?.libraryKeys.includes(key) ?? false;
// 题库行「CF 已刷」徽章：题目 CF{key} tag 命中已刷清单即点亮（客户端 join，boot 时静默拉清单）。
const cfSolvedTags = computed(() => new Set((cfHistory.value?.items ?? []).map(i => 'CF' + i.key)));
const isCfSolved = (p: ProblemSummary) => (p.tags ?? []).some(t => cfSolvedTags.value.has(t));
function toggleCfPick(key: string) { cfPicked.value = cfPicked.value.includes(key) ? cfPicked.value.filter(k => k !== key) : [...cfPicked.value, key]; }
async function importPicked() {
  const keys = cfPicked.value.filter(k => !cfInLibrary(k));
  if (!keys.length) return;
  cfImporting.value = true; cfImportDone.value = 0; cfImportTotal.value = keys.length; cfImportLog.value = [];
  for (const key of keys) {
    try {
      const r = await api<{ status: string; title?: string }>('/cf-history/import', { method: 'POST', body: JSON.stringify({ key }) });
      cfImportLog.value.unshift(`${key} · ${r.status === 'imported' ? '已导入' : r.status === 'exists' ? '题库已有' : r.status === 'interactive' ? '交互题跳过' : r.status === 'unrated' ? '无评级跳过' : r.status}`);
    } catch (e) { cfImportLog.value.unshift(`${key} · 失败：${e instanceof Error ? e.message : String(e)}`); }
    cfImportDone.value++;
    await loadCfHistory(); await loadList();
  }
  cfImporting.value = false; cfPicked.value = [];
  notice.value = `CF 历史导入完成：${cfImportTotal.value} 题已处理`;
}
// —— 对拍工作台：贴暴力程序对现有数据逐点运行，检验正解强度 ——
const bruteSource = ref(''), bruteRows = ref<{ name: string; verdict: string; cpuMs: number }[]>(), bruteStopped = ref(false), bruteBusy = ref(false);
const bruteEvidence = computed(() => bruteRows.value?.length ? bruteAssessment(bruteRows.value) : null);
async function runBrute() {
  if (!selected.value || !bruteSource.value.trim()) return;
  await perform(async () => {
    const r = await api<{ results: { name: string; verdict: string; cpuMs: number }[]; stopped: boolean }>('/problems/' + selected.value!.id + '/brute', { method: 'POST', body: JSON.stringify({ source: bruteSource.value }) });
    bruteRows.value = r.results; bruteStopped.value = r.stopped;
  });
}
// —— 个人数据备份：错题本/笔记/题单/CF 清单导出与恢复 ——
async function exportBackup() {
  await perform(async () => {
    const data = await api<Record<string, unknown>>('/users/me/backup');
    const url = URL.createObjectURL(new Blob([JSON.stringify(data, null, 1)], { type: 'application/json' }));
    const a = document.createElement('a'); a.href = url; a.download = `acm-backup-${new Date().toISOString().slice(0, 10)}.json`; a.click();
    URL.revokeObjectURL(url);
    notice.value = '备份已下载，请妥善保存';
  });
}
async function importBackup(event: Event) {
  const input = event.target as HTMLInputElement; const file = input.files?.[0];
  try {
    if (!file) return;
    if (file.size > 20 * 1024 * 1024) throw new Error('备份文件超过 20 MiB');
    const payload = JSON.parse(await file.text());
    if (!confirm('恢复将合并备份中的错题本/笔记/题单（按 id 覆盖同 id 条目），继续？')) return;
    await perform(async () => {
      const r = await api<{ restored: { notes: number; reviewItems: number; lists: number; dailies: number } }>('/users/me/backup/restore', { method: 'POST', body: JSON.stringify(payload) });
      notice.value = `恢复完成：笔记 ${r.restored.notes} · 错题 ${r.restored.reviewItems} · 题单 ${r.restored.lists}`;
      await loadReview(); await loadList();
    });
  } catch (e) { error.value = e instanceof Error ? e.message : String(e); } finally { input.value = ''; }
}
// —— 回解联动：回解导入题的识别（CF{key} 标签）与手动回写兜底；复习调度权在回解 ——
const bridgeTagOf = (p?: Problem | ProblemSummary | null) => (p?.tags ?? []).find(t => /^CF\d{1,6}:[A-Za-z]\d?$/.test(t));
async function writebackBridge() {
  if (!selected.value) return;
  await perform(async () => {
    const r = await api<{ result: string }>('/review-bridge/writeback', { method: 'POST', body: JSON.stringify({ problemId: selected.value!.id }) });
    notice.value = r.result === 'completed' ? '已回写回解：重做完成，复习标记为已掌握'
      : r.result === 'already-mastered' ? '回解侧已是已掌握，无需回写'
      : r.result === 'attempt-recorded' ? '已记录做题尝试（未自动标记完成）'
      : '回写结果：' + r.result;
  });
}
const lastOf = computed(() => { const m = new Map<string, Submission>(); for (const s of myHistory.value) if (!m.has(s.problemId)) m.set(s.problemId, s); return m; });
const statusOf = (p: ProblemSummary): string => training.value?.solvedProblemIds.includes(p.id) ? 'AC' : lastOf.value.get(p.id)?.status ?? (training.value?.attemptedProblemIds.includes(p.id) ? 'WA' : '');
const statusOfId = (id: string) => statusOf({ id } as ProblemSummary);
// 从技能树「去做题」跳到题库：按知识点标签过滤并清掉其它筛选，保证该知识点的题都在列。
const practiceFromSkill = (tag: string) => {
  search.value = ''; filter.value = 'all'; contestFilter.value = 'all'; statusFilter.value = 'all'; ratingBand.value = 'all'; sortBy.value = 'default';
  tagFilter.value = tag; nav.value = 'set';
};
// 反向联动：题库标签 / AC 结果面板跳到学习页对应知识点。普通标签（非知识点）不响应。
const skillFocus = ref('');
function openSkill(tag: string) {
  if (!skillNodeByTag(tag)) return;
  skillFocus.value = tag; nav.value = 'skills';
  selected.value = undefined; standings.value = undefined; contestHome.value = undefined; discussionHome.value = undefined; contestClarifications.value = undefined;
}
const statusMatch = (p: ProblemSummary) => statusFilter.value === 'all' || (statusFilter.value === 'solved' ? statusOf(p) === 'AC' : statusFilter.value === 'attempted' ? !!statusOf(p) && statusOf(p)!=='AC' : statusOf(p)!=='AC');
// CF 配色分档的难度区间筛选；bands 与 ratingColor 的阈值保持一致。
const ratingBands = [
  { value: 'all', label: '全部难度' },
  { value: '0', label: '未评级' },
  { value: '1-1199', label: '入门 · <1200' },
  { value: '1200-1599', label: '简单 · 1200–1599' },
  { value: '1600-1899', label: '基础 · 1600–1899' },
  { value: '1900-2399', label: '进阶 · 1900–2399' },
  { value: '2400-3500', label: '困难 · 2400+' },
];
const ratingBand = ref('all');
const bandMatch = (p: ProblemSummary) => {
  if (ratingBand.value === 'all') return true;
  if (ratingBand.value === '0') return !p.rating;
  const [min, max] = ratingBand.value.split('-').map(Number);
  return p.rating >= min && p.rating <= max;
};
const setRowsBase = computed(() => problems.value.filter(p =>
  (p.title+' '+p.id).toLowerCase().includes(search.value.trim().toLowerCase()) &&
  (filter.value === 'all' || p.mode === filter.value) &&
  (contestFilter.value === 'all' || contestFilter.value === 'none' && !p.contestTitle || p.contestTitle === contestFilter.value) &&
  statusMatch(p) && bandMatch(p)).sort((a,b) => sortBy.value==='rating-asc' ? a.rating-b.rating : sortBy.value==='rating-desc' ? b.rating-a.rating : sortBy.value==='popular' ? (b.solvedBy??0)-(a.solvedBy??0) : 0));
const allTags = computed(() => [...new Set(problems.value.flatMap(p => p.tags ?? []))].sort());
const setRows = computed(() => setRowsBase.value.filter(p => tagFilter.value==='all' || (p.tags ?? []).includes(tagFilter.value)));
const shownContests = computed(() => contests.value.filter(c => contestPhase.value==='all'||c.phase===contestPhase.value).filter(c => contestKindFilter.value==='all' || (c.kind ?? 'formal') === contestKindFilter.value));
const ungrouped = computed(() => problems.value.filter(p => !p.contestTitle).length);
const me = computed(() => currentUser.value);
// 展示头衔（管理员授予）：颜色取荣誉目录里同名 title 的配色。
const myTitle = computed(() => myHonors.value.find(h => h.type === 'title' && h.name === (me.value?.displayedTitle ?? '')));
// —— 右上角消息中心：评论/回复/官方回答/rating 结算与处罚/荣誉授予的事件通知 ——
const notifications = ref<NotificationItem[]>(), unreadCount = ref(0), notifOpen = ref(false), notifBusy = ref(false);
const notifIcon = (t: string) => ({ comment: '💬', reply: '↩️', answer: '📢', rating: '📈', sanction: '⚠️', honor: '🏅' } as Record<string, string>)[t] ?? '🔔';
async function loadNotifications() {
  if (!me.value) { notifications.value = []; unreadCount.value = 0; return; }
  try { const d = await api<{ items: NotificationItem[]; unread: number }>('/notifications/me'); notifications.value = d.items; unreadCount.value = d.unread; } catch { /* 静默：消息中心失败不打扰主流程 */ }
}
async function openNotifications() {
  notifOpen.value = !notifOpen.value;
  if (notifOpen.value) { notifBusy.value = true; await loadNotifications(); notifBusy.value = false; }
}
async function readNotification(n: NotificationItem) {
  if (!n.read) { try { await api('/notifications/read', { method: 'POST', body: JSON.stringify({ ids: [n.id] }) }); } catch { /* 忽略 */ } }
  notifOpen.value = false;
  // 按类型跳转：讨论/回复/回答 → 该比赛讨论页；rating/处罚 → 排行榜；荣誉 → 个人设置荣誉墙。
  if (['comment', 'reply', 'answer'].includes(n.type) && n.contestId) await openDiscussion(n.contestId);
  else if (['rating', 'sanction'].includes(n.type) && n.contestId) { nav.value = 'contests'; selected.value = undefined; await openStandings(n.contestId); }
  else { menuOpen.value = false; notifOpen.value = false; openProfile(); profileSection.value = 'honors'; }
  loadNotifications().catch(() => {});
}
async function readAllNotifications() {
  await perform(async () => { const r = await api<{ unread: number }>('/notifications/read', { method: 'POST', body: JSON.stringify({ ids: null }) }); unreadCount.value = r.unread; notifications.value = (notifications.value ?? []).map(n => ({ ...n, read: true })); });
}
// 一血只属于当前这场比赛：比赛结束后，本题在本场比赛的首杀；离开比赛（题库视角）不再是首杀。
const contestFirstBlood = computed(() => contestHome.value?.phase === 'finished' ? contestHome.value.problems.find(p => p.problemId === selected.value?.id)?.firstBlood ?? null : null);
const showAuth = computed(() => !me.value || needsAuth.value);
// —— 登录 / 注册 ——
const authTab = ref<'login' | 'register'>('login');
const authForm = ref({ studentId: '', name: '', email: '', password: '', confirm: '' });
const authError = ref(''), authBusy = ref(false);
// —— 排行榜 ——
const leaderboard = ref<{ cf: LeaderboardEntry[]; solved: LeaderboardEntry[]; site: SiteLeaderboardEntry[] }>();
const lbTab = ref<'cf' | 'solved' | 'site'>('cf');
// 三个榜的行形状取并集（site 榜缺 CF/解题字段，其余缺 rating 字段），模板按当前 tab 访问。
type LbRow = LeaderboardEntry & Partial<SiteLeaderboardEntry>;
const lbRows = computed<LbRow[]>(() => (leaderboard.value ? (lbTab.value === 'cf' ? leaderboard.value.cf : lbTab.value === 'solved' ? leaderboard.value.solved : leaderboard.value.site) as LbRow[] : []).filter(row => !leaderboardSearch.value || row.userId===me.value?.id || !row.anonymous && (row.name+' '+row.studentId+' '+row.cfHandle).toLowerCase().includes(leaderboardSearch.value.toLowerCase())));
// —— 个人设置 ——
const showProfile = ref(false), menuOpen = ref(false), profileSection=ref('account');
const profileForm = ref({ name: '', email: '', anonymous: false });
const passwordForm = ref({ current: '', next: '', confirm: '' });
const cfHandleInput = ref(''), cfChallenge = ref(''), cfChallengeCode = ref(''), cfMinutes = ref(15);
let pendingOperations=0;
async function perform<T>(fn: () => Promise<T>):Promise<T|undefined> { error.value=''; pendingOperations++; busy.value=true; try { return await fn(); } catch(e) { error.value=e instanceof Error?e.message:String(e); } finally { busy.value=--pendingOperations>0; } }
async function loadList() { problems.value = await api('/problems'); }
// 提交记录的 CF 式筛选：范围（全部/我的）× 判定 × 题目，由服务端完成过滤。
const historyScope = ref<'all' | 'mine'>('all'), historyStatus = ref('all'), historyProblem = ref('all');
const statusOptions = ['AC', 'WA', 'TLE', 'MLE', 'RE', 'CE', 'OLE', 'PE', 'Judge Error', 'Cancelled', 'Interrupted'];
async function loadHistory() {
  const params = new URLSearchParams();
  if (historyScope.value === 'mine') params.set('mine', '1');
  if (historyStatus.value !== 'all') params.set('status', historyStatus.value);
  if (historyProblem.value !== 'all') params.set('problemId', historyProblem.value);
  history.value = await api('/submissions' + (params.size ? '?' + params.toString() : ''));
}
async function loadContests() { contests.value = await api('/contests'); }
async function loadLeaderboard() { leaderboard.value = await api('/leaderboard'); }
// —— 比赛排行榜 ——
async function openStandings(id: string) {
  await perform(async () => { standings.value = await api<StandingsData>('/contests/' + id + '/standings'); });
}
function closeStandings() { standings.value = undefined; }
async function openContestHome(id: string) {
  await perform(async () => {
    contestHome.value = await api<ContestDetail>('/contests/' + id);
    standings.value = undefined; selected.value = undefined; discussionHome.value = undefined; nav.value = 'contests';
    contestClarifications.value = await api<ClarificationView[]>('/contests/' + id + '/clarifications').catch(() => []);
  });
}
async function backToContest() { selected.value = undefined; closeFeed(); standings.value = undefined; if (contestHome.value) await openContestHome(contestHome.value.id); }
// 阶段自动切换：倒计时越过开赛/结束时刻后重拉主页，徽章与题目列表不再僵死。
watch(nowMs, async (_, old) => {
  const home = discussionHome.value ?? contestHome.value; if (!home) return;
  const crossed = [home.startsAt, home.endsAt].some(iso => iso && ((new Date(iso).getTime() <= nowMs.value) !== (new Date(iso).getTime() <= old)));
  if (crossed) { if (discussionHome.value) openDiscussion(home.id).catch(() => {}); else openContestHome(home.id).catch(() => {}); }
});
async function askQuestion() {
  if (!contestHome.value) return;
  askBusy.value = true;
  try {
    await api('/contests/' + contestHome.value.id + '/clarifications', { method: 'POST', body: JSON.stringify({ question: askDraft.value.question.trim(), problemId: askDraft.value.problemId || null }) });
    askDraft.value = { problemId: '', question: '' }; askOpen.value = false;
    contestClarifications.value = await api('/contests/' + contestHome.value.id + '/clarifications');
    notice.value = '提问已提交，等待管理员回复';
  } catch (e) { error.value = e instanceof Error ? e.message : String(e); } finally { askBusy.value = false; }
}
// —— 讨论版：独立页面（与题面/比赛主页分离），开赛前/结束后自由发言与评论；官方帖 markdown 渲染 ——
const discussionHome = ref<ContestDetail>();
const discussOpen = ref(false), discussBusy = ref(false), discussDraft = ref('');
const commentDrafts = ref<Record<string, string>>({});
async function openDiscussion(id: string) {
  await perform(async () => {
    discussionHome.value = await api<ContestDetail>('/contests/' + id);
    contestClarifications.value = await api<ClarificationView[]>('/contests/' + id + '/clarifications').catch(() => []);
    standings.value = undefined; contestHome.value = undefined; selected.value = undefined;
  });
}
function backToContestFromDiscussion() { if (discussionHome.value) openContestHome(discussionHome.value.id); }
const canDiscuss = computed(() => discussionHome.value?.phase !== 'running');
const discussions = computed(() => (contestClarifications.value ?? []).filter(c => c.isAnnouncement || c.kind === 'discussion'));
const feedbacks = computed(() => (contestClarifications.value ?? []).filter(c => !c.isAnnouncement && c.kind !== 'discussion'));
async function reloadClarifications() { if (discussionHome.value) contestClarifications.value = await api<ClarificationView[]>('/contests/' + discussionHome.value.id + '/clarifications'); }
async function postDiscussion() {
  if (!discussionHome.value) return;
  discussBusy.value = true;
  try {
    await api('/contests/' + discussionHome.value.id + '/clarifications', { method: 'POST', body: JSON.stringify({ question: discussDraft.value.trim(), kind: 'discussion' }) });
    discussDraft.value = ''; discussOpen.value = false;
    await reloadClarifications();
    notice.value = '已发布到讨论版';
  } catch (e) { error.value = e instanceof Error ? e.message : String(e); } finally { discussBusy.value = false; }
}
async function postComment(row: ClarificationView) {
  const content = (commentDrafts.value[row.id] ?? '').trim();
  if (!content) return;
  await perform(async () => {
    await api('/clarifications/' + row.id + '/comments', { method: 'POST', body: JSON.stringify({ question: content }) });
    commentDrafts.value[row.id] = '';
    await reloadClarifications();
  });
}
async function removeComment(row: ClarificationView, commentId: string) {
  if (!confirm('删除这条评论？')) return;
  await perform(async () => { await api('/clarifications/' + row.id + '/comments/' + commentId, { method: 'DELETE' }); await reloadClarifications(); });
}
// 官方帖（声明/题解）markdown 渲染表：id → 消毒后的 html。
const renderedDiscussions = computed(() => {
  const map = new Map<string, string>();
  for (const c of discussions.value) if (c.official || c.isAnnouncement) map.set(c.id, DOMPurify.sanitize(marked.parse(normalizeMathDelimiters(c.question)) as string));
  return map;
});
const renderedDiscussionAnswer = (c: ClarificationView) => DOMPurify.sanitize(marked.parse(normalizeMathDelimiters(c.answer)) as string);
// —— CF 式评论树：按父级链计算深度，DFS 顺序平铺 + 缩进；每条可「回复」，回复框锚在被回复的那条下面 ——
const replyTarget = ref<{ postId: string; commentId: string; name: string }>(), replyDraft = ref('');
const commentTree = (row: ClarificationView) => {
  const depthOf = new Map(row.comments.map(m => [m.id, 0]));
  for (const m of row.comments) if (m.parentId) { const d = (depthOf.get(m.parentId) ?? 0) + 1; depthOf.set(m.id, d); }
  return [...row.comments]
    .sort((a, b) => a.createdAt.localeCompare(b.createdAt) || a.id.localeCompare(b.id))
    .map(m => ({ ...m, depth: depthOf.get(m.id) ?? 0 }));
};
async function postReply(row: ClarificationView, parent: ClarificationCommentView) {
  const content = replyDraft.value.trim();
  if (!content) return;
  await perform(async () => {
    await api('/clarifications/' + row.id + '/comments', { method: 'POST', body: JSON.stringify({ question: content, parentId: parent.id }) });
    replyDraft.value = ''; replyTarget.value = undefined;
    await reloadClarifications();
  });
}
// 榜单 CSV 导出（含 BOM，Excel 直接打开中文不乱码）。
function exportStandingsCsv() {
  if (!standings.value) return;
  const head = ['排名', '姓名', '学号', '通过', '罚时', ...standings.value.problems.map(p => p.letter + ' ' + p.title)];
  const lines = standings.value.rows.map(r => [r.rank, r.name || (r.anonymous ? '已匿名' : ''), r.studentId || '', r.solved, r.penalty, ...r.cells.map(c => c.frozen ? '?' : c.accepted ? '+' + (c.attempts > 1 ? c.attempts : '') : c.attempts ? '-' + c.attempts : '')]);
  const csv = '\ufeff' + [head, ...lines].map(row => row.map(v => '"' + String(v).replace(/"/g, '""') + '"').join(',')).join('\r\n');
  const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
  const a = document.createElement('a'); a.href = url; a.download = 'standings-' + standings.value.contestId.slice(0, 8) + '.csv'; a.click();
  URL.revokeObjectURL(url);
}
const pad2 = (n: number) => String(n).padStart(2, '0');
const formatDuration = (ms: number) => { const s = Math.max(0, Math.floor(ms / 1000)); return `${pad2(Math.floor(s / 3600))}:${pad2(Math.floor(s % 3600 / 60))}:${pad2(s % 60)}`; };
const untilText = (iso: string) => { const ms = new Date(iso).getTime() - nowMs.value; return ms <= 0 ? '即将开始' : formatDuration(ms); };
const fmtTime = (iso: string) => new Date(iso).toLocaleString('zh-CN', { month: 'numeric', day: 'numeric', hour: '2-digit', minute: '2-digit' });
// 封榜格：本人（或管理端）看到真实判定，他人只见「?提交次数」；特殊颜色标识冻结。
const cellText = (c: StandingsCell, own?: boolean) => c.frozen && !own && !c.accepted ? '?' + (c.attempts || '') : c.pending && !c.accepted ? '…' : c.accepted ? (c.attempts > 1 ? '+' + c.attempts : '+') : c.attempts > 0 ? '-' + c.attempts : '';
async function copySample(text: string, key: string) {
  try { await navigator.clipboard.writeText(text); copiedSample.value = key; setTimeout(() => copiedSample.value = '', 1200); }
  catch { error.value = '复制失败：浏览器未授权剪贴板访问'; }
}
// 首屏数据未就绪前置 false：列表页据此显示加载态，而不是先闪「没有匹配的题目」这类欺骗性空态。
const booted = ref(false);
async function boot() {
  try {
    await Promise.all([loadList(), loadHistory(), loadContests(), loadLeaderboard(), loadMyHistory(), loadTraining(), loadMe(), loadNotifications(), loadReview(), api<typeof environment.value>('/environment').then(x => environment.value = x), api<CfHistoryData>('/cf-history').then(x => cfHistory.value = x).catch(() => {})]);
  } catch (e) {
    // 401 已由 api() 切到登录/令牌界面；其它错误必须浮出，不能吞掉。
    if (!needsAuth.value && !needsToken.value) error.value = '加载失败：' + (e instanceof Error ? e.message : String(e)) + '，请刷新重试';
  } finally { booted.value = true; }
}
async function submitAuth() {
  authError.value = '';
  if (authTab.value === 'register' && authForm.value.password !== authForm.value.confirm) { authError.value = '两次输入的密码不一致'; return; }
  authBusy.value = true;
  try {
    if (authTab.value === 'login') await userLogin(authForm.value.studentId.trim(), authForm.value.password);
    else await registerUser({ studentId: authForm.value.studentId.trim(), name: authForm.value.name.trim(), email: authForm.value.email.trim(), password: authForm.value.password });
    notice.value = '登录成功，评测机已就绪';
    standings.value = undefined; contestHome.value = undefined; discussionHome.value = undefined; contestClarifications.value = undefined; nav.value = 'set';
    await boot();
  } catch (e) { authError.value = e instanceof Error ? e.message : String(e); } finally { authBusy.value = false; }
}
async function doLogout() {
  menuOpen.value = false;
  try { await userLogout(); } catch(e) { error.value=e instanceof Error?e.message:String(e); return; }
  nav.value = 'set'; selected.value = undefined; closeFeed();
  standings.value = undefined; contestHome.value = undefined; discussionHome.value = undefined; contestClarifications.value = undefined;
  leaderboard.value = undefined; myHistory.value = []; training.value = undefined; history.value = []; review.value = undefined; noteText.value = ''; source.value = ''; notice.value = ''; error.value = '';
}
function openProfile() {
  if (!me.value) return;
  error.value = '';
  profileForm.value = { name: me.value.name, email: me.value.email, anonymous: me.value.anonymous };
  passwordForm.value = { current: '', next: '', confirm: '' };
  cfHandleInput.value = ''; resetChallenge();
  aiForm.value = loadAiConfig(); aiTestNote.value = ''; aiModels.value = [];
  profileSection.value='account'; showProfile.value = true;
}
async function saveProfile() {
  await perform(async () => {
    const data = await api<{ user: UserInfo }>('/users/me', { method: 'PUT', body: JSON.stringify(profileForm.value) });
    currentUser.value = data.user; showProfile.value = false; notice.value = '个人资料已保存';
  });
}
async function savePassword() {
  if (passwordForm.value.next !== passwordForm.value.confirm) { error.value = '两次输入的新密码不一致'; return; }
  await perform(async () => {
    await api('/users/me/password', { method: 'POST', body: JSON.stringify({ currentPassword: passwordForm.value.current, newPassword: passwordForm.value.next }) });
    passwordForm.value = { current: '', next: '', confirm: '' }; notice.value = '密码已修改'; showProfile.value = false;
  });
}
function resetChallenge() { cfChallenge.value = ''; cfChallengeCode.value = ''; }
async function issueChallenge() {
  await perform(async () => {
    const data = await api<{ code: string; minutes: number }>('/users/me/codeforces', { method: 'POST', body: JSON.stringify({ handle: cfHandleInput.value.trim() }) });
    cfChallenge.value = cfHandleInput.value.trim(); cfChallengeCode.value = data.code; cfMinutes.value = data.minutes;
  });
}
async function verifyChallenge() {
  await perform(async () => {
    const data = await api<{ user: UserInfo }>('/users/me/codeforces/verify', { method: 'POST', body: JSON.stringify({ code: cfChallengeCode.value }) });
    currentUser.value = data.user; resetChallenge(); showProfile.value = false;
    notice.value = 'Codeforces 绑定成功'; loadLeaderboard().catch(() => {});
  });
}
async function unbindCf() {
  await perform(async () => {
    const data = await api<{ user: UserInfo }>('/users/me/codeforces', { method: 'DELETE' });
    currentUser.value = data.user; showProfile.value = false;
    notice.value = '已解除 Codeforces 绑定'; loadLeaderboard().catch(() => {});
  });
}
function openContest(title: string) { contestFilter.value = title; nav.value = 'set'; standings.value = undefined; contestHome.value = undefined; discussionHome.value = undefined; }
// 题库导航与「返回题库」共用：无论当前在哪个页（含排行榜/比赛/提交记录）都回到题库视图。
function back() { selected.value = undefined; closeFeed(); nav.value = 'set'; standings.value = undefined; contestHome.value = undefined; discussionHome.value = undefined; }
async function select(id: string) {
  await perform(async () => {
    const p = await api<Problem>('/problems/' + id); selected.value = p;
    restoreSource(p);
    result.value = undefined; submission.value = undefined; submissionContext.value=undefined; expanded.value = undefined; closeFeed(); tab.value = 'statement';
    loadNote();
  });
}
function restoreSource(p: Problem) {
  let saved: { source?: string; updatedAt?: string } = {};
  try { saved = JSON.parse(localStorage.getItem(draftKey(me.value?.id ?? 'token',p.id)) || '{}'); } catch { /* A damaged local draft must not prevent opening the problem. */ }
  source.value = typeof saved.source==='string' ? saved.source : p.exampleSource || '// C++23\n#include <bits/stdc++.h>\nusing namespace std;\nint main() {\n    return 0;\n}\n';
  draftSaved.value = saved.updatedAt ? '已恢复本账号草稿 · '+new Date(saved.updatedAt).toLocaleTimeString('zh-CN') : '新草稿';
}
watch(source, value => {
  if (!selected.value || !me.value) return;
  const ok = saveLocal(localStorage,draftKey(me.value.id,selected.value.id),JSON.stringify({source:value,updatedAt:new Date().toISOString()}));
  draftSaved.value = ok ? '草稿已保存 · '+new Date().toLocaleTimeString('zh-CN') : '本机存储已满，请下载代码备份';
});
watch([selected, source], () => { notice.value = ''; });
function protect(e: BeforeUnloadEvent) { if (running.value && canViewSource.value) { e.preventDefault(); e.returnValue = ''; } }
async function submit() {
  if (!selected.value || busy.value || running.value && canViewSource.value) return;
  await perform(async () => {
    submission.value = await api<Submission>('/submissions', { method: 'POST', body: JSON.stringify({ problemId: selected.value!.id, source: source.value }) });
    submissionContext.value={title:selected.value!.title,mode:selected.value!.mode,limits:{...selected.value!.limits},testCount:selected.value!.tests.length};
    snapshotSource.value = source.value; canViewSource.value = true;
    result.value = { status: 'Queued', message: '', compilerVersion: '', compileArgs: '', compileLog: '', cases: [] }; expanded.value = undefined;
    connect(submission.value.id); await loadHistory();
  });
}
async function openSubmission(id: string) {
  await perform(async () => {
    const data = await api<{submission: Submission; result: Result; context?: SubmissionContext; source: string; userName?: string; canViewSource?: boolean}>('/submissions/' + id);
    if (!selected.value || selected.value.id !== data.submission.problemId)
      selected.value = problems.value.find(p => p.id === data.submission.problemId) ? await api<Problem>('/problems/' + data.submission.problemId) : blankProblem();
    if (selected.value?.id===data.submission.problemId) restoreSource(selected.value);
    snapshotSource.value = data.source;
    canViewSource.value = data.canViewSource ?? !!data.source;
    submissionContext.value=data.context; submission.value = data.submission; result.value = data.result; expanded.value = undefined;
    if (active(data.submission.status)) connect(id); else closeFeed();
  });
}
async function cancel() { if (submission.value) await perform(async () => { await api('/submissions/' + submission.value!.id + '/cancel', { method: 'POST' }); await loadHistory(); }); }
async function uploadCode(event: Event) { const input=event.target as HTMLInputElement; const file=input.files?.[0]; try { if(file) await perform(async()=>{if(file.size>1048576)throw new Error('源码超过 1 MiB，请精简后载入');source.value=await file.text();}); } finally {input.value='';} }
function loadExample() { if (selected.value && confirm('用本题读写模板替换当前编辑器内容？')) source.value = selected.value.exampleSource; }
let clock: ReturnType<typeof setInterval> | undefined, environmentClock: ReturnType<typeof setInterval> | undefined, notifClock: ReturnType<typeof setInterval> | undefined;
// ESC 关最上层弹窗：数组顺序即优先级（后打开的弹窗由用户操作顺序决定，这里按常见层级兜底）。
useModalAccessibility(
  computed(()=>[showProfile.value,showSnapshot.value,currentCase.value,notifOpen.value,listPickerOpen.value,cfHistoryOpen.value,revealOpen.value].filter(Boolean).length),
  () => {
    if (showProfile.value) showProfile.value = false;
    else if (showSnapshot.value) showSnapshot.value = false;
    else if (currentCase.value) expanded.value = undefined;
    else if (notifOpen.value) notifOpen.value = false;
    else if (listPickerOpen.value) listPickerOpen.value = false;
    else if (cfHistoryOpen.value) cfHistoryOpen.value = false;
    else if (revealOpen.value) revealOpen.value = false;
  });
onMounted(async () => {
  addEventListener('beforeunload', protect);
  clock = setInterval(() => nowMs.value = Date.now(), 1000);
  environmentClock=setInterval(()=>{ if(me.value&&!showAuth.value) api<typeof environment.value>('/environment').then(data=>environment.value=data).catch(()=>{}); },15000);
  // 未读数轮询（60s）：新回复/rating 变动时红点自动亮起。
  notifClock=setInterval(()=>{ if(me.value&&!showAuth.value&&!notifOpen.value) loadNotifications(); },60000);
  await loadFeatures();
  await loadMe();
  if (me.value) await boot();
});
onBeforeUnmount(() => { clearInterval(clock); clearInterval(environmentClock); clearInterval(notifClock); closeFeed(); removeEventListener('beforeunload', protect); });
</script>

<template>
  <div class="app-shell">
    <main v-if="showAuth" class="auth-page">
      <div class="auth-story"><span class="eyebrow">COMPILE / RUN / UNDERSTAND</span><h1>下一次 AC，<br />始于这一次尝试。</h1><p>把思路写成程序，让真实的运行证据<br />帮助你找到下一步。</p><ol><li><b>01</b>五类评测，覆盖不同竞赛协议</li><li><b>02</b>逐测试点定位时间、内存与输出</li><li><b>03</b>在比赛与日常训练中持续进步</li></ol></div><section class="auth-card">
        <a class="brand auth-brand"><span class="brand-mark"><Terminal :size="21" /></span><span>ACM<span class="brand-sub">ONLINE JUDGE</span></span></a>
        <p class="auth-school">{{ features.siteTitle || '浙江科技大学 · 算法竞赛在线评测' }}</p>
        <div class="auth-tabs"><button type="button" :class="{active: authTab==='login'}" @click="authTab='login'; authError=''">登录</button><button v-if="features.canRegister" type="button" :class="{active: authTab==='register'}" @click="authTab='register'; authError=''">注册</button></div>
        <form @submit.prevent="submitAuth">
          <label>{{ features.personalMode ? '用户名' : '学号' }}<input v-model="authForm.studentId" autocomplete="username" :placeholder="features.personalMode ? '用户名（2–32 位字母数字）' : '浙江科技大学学号（4–12 位数字）'" required /></label>
          <template v-if="authTab==='register'">
            <label>{{ features.personalMode ? '昵称' : '真实姓名' }}<input v-model="authForm.name" :placeholder="features.personalMode ? '用于展示' : '用于排行榜与提交记录展示'" required /></label>
            <label>邮箱<input v-model="authForm.email" type="email" :required="!features.personalMode" :placeholder="features.personalMode ? '可选' : '用于唯一标识账号'" /></label>
          </template>
          <label>密码<input v-model="authForm.password" type="password" :autocomplete="authTab==='login' ? 'current-password' : 'new-password'" placeholder="至少 6 位" required /></label>
          <label v-if="authTab==='register'">确认密码<input v-model="authForm.confirm" type="password" autocomplete="new-password" required /></label>
          <p v-if="authError" class="auth-error">{{ authError }}</p>
          <button class="button primary auth-submit" :disabled="authBusy">{{ authTab==='login' ? '登录' : '注册并登录' }}</button>
        </form>
        <p class="auth-hint">{{ features.personalMode ? '个人训练站：首个注册的账号即站长账号，此后不再开放注册。' : '注册需绑定浙江科技大学学号，一个学号只能注册一个账号。真实姓名与学号会出现在校内排行榜和提交记录中，可在个人设置中选择匿名。' }}</p>
      </section>
    </main>

    <template v-else>
      <aside class="sidebar">
        <a class="brand" href="/" aria-label="ACM OJ 首页"><span class="brand-mark"><Terminal :size="21" /></span><span>ACM<span class="brand-sub">ONLINE JUDGE</span></span><span class="version">01</span></a>
        <div class="side-label">在线评测<span class="local-dot"></span></div>
        <button class="nav-item" :class="{selected: nav==='set' && !selected && !standings}" @click="back()"><Layers :size="17" /> 题库 <span>{{ problems.length }}</span></button>
        <button v-if="!features.personalMode" class="nav-item" :class="{selected: nav==='contests'}" @click="nav='contests'; selected=undefined; standings=undefined; contestHome=undefined; discussionHome=undefined; loadContests()"><Trophy :size="16" /> 比赛 <span>{{ contests.length }}</span></button>
        <button class="nav-item" :class="{selected: nav==='activity'}" @click="nav='activity'; selected=undefined; standings=undefined; contestHome=undefined; discussionHome=undefined"><CalendarDays :size="16" /> 活动</button>
        <button class="nav-item" :class="{selected: nav==='skills'}" @click="nav='skills'; selected=undefined; standings=undefined; contestHome=undefined; discussionHome=undefined"><GraduationCap :size="16" /> 学习</button>
        <button class="nav-item" :class="{selected: nav==='stats'}" @click="nav='stats'; selected=undefined; standings=undefined; contestHome=undefined; discussionHome=undefined; loadTraining()"><BarChart3 :size="16" /> 统计</button>
        <button class="nav-item" :class="{selected: nav==='review'}" @click="nav='review'; selected=undefined; standings=undefined; contestHome=undefined; discussionHome=undefined; loadReview()"><NotebookPen :size="16" /> 错题本 <span v-if="reviewDue">{{ reviewDue }}</span></button>
        <button class="nav-item" :class="{selected: nav==='lists'}" @click="nav='lists'; selected=undefined; standings=undefined; contestHome=undefined; discussionHome=undefined"><ListChecks :size="16" /> 题单</button>
        <button class="nav-item" :class="{selected: nav==='mock'}" @click="nav='mock'; selected=undefined; standings=undefined; contestHome=undefined; discussionHome=undefined; mockSummary=undefined; loadMocks(); loadList()"><Timer :size="16" /> 模拟赛</button>
        <button v-if="!features.personalMode" class="nav-item" :class="{selected: nav==='leaderboard'}" @click="nav='leaderboard'; selected=undefined; standings=undefined; contestHome=undefined; discussionHome=undefined; loadLeaderboard()"><Medal :size="16" /> 排行榜</button>
        <button class="nav-item" :class="{selected: nav==='history'}" @click="nav='history'; selected=undefined; standings=undefined; contestHome=undefined; discussionHome=undefined; loadHistory()"><History :size="17" /> 提交记录 <ArrowUpRight :size="14" class="push" /></button>
        <div class="library-title"><span>快速切换</span></div>
        <div class="search-box"><Search :size="15" /><input v-model="search" autocomplete="off" placeholder="搜索题目…" aria-label="搜索题目" /></div>
        <div class="problem-list">
          <button v-for="(p,i) in problems.filter(p=>p.title.toLowerCase().includes(search.toLowerCase()))" :key="p.id" class="problem-link" :class="{current:selected?.id===p.id}" @click="select(p.id)">
            <span class="problem-index">{{ String(i+1).padStart(2,'0') }}</span><span class="problem-link-content"><strong>{{ p.title }}</strong><span><i :style="{background:modeInfo(p.mode).color}"></i>{{ modeInfo(p.mode).label }}<span class="test-count">{{ p.testCount }} 点</span></span></span><ChevronRight v-if="selected?.id===p.id" :size="14" />
          </button>
          <p v-if="!booted" class="muted empty-small"><RefreshCw :size="14" class="spin" /> 正在加载题目…</p>
          <p v-else-if="!problems.length" class="muted empty-small">没有匹配的题目</p>
        </div>
        <div class="sidebar-bottom"><p><span class="local-dot"></span> 提交即表示同意仅用于学习训练</p></div>
      </aside>

      <div class="main-shell">
        <header class="topbar">
          <div class="breadcrumb">在线评测<ChevronRight :size="12" /><b>{{ standings ? standings.title + ' · 排行榜' : discussionHome ? discussionHome.title + ' · 讨论版' : selected ? selected.title : contestHome ? contestHome.title : nav==='contests' ? '比赛' : nav==='history' ? '提交记录' : nav==='leaderboard' ? '排行榜' : nav==='activity' ? '活动中心' : nav==='skills' ? '算法学习' : nav==='stats' ? '训练统计' : nav==='review' ? '错题本' : nav==='lists' ? '题单' : nav==='mock' ? '模拟赛' : '题库' }}</b></div>
          <div class="topbar-right"><EnvironmentStatus :value="environment" />
            <div class="runtime-tag"><span class="local-dot"></span>{{ platformTag }}<span class="separator">/</span><strong>C++23</strong></div>
            <div class="user-chip notif-chip">
              <button class="notif-button" :class="{active: notifOpen}" aria-label="消息中心" :title="unreadCount ? unreadCount + ' 条未读消息' : '消息中心'" @click="openNotifications">
                <Bell :size="17" /><span v-if="unreadCount" class="notif-badge">{{ Math.min(unreadCount, 99) }}</span>
              </button>
              <div v-if="notifOpen" class="menu-backdrop" @click="notifOpen=false"></div>
              <div v-if="notifOpen" class="user-menu notif-panel">
                <div class="notif-head"><b>消息中心</b><button class="text-link" :disabled="!unreadCount || notifBusy" @click="readAllNotifications">全部已读</button></div>
                <div class="notif-list">
                  <button v-for="n in (notifications ?? [])" :key="n.id" class="notif-item" :class="{unread: !n.read}" @click="readNotification(n)">
                    <span class="notif-icon">{{ notifIcon(n.type) }}</span>
                    <span class="notif-main"><b>{{ n.title }}</b><small v-if="n.body">{{ n.body }}</small><small class="muted">{{ new Date(n.createdAt).toLocaleString('zh-CN') }}</small></span>
                    <span v-if="!n.read" class="notif-dot"></span>
                  </button>
                  <p v-if="!(notifications ?? []).length" class="muted empty-small">还没有消息。有人评论/回复你、rating 变动或获得荣誉时会在这里提醒。</p>
                </div>
              </div>
            </div>
            <div class="user-chip">
              <button class="user-button" @click="menuOpen=!menuOpen"><span class="user-avatar">{{ me?.name.slice(0,1) }}</span><span class="user-meta"><strong>{{ me?.name }}</strong><span v-if="me?.displayedTitle" class="title-chip" :style="{color:myTitle?.color ?? '#5b6472',borderColor:(myTitle?.color ?? '#5b6472')+'55'}">{{ myTitle?.icon }}{{ me?.displayedTitle }}</span><small>{{ me?.studentId }}</small></span><ChevronDown :size="14" /></button>
              <div v-if="menuOpen" class="menu-backdrop" @click="menuOpen=false"></div>
              <div v-if="menuOpen" class="user-menu">
                <button @click="menuOpen=false; openProfile()"><Settings :size="15" />个人设置</button>
                <button @click="doLogout"><LogOut :size="15" />退出登录</button>
              </div>
            </div>
          </div>
        </header>
        <div v-if="error" class="alert" role="alert"><AlertCircle :size="17" />{{ error }}<button class="icon-btn push" aria-label="关闭错误" @click="error='' "><X :size="16" /></button></div>
        <div v-if="notice" class="notice" role="status"><Check :size="16" />{{ notice }}</div>

        <ScoreboardReveal v-if="standings && revealOpen && standings.frozenRows" :frozen-rows="standings.frozenRows" :final-rows="standings.rows.map(r => ({ userId: r.userId, name: r.name || '已匿名', solved: r.solved, penalty: r.penalty, lastAcAt: r.lastAcAt, cells: r.cells }))" @close="revealOpen = false" />
        <main v-if="standings" class="history-page"><div class="page-heading"><div><div class="eyebrow">STANDINGS</div><h1>{{ standings.title }} · 排行榜</h1><p class="muted">{{ phaseLabel(standings.phase) }}<template v-if="standings.startsAt"> · {{ fmtTime(standings.startsAt) }}<template v-if="standings.endsAt"> – {{ fmtTime(standings.endsAt) }}</template></template> · {{ standings.kind === 'fun' ? '娱乐赛：按通过数排名' : 'ICPC 赛制：通过数优先，罚时 = 用时（分钟）+ 每次错误提交 20 分钟' }}<template v-if="standings.frozen"> · <b>已封榜</b>（结束自动解冻）</template><template v-if="standings.rated"> · Rated<template v-if="standings.settled">，已结算校内 rating</template></template></p></div><div class="heading-actions"><button class="button secondary" @click="openStandings(standings.contestId)"><RefreshCw :size="15" />刷新</button><button v-if="standings.freezeMinutes && standings.freezeMinutes > 0 && standings.phase === 'finished' && standings.frozenRows" class="button primary" @click="revealOpen = true"><Play :size="15" />滚榜</button><button class="button secondary" @click="exportStandingsCsv"><Download :size="15" />导出 CSV</button><button class="button secondary" @click="contestHome ? backToContest() : (standings=undefined, mockSummary ? (mockSummary=undefined, nav='mock', loadMocks()) : (nav='contests', loadContests()))"><ChevronLeft :size="15" />{{ contestHome ? '返回比赛主页' : mockSummary ? '返回模拟赛' : '返回比赛列表' }}</button></div></div>
          <div class="table-wrap standings-wrap"><table class="standings-table"><thead><tr><th>#</th><th>选手</th><th v-for="p in standings.problems" :key="p.problemId" class="cell-head" :class="{'cell-head-masked': p.letter === '?'}" :title="p.letter === '?' ? '该题题号尚未揭晓（AC≥50 或 ≥20% 参赛选手做出后逐步揭晓）' : p.title + ' · ' + p.rating">{{ p.letter }}</th><th>通过</th><th v-if="standings.kind !== 'fun'">罚时</th><th v-if="standings.rated && standings.settled">Rating</th></tr></thead>

            <tbody>
              <tr v-for="r in standings.rows" :key="r.userId" :class="{'own-row':r.userId===me?.id}">
                <td><span class="problem-index">{{ r.rank }}</span></td>
                <td><strong v-if="!r.anonymous">{{ r.name }}</strong><span v-else class="muted">已匿名</span><span v-if="!r.anonymous && r.title" class="title-chip" :style="{color:r.title.color,borderColor:r.title.color+'55'}">{{ r.title.icon }}{{ r.title.name }}</span><span v-if="r.clown" class="clown-badge" title="娱乐赛作弊处罚">🤡小丑</span><span v-for="(m,mi) in (r.medals ?? []).slice(0,6)" :key="mi" class="medal-dot" :title="m.name">{{ m.icon }}</span></td>
                <td v-for="(c, i) in r.cells" :key="i" class="standings-cell" :class="c.frozen ? (c.accepted && r.userId === me?.id ? 'frozen frozen-self-ac' : 'frozen') : c.accepted ? 'ac' : c.attempts ? 'wa' : ''"><span>{{ cellText(c, r.userId === me?.id) }}</span><small v-if="c.accepted && (!c.frozen || r.userId === me?.id)">{{ c.acMinutes }}</small></td>
                <td><strong>{{ r.solved }}</strong></td>
                <td v-if="standings.kind !== 'fun'" class="muted">{{ r.penalty }}</td>
                <td v-if="standings.rated && standings.settled"><span :class="(r.delta ?? 0) >= 0 ? 'success-text' : 'danger-text'"><b>{{ (r.delta ?? 0) >= 0 ? '+' : '' }}{{ r.delta }}</b></span></td>
              </tr>
            </tbody>
          </table><div v-if="!standings.rows.length" class="empty-state">{{ standings.phase === 'running' ? '比赛进行中，还没有选手提交。' : '本场还没有有效提交。' }}</div></div>
          <section v-if="standings.kind === 'mock' && mockSummary" class="work-panel mock-summary">
            <div class="section-toolbar"><h3><Timer :size="15" /> 赛后总结</h3><span class="muted">{{ mockSummary.solved }} / {{ mockSummary.problemCount }} 通过 · 罚时 {{ mockSummary.penalty }} · 时长 {{ mockSummary.durationMinutes }} 分钟</span><button class="button secondary push" :disabled="mockAiBusy || !aiConfigured" :title="aiConfigured ? 'AI 教练按本场时间线写复盘，存入笔记' : '先在个人设置 · AI 助手里配置 AI 服务'" @click="generateMockReview"><Sparkles :size="15" />AI 复盘</button></div>
            <div v-for="p in mockSummary.perProblem" :key="p.problemId" class="review-row">
              <span class="problem-index">{{ p.label }}</span>
              <button class="review-title" @click="select(p.problemId)"><strong>{{ p.title }}</strong><small class="muted">{{ p.accepted ? `${p.attempts} 次提交 · ${p.acMinute} 分钟 AC` : p.attempts ? `${p.attempts} 次提交未通过 · 最后判定 ${p.lastStatus}` : '未提交' }}</small></button>
              <span v-if="p.attempts" class="verdict" :class="p.accepted ? 'success' : 'failed'">{{ p.accepted ? '+' + (p.attempts > 1 ? p.attempts : '') : '-' + p.attempts }}</span><span v-else class="muted">—</span>
              <button class="button secondary" @click="select(p.problemId)"><Play :size="13" />重做</button>
            </div>
            <p class="muted">卡题提示：尝试次数最多、或 AC 分钟最大的题就是本场最大失分点——把它加进错题本隔天重做。</p>
            <section v-if="mockAiText" class="mock-ai-review"><h4 class="section-label"><Sparkles :size="14" /> AI 教练复盘</h4><article v-if="!mockAiBusy" class="markdown" v-html="renderedMockAi"></article><p v-else class="muted">{{ mockAiText }}</p></section>
          </section>
        </main>

        <main v-else-if="contestHome && !selected" class="history-page contest-home">
          <div class="page-heading kind-banner" :class="'kind-banner-' + (contestHome.kind ?? 'formal')"><div><div class="eyebrow">CONTEST · {{ kindLabel(contestHome.kind ?? 'formal') }}</div><h1>{{ contestHome.title }}<span v-if="contestHome.rated" class="rated-chip" title="结束后结算校内 rating">RATED</span><span v-if="contestHome.frozen" class="phase-badge running" title="排行榜已冻结，结束自动解冻">已封榜</span><span class="phase-badge" :class="contestHome.phase">{{ phaseLabel(contestHome.phase) }}</span></h1><p class="muted"><template v-if="contestHome.startsAt">{{ fmtTime(contestHome.startsAt) }}<template v-if="contestHome.endsAt"> – {{ fmtTime(contestHome.endsAt) }}</template> · </template>{{ contestHome.phase==='upcoming' ? contestHome.problemCount + ' 道题，开赛后公布' : contestHome.problems.length + ' 道题' }}<span v-if="contestHome.phase==='upcoming'" class="countdown-text"> · {{ untilText(contestHome.startsAt!) }} 后开赛</span><span v-else-if="contestHome.phase==='running' && contestHome.endsAt" class="countdown-text live"> · <span class="local-dot"></span>{{ untilText(contestHome.endsAt) }} 后结束</span><template v-if="contestHome.rated && contestHome.settled"> · 已结算校内 rating</template></p></div><div class="heading-actions"><button class="button secondary" @click="openContestHome(contestHome.id)"><RefreshCw :size="15" />刷新</button><button v-if="contestHome.kind !== 'mock'" class="button secondary" @click="openDiscussion(contestHome.id)"><MessageSquare :size="15" />讨论版<span v-if="discussions.length" class="muted">&nbsp;{{ discussions.length }}</span></button><button v-if="contestHome.phase!=='upcoming' && (contestHome.kind ?? 'formal') !== 'training' && !(contestHome.kind === 'mock' && contestHome.phase === 'running')" class="button secondary" @click="openStandings(contestHome.id)"><BarChart3 :size="15" />排行榜</button><button v-if="contestHome.kind === 'mock' && contestHome.phase === 'finished'" class="button primary" @click="openMockSummary(contestHome)"><Timer :size="15" />赛后总结</button><button v-if="contestHome.phase!=='upcoming'" class="button secondary" @click="openContest(contestHome.title)"><Layers :size="15" />在题库中筛选</button><button class="button secondary" @click="contestHome.kind === 'mock' ? backFromContestViews() : (contestHome=undefined, loadContests())"><ChevronLeft :size="15" />{{ contestHome.kind === 'mock' ? '返回模拟赛' : '返回比赛列表' }}</button></div></div>
          <article v-if="contestHome.description" class="markdown contest-description" v-html="contestDescription" v-math></article>
          <div class="contest-staff"><div><h4><Users :size="14" /> 出题人员</h4><div class="chips"><span v-for="u in contestHome.setters" :key="u.userId" class="chip">{{ u.name }}</span><span v-if="!contestHome.setters.length" class="muted">未公布</span></div></div><div><h4><Check :size="14" /> 内测人员</h4><div class="chips"><span v-for="u in contestHome.testers" :key="u.userId" class="chip">{{ u.name }}</span><span v-if="!contestHome.testers.length" class="muted">未公布</span></div></div></div>
          <div class="contest-clarifications"><div class="section-toolbar"><h3><Send :size="15" /> 问题反馈</h3><button v-if="contestHome.phase!=='upcoming' && contestHome.phase!=='finished'" class="button secondary" @click="askOpen=!askOpen">{{ askOpen ? '收起' : '我要提问' }}</button></div>
            <p class="muted" style="margin:0 0 8px">赛时疑问专用通道：向管理员提问（可关联题目），回复公开后所有人可见。</p>
            <form v-if="askOpen" class="ask-form" @submit.prevent="askQuestion"><select v-model="askDraft.problemId" aria-label="关联题目"><option value="">不关联具体题目</option><option v-for="p in contestHome.problems" :key="p.problemId" :value="p.problemId">{{ p.label }} · {{ p.title }}</option></select><textarea v-model="askDraft.question" rows="2" placeholder="向管理员提问（最多 2000 字符），回复公开后所有人可见" aria-label="问题内容"></textarea><button class="button primary" :disabled="askBusy || !askDraft.question.trim()" type="submit"><Send :size="14" />提交提问</button></form>
            <div class="clarify-list"><div v-for="row in feedbacks" :key="row.id" class="clarify-row"><div class="clarify-head"><span class="chip">{{ row.public ? '公开问答' : '我的提问' }}</span><span v-if="row.problemId" class="muted">{{ (contestHome.problems.find(p=>p.problemId===row.problemId)?.label ?? '') ? '题 ' + contestHome.problems.find(p=>p.problemId===row.problemId)!.label : '' }}</span><span class="muted">{{ row.asker }}</span></div><p class="clarify-question">{{ row.question }}</p><p v-if="row.answer" class="clarify-answer"><b>回复：</b>{{ row.answer }}</p></div><p v-if="!feedbacks.length" class="muted empty-small">暂无公开问答。{{ contestHome.phase==='running' ? '赛中遇到问题请点击「我要提问」。' : '' }}</p></div></div>
            <div v-if="contestHome.phase==='upcoming'" class="empty-state">题目将在开赛时公布，届时刷新本页即可。</div>
          <div v-else class="table-wrap compact"><table><thead><tr><th>编号</th><th>题目</th><th>出题人</th><th>难度</th><th>类型</th><th>通过</th><th>状态</th></tr></thead><tbody>
            <tr v-for="p in contestHome.problems" :key="p.problemId" tabindex="0" @keydown.enter="select(p.problemId)" @click="select(p.problemId)"><td><span class="problem-index">{{ p.label }}</span></td><td class="set-title"><strong>{{ p.title }}</strong><span v-if="p.firstBlood" class="medal-dot" title="本场比赛该题的首个 AC">🩸 {{ p.firstBlood.name }}</span></td><td class="muted">{{ p.authorName || '—' }}</td><td><b class="rating-cell" :style="{color:ratingColor(p.rating)}">{{ p.rating || '—' }}</b></td><td><span class="mode-badge" :style="{color:modeInfo(p.mode).color,background:modeInfo(p.mode).color+'12'}">{{ modeInfo(p.mode).label }}</span></td><td class="muted">{{ p.solvedBy }} 人</td><td><span v-if="statusOfId(p.problemId)" class="verdict" :class="statusOfId(p.problemId)==='AC'?'success':active(statusOfId(p.problemId))?'pending':'failed'">{{ statusOfId(p.problemId)==='AC'?'已解决':statusOfId(p.problemId) }}</span><span v-else class="muted">—</span></td></tr>
          </tbody></table><div v-if="!contestHome.problems.length" class="empty-state">这场比赛还没有公开的题目。</div></div>
        </main>

        <main v-else-if="discussionHome" class="history-page contest-home">
          <div class="page-heading"><div><div class="eyebrow">DISCUSSION · {{ kindLabel(discussionHome.kind ?? 'formal') }}</div><h1>{{ discussionHome.title }} · 讨论版</h1><p class="muted"><span class="phase-badge" :class="discussionHome.phase">{{ phaseLabel(discussionHome.phase) }}</span><template v-if="discussionHome.startsAt"> · {{ fmtTime(discussionHome.startsAt) }}<template v-if="discussionHome.endsAt"> – {{ fmtTime(discussionHome.endsAt) }}</template></template> · 开赛前与结束后自由交流，赛时锁定（赛中疑问请回主页使用问题反馈）· 出题组与管理员发布的「官方 · 声明/题解」帖按 Markdown 渲染</p></div><div class="heading-actions"><button class="button secondary" @click="openDiscussion(discussionHome.id)"><RefreshCw :size="15" />刷新</button><button class="button secondary" @click="backToContestFromDiscussion"><ChevronLeft :size="15" />返回比赛主页</button></div></div>
          <div class="contest-clarifications discussion-board"><div class="section-toolbar"><h3><MessageSquare :size="15" /> 全部讨论 · {{ discussions.length }}</h3><button v-if="canDiscuss" class="button secondary" @click="discussOpen=!discussOpen">{{ discussOpen ? '收起' : '发言' }}</button></div>
            <p v-if="!canDiscuss" class="muted lock-hint">🔒 比赛进行中，讨论版已锁定——赛中疑问请返回比赛主页，通过「问题反馈」向管理员提问。</p>
            <form v-if="discussOpen && canDiscuss" class="ask-form" @submit.prevent="postDiscussion"><textarea v-model="discussDraft" rows="2" placeholder="交流、求助、赛后复盘……（最多 2000 字符，所有人可见）" aria-label="讨论内容"></textarea><button class="button primary" :disabled="discussBusy || !discussDraft.trim()" type="submit"><Send :size="14" />发布</button></form>
            <div class="clarify-list"><div v-for="row in discussions" :key="row.id" class="clarify-row" :class="{'clarify-official': row.official || row.isAnnouncement}"><div class="clarify-head"><span v-if="row.isAnnouncement" class="chip announcement">公告</span><span v-else-if="row.official" class="chip official-chip">官方 · 声明/题解</span><span v-if="row.problemId" class="muted">{{ (discussionHome.problems.find(p=>p.problemId===row.problemId)?.label ?? '') ? '题 ' + discussionHome.problems.find(p=>p.problemId===row.problemId)!.label : '' }}</span><b class="cf-name" :class="{'cf-name-official': row.official}">{{ row.asker }}</b><span class="muted">{{ fmtTime(row.createdAt) }}</span></div><article v-if="row.official || row.isAnnouncement" class="markdown clarify-markdown" v-html="renderedDiscussions.get(row.id) || ''" v-math></article><p v-else class="clarify-question">{{ row.question }}</p><p v-if="row.answer" class="clarify-answer"><b>官方回复：</b><article class="markdown clarify-markdown" v-html="renderedDiscussionAnswer(row)" v-math></article></p>
              <div v-if="row.comments.length" class="comment-list">
                <div v-for="m in commentTree(row)" :key="m.id" class="cf-comment" :class="{'cf-comment-official': m.official}" :style="{marginLeft: Math.min(m.depth, 6) * 26 + 'px'}">
                  <span class="cf-avatar" :style="{background: m.official ? '#1e5ea8' : '#7d9174'}">{{ m.userName.slice(0,1) }}</span>
                  <div class="cf-comment-main">
                    <div class="cf-comment-head"><b class="cf-name" :class="{'cf-name-official': m.official}">{{ m.userName }}</b><span v-if="m.official" class="chip official-chip">官方</span><span class="muted">{{ fmtTime(m.createdAt) }}</span></div>
                    <p class="cf-comment-content">{{ m.content }}</p>
                    <div class="cf-comment-actions"><button v-if="canDiscuss" class="text-link" @click="replyTarget = replyTarget?.commentId === m.id && replyTarget?.postId === row.id ? undefined : { postId: row.id, commentId: m.id, name: m.userName }; replyDraft=''">回复</button><button v-if="m.userId === me?.id" class="text-link danger-text" @click="removeComment(row, m.id)">删除</button></div>
                    <div v-if="replyTarget?.postId === row.id && replyTarget?.commentId === m.id" class="cf-reply-form"><input v-model="replyDraft" autocomplete="off" :placeholder="'回复 @' + replyTarget.name + ' …（最多 1000 字符）'" maxlength="1000" @keyup.enter="postReply(row, m)" /><button class="button secondary" :disabled="busy || !replyDraft.trim()" @click="postReply(row, m)">发送</button></div>
                  </div>
                </div>
              </div>
              <div v-if="canDiscuss" class="comment-form"><input v-model="commentDrafts[row.id]" autocomplete="off" placeholder="发表评论…（最多 1000 字符）" aria-label="评论内容" maxlength="1000" @keyup.enter="postComment(row)" /><button class="button secondary" :disabled="busy || !(commentDrafts[row.id] ?? '').trim()" @click="postComment(row)"><Send :size="13" />评论</button></div>
            </div><p v-if="!discussions.length" class="muted empty-small">还没有讨论。{{ canDiscuss ? '来发第一帖吧。' : '' }}</p></div></div>
        </main>
        <main v-else-if="nav==='leaderboard' && !selected" class="history-page"><div class="page-heading"><div><div class="eyebrow">LEADERBOARD</div><h1>校内排行榜</h1><p class="muted">校内 rating 榜由 rated 比赛结算；Codeforces 榜基于绑定的 CF 账号；解题榜统计在本机通过的题目数。可在个人设置中选择匿名。</p></div><button class="button secondary" @click="loadLeaderboard"><RefreshCw :size="15" />刷新</button></div>
          <div class="set-bar"><div class="search-box"><Search :size="15" /><input v-model="leaderboardSearch" autocomplete="off" placeholder="搜索选手、学号或 CF 账号" aria-label="搜索排行榜" /></div><span class="muted">你的记录会高亮显示 · 匿名账号不会被姓名搜索命中</span></div><div class="panel-tabs lb-tabs">
            <button :class="{active:lbTab==='site'}" @click="lbTab='site'"><BarChart3 :size="16" />校内 rating</button>
            <button :class="{active:lbTab==='cf'}" @click="lbTab='cf'"><Trophy :size="16" />Codeforces rating</button>
            <button :class="{active:lbTab==='solved'}" @click="lbTab='solved'"><Check :size="16" />校内解题</button>
          </div>
          <div class="table-wrap"><table><thead><tr><th>名次</th><th>姓名</th><th>学号</th><th v-if="lbTab==='cf'">CF 账号</th><th v-if="lbTab==='cf'">Rating</th><th v-if="lbTab==='site'">校内 Rating</th><th v-if="lbTab==='site'">参赛场次</th><template v-if="lbTab!=='site'"><th>解题数</th><th>提交数</th></template></tr></thead>
            <tbody>
              <tr v-for="e in lbRows" :key="e.userId" :class="{'own-row':e.userId===me?.id}">
                <td><span class="problem-index">{{ e.rank }}</span></td>
                <td><strong v-if="!e.anonymous">{{ e.name }}</strong><span v-else class="muted">已匿名</span><span v-if="lbTab==='site' && e.siteRating != null" class="tier-chip" :style="{color:siteTier(e.siteRating).color,borderColor:siteTier(e.siteRating).color+'55'}">{{ siteTier(e.siteRating).icon }} {{ siteTier(e.siteRating).name }}</span></td>
                <td class="muted">{{ e.anonymous ? '已匿名' : e.studentId }}</td>
                <td v-if="lbTab==='cf'">{{ e.anonymous ? '已匿名' : e.cfHandle }}</td>
                <td v-if="lbTab==='cf'"><strong :style="{color: cfRankColor(e.cfRank)}">{{ e.cfRating ?? '—' }}</strong> <span class="muted cf-rank-label">{{ e.cfRank }}</span></td>
                <td v-if="lbTab==='site'"><strong :style="{color: ratingColor(e.siteRating ?? 0)}">{{ e.siteRating }}</strong></td>
                <td v-if="lbTab==='site'" class="muted">{{ e.contestsPlayed }}</td>
                <td v-if="lbTab!=='site'"><strong>{{ e.solvedCount }}</strong></td>
                <td v-if="lbTab!=='site'" class="muted">{{ e.submissionCount }}</td>
              </tr>
            </tbody>
          </table><div v-if="!booted" class="empty-state"><RefreshCw :size="16" class="spin" /> 正在加载排行榜…</div><div v-else-if="!lbRows.length" class="empty-state">{{ lbTab==='site' ? '还没有已结算的 rated 比赛。比赛结束后访问其排行榜即自动结算。' : lbTab==='cf' ? '还没有人绑定 Codeforces 账号。在个人设置中绑定后即可上榜。' : '还没有用户在本机通过题目。' }}</div></div>
        </main>

        <main v-else-if="nav==='history' && !selected" class="history-page"><div class="page-heading"><div><div class="eyebrow">SUBMISSIONS</div><h1>提交记录</h1><p class="muted">保留逐测试点评测结果；源码仅本人可见。</p></div><button class="button secondary" @click="loadHistory"><RefreshCw :size="15" />刷新</button></div>
          <div class="set-bar">
            <select v-model="historyScope" aria-label="范围筛选" @change="loadHistory()"><option value="all">全部选手</option><option value="mine">我的提交</option></select>
            <select v-model="historyStatus" aria-label="状态筛选" @change="loadHistory()"><option value="all">全部状态</option><option v-for="s in statusOptions" :value="s">{{ s }} · {{ statusLabel(s) }}</option></select>
            <select v-model="historyProblem" aria-label="题目筛选" @change="loadHistory()"><option value="all">全部题目</option><option v-for="p in problems" :value="p.id">{{ p.title }}</option></select>
            <button v-if="historyScope!=='all' || historyStatus!=='all' || historyProblem!=='all'" class="button secondary" @click="historyScope='all'; historyStatus='all'; historyProblem='all'; loadHistory()"><Filter :size="14" />清除筛选</button>
          </div>
          <div class="table-wrap"><table><thead><tr><th>状态</th><th>题目</th><th>提交者</th><th>类型</th><th>提交时间</th><th></th></tr></thead><tbody><tr v-for="s in history" :key="s.id" tabindex="0" @keydown.enter="openSubmission(s.id)" @click="openSubmission(s.id)"><td><span class="verdict" :class="s.status==='AC'?'success':active(s.status)?'pending':'failed'">{{ s.status }}</span></td><td>{{ s.title }}</td><td>{{ s.userName || '—' }}</td><td>{{ modeInfo(s.mode).label }}</td><td class="muted">{{ new Date(s.createdAt).toLocaleString('zh-CN') }}</td><td><ArrowUpRight :size="16" /></td></tr></tbody></table><div v-if="!booted" class="empty-state"><RefreshCw :size="16" class="spin" /> 正在加载提交记录…</div><div v-else-if="!history.length" class="empty-state">没有符合条件的提交记录。</div></div></main>

        <main v-else-if="nav==='contests' && !selected" class="history-page"><div class="page-heading"><div><div class="eyebrow">CONTESTS</div><h1>比赛</h1><p class="muted">AtCoder 式时间窗：未开赛的题目对选手隐藏，开赛后自动公布；rated 比赛结束后访问排行榜即结算校内 rating。</p></div><button class="button secondary" @click="loadContests(); loadList()"><RefreshCw :size="15" />刷新</button></div>
          <div class="set-bar"><label>比赛阶段<select v-model="contestPhase"><option value="all">全部比赛</option><option value="running">进行中</option><option value="upcoming">未开始</option><option value="finished">已结束</option><option value="open">长期开放</option></select></label><label>类型<select v-model="contestKindFilter"><option value="all">全部类型</option><option v-for="k in ['formal','monthly','fun','training']" :key="k" :value="k">{{ kindLabel(k) }}</option></select></label><span class="muted">{{ shownContests.length }} 场比赛</span></div><div class="contest-list">
            <div v-for="c in shownContests" :key="c.id" class="contest-row" :class="{upcoming: c.phase==='upcoming'}">
              <button class="contest-main" @click="openContestHome(c.id)">
                <span class="contest-title-line"><span class="kind-badge" :class="'kind-' + (c.kind ?? 'formal')">{{ kindLabel(c.kind ?? 'formal') }}</span><Trophy :size="16" class="success-text" /><strong>{{ c.title }}</strong><span v-if="c.rated" class="rated-chip" title="结束后结算校内 rating">RATED</span><span class="phase-badge" :class="c.phase">{{ phaseLabel(c.phase) }}</span></span>
                <span class="contest-info">
                  <span class="muted">{{ c.phase==='upcoming' ? '题目开赛后公布 · 点击查看比赛主页' : c.count + ' 道题 · 点击查看比赛主页' }}</span>
                  <span v-if="c.startsAt" class="muted contest-time"><Clock :size="13" />{{ fmtTime(c.startsAt) }}<template v-if="c.endsAt"> – {{ fmtTime(c.endsAt) }}</template></span>
                  <span v-if="c.phase==='upcoming'" class="countdown-text">{{ untilText(c.startsAt!) }} 后开赛</span>
                  <span v-else-if="c.phase==='running' && c.endsAt" class="countdown-text live"><span class="local-dot"></span>{{ untilText(c.endsAt) }} 后结束</span>
                </span>
              </button>
              <button class="button secondary" @click="openDiscussion(c.id)"><MessageSquare :size="14" />讨论</button>
              <button v-if="c.phase!=='upcoming' && (c.kind ?? 'formal') !== 'training'" class="button secondary" @click="openStandings(c.id)"><BarChart3 :size="14" />排行榜</button>
            </div>
            <div class="contest-row">
              <button class="contest-main" @click="openContest('none')"><span class="contest-title-line"><Layers :size="16" class="muted" /><strong>未分组</strong><span class="phase-badge open">长期开放</span></span><span class="contest-info"><span class="muted">{{ ungrouped }} 道题 · 点击进入题库</span></span></button>
            </div>
          </div>
          <div v-if="!booted" class="empty-state"><RefreshCw :size="16" class="spin" /> 正在加载比赛…</div>
          <div v-else-if="!contests.length" class="empty-state">还没有比赛。管理员可在 /admin 的「比赛管理」中创建。</div>
        </main>

        <main v-else-if="nav==='activity' && !selected" class="history-page">
          <ActivityCenter :problems="problems" :solved-ids="training?.solvedProblemIds ?? []" :review-due-problem-id="review?.due[0]?.problemId" @open-problem="id => select(id)" />
        </main>

        <main v-else-if="nav==='skills' && !selected" class="history-page">
          <SkillTree :problems="problems" :solved-ids="training?.solvedProblemIds ?? []" :focus="skillFocus" :loading="!booted" @practice="practiceFromSkill" />
        </main>

        <main v-else-if="nav==='stats' && !selected" class="history-page">
          <StatsDashboard :problems="problems" :solved-ids="training?.solvedProblemIds ?? []" :name="me?.name || '选手'" />
        </main>

        <main v-else-if="nav==='lists' && !selected" class="history-page">
          <ProblemLists :problems="problems" :solved-ids="training?.solvedProblemIds ?? []" :attempted-ids="training?.attemptedProblemIds ?? []" @open-problem="id => select(id)" @start-mock="startMockFromList" />
        </main>

        <main v-else-if="nav==='mock' && !selected" class="history-page">
          <div class="page-heading"><div><div class="eyebrow">MOCK CONTEST</div><h1>模拟赛</h1><p class="muted">VP 训练场：选题组、定时长，赛内不看排行榜，结束后出完整总结（时间线 / 罚时 / 卡题分析）。</p></div><div class="heading-actions"><button class="button primary" @click="mockCreating = !mockCreating"><Timer :size="15" />{{ mockCreating ? '收起' : '开始模拟赛' }}</button><button class="button secondary" @click="vpOpen = true; vpQuery = ''; vpPreview = undefined; vpPicked = []; vpLog = []"><Globe :size="15" />CF 真赛 VP</button><button class="button secondary" @click="loadMocks"><RefreshCw :size="15" />刷新</button></div></div>
          <div v-if="mockCreating" class="work-panel mock-create">
            <div class="set-bar">
              <div class="search-box"><Search :size="15" /><input v-model="mockSearch" autocomplete="off" placeholder="搜索题名挑选题目…" aria-label="搜索题名" /></div>
              <select v-model.number="mockDuration" aria-label="比赛时长"><option v-for="m in [60, 90, 120, 150, 180]" :key="m" :value="m">{{ m }} 分钟</option></select>
              <input v-model="mockTitle" class="mock-title-input" autocomplete="off" placeholder="标题（留空自动生成）" aria-label="模拟赛标题" />
            </div>
            <div class="chips mock-picked"><span v-for="pid in mockPicked" :key="pid" class="chip" title="点击移除" @click="mockPicked = mockPicked.filter(x => x !== pid)">{{ problems.find(p => p.id === pid)?.title ?? pid }} ✕</span><span v-if="!mockPicked.length" class="muted">从下方结果点选题目（建议按真实赛制混难度）</span><span v-else class="muted">已选 {{ mockPicked.length }} 道</span></div>
            <div class="problem-list mock-pick-list">
              <button v-for="p in mockCandidates" :key="p.id" class="problem-link" :class="{current: mockPicked.includes(p.id)}" @click="mockPicked.includes(p.id) ? mockPicked = mockPicked.filter(x => x !== p.id) : mockPicked.push(p.id)">
                <span class="problem-link-content"><strong>{{ p.title }}</strong><span><b :style="{color: ratingColor(p.rating)}">{{ p.rating || '—' }}</b> · {{ p.testCount }} 点</span></span><Check v-if="mockPicked.includes(p.id)" :size="14" />
              </button>
              <p v-if="!mockCandidates.length" class="muted empty-small">没有匹配的题目。</p>
            </div>
            <div class="profile-actions"><button class="button primary" :disabled="mockBusy || !mockPicked.length" @click="createMock"><Play :size="14" />开始计时</button><span class="muted">点击即开赛：立即进入考场视图，时长 {{ mockDuration }} 分钟，结束后出赛后总结。</span></div>
          </div>
          <div class="contest-list">
            <div v-for="m in mocks" :key="m.id" class="contest-row">
              <button class="contest-main" @click="m.phase === 'running' ? openContestHome(m.id) : openMockSummary(m)">
                <span class="contest-title-line"><span class="kind-badge kind-mock">{{ kindLabel('mock') }}</span><Timer :size="15" class="success-text" /><strong>{{ m.title }}</strong><span class="phase-badge" :class="m.phase">{{ phaseLabel(m.phase) }}</span></span>
                <span class="contest-info">
                  <span class="muted">{{ m.problemCount }} 道题 · {{ m.durationMinutes }} 分钟</span>
                  <span v-if="m.phase === 'running' && m.endsAt" class="countdown-text live"><span class="local-dot"></span>{{ untilText(m.endsAt) }} 后结束 · 点此进入考场</span>
                  <span v-else-if="m.phase === 'finished'" class="muted">成绩：{{ m.solved }} / {{ m.problemCount }} · 罚时 {{ m.penalty }} · 点此看总结</span>
                </span>
              </button>
              <button v-if="m.phase === 'finished'" class="button secondary" @click="openMockSummary(m)"><BarChart3 :size="14" />总结</button>
              <button class="button secondary" @click="abandonMock(m)">放弃</button>
            </div>
            <p v-if="!mocks?.length" class="muted empty-small">还没有模拟赛。选一组题开始第一场 VP。</p>
          </div>
        </main>

        <main v-else-if="nav==='review' && !selected" class="history-page">
          <ReviewBridgeCard @open-problem="id => select(id)" @open-lists="nav='lists'; selected=undefined" @synced="loadReview(); loadList()" />
          <ReviewNotebook :data="review" :loading="!booted" @open-problem="id => select(id)" @refresh="loadReview()" />
        </main>

        <main v-else-if="!selected" class="history-page"><TrainingOverview :data="training" :problems="problems" :name="me?.name || '选手'" @open="select" @history="nav='history'; historyScope='mine'; loadHistory()" /><div class="page-heading"><div><div class="eyebrow">PROBLEM SET <span class="tiny-rule"></span> {{ setRows.length }} / {{ problems.length }}</div><h1>题库</h1><p class="muted">点击任意一行进入题目；支持按关键词、难度、类型、比赛与做题状态筛选。</p></div></div>
          <div class="set-bar">
            <div class="search-box"><Search :size="15" /><input v-model="search" autocomplete="off" placeholder="搜索题名…" aria-label="搜索题名" /></div>
            <select v-model="sortBy" aria-label="题库排序"><option value="default">默认顺序</option><option value="rating-asc">难度从低到高</option><option value="rating-desc">难度从高到低</option><option value="popular">通过人数最多</option></select><select v-model="filter" aria-label="类型筛选"><option value="all">全部类型</option><option v-for="m in modes" :value="m.value">{{ m.label }}</option></select>
            <select v-model="ratingBand" aria-label="难度筛选"><option v-for="b in ratingBands" :value="b.value">{{ b.label }}</option></select>
            <select v-model="contestFilter" aria-label="比赛筛选"><option value="all">全部比赛</option><option v-for="c in contests" :value="c.title">{{ c.title }}</option><option value="none">未分组</option></select><select v-model="tagFilter" aria-label="标签筛选"><option value="all">全部标签</option><option v-for="t in allTags" :key="t" :value="t">{{ t }}</option></select>
            <select v-model="statusFilter" aria-label="状态筛选"><option value="all">全部状态</option><option value="solved">已解决</option><option value="attempted">尝试过</option><option value="unsolved">未解决</option></select>
            <button class="button secondary" title="同步你在 Codeforces 的已刷题清单，防重复刷" @click="openCfHistory"><Clock :size="14" />CF 历史</button>
            <button v-if="search||filter!=='all'||contestFilter!=='all'||statusFilter!=='all'||ratingBand!=='all'||tagFilter!=='all'" class="button secondary" @click="search=''; filter='all'; contestFilter='all'; statusFilter='all'; ratingBand='all'; tagFilter='all'"><Filter :size="14" />清除筛选</button>
            <button v-if="tagFilter!=='all' && skillNodeByTag(tagFilter)" class="button secondary skill-return" @click="openSkill(tagFilter)"><GraduationCap :size="14" />在学习页查看「{{ skillNodeByTag(tagFilter)!.name }}」</button>
          </div>
          <div class="table-wrap compact"><table><thead><tr><th>编号</th><th>题目</th><th>比赛</th><th>难度</th><th>类型</th><th>测试点</th><th>通过</th><th>状态</th></tr></thead>
            <tbody>
              <tr v-for="(p,i) in setRows" :key="p.id" tabindex="0" @keydown.enter="select(p.id)" @click="select(p.id)">
                <td><span class="problem-index">{{ p.contestLabel || String(i+1).padStart(2,'0') }}</span></td>
                <td class="set-title"><strong>{{ p.title }}</strong><span v-if="isCfSolved(p)" class="cf-done" title="你在 Codeforces 已通过该题（来自 CF 已刷清单）">CF 已刷</span></td>
                <td class="muted">{{ p.contestTitle || '未分组' }}</td>
                <td><b class="rating-cell" :style="{color:ratingColor(p.rating)}">{{ p.rating || '—' }}</b></td>
                <td><span class="mode-badge" :style="{color:modeInfo(p.mode).color,background:modeInfo(p.mode).color+'12'}">{{ modeInfo(p.mode).label }}</span></td>
                <td class="muted">{{ p.testCount }}</td>
                <td class="muted">{{ p.solvedBy ?? 0 }} 人</td>
                <td><span v-if="statusOf(p)" class="verdict" :class="statusOf(p)==='AC'?'success':active(statusOf(p))?'pending':'failed'">{{ statusOf(p)==='AC'?'已解决':statusOf(p) }}</span><span v-else class="muted">—</span></td>
              </tr>
            </tbody>
          </table><div v-if="!booted" class="empty-state"><RefreshCw :size="16" class="spin" /> 正在加载题目…</div><div v-else-if="!setRows.length" class="empty-state">没有符合条件的题目。</div></div>
        </main>

        <main v-else-if="selected" class="workspace">
          <div class="page-heading"><div><div class="eyebrow">PROBLEM <span class="tiny-rule"></span> {{ info.short }}</div><h1>{{ selected.title }}</h1><div class="problem-meta"><span class="mode-badge" :style="{color:info.color,background:info.color+'12'}">{{ info.label }}</span><span>{{ selected.limits.cpuMs }} ms</span><span>{{ selected.limits.memoryMiB }} MiB</span><span>{{ selected.tests.length }} 个测试点</span><span v-if="selected.authorName">出题人 · {{ selected.authorName }}</span><span v-if="bridgeTagOf(selected)" class="mode-badge" title="回解导入的题目：复习调度在回解，AC 后自动回写重做结果" style="color:#1e5ea8;background:#e8f0fa">回解 · 重做</span><span v-if="contestFirstBlood" class="medal-dot" title="本场比赛该题的首个 AC">🩸 一血 · {{ contestFirstBlood.name }}</span><span v-for="t in (selected.tags ?? [])" :key="t" class="mode-badge" :class="{'tag-link': !!skillNodeByTag(t)}" :title="skillNodeByTag(t) ? '在学习页查看「' + skillNodeByTag(t)!.name + '」' : ''" style="color:#637766;background:#f2f6eb" @click="openSkill(t)">{{ t }}</span><span v-if="selected.contestTitle" class="muted">{{ selected.contestTitle }}<template v-if="selected.contestLabel"> · {{ selected.contestLabel }}</template></span></div></div><div class="heading-actions"><button v-if="bridgeTagOf(selected)" class="button secondary" :disabled="busy" @click="writebackBridge"><Link2 :size="15" />回写回解</button><button class="button secondary" @click="openListPicker"><ListChecks :size="15" />题单</button><button v-if="inNotebook" class="button secondary" @click="removeFromNotebook"><NotebookPen :size="15" />已在错题本 · 移出</button><button v-else class="button secondary" @click="addToNotebook"><NotebookPen :size="15" />加入错题本</button><button class="button secondary" @click="contestHome ? backToContest() : back()"><ChevronLeft :size="15" />{{ contestHome ? '返回比赛主页' : '返回题库' }}</button></div></div>
          <div class="work-grid">
            <section class="work-panel">
              <div class="panel-tabs"><button :class="{active:tab==='statement'}" @click="tab='statement'"><BookOpen :size="16" />题目说明</button><button :class="{active:tab==='code'}" @click="tab='code'"><Code2 :size="17" />编写代码</button><button :class="{active:tab==='note'}" @click="tab='note'"><NotebookPen :size="16" />笔记</button><button :class="{active:tab==='duel'}" @click="tab='duel'"><GitCompare :size="16" />对拍</button><span class="push file-label">{{ tab==='code'?'main.cpp':tab==='note'?'notes.md':tab==='duel'?'brute.cpp':'README.md' }}</span></div>
              <div v-if="tab==='statement'" class="statement-area"><div class="mode-callout" :style="{'--mode':info.color}"><span class="callout-icon"><Layers :size="19" /></span><div><strong>{{ info.label }}</strong><p>{{ info.description }}</p></div></div><article class="markdown" v-html="rendered" v-math></article><article v-if="selected.editorial" class="markdown editorial-block" v-math><h2>题解 · Editorial</h2><div v-html="renderedEditorial"></div></article><PublicFlowPreview v-if="selected.communicationSample" :sample="selected.communicationSample" /><div v-if="selected.protocol" class="protocol-note"><strong>读写约定</strong><p>{{ selected.protocol }}</p></div><div class="sample-grid" v-if="selected.tests[0] && (selected.tests[0].input || selected.tests[0].answer)"><div><div class="sample-label">{{ selected.mode === 'Multiprocess' ? '测试数据（仅调度器读取）' : '示例输入' }}<button class="copy-btn" v-if="selected.tests[0].input" @click="copySample(selected.tests[0].input, 'in')"><Copy :size="12" />{{ copiedSample==='in' ? '已复制' : '复制' }}</button></div><pre>{{ selected.tests[0].input || '（由评测程序提供）' }}</pre></div><div><div class="sample-label">{{ selected.mode === 'Multiprocess' ? '参考判定（仅调度器读取）' : '参考答案' }}<button class="copy-btn" v-if="selected.tests[0].answer" @click="copySample(selected.tests[0].answer, 'ans')"><Copy :size="12" />{{ copiedSample==='ans' ? '已复制' : '复制' }}</button></div><pre>{{ selected.tests[0].answer || '（由判题程序决定）' }}</pre></div></div><div class="statement-footer"><span>{{ latest ? '最近提交：'+statusLabel(latest.status) : '准备好后，切换到代码编辑器开始。' }}</span><button class="button secondary" @click="aiHintsOpen = !aiHintsOpen"><Sparkles :size="14" />AI 点拨</button><button class="button primary" @click="tab='code'">开始编写<ChevronRight :size="16" /></button></div></div>
              <AiTutorPanel v-if="tab==='statement' && aiHintsOpen && selected" mode="hints" :problem="selected" :attempts="aiAttempts" :last-status="aiLastStatus" />
              <template v-else-if="tab==='code'"><div class="editor-toolbar"><span><span class="file-dot"></span>C++23 <span class="muted">/ GNU G++</span></span><div class="toolbar-actions"><button @click="loadExample()">读写模板</button><label><Upload :size="13" />载入 .cpp<input hidden type="file" accept=".cpp,.cc,.cxx" @change="uploadCode" /></label></div></div><div class="editor-keymap"><CodeEditor v-model="source" @submit="submit" /></div><div class="editor-footer"><span><span class="local-dot"></span>{{ draftSaved }} · <kbd>Ctrl</kbd>+<kbd>Enter</kbd> 提交</span><kbd>UTF-8</kbd></div></template>
              <div v-else-if="tab==='duel'" class="brute-workspace">
                <p class="muted">对拍：贴一份「暴力/候选程序」用本题全部测试点逐点运行。全 AC 只说明现有数据无法区分它（数据可能不够强）；WA/TLE 则帮你定位正解漏洞或验证数据强度。首个非 AC 即停。</p>
                <textarea v-model="bruteSource" class="brute-source" rows="10" placeholder="// 与评测同语义：stdin 读入、stdout 输出，按题目时限运行" aria-label="暴力程序源码"></textarea>
                <div class="note-footer"><span class="muted">{{ selected.tests.length }} 个测试点</span><button class="button secondary" :disabled="bruteBusy || !bruteSource.trim() || !selected.tests.length" @click="runBrute"><Play :size="14" />运行对拍</button></div>
                <div v-if="bruteRows?.length" class="brute-cases">
                  <span v-for="r in bruteRows" :key="r.name" class="brute-case" :class="r.verdict === 'AC' ? 'brute-ok' : 'brute-warn'">#{{ r.name }} {{ r.verdict }}<small>{{ Math.round(r.cpuMs) }}ms</small></span>
                </div>
                <p v-if="bruteEvidence" class="brute-note" :class="bruteEvidence.tone">{{ bruteEvidence.text }}<template v-if="bruteStopped">（已在首个非 AC 测试点停止）</template></p>
              </div>
              <div v-else class="note-area"><textarea v-model="noteText" class="note-input" rows="12" placeholder="解题思路、坑点、关键结论……（Markdown，仅自己可见；清空并保存即删除）" aria-label="题目笔记"></textarea><div class="note-footer"><span class="muted">{{ noteText.length }} / 50000 字符</span><div class="note-footer-actions"><button class="button secondary" @click="aiRecapOpen = !aiRecapOpen"><Bot :size="14" />AI 复盘</button><button class="button secondary" :disabled="busy || noteText.length > 50000" @click="saveNote"><Check :size="14" />保存笔记</button></div></div><AiTutorPanel v-if="aiRecapOpen && selected" mode="recap" :problem="selected" :source="snapshotSource" :attempts="aiAttempts" :last-status="aiLastStatus" @append-note="md => noteText = appendRecap(noteText, md)" /><article v-if="noteText.trim()" class="markdown note-preview" v-html="renderedNoteHtml" v-math></article></div>
              <div class="submit-bar"><div><span class="language-pill">C++23</span><span class="muted">-O2 · 标准输入输出</span></div><button v-if="running && canViewSource" class="button secondary" @click="cancel"><Square :size="14" />取消评测</button><button v-else class="button primary" :disabled="busy || !source.trim() || !selected.tests.length" @click="submit"><Play :size="15" fill="currentColor" />提交评测</button></div>
            </section>
            <div v-if="result?.status==='AC' && (selected.tags ?? []).some(t => skillNodeByTag(t))" class="skill-gain">
              <GraduationCap :size="16" />
              <span>已点亮知识点：</span>
              <button v-for="t in (selected.tags ?? []).filter(t => skillNodeByTag(t))" :key="t" class="skill-gain-chip" @click="openSkill(t)">{{ t }}<ChevronRight :size="13" /></button>
            </div>
            <JudgeResult :result="result" :submission="submission" :limits="submissionContext?.limits" :total="submissionContext?.testCount ?? result?.cases.length ?? 0" :mode="submissionContext?.mode ?? submission?.mode ?? selected?.mode" :connection="connection" :memory-metric="environment?.memoryMetric" :source-visible="canViewSource" title="评测结果" @inspect="expanded=$event" @source="showSnapshot=true" @refresh="submission && openSubmission(submission.id)"></JudgeResult>
          </div>
          <div v-if="result && result.status !== 'AC' && !active(result.status) && canViewSource" class="ai-diagnosis-bar"><button class="button secondary" @click="aiDiagnosisOpen = !aiDiagnosisOpen"><Bot :size="15" />AI 诊断</button><span class="muted">把失败判定与源码交给 AI，定位算法/实现问题</span></div>
          <AiTutorPanel v-if="aiDiagnosisOpen && selected" mode="diagnosis" :problem="selected" :source="snapshotSource" :verdict-summary="aiVerdictSummary" :attempts="aiAttempts" :last-status="aiLastStatus" />
          <footer class="workspace-footer"><span>ACM ONLINE JUDGE</span><span>五种评测模式，一个在线工作台。</span><span>仅用于可信代码训练</span></footer>
        </main>
      </div>

      <CaseInspector :value="currentCase" @close="expanded=undefined" />

      <div v-if="showSnapshot" class="modal-backdrop"><section class="modal" role="dialog" aria-modal="true" aria-label="提交源码"><header class="modal-header"><h2>本次提交源码 · {{ submission?.title }}</h2><button class="icon-btn" aria-label="关闭源码" @click="showSnapshot=false"><X :size="20" /></button></header><CodeEditor v-model="snapshotSource" read-only /></section></div>

      <div v-if="listPickerOpen" class="modal-backdrop"><section class="modal small-modal" role="dialog" aria-modal="true" aria-label="我的题单"><header class="modal-header"><h2>我的题单</h2><button class="icon-btn" aria-label="关闭题单" @click="listPickerOpen=false"><X :size="20" /></button></header>
        <div class="modal-body">
          <p class="muted">勾选把「{{ selected?.title }}」加入题单，再点一次移除；或在下方就地新建。</p>
          <div v-if="myLists.length" class="list-picker">
            <button v-for="l in myLists" :key="l.id" class="list-row" :class="{on: inList(l)}" @click="toggleList(l)"><span class="list-check">{{ inList(l) ? '✓' : '' }}</span><strong>{{ l.title }}</strong><span class="muted push">{{ l.count }} 题</span></button>
          </div>
          <p v-else class="muted empty-small">还没有题单，新建一个吧。</p>
          <div class="list-new"><input v-model="listDraft" placeholder="新题单标题（≤60 字）" maxlength="60" aria-label="新题单标题" @keyup.enter="createListAndAdd" /><button class="button secondary" :disabled="busy || !listDraft.trim()" @click="createListAndAdd"><Plus :size="14" />新建并加入</button></div>
        </div>
      </section></div>

      <div v-if="cfHistoryOpen" class="modal-backdrop"><section class="modal small-modal" role="dialog" aria-modal="true" aria-label="CF 已刷历史"><header class="modal-header"><h2>CF 已刷历史</h2><button class="icon-btn" aria-label="关闭" @click="cfHistoryOpen=false"><X :size="20" /></button></header>
        <div class="modal-body">
          <p class="muted">同步你在 Codeforces 的 AC 清单：已在题库的标「已在题库」，没练过的可勾选批量导入（约 3 秒/题，无评级题会跳过）。</p>
          <div class="list-new"><input v-model="cfHandleInput" autocomplete="off" placeholder="CF handle（默认用已绑定账号）" @keyup.enter="syncCfHistory" /><button class="button secondary" :disabled="cfBusy || busy" @click="syncCfHistory"><RefreshCw :size="14" />同步</button></div>
          <p v-if="cfNotice" class="muted">{{ cfNotice }}</p>
          <div v-if="cfHistory?.items?.length" class="problem-list cf-history-list">
            <button v-for="item in cfHistory.items" :key="item.key" class="problem-link" :class="{current: cfPicked.includes(item.key)}" :disabled="cfInLibrary(item.key) || cfImporting" @click="!cfInLibrary(item.key) && toggleCfPick(item.key)">
              <span class="problem-link-content"><strong>{{ item.name }}</strong><span>{{ item.key }} · <b :style="{color: ratingColor(item.rating ?? 0)}">{{ item.rating ?? '—' }}</b> · {{ item.acCount }} 次 AC</span></span>
              <span class="muted">{{ cfInLibrary(item.key) ? '已在题库' : cfPicked.includes(item.key) ? '已勾选' : '' }}</span>
            </button>
          </div>
          <p v-else-if="cfHistory" class="muted empty-small">这份 handle 在 CF 上还没有 AC 记录。</p>
          <div v-if="cfPicked.length" class="list-new"><button class="button primary" :disabled="cfImporting" @click="importPicked"><Download :size="14" />导入所选（{{ cfPicked.length }}）</button><span v-if="cfImporting" class="muted">{{ cfImportDone }} / {{ cfImportTotal }} …每题约 3 秒，请勿关闭</span></div>
          <div v-if="cfImportLog.length" class="cf-import-log"><span v-for="(l, i) in cfImportLog.slice(0, 8)" :key="i" class="muted">{{ l }}</span></div>
        </div>
      </section></div>

      <div v-if="vpOpen" class="modal-backdrop"><section class="modal small-modal" role="dialog" aria-modal="true" aria-label="CF 真赛 VP"><header class="modal-header"><h2>CF 真赛 VP</h2><button class="icon-btn" aria-label="关闭" @click="vpOpen=false"><X :size="20" /></button></header>
        <div class="modal-body">
          <p class="muted">输入 Codeforces 比赛 ID 或链接，拉取官方题集；已入库标「已在题库」、你刷过的标「CF 已刷」（默认排除，做过再 VP 会虚高）。导入完成后立即开赛。</p>
          <div class="list-new"><input v-model="vpQuery" autocomplete="off" placeholder="比赛 ID（如 2280）或比赛链接" @keyup.enter="fetchVpPreview" /><button class="button secondary" :disabled="busy || vpImporting" @click="fetchVpPreview"><RefreshCw :size="14" />获取赛题</button></div>
          <template v-if="vpPreview">
            <div class="chips mock-picked"><span class="muted">{{ vpPreview.name }} · {{ vpPreview.problems.length }} 题 · 官方时长 {{ vpPreview.durationMinutes }} 分钟</span></div>
            <div class="problem-list cf-history-list">
              <button v-for="p in vpPreview.problems" :key="p.key" class="problem-link" :class="{current: vpPicked.includes(p.key)}" :disabled="p.inLibrary || vpImporting" @click="!p.inLibrary && toggleVpPick(p.key)">
                <span class="problem-link-content"><strong>{{ p.index }} · {{ p.name || vpPreview.name }}</strong><span><b :style="{color: ratingColor(p.rating)}">{{ p.rating || '—' }}</b> · {{ p.key }}</span></span>
                <span class="muted">{{ p.inLibrary ? '已在题库' : p.solved ? 'CF 已刷' : vpPicked.includes(p.key) ? '已勾选' : '' }}</span>
              </button>
            </div>
            <label class="checkbox"><input type="checkbox" v-model="vpIncludeSolved" @change="vpIncludeSolvedToggle" :disabled="vpImporting" /> 把已刷过的题也排进考场（默认排除）</label>
            <div class="list-new"><label class="backup-import-label">时长<input v-model.number="vpDuration" type="number" min="10" max="300" step="10" style="width:80px" /> 分钟（10–300）</label></div>
            <div class="list-new"><button class="button primary" :disabled="vpImporting || !vpPicked.length" @click="launchVp"><Play :size="14" />导入并开赛（{{ vpPicked.length }}）</button><span v-if="vpImporting" class="muted">{{ vpDone }} / {{ vpTotal }} …每题约 3 秒，请勿关闭</span></div>
            <div v-if="vpLog.length" class="cf-import-log"><span v-for="(l, i) in vpLog.slice(0, 10)" :key="i" class="muted">{{ l }}</span></div>
          </template>
        </div>
      </section></div>

      <div v-if="showProfile" class="modal-backdrop"><section class="modal" role="dialog" aria-modal="true" aria-label="个人设置"><header class="modal-header"><div><span class="eyebrow">PROFILE</span><h2>个人设置</h2></div><button class="icon-btn" aria-label="关闭设置" @click="showProfile=false"><X :size="20" /></button></header>
        <div class="modal-body profile-body">
          <div v-if="error" class="alert"><AlertCircle :size="17" />{{ error }}<button class="icon-btn push" aria-label="关闭错误" @click="error=''"><X :size="16" /></button></div>
          <div class="panel-tabs profile-tabs"><button :class="{active:profileSection==='account'}" @click="profileSection='account'">资料与隐私</button><button :class="{active:profileSection==='honors'}" @click="profileSection='honors'">荣誉墙</button><button :class="{active:profileSection==='security'}" @click="profileSection='security'">账号安全</button><button :class="{active:profileSection==='ai'}" @click="profileSection='ai'">AI 助手</button><button :class="{active:profileSection==='cf'}" @click="profileSection='cf'">Codeforces</button></div>
          <div v-if="profileSection==='account'">          <h3 class="section-label">基本资料</h3>
          <p class="site-rating-line">校内 Rating <b :style="{color: ratingColor(me?.siteRating ?? 0)}">{{ me?.siteRating ?? '—' }}</b><span v-if="me?.siteRating != null" class="tier-chip" :style="{color:siteTier(me?.siteRating).color,borderColor:siteTier(me?.siteRating).color+'55'}">{{ siteTier(me?.siteRating).icon }} {{ siteTier(me?.siteRating).name }}</span><span class="muted">{{ me?.siteRating == null ? '参加 rated 比赛并在结束后查看排行榜即可自动定级' : '随 rated 比赛结算更新' }}</span></p>
          <p class="site-rating-line">贡献值 <b>{{ me?.contribution ?? 0 }}</b><span class="muted">每参加一次内测训练赛 +2，管理员可手动调整</span></p>
          <div class="form-grid">
            <label>姓名<input v-model="profileForm.name" autocomplete="off" /></label>
            <label>邮箱<input v-model="profileForm.email" type="email" autocomplete="off" /></label>
          </div>
          <label class="checkbox"><input type="checkbox" v-model="profileForm.anonymous" /> 在排行榜中匿名（保留名次，隐藏姓名 / 学号 / CF 账号）</label>
          <div class="privacy-preview">榜单展示预览：{{ profileForm.anonymous ? '已匿名 · 姓名、学号与 CF 账号隐藏' : profileForm.name+' · '+me?.studentId }}</div><div class="profile-actions"><button class="button secondary" :disabled="busy" @click="saveProfile">保存资料</button></div>

</div><div v-else-if="profileSection==='honors'">
          <h3 class="section-label">勋章墙 · {{ myHonors.filter(h=>h.type==='medal').length }}</h3>
          <div class="medal-wall">
            <span v-for="h in myHonors.filter(h=>h.type==='medal')" :key="h.id" class="medal-item" :style="{color:h.color,borderColor:h.color+'55'}"><span class="medal-icon">{{ h.icon }}</span><span>{{ h.name }}</span><small class="muted">{{ new Date(h.grantedAt).toLocaleDateString('zh-CN') }}</small></span>
            <span v-if="!myHonors.some(h=>h.type==='medal')" class="muted empty-small">还没有勋章：参加一次内测（训练赛）即可获得内测勋章；一个自然年内正赛、月赛、娱乐赛各有有效过题可获得年度勋章。</span>
          </div>
          <h3 class="section-label" style="margin-top:18px">展示头衔 · {{ me?.displayedTitle || '暂无' }}</h3>
          <p class="muted">头衔由管理员授予，显示在名字旁与排行榜中。</p>
          <h3 class="section-label" style="margin-top:18px">警告记录 · {{ myWarnings }}</h3>
          <p class="muted">{{ myWarnings ? '有 ' + myWarnings + ' 条警告记录，请遵守比赛纪律。' : '没有警告记录。' }}</p>
</div><div v-else-if="profileSection==='security'">          <h3 class="section-label">修改密码</h3>
          <!-- 诱饵用户名框：Edge/Chrome 密码管理器在出现密码框时会把存的「用户名」回填到附近的文本框 -->
          <!-- （曾把 AI 模型名填进题库搜索框）。提供屏幕外的正式落点，避免误填真实输入框。 -->
          <input type="text" name="decoy-username" autocomplete="username" aria-hidden="true" tabindex="-1" style="position:absolute;left:-9999px;top:-9999px;opacity:0;height:0;width:0" />
          <div class="form-grid">
            <label>当前密码<input v-model="passwordForm.current" type="password" autocomplete="current-password" /></label>
            <label>新密码<input v-model="passwordForm.next" type="password" autocomplete="new-password" placeholder="至少 6 位" /></label>
            <label>确认新密码<input v-model="passwordForm.confirm" type="password" autocomplete="new-password" /></label>
          </div>
          <div class="profile-actions"><button class="button secondary" :disabled="busy || !passwordForm.current || !passwordForm.next" @click="savePassword">修改密码</button></div>
          <h3 class="section-label" style="margin-top:18px">数据备份</h3>
          <p class="muted">一键导出错题本、笔记、题单、CF 已刷清单（不含密码）；恢复按 id 合并覆盖，可跨设备迁移。</p>
          <div class="profile-actions">
            <button class="button secondary" :disabled="busy" @click="exportBackup"><Download :size="14" />导出备份</button>
            <label class="button secondary backup-import-label"><Upload :size="14" />导入恢复<input hidden type="file" accept=".json" @change="importBackup" /></label>
          </div>

</div><div v-else-if="profileSection==='ai'">
          <h3 class="section-label">AI 助手配置</h3>
          <p class="muted">与管理端共用同一份配置（仅存本浏览器 localStorage，不上传服务端）；填写后自动保存。用于题目的「AI 点拨 / 诊断 / 复盘」。</p>
          <div class="form-grid">
            <label>API Base URL<input v-model="aiForm.base" autocomplete="off" placeholder="https://api.deepseek.com/v1" /></label>
            <label>模型<input v-model="aiForm.model" autocomplete="off" list="oj-ai-models" placeholder="deepseek-chat" /><datalist id="oj-ai-models"><option v-for="m in aiModels" :key="m" :value="m" /></datalist></label>
            <!-- type=text + CSS 圆点掩码：不用 type=password，避免 Edge 把「API Key」当登录凭据存进密码管理器 -->
            <label>API Key<input v-model="aiForm.key" type="text" autocomplete="off" placeholder="sk-…" style="-webkit-text-security:disc" /></label>
          </div>
          <div class="profile-actions"><button class="button secondary" :disabled="busy || !aiForm.base.trim() || !aiForm.key.trim()" @click="aiLoadModels">获取模型列表</button><button class="button secondary" :disabled="busy || !aiConfigured" @click="aiTest">测试连接</button></div>
          <p v-if="aiTestNote" class="muted">连接成功 · {{ aiTestNote }}</p>
          <p class="muted">浏览器直连要求 AI 服务支持跨域（CORS），DeepSeek / Kimi / 通义官方接口均可直连。</p>
</div><div v-else>          <h3 class="section-label">Codeforces 绑定</h3>
          <template v-if="!me?.cfHandle">
            <p class="muted bind-note">绑定后你的 Codeforces rating 将出现在校内排行榜。为防止冒用，绑定需要验证账号归属。</p>
            <div class="cf-bind">
              <label>CF handle<input v-model="cfHandleInput" autocomplete="off" placeholder="如 tourist" /></label>
              <button v-if="!cfChallenge" class="button secondary" :disabled="busy || !cfHandleInput.trim()" @click="issueChallenge">获取验证码</button>
            </div>
            <div v-if="cfChallenge" class="cf-challenge">
              <p>1. 登录 Codeforces → Settings → Social，把 <b>Last name</b> 临时改为：</p>
              <p><code class="cf-code">{{ cfChallengeCode }}</code> <span class="muted">（{{ cfMinutes }} 分钟内有效）</span></p>
              <p>2. 保存后点击下方按钮验证；验证成功后可将 Last name 改回原值。</p>
              <div class="profile-actions"><button class="button primary" :disabled="busy" @click="verifyChallenge">我已修改，立即验证</button><button class="text-link" @click="resetChallenge">取消</button></div>
            </div>
          </template>
          <template v-else>
            <div class="cf-bound">
              <span class="cf-bound-handle"><b>{{ me.cfHandle }}</b></span>
              <span :style="{color: cfRankColor(me.cfRank)}"><b>{{ me.cfRating ?? '—' }}</b> <small>{{ me.cfRank }}</small></span>
              <button class="text-link danger-text" @click="unbindCf">解除绑定</button>
            </div>
          </template>
</div>
        </div>
      </section></div>
    </template>
  </div>
</template>
