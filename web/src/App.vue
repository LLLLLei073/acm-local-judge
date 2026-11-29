<script setup lang="ts">
import { computed, defineAsyncComponent, onMounted, onBeforeUnmount, ref, watch } from 'vue';
import { Plus, Search, Upload, Download, Play, Square, Settings2, ChevronRight, History, Check, X, FileCode2, Terminal, ArrowUpRight, RefreshCw, Pencil, Trash2, FlaskConical, Layers, AlertCircle, ChevronDown, Trophy, Users, Eye, EyeOff, Sparkles, ArrowLeft, ArrowUp, ArrowDown, Send, MessageSquare, Medal, ShieldAlert, Fingerprint, CalendarDays } from 'lucide-vue-next';
import { CodeEditor as AsyncCodeEditor } from './components/AsyncEditor';
import { marked } from 'marked';
import DOMPurify from 'dompurify';
import { normalizeMathDelimiters } from './domain/mathText';
import FlowEditor from './FlowEditor.vue';
import FlowPreview from './FlowPreview.vue';
import { newFlow } from './flow';
import { api, needsToken, token, loginRequest } from './client';
import JudgeResult from './components/JudgeResult.vue';
import CaseInspector from './components/CaseInspector.vue';
import TestDataWorkbench from './components/TestDataWorkbench.vue';
import PreparationChecklist from './components/PreparationChecklist.vue';
import EnvironmentStatus from './components/EnvironmentStatus.vue';
import DraftShelf from './components/DraftShelf.vue';
import JudgeToolEditor from './components/JudgeToolEditor.vue';
import AiPipelinePanel from './components/AiPipelinePanel.vue';
import { bruteAssessment } from './domain/judge-tools';
import { useProblemDrafts } from './composables/useProblemDrafts';
import type { SubmissionContext } from './types';
import { useSubmissionFeed } from './composables/useSubmissionFeed';
import { useModalAccessibility } from './composables/useModalAccessibility';
const CodeEditor = AsyncCodeEditor;
import { modes, modeInfo, statusLabel, active, blankProblem, ratingColor, type Problem, type ProblemSummary, type Submission, type Result, type ContestInfo, type ClarificationView, type HonorDef, type UserHonorRow, type SanctionRow, type PlagiarismPair } from './types';
import { loadAiConfig, saveAiConfig, aiReady, suggestRating, generateHarshTests, draftStatement, draftSolution, translateStatement, testConnection, fetchModels } from './ai';
import { vMath } from './composables/mathRender';
import { toolTemplates } from './domain/judge-tools';
import { contestKinds, kindLabel } from './types';

const problems = ref<ProblemSummary[]>([]), selected = ref<Problem>(), search = ref('');
const history = ref<Submission[]>([]), submission = ref<Submission>(), result = ref<Result>();
const submissionContext=ref<SubmissionContext>();
const busy = ref(false), error = ref(''), notice = ref(''), showHistory = ref(false), showContests = ref(false), showUsers = ref(false), expanded = ref<string>();
const users = ref<{ id: string; studentId: string; name: string; email: string; cfHandle: string; cfRating: number | null; cfRank: string; siteRating: number | null; contribution: number; displayedTitle: string; anonymous: boolean; createdAt: string }[]>([]);
const contests = ref<ContestInfo[]>([]);
const contestDraft = ref<{ id?: string; kind: string; title: string; description: string; freezeMinutes: number; freezeRule: 'icpc' | 'ccpc'; problemIds: string[]; labels: Record<string, string>; setterIds: string[]; testerIds: string[]; startsAt: string; endsAt: string; rated: boolean }>();
const clarifyPanel = ref<{ contestId: string; title: string }>(), clarifications = ref<ClarificationView[]>([]), announcementDraft = ref(''), replyDrafts = ref<Record<string, string>>({});
const rosterPick = ref({ setter: '', tester: '' });
// —— 批量操作：工作台多选后批量评级 / 指定出题人 / 发布 / 下架（逐题走现有 PUT，门禁天然生效） ——
const batchSelected = ref<string[]>([]), batchRating = ref<number>(), batchSetter = ref(''), batchBusy = ref(false), batchTags = ref('');
// —— AI 出题流水线：分步执行（起草/修正标程 → 验证 → 强化 → 评级），结果写回草稿，人工确认后保存 ——
const pipelineOpen = ref(false), tagsDraft = ref('');
function applyPipelineSource(source: string) { if (draft.value) draft.value.exampleSource = source; else if (selected.value) selected.value.exampleSource = source; }
function applyPipelineTests(tests: { input: string }[]) { if (selected.value) selected.value.tests = tests.map((t, i) => ({ name: 'h' + String(i + 1).padStart(2, '0'), input: t.input, answer: '' })); }
function applyPipelineRating(rating: number) { if (draft.value) draft.value.rating = rating; else if (selected.value) selected.value.rating = rating; }
const batchCheckedAll = computed(() => batchSelected.value.length > 0 && batchSelected.value.length === visible.value.length);
function toggleBatchRow(id: string, on: boolean) { batchSelected.value = on ? [...batchSelected.value, id] : batchSelected.value.filter(x => x !== id); }
function toggleBatchAll(on: boolean) { batchSelected.value = on ? visible.value.map(p => p.id) : []; }
// 比赛主页预览：用编辑器草稿（含未保存修改）按选手端同样的结构渲染，阶段按当前时间计算。
const contestPreview = ref(false);
const contestDescriptionPreview = computed(() => DOMPurify.sanitize(marked.parse(normalizeMathDelimiters(contestDraft.value?.description || '')) as string));
const importStatementRendered = computed(() => DOMPurify.sanitize(marked.parse(normalizeMathDelimiters(importPreview.value?.statement || '')) as string));
const contestPreviewPhase = computed(() => { const d = contestDraft.value; if (!d?.startsAt) return 'open'; const now = Date.now(), start = new Date(d.startsAt).getTime(), end = d.endsAt ? new Date(d.endsAt).getTime() : NaN; return now < start ? 'upcoming' : !isNaN(end) && now >= end ? 'finished' : 'running'; });
const contestPreviewProblems = computed(() => (contestDraft.value?.problemIds ?? []).map((id, i) => { const p = problemOf(id); return { id, label: (contestDraft.value!.labels[id] ?? '').trim() || autoLabel(i), title: p?.title ?? '（题目已删除）', rating: p?.rating ?? 0, mode: p?.mode ?? 'Standard', authorName: p?.authorName ?? '', published: p?.published ?? false }; }));
const rosterSearch = ref('');
const bruteSource = ref(''), bruteResult = ref<{ results: { name: string; verdict: string; cpuMs: number }[]; stopped: boolean }>();
const snapshotSource = ref(''), showSnapshot = ref(false);
const bruteEvidence=computed(()=>bruteAssessment(bruteResult.value?.results??[]));
const draft = ref<Problem>(), editTab = ref('basic');
const importPreview = ref<Problem & { packageFormat?: string }>(), importDialog = ref(false), importMulti = ref<{ problem: Problem & { packageFormat?: string }; chosen: boolean }[]>(), cfQuery = ref(''), cfTranslate = ref(true), cfTranslating = ref(false), environment = ref<{ os: string; memoryMetric: string; compiler: string; compilerExists: boolean; workerReady: boolean; parallelism: number; judging: number; queued: number; rateLimit: number; reviewBridgeUrl: string; reviewBridgeAutoComplete: boolean; cfScraper: string }>(), settings = ref(false), compiler = ref(''), parallelism = ref(2), siteTitle = ref(''), personalMode = ref(false), reviewBridgeUrl = ref(''), reviewBridgeAuto = ref(true), cfScraper = ref('');
// 预览接口附带的题包格式：native=本系统导出格式，pta-data=仅测试数据，pta-folder=含题面/源码的出题目录
const importFormatLabel = computed(() => ({ native: '本系统题包', 'pta-data': 'PTA 数据包（仅测试数据）', 'pta-folder': 'PTA 出题文件夹包', cf: 'Codeforces 抓取（题面 + 官方样例）' } as Record<string, string>)[importPreview.value?.packageFormat ?? ''] ?? '未知格式');
// CF 抓取的题面做 AI 翻译与排版（失败回退原文）；其余格式原样预览。
async function prepareImport(problem: Problem & { packageFormat?: string }) {
  if (problem.packageFormat === 'cf' && cfTranslate.value && aiConfigured.value && problem.statement) {
    cfTranslating.value = true;
    try { problem.statement = await translateStatement(problem.statement); }
    catch (e) { notice.value = 'AI 翻译失败，已保留原文：' + (e instanceof Error ? e.message : String(e)); }
    finally { cfTranslating.value = false; }
  }
  importPreview.value = problem;
}
async function retranslateImport() {
  const preview = importPreview.value; if (!preview) return;
  await perform(async () => {
    cfTranslating.value = true;
    try { preview.statement = await translateStatement(preview.statement); }
    finally { cfTranslating.value = false; }
  });
}
async function scrapeCodeforces() {
  const q = cfQuery.value.trim(); if (!q) return;
  await perform(async () => {
    const problem = await api<Problem & { packageFormat?: string }>('/packages/codeforces', { method: 'POST', body: JSON.stringify({ query: q }) });
    importDialog.value = false; cfQuery.value = '';
    await prepareImport(problem);
  });
}
const ai = ref(loadAiConfig()), aiBusy = ref(false), aiSuggestion = ref<{ rating: number; reason: string }>();
const aiTopic = ref('');
const aiModels = ref<string[]>([]), aiLoadingModels = ref(false), aiFeedback=ref('');
const aiConfigured = computed(() => aiReady(ai.value));
// AI 配置输入即保存：任何时刻点「建议评级/生成强化数据」用的都是最新配置。
watch(ai, v => saveAiConfig(v), { deep: true });
const { connect, close: closeFeed, connection } = useSubmissionFeed(submission, result, () => { loadHistory().catch(() => {}); }, submissionContext);
const adminFilter = ref('all'), userSearch = ref(''), historySearch = ref(''), historyVerdict = ref('all');
const visible = computed(() => problems.value.filter(p => (p.title+' '+p.id).toLowerCase().includes(search.value.trim().toLowerCase()) && (adminFilter.value==='all'||adminFilter.value==='draft'&&!p.published||adminFilter.value==='published'&&p.published||adminFilter.value==='unrated'&&!p.rating||adminFilter.value==='untested'&&!verifyOf(p.id))));
const visibleUsers = computed(()=>users.value.filter(u=>(u.name+' '+u.studentId+' '+u.email+' '+u.cfHandle).toLowerCase().includes(userSearch.value.trim().toLowerCase())));
const visibleHistory = computed(()=>history.value.filter(s=>(s.title+' '+(s.userName??'')+' '+s.id).toLowerCase().includes(historySearch.value.trim().toLowerCase())&&(historyVerdict.value==='all'||s.status===historyVerdict.value)));
const {entries:localDrafts,open:openProblemDraft,restore:restoreProblemDraft,saved:finishProblemDraft,remove:removeProblemDraft,dirty:dirtyProblemDraft,persisted:draftPersisted,status:draftStatus}=useProblemDrafts(draft);
const previewStatement = ref(false);
const draftRendered = computed(()=>DOMPurify.sanitize(marked.parse(normalizeMathDelimiters(draft.value?.statement||'')) as string));
const aiPreview = ref<{problemId:string;tests:{input:string}[]}>();
const statementSuggestion = ref('');

const verifyOf = (problemId: string) => history.value.filter(s => s.problemId === problemId && !s.userId).sort((a, b) => b.createdAt.localeCompare(a.createdAt))[0];
const info = computed(() => selected.value ? modeInfo(selected.value.mode) : modes[0]);
const rendered = computed(() => DOMPurify.sanitize(marked.parse(normalizeMathDelimiters(selected.value?.statement || '')) as string));
const running = computed(() => submission.value && active(submission.value.status));
const currentCase = computed(() => result.value?.cases.find(c => c.name === expanded.value));
const osName = computed(() => environment.value ? environment.value.os.split(' ')[0] : '本地');
let pendingOperations=0;
async function perform<T>(fn: () => Promise<T>):Promise<T|undefined> { error.value=''; pendingOperations++; busy.value=true; try { return await fn(); } catch(e) { error.value=e instanceof Error?e.message:String(e); } finally { busy.value=--pendingOperations>0; } }
async function login() {
  await perform(async () => {
    await loginRequest();
    await Promise.all([loadList(), loadHistory(), loadContests(), api<typeof environment.value>('/environment').then(data=>environment.value=data)]);
    notice.value = '登录成功，评测机已就绪';
  });
}
async function loadList() { problems.value = await api('/problems'); }
async function loadHistory() { history.value = await api('/submissions'); }
async function loadContests() { contests.value = await api('/contests'); }
async function loadUsers() { users.value = await api('/users'); }
async function removeUser(u: { id: string; name: string; studentId: string }) {
  if (!confirm('删除用户「' + u.name + '（' + u.studentId + '）」？其提交记录会保留但不再显示姓名。')) return;
  await perform(async () => { await api('/users/' + u.id, { method: 'DELETE' }); await loadUsers(); notice.value = '用户已删除'; });
}
// —— 荣誉 / 头衔 / 处罚：目录 CRUD、按用户授予与撤销、警告与查重处罚（rating 扣分 / 娱乐赛小丑） ——
const showHonors = ref(false);
const honorDefs = ref<HonorDef[]>([]);
const honorDraft = ref<{ id?: string; type: 'medal' | 'title'; name: string; icon: string; color: string; description: string }>();
const userOps = ref<{ id: string; studentId: string; name: string; contribution: number; displayedTitle: string }>(), userOpsHonors = ref<UserHonorRow[]>([]), userOpsSanctions = ref<SanctionRow[]>([]);
const grantPick = ref(''), opsTitle = ref(''), opsDelta = ref(1), opsReason = ref('');
const plagiarism = ref<{ threshold: number; pairs: PlagiarismPair[] }>();
const problemContests = computed(() => selected.value ? contests.value.filter(c => c.problemIds.includes(selected.value!.id)) : []);
// —— 每日一题（活动）：手动指定优先，未指定日期自动轮换 ——
const dailyAdmin = ref({ date: new Date().toISOString().slice(0, 10), problemId: '' });
const dailyCurrent = ref<{ date: string; problemId: string; title: string; manual: boolean }>();
async function loadDaily() { dailyCurrent.value = await api<typeof dailyCurrent.value>('/daily?date=' + dailyAdmin.value.date); }
async function saveDaily() {
  await perform(async () => {
    const r = await api<{ title?: string }>('/daily', { method: 'PUT', body: JSON.stringify({ date: dailyAdmin.value.date, problemId: dailyAdmin.value.problemId }) });
    await loadDaily(); notice.value = '每日一题已指定「' + r.title + '」（' + dailyAdmin.value.date + '）';
  });
}
async function clearDaily() {
  await perform(async () => {
    await api('/daily', { method: 'PUT', body: JSON.stringify({ date: dailyAdmin.value.date, problemId: '' }) });
    await loadDaily(); notice.value = '已清除该日指定，回退自动轮换';
  });
}
async function loadHonors() { honorDefs.value = await api('/honors'); await loadDaily().catch(() => {}); }
function editHonor(h?: HonorDef) { honorDraft.value = h ? { ...h } : { type: 'medal', name: '', icon: '🏅', color: '#d97a1a', description: '' }; }
async function saveHonor() {
  if (!honorDraft.value) return;
  await perform(async () => {
    const d = honorDraft.value!;
    if (!d.name.trim()) throw new Error('请填写荣誉名称');
    if (d.name.trim().length > 40) throw new Error('荣誉名称不能超过 40 字符');
    const saved = await api<HonorDef>('/honors' + (d.id ? '/' + d.id : ''), { method: d.id ? 'PUT' : 'POST', body: JSON.stringify({ type: d.type, name: d.name.trim(), icon: d.icon.trim() || (d.type === 'medal' ? '🏅' : '🔧'), color: d.color || '#5b6472', description: d.description.trim() }) });
    honorDraft.value = undefined; await loadHonors(); notice.value = '荣誉「' + saved.name + '」已保存';
  });
}
async function removeHonorDef(h: HonorDef) {
  if (!confirm('删除荣誉「' + h.name + '」？已授予的记录会保留，但不再显示图标与名称。')) return;
  await perform(async () => { await api('/honors/' + h.id, { method: 'DELETE' }); await loadHonors(); });
}
async function refreshUserOps(u: { id: string }) { [userOpsHonors.value, userOpsSanctions.value] = await Promise.all([api<UserHonorRow[]>('/users/' + u.id + '/honors'), api<SanctionRow[]>('/users/' + u.id + '/sanctions')]); }
async function openUserOps(u: typeof users.value[number]) {
  userOps.value = u; grantPick.value = ''; opsTitle.value = u.displayedTitle ?? ''; opsDelta.value = 1; opsReason.value = '';
  await perform(async () => { await refreshUserOps(u); });
}
async function grantHonor() {
  const u = userOps.value; if (!u || !grantPick.value) return;
  await perform(async () => {
    await api('/honors/grant', { method: 'POST', body: JSON.stringify({ honorId: grantPick.value, userId: u.id }) });
    grantPick.value = ''; await refreshUserOps(u); await loadUsers(); notice.value = '荣誉已授予「' + u.name + '」';
  });
}
async function revokeHonor(row: UserHonorRow) {
  const u = userOps.value; if (!u) return;
  if (!confirm('撤销「' + u.name + '」的「' + row.name + '」这份荣誉记录？')) return;
  await perform(async () => {
    await api('/userHonors/' + row.id, { method: 'DELETE' });
    await refreshUserOps(u); await loadUsers(); notice.value = '已撤销「' + row.name + '」';
  });
}
async function saveOpsTitle() {
  const u = userOps.value; if (!u) return;
  await perform(async () => {
    await api('/users/' + u.id + '/title', { method: 'PUT', body: JSON.stringify({ title: opsTitle.value.trim() }) });
    u.displayedTitle = opsTitle.value.trim(); await loadUsers();
    notice.value = opsTitle.value.trim() ? '展示头衔已更新' : '已清空展示头衔';
  });
}
async function applyContribution(sign: 1 | -1) {
  const u = userOps.value; if (!u) return;
  const delta = sign * Math.abs(Math.round(opsDelta.value || 0));
  if (!delta) return;
  await perform(async () => {
    const r = await api<{ contribution: number }>('/users/' + u.id + '/contribution', { method: 'POST', body: JSON.stringify({ delta }) });
    u.contribution = r.contribution; notice.value = '贡献值已调整为 ' + r.contribution;
  });
}
async function addSanction(kind: 'warn' | 'clown' | 'rating', contestId?: string) {
  const u = userOps.value; if (!u) return;
  const reason = opsReason.value.trim() || (kind === 'warn' ? '管理员警告' : kind === 'clown' ? '娱乐赛作弊' : '查重处罚');
  const label = { warn: '记一次警告', clown: '授予 🤡 小丑头衔（娱乐赛排行榜显示标记）', rating: '执行 rating 处罚（扣除本场加分后再 -200，撤销记录不会自动回滚 rating）' } as Record<string, string>;
  if (!confirm('对「' + u.name + '（' + u.studentId + '）」' + label[kind] + '？')) return;
  await perform(async () => {
    await api('/sanctions', { method: 'POST', body: JSON.stringify({ userId: u.id, kind, reason, contestId: contestId ?? null }) });
    await refreshUserOps(u); opsReason.value = '';
    notice.value = kind === 'warn' ? '警告已记录' : kind === 'clown' ? '已授予小丑头衔，娱乐赛排行榜会显示 🤡 标记' : 'rating 处罚已执行（扣除本场加分后再 -200）';
  });
}
async function revokeSanction(row: SanctionRow) {
  const u = userOps.value; if (!u) return;
  if (!confirm('撤销这条「' + ({ warn: '警告', rating: 'rating 处罚', clown: '小丑头衔' } as Record<string, string>)[row.kind] + '」记录？被扣的 rating 与小丑头衔不会自动回滚，需要的话请再手动调整。')) return;
  await perform(async () => { await api('/sanctions/' + row.id, { method: 'DELETE' }); await refreshUserOps(u); notice.value = '处罚记录已撤销'; });
}
// —— 查重：按题目对真实用户提交两两比对；报告内直接警告或按所属比赛处罚 ——
async function runPlagiarism() {
  if (!selected.value) return;
  const threshold = plagiarism.value?.threshold ?? 0.85;
  await perform(async () => { plagiarism.value = { threshold, pairs: (await api<{ threshold: number; pairs: PlagiarismPair[] }>('/problems/' + selected.value!.id + '/plagiarism', { method: 'POST', body: JSON.stringify({ threshold }) })).pairs }; });
}
async function sanctionFromReport(userId: string, userName: string, kind: 'warn' | 'clown' | 'rating', contestId?: string, contestTitle?: string) {
  const reason = kind === 'warn' ? '查重相似（' + (selected.value?.title ?? '') + '）' : '查重坐实（' + (contestTitle ?? selected.value?.title ?? '') + '）';
  const label = { warn: '记一次警告', clown: '授予 🤡 小丑头衔', rating: '执行 rating 处罚（撤销记录不会自动回滚 rating）' } as Record<string, string>;
  if (!confirm('对「' + userName + '」' + label[kind] + '？理由将记为「' + reason + '」。')) return;
  await perform(async () => {
    await api('/sanctions', { method: 'POST', body: JSON.stringify({ userId, kind, reason, contestId: contestId ?? null }) });
    notice.value = userName + '：' + (kind === 'warn' ? '警告已记录' : kind === 'clown' ? '小丑头衔已授予并标记排行榜' : 'rating 处罚已执行');
  });
}
// —— 批量操作：逐题 GET 全量 → 改字段 → PUT；skip(p) 返回原因则跳过该题，失败逐题收集，不打断其它题 ——
async function batchPut(label: string, apply: (p: Problem) => void, skip?: ((p: Problem) => string | null) | null) {
  if (!batchSelected.value.length || batchBusy.value) return;
  batchBusy.value = true; error.value = ''; const failed: string[] = []; let done = 0;
  try {
    for (const id of batchSelected.value) {
      const title = problems.value.find(p => p.id === id)?.title ?? id.slice(0, 8);
      try {
        const full = await api<Problem>('/problems/' + id);
        const reason = skip?.(full);
        if (reason) { failed.push(title + '：' + reason); continue; }
        apply(full);
        await api('/problems/' + id, { method: 'PUT', body: JSON.stringify({ ...full, published: full.published }) });
        done++;
      } catch (e) { failed.push(title + '：' + (e instanceof Error ? e.message : String(e))); }
    }
    await loadList();
    notice.value = failed.length ? label + '完成：成功 ' + done + '，未处理 ' + failed.length + '（' + failed.join('；') + '）' : label + '：' + done + ' 题已全部完成';
    batchSelected.value = []; batchRating.value = undefined; batchSetter.value = '';
  } finally { batchBusy.value = false; }
}
async function batchApplyRating() {
  const r = batchRating.value; if (!r) return;
  if (!confirm('把选中的 ' + batchSelected.value.length + ' 题评级统一设为 ' + r + '？')) return;
  await batchPut('批量评级', p => { p.rating = Math.round(r); });
}
async function batchApplySetter() {
  const uid = batchSetter.value; if (!uid) return;
  const name = users.value.find(u => u.id === uid)?.name ?? uid;
  if (!confirm('把选中的 ' + batchSelected.value.length + ' 题出题人统一设为「' + name + '」？')) return;
  await batchPut('批量指定出题人', p => { p.authorId = uid; });
}
async function batchApplyTags() {
  const tags = [...new Set(batchTags.value.split(/[，,]/).map(t => t.trim()).filter(Boolean))];
  if (!tags.length) return;
  if (tags.some(t => t.length > 16 || /\s/.test(t))) { error.value = '标签应为不含空白、不超过 16 字符的文本'; return; }
  if (!confirm('给选中的 ' + batchSelected.value.length + ' 题追加标签「' + tags.join(', ') + '」（与已有标签合并去重）？')) return;
  await batchPut('批量打标', p => { p.tags = [...new Set([...(p.tags ?? []), ...tags])]; });
}
async function batchPublish(publish: boolean) {
  if (!confirm((publish ? '发布' : '下架') + '选中的 ' + batchSelected.value.length + ' 题？')) return;
  await batchPut(publish ? '批量发布' : '批量下架', p => { p.published = publish; },
    publish ? (p: Problem) => !p.rating ? '未评级' : null : undefined);
}
// datetime-local 输入 ↔ ISO：编辑器里用本地时间，传输与存储用 UTC ISO。
const toLocalInput = (iso: string | null) => {
  if (!iso) return '';
  const d = new Date(iso), p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}T${p(d.getHours())}:${p(d.getMinutes())}`;
};
const toIso = (value: string) => value ? new Date(value).toISOString() : null;
const phaseText = (phase: string) => ({ open: '长期开放', upcoming: '未开始', running: '进行中', finished: '已结束' }[phase] ?? phase);
const fmtTime = (iso: string | null) => iso ? new Date(iso).toLocaleString('zh-CN', { month: 'numeric', day: 'numeric', hour: '2-digit', minute: '2-digit' }) : '—';
function editContest(c?: ContestInfo) {
  if (!users.value.length) loadUsers().catch(() => {});
  rosterPick.value = { setter: '', tester: '' }; contestPreview.value = false;
  contestDraft.value = c
    ? { kind: c.kind ?? 'formal', id: c.id, title: c.title, description: c.description ?? '', freezeMinutes: c.freezeMinutes ?? 0, freezeRule: c.freezeRule === 'ccpc' ? 'ccpc' : 'icpc', problemIds: [...c.problemIds], labels: { ...(c.labels ?? {}) }, setterIds: [...(c.setterIds ?? [])], testerIds: [...(c.testerIds ?? [])], startsAt: toLocalInput(c.startsAt), endsAt: toLocalInput(c.endsAt), rated: c.rated }
    : { kind: 'formal', title: '', description: '', freezeMinutes: 0, freezeRule: 'icpc', problemIds: [], labels: {}, setterIds: [], testerIds: [], startsAt: '', endsAt: '', rated: false };
  normalizeKindFlags();
}
// 类型联动：娱乐赛/训练赛不计 rating（自动取消 Rated），训练赛不提供排行榜（封榜无意义，自动归零）。
const noRatingKind = computed(() => contestDraft.value?.kind === 'fun' || contestDraft.value?.kind === 'training');
const noLeaderboardKind = computed(() => contestDraft.value?.kind === 'training');
function normalizeKindFlags() {
  const d = contestDraft.value; if (!d) return;
  if (noRatingKind.value) d.rated = false;
  if (noLeaderboardKind.value) d.freezeMinutes = 0;
}
watch(() => contestDraft.value?.kind, () => normalizeKindFlags());
// CCPC 规则固定结束前 60 分钟封榜（服务端 Validate 也会强制归一）。
watch(() => contestDraft.value?.freezeRule, rule => { if (contestDraft.value && rule === 'ccpc') contestDraft.value.freezeMinutes = 60; });
// 未保存确认：编辑器里有实质内容时关闭前提示（对齐题目编辑器的 closeEdit 行为）。
function closeContestDraft() {
  const d = contestDraft.value; if (!d) return;
  const touched = d.title.trim() || d.description.trim() || d.problemIds.length || d.setterIds.length || d.testerIds.length || Object.keys(d.labels).length;
  if (touched && !confirm('比赛编辑尚未保存，确定关闭？')) return;
  contestDraft.value = undefined;
}
// 比赛内编号：留空则按顺序自动 A、B…Z、AA…（与服务端 Contest.AutoLabel 一致）
const autoLabel = (index: number) => { let text = ''; for (let n = index; n >= 0; n = Math.floor(n / 26) - 1) text = String.fromCharCode(65 + n % 26) + text; return text; };
const userName = (id: string) => users.value.find(u => u.id === id)?.name ?? '（账号已删除）';
const problemOf = (id: string) => problems.value.find(p => p.id === id);
function rosterMove(problemId: string, into: boolean) {
  const draft = contestDraft.value; if (!draft) return;
  const target = problemOf(problemId);
  if (into && !target?.rating) { error.value='请先为题目评级，再加入比赛'; return; }
  if (into && !target?.authorName) { error.value='请先在题目编辑中指定出题人，再加入比赛'; return; }
  error.value = '';
  draft.problemIds = into ? [...draft.problemIds, problemId] : draft.problemIds.filter(x => x !== problemId);
  if (!into) delete draft.labels[problemId];
}
function rosterShift(index: number, offset: number) {
  const draft = contestDraft.value; if (!draft) return;
  const to = index + offset; if (to < 0 || to >= draft.problemIds.length) return;
  const ids = [...draft.problemIds]; const [row] = ids.splice(index, 1); ids.splice(to, 0, row!); draft.problemIds = ids;
}
function addPerson(role: 'setterIds' | 'testerIds', userId: string) {
  const draft = contestDraft.value; if (!draft || !userId || draft[role].includes(userId)) return;
  draft[role] = [...draft[role], userId];
}
async function saveContest() {
  if (!contestDraft.value) return;
  await perform(async () => {
    const draft = contestDraft.value!;
    if (!draft.title.trim()) throw new Error('请填写比赛标题');
    if (draft.startsAt && draft.endsAt && new Date(draft.endsAt) <= new Date(draft.startsAt)) throw new Error('结束时间必须晚于开始时间');
    const saved = await api<{ id: string }>('/contests' + (draft.id ? '/' + draft.id : ''), { method: draft.id ? 'PUT' : 'POST', body: JSON.stringify({ kind: draft.kind, title: draft.title.trim(), description: draft.description, problemIds: draft.problemIds, labels: Object.fromEntries(Object.entries(draft.labels).filter(([id, label]) => draft.problemIds.includes(id) && label.trim()).map(([id, label]) => [id, label.trim()])), setterIds: draft.setterIds, testerIds: draft.testerIds, freezeMinutes: draft.freezeRule === 'ccpc' ? 60 : Math.max(0, Math.min(240, Math.round(draft.freezeMinutes || 0))), freezeRule: draft.freezeRule === 'ccpc' ? 'ccpc' : 'icpc', startsAt: toIso(draft.startsAt), endsAt: toIso(draft.endsAt), rated: draft.rated }) });
    contestDraft.value = undefined; await loadContests(); await loadList(); notice.value = '比赛已保存（' + saved.id.slice(0, 8) + '…）';
  });
}
async function removeContest(c: { id: string; title: string; count: number }) {
  if (!confirm('解散比赛「' + c.title + '」？比赛内的题目不会被删除。')) return;
  await perform(async () => { await api('/contests/' + c.id, { method: 'DELETE' }); await loadContests(); await loadList(); });
}
async function select(id: string) {
  return perform(async () => {
    const p = await api<Problem>('/problems/' + id); selected.value = p; showHistory.value = false; showContests.value = false; showUsers.value = false; showHonors.value = false;
    result.value = undefined; submission.value = undefined; submissionContext.value=undefined; expanded.value = undefined; closeFeed(); return p;
  });
}
function protect(e: BeforeUnloadEvent) { if (dirtyProblemDraft.value && !draftPersisted.value || running.value) { e.preventDefault(); e.returnValue = ''; } }
async function verify() {
  if (!selected.value) return;
  // 标程编辑中（未保存）也能直接验证：草稿里刚粘贴的源码优先。
  const src = (draft.value?.exampleSource ?? selected.value.exampleSource).trim();
  if (!src) return;
  await perform(async () => {
    submission.value = await api<Submission>('/submissions', { method: 'POST', body: JSON.stringify({ problemId: selected.value!.id, source: src, purpose: 'verify' }) });
    submissionContext.value={title:selected.value!.title,mode:selected.value!.mode,limits:{...selected.value!.limits},testCount:selected.value!.tests.length};
    snapshotSource.value = src;
    result.value = { status: 'Queued', message: '', compilerVersion: '', compileArgs: '', compileLog: '', cases: [] }; expanded.value = undefined;
    connect(submission.value.id); await loadHistory();
  });
}
// 题目克隆：全量取当前题 → 剥离身份与状态 → 以新草稿创建并进入编辑。
async function cloneProblem() {
  if (!selected.value || busy.value) return;
  await perform(async () => {
    const full = await api<Problem>('/problems/' + selected.value!.id);
    const copy: Problem = { ...full, id: '', title: full.title + '（副本）', published: false, authorId: '', tags: [...(full.tags ?? [])] };
    const created = await api<Problem>('/problems', { method: 'POST', body: JSON.stringify(copy) });
    await loadList(); await select(created.id); edit(created);
    notice.value = '已克隆为新草稿「' + created.title + '」，请按需修改后评级发布';
  });
}
async function fillAnswers() {
  if (!selected.value || busy.value) return;
  const missing = selected.value.tests.filter(t => !t.sampleOnly && !t.answer.trim());
  if (!missing.length) { notice.value = '没有缺答案的测试点'; return; }
  if (!confirm('将用标准答案对 ' + missing.length + ' 个缺答案测试点（' + missing.map(t=>t.name).join(', ') + '）沙箱运行并回填答案，继续？')) return;
  // 补答案作用于已保存数据：先把当前草稿（含新粘贴的 .in）落库，再调服务端。
  if (draft.value) await save();
  await perform(async () => {
    const saved = await api<Problem>('/problems/' + selected.value!.id + '/answers', { method: 'POST', body: JSON.stringify({ names: missing.map(t => t.name) }) });
    selected.value = saved; draft.value = undefined; finishProblemDraft();
    notice.value = '已用标准答案回填 ' + missing.length + ' 个测试点答案';
  });
}
async function runBrute() {
  if (!selected.value || busy.value) return;
  await perform(async () => {
    bruteResult.value = await api('/problems/' + selected.value!.id + '/brute', { method: 'POST', body: JSON.stringify({ source: bruteSource.value }) });
  });
}
async function rejudgeAll() {
  if (!selected.value || !confirm('把该题全部历史提交按当前测试数据重新评测？')) return;
  await perform(async () => {
    const r = await api<{ requeued: number }>('/problems/' + selected.value!.id + '/rejudge-all', { method: 'POST' });
    await loadHistory();
    notice.value = '已重新入队 ' + r.requeued + ' 份提交，可在「提交记录」查看进度';
  });
}
async function openSubmission(id: string) {
  await perform(async () => {
    const data = await api<{submission: Submission; result: Result; context?: SubmissionContext; source: string}>('/submissions/' + id);
    selected.value = await api<Problem>('/problems/' + data.submission.problemId).catch(() => ({...blankProblem(), title: data.submission.title}));
    snapshotSource.value = data.source;
    submissionContext.value=data.context; submission.value = data.submission; result.value = data.result; showHistory.value = false; expanded.value = undefined;
    if (active(data.submission.status)) connect(id); else closeFeed();
  });
}
async function cancel() { if (submission.value) await perform(async () => { await api('/submissions/' + submission.value!.id + '/cancel', { method: 'POST' }); await loadHistory(); }); }
async function rejudge() { if (!submission.value||busy.value||running.value)return; await perform(async () => { submission.value = await api('/submissions/' + submission.value!.id + '/rejudge', {method:'POST'}); result.value={status:'Queued',message:'按原快照重新评测',compilerVersion:'',compileArgs:'',compileLog:'',cases:[]}; connect(submission.value!.id); }); }
async function togglePublish() {
  if (!selected.value) return;
  // 发布质量门：未验证或最近验证未通过的题目，发布前二次确认。
  if (!selected.value.published) {
    const v = verifyOf(selected.value.id);
    const state = v ? (v.status === 'AC' ? '最近验证通过' : '最近验证：' + v.status) : '尚无验证记录';
    if (v?.status !== 'AC' && !confirm('该题' + state + '。未经验证的题目发布后可能给出错误判定，确定发布？')) return;
  }
  await perform(async () => {
    const p = await api<Problem>('/problems/' + selected.value!.id, { method: 'PUT', body: JSON.stringify({ ...selected.value!, published: !selected.value!.published }) });
    selected.value = p; await loadList();
    notice.value = p.published ? '题目已发布，选手端立即可见' : '题目已下架，选手端不再显示';
  });
}
async function toggleContest(c: ContestInfo, into: boolean) {
  if (!selected.value) return;
  await perform(async () => {
    const target = problems.value.find(p => p.id === selected.value!.id);
    if (into && !target?.rating) throw new Error('请先为题目评级，再加入比赛');
    if (into && !target?.authorName) throw new Error('请先在题目编辑中指定出题人，再加入比赛');
    const problemIds = into ? [...c.problemIds, selected.value!.id] : c.problemIds.filter(x => x !== selected.value!.id);
    // PUT 是整体覆盖：保留原比赛的简介、编号、名单、时间窗与 rated，只改题目名单。
    await api('/contests/' + c.id, { method: 'PUT', body: JSON.stringify({ title: c.title, description: c.description ?? '', labels: c.labels ?? {}, setterIds: c.setterIds ?? [], testerIds: c.testerIds ?? [], freezeMinutes: c.freezeMinutes ?? 0, problemIds, startsAt: c.startsAt, endsAt: c.endsAt, rated: c.rated }) });
    await loadContests(); await loadList();
    notice.value = (into ? '已加入比赛「' : '已移出比赛「') + c.title + '」';
  });
}
async function aiTest() {
  await perform(async () => { const model = await testConnection(); aiFeedback.value = 'AI 连接正常，模型 ' + model + ' 已就绪'; notice.value=aiFeedback.value; });
}
async function aiLoadModels() {
  await perform(async () => {
    aiLoadingModels.value = true;
    try {
      aiModels.value = await fetchModels();
      if (!ai.value.model.trim() && aiModels.value.length) ai.value.model = aiModels.value[0];
      aiFeedback.value = '已获取 ' + aiModels.value.length + ' 个可用模型，在模型输入框下拉选择'; notice.value=aiFeedback.value;
    } finally { aiLoadingModels.value = false; }
  });
}
async function aiRate() {
  if (!selected.value || aiBusy.value) return;
  await perform(async () => { aiBusy.value = true; try { aiSuggestion.value = await suggestRating(selected.value!); } finally { aiBusy.value = false; } });
}
async function aiAdoptRating() {
  if (!selected.value || !aiSuggestion.value) return;
  await perform(async () => {
    const p = await api<Problem>('/problems/' + selected.value!.id, { method: 'PUT', body: JSON.stringify({ ...selected.value!, rating: aiSuggestion.value!.rating }) });
    selected.value = p; aiSuggestion.value = undefined; await loadList(); notice.value = '已评级 ' + p.rating;
  });
}
async function aiDraftStatement() {
  const d = draft.value;
  if (!d || aiBusy.value) return;
  await perform(async () => {
    aiBusy.value = true;
    let markdown: string;
    try { markdown = await draftStatement(aiTopic.value.trim() || d.title, modeInfo(d.mode).label, modeInfo(d.mode).description); }
    finally { aiBusy.value = false; }
    if (!markdown) throw new Error('AI 未返回题面，请重试');
    statementSuggestion.value = markdown; notice.value = '题面建议已生成，预览后可应用到草稿';
  });
}
async function aiHarden() {
  if (!selected.value || aiBusy.value) return;
  await perform(async () => {
    aiBusy.value = true; let gen: { tests: { input: string }[] };
    try { gen = await generateHarshTests(selected.value!); } finally { aiBusy.value = false; }
    if(!gen.tests.length) throw new Error('AI 未能依据题面约束给出可靠输入，请补充明确的数据范围后重试');
    aiPreview.value={problemId:selected.value!.id,tests:gen.tests};
  });
}
async function applyAiTests() {
  if(!aiPreview.value) return;
  const preview=aiPreview.value;
  await perform(async()=> { const p=await api<Problem>('/problems/'+preview.problemId+'/harden',{method:'POST',body:JSON.stringify({tests:preview.tests,source:draft.value?.exampleSource})}); selected.value=p; aiPreview.value=undefined; await loadList(); notice.value='已计算答案并追加数据。请运行标准答案验证；AI 输入仍需检查是否满足题面约束。'; });
}
function edit(p?: Problem) { if (!users.value.length) loadUsers().catch(() => {}); const restored=openProblemDraft(p??blankProblem()); if (draft.value && draft.value.authorId === undefined) draft.value.authorId = ''; ensureToolTemplates(); tagsDraft.value = (draft.value?.tags ?? []).join(', '); editTab.value='basic'; previewStatement.value=false; statementSuggestion.value=''; if(restored)notice.value='已恢复本题未保存草稿'; }
// 切换评测类型时为空槽位自动预填判题程序模板（已有代码不覆盖），新手第一次保存不再 400。
function ensureToolTemplates() {
  const d = draft.value; if (!d) return;
  for (const tool of ['checker','interactor','manager'] as const) if (!d[tool].trim()) d[tool] = toolTemplates[tool] ?? '';
}
watch(() => draft.value?.mode, () => ensureToolTemplates());
function restoreDraft(id:string) { if(restoreProblemDraft(id)) { editTab.value='basic'; notice.value='已恢复本机草稿，请检查后保存'; } else error.value='该恢复点已不存在或无法读取'; }
function discardDraft(id:string) { if(confirm('丢弃这份本机未保存草稿？服务器题目和其他草稿将保留。')) removeProblemDraft(id); }
function editSection(section:string) { edit(selected.value); editTab.value=section; }

function openFlow() { if (draft.value) { draft.value.flow ??= newFlow(draft.value.processCount); editTab.value = 'flow'; } }
watch(() => draft.value?.mode, mode => { if (mode !== 'Multiprocess' && draft.value?.flow) draft.value.flow.enabled = false; });
function closeEdit() { if(busy.value)return; if(dirtyProblemDraft.value&&!draftPersisted.value&&!confirm('本机未能保存草稿，直接关闭将丢失修改。继续关闭？'))return; draft.value=undefined; }
async function save() {
  if (!draft.value) return;
  draft.value.tags = [...new Set(tagsDraft.value.split(/[，,]/).map(t => t.trim()).filter(Boolean))];
  await perform(async () => {
    const body=JSON.stringify(draft.value);
    const p = await api<Problem>('/problems' + (draft.value!.id ? '/' + draft.value!.id : ''), { method: draft.value!.id ? 'PUT' : 'POST', body });
    if(JSON.stringify(draft.value)!==body) { await loadList(); notice.value='提交版本已保存；提交后的新修改仍保留在本机草稿中'; return; }
    finishProblemDraft(); await loadList(); await select(p.id); notice.value = '题目已保存';
  });
}
async function remove() {
  if (!selected.value || !confirm('删除当前题目？历史提交和快照仍会保留。')) return;
  await perform(async () => { await api('/problems/' + selected.value!.id, {method:'DELETE'}); selected.value = undefined; await loadList(); if (problems.value[0]) await select(problems.value[0].id); });
}
async function importZip(event: Event) {
  const input = event.target as HTMLInputElement; const file = input.files?.[0]; if (!file) return;
  await perform(async () => {
    const form = new FormData(); form.append('file', file);
    const list = await api<{ problem: Problem & { packageFormat?: string }; packageFormat: string }[]>('/packages/preview-multi', { method: 'POST', body: form });
    importDialog.value = false;
    if (list.length === 1) await prepareImport(list[0].problem);
    else importMulti.value = list.map(entry => ({ problem: entry.problem, chosen: true }));
  }); input.value = '';
}
async function confirmImport() {
  await perform(async () => {
    const { packageFormat: _format, ...body } = importPreview.value!;
    const p = await api<Problem>('/problems', {method:'POST', body:JSON.stringify({...body,published:false})}); importPreview.value = undefined; await loadList(); await select(p.id); notice.value = '题目包已导入为新草稿';
  });
}
async function confirmMultiImport() {
  const list = importMulti.value; if (!list) return;
  await perform(async () => {
    const chosen = list.filter(x => x.chosen);
    for (const entry of chosen) {
      const { packageFormat: _format, ...body } = entry.problem;
      await api('/problems', { method: 'POST', body: JSON.stringify({ ...body, published: false }) });
    }
    importMulti.value = undefined; await loadList();
    notice.value = `已导入 ${chosen.length} 道题为草稿（每题请评级并验证后发布）`;
  });
}
async function openClarifications(c: { id: string; title: string }) {
  clarifyPanel.value = { contestId: c.id, title: c.title }; announcementDraft.value = ''; replyDrafts.value = {};
  await perform(async () => { clarifications.value = await api<ClarificationView[]>('/contests/' + c.id + '/clarifications'); });
}
async function reloadClarifications() {
  if (!clarifyPanel.value) return;
  await perform(async () => { clarifications.value = await api<ClarificationView[]>('/contests/' + clarifyPanel.value!.contestId + '/clarifications'); });
}
async function replyClarification(row: ClarificationView) {
  await perform(async () => {
    await api('/clarifications/' + row.id, { method: 'PUT', body: JSON.stringify({ answer: replyDrafts.value[row.id] ?? '', public: true }) });
    await reloadClarifications(); notice.value = '已回复并公开';
  });
}
async function toggleClarificationPublic(row: ClarificationView) {
  await perform(async () => { await api('/clarifications/' + row.id, { method: 'PUT', body: JSON.stringify({ public: !row.public }) }); await reloadClarifications(); });
}
async function removeClarification(row: ClarificationView) {
  if (!confirm('删除这条' + (row.isAnnouncement ? '公告' : '提问') + '？')) return;
  await perform(async () => { await api('/clarifications/' + row.id, { method: 'DELETE' }); await reloadClarifications(); });
}
async function postAnnouncement() {
  if (!clarifyPanel.value) return;
  await perform(async () => {
    await api('/contests/' + clarifyPanel.value!.contestId + '/announcements', { method: 'POST', body: JSON.stringify({ question: announcementDraft.value }) });
    announcementDraft.value = ''; await reloadClarifications(); notice.value = '公告已发布';
  });
}
async function openSettings() { aiFeedback.value=''; await perform(async () => { environment.value = await api('/environment'); compiler.value = environment.value!.compiler; parallelism.value = environment.value!.parallelism; reviewBridgeUrl.value = environment.value!.reviewBridgeUrl ?? ''; reviewBridgeAuto.value = environment.value!.reviewBridgeAutoComplete !== false; cfScraper.value = environment.value!.cfScraper ?? ''; const site=await fetch('/api/features').then(r=>r.json()); siteTitle.value = site.siteTitle ?? ''; personalMode.value = !!site.personalMode; settings.value = true; }); }
async function saveSettings() { await perform(async () => { if (!Number.isInteger(parallelism.value) || parallelism.value < 1 || parallelism.value > 8) throw new Error('并行评测数必须是 1–8 的整数'); await api('/settings', {method:'PUT', body:JSON.stringify({compiler: compiler.value, parallelism: String(parallelism.value), siteTitle: siteTitle.value.trim(), personalMode: personalMode.value ? 'true' : 'false', reviewBridgeUrl: reviewBridgeUrl.value.trim(), reviewBridgeAutoComplete: reviewBridgeAuto.value ? 'true' : 'false', cfScraper: cfScraper.value.trim()})}); settings.value = false; environment.value = await api('/environment'); notice.value = '设置已保存。回解联动' + (reviewBridgeUrl.value.trim() ? '已启用（OJ 端约一分钟内自动探测连接）' : '保持关闭') + '；CF 抓取回退' + (cfScraper.value.trim() ? '已启用' : '保持关闭'); }); }
async function openEditor(p: ProblemSummary) { const loaded=await select(p.id); if(loaded)edit(loaded); }
let environmentClock: ReturnType<typeof setInterval> | undefined;
// ESC 关最上层弹窗：按数组顺序兜底关闭一个（needsToken 令牌页放最后，其余按常见层级）。
useModalAccessibility(
  computed(()=>[draft.value,settings.value,importPreview.value,importMulti.value,showSnapshot.value,currentCase.value,contestDraft.value,contestPreview.value,clarifyPanel.value,pipelineOpen.value,needsToken.value,aiPreview.value,honorDraft.value,userOps.value,plagiarism.value,statementSuggestion.value&&draft.value].filter(Boolean).length),
  () => {
    if (draft.value) { closeEdit(); return; }
    if (settings.value) { settings.value = false; return; }
    if (importPreview.value) { importPreview.value = undefined; return; }
    if (importMulti.value) { importMulti.value = undefined; return; }
    if (showSnapshot.value) { showSnapshot.value = false; return; }
    if (currentCase.value) { expanded.value = undefined; return; }
    if (contestDraft.value) { closeContestDraft(); return; }
    if (contestPreview.value) { contestPreview.value = false; return; }
    if (clarifyPanel.value) { clarifyPanel.value = undefined; return; }
    if (pipelineOpen.value) { pipelineOpen.value = false; return; }
    if (aiPreview.value) { aiPreview.value = undefined; return; }
    if (honorDraft.value) { honorDraft.value = undefined; return; }
    if (userOps.value) { userOps.value = undefined; return; }
    if (plagiarism.value) { plagiarism.value = undefined; return; }
  });
onMounted(async () => { environmentClock=setInterval(()=>{ if(!needsToken.value) api<typeof environment.value>('/environment').then(data=>environment.value=data).catch(()=>{}); },15000); addEventListener('beforeunload', protect); try { await Promise.all([loadList(), loadHistory(), loadContests(), api<typeof environment.value>('/environment').then(data=>environment.value=data)]); } catch { /* 401 已由 api() 弹出令牌输入 */ } });
onBeforeUnmount(() => { clearInterval(environmentClock); closeFeed(); removeEventListener('beforeunload', protect); });
</script>

<template>
  <div class="app-shell">
    <aside class="sidebar">
      <a class="brand" href="/admin" aria-label="ACM 管理控制台"><span class="brand-mark"><Terminal :size="21" /></span><span>ACM<span class="brand-sub">ADMIN</span></span><span class="version">01</span></a>
      <div class="side-label">管理控制台<span class="local-dot"></span></div>
      <button class="nav-item" :class="{selected: !showHistory && !showContests && !showUsers && !showHonors && !selected}" @click="showHistory=false; showContests=false; showUsers=false; showHonors=false; selected=undefined"><Layers :size="17" /> 题目工作台 <span>{{ problems.length }}</span></button>
      <button class="nav-item" :class="{selected: showContests}" @click="showContests=true; showHistory=false; showUsers=false; showHonors=false; loadContests()"><Trophy :size="16" /> 比赛管理 <span>{{ contests.length }}</span></button>
      <button class="nav-item" :class="{selected: showUsers}" @click="showUsers=true; showHistory=false; showContests=false; showHonors=false; loadUsers()"><Users :size="16" /> 用户管理 <span>{{ users.length }}</span></button>
      <button class="nav-item" :class="{selected: showHonors}" @click="showHonors=true; showHistory=false; showContests=false; showUsers=false; loadHonors()"><Medal :size="16" /> 荣誉·活动 <span>{{ honorDefs.length }}</span></button>
      <button class="nav-item" :class="{selected: showHistory}" @click="showHistory=true; showContests=false; showUsers=false; showHonors=false; loadHistory()"><History :size="17" /> 提交记录 <ArrowUpRight :size="14" class="push" /></button>
      <div class="sidebar-bottom"><button class="nav-item" @click="error=''; importDialog=true"><Upload :size="16" /> 导入题目包</button><button class="nav-item" @click="openSettings"><Settings2 :size="16" /> 运行环境</button></div>
    </aside>

    <div class="main-shell">
      <header class="topbar"><div class="breadcrumb">工作空间<ChevronRight :size="12" /><b>{{ showHistory ? '提交记录' : showContests ? '比赛管理' : showUsers ? '用户管理' : showHonors ? '荣誉与活动' : '题目工作台' }}</b></div><EnvironmentStatus :value="environment" /></header>
      <div v-if="error" class="alert" role="alert"><AlertCircle :size="17" />{{ error }}<button class="icon-btn push" aria-label="关闭错误" @click="error='' "><X :size="16" /></button></div>
      <div v-if="notice" class="notice" role="status"><Check :size="16" />{{ notice }}</div>

      <main v-if="showUsers" class="history-page"><div class="set-bar"><div class="search-box"><Search :size="15" /><input v-model="userSearch" autocomplete="off" placeholder="搜索姓名、学号、邮箱或 CF 账号" aria-label="搜索用户" /></div><span class="muted">{{ visibleUsers.length }} / {{ users.length }} 位用户</span><button class="button secondary" @click="loadUsers">刷新用户</button></div><div class="page-heading"><div><div class="eyebrow">USERS</div><h1>用户管理</h1><p class="muted">注册用户绑定浙江科技大学学号（唯一）；删除用户后其提交仍保留，但榜单与提交记录不再显示其姓名。荣誉授予、头衔、贡献值与警告处罚在每行的「荣誉·处罚」中操作。</p></div></div><div class="table-wrap"><table><thead><tr><th>姓名</th><th>学号</th><th>邮箱</th><th>校内 Rating</th><th>Codeforces</th><th>头衔</th><th>贡献值</th><th>匿名</th><th>注册时间</th><th></th></tr></thead><tbody><tr v-for="u in visibleUsers" :key="u.id"><td><strong>{{ u.name }}</strong></td><td class="muted">{{ u.studentId }}</td><td class="muted">{{ u.email }}</td><td><b v-if="u.siteRating" :style="{color:ratingColor(u.siteRating)}">{{ u.siteRating }}</b><span v-else class="muted">未定级</span></td><td>{{ u.cfHandle ? u.cfHandle + ' · ' + (u.cfRating ?? '—') : '—' }}</td><td><span v-if="u.displayedTitle" class="title-chip">{{ u.displayedTitle }}</span><span v-else class="muted">—</span></td><td><b>{{ u.contribution ?? 0 }}</b></td><td>{{ u.anonymous ? '是' : '否' }}</td><td class="muted">{{ new Date(u.createdAt).toLocaleString('zh-CN') }}</td><td><div class="heading-actions"><button class="button secondary" @click="openUserOps(u)"><Medal :size="14" />荣誉·处罚</button><button class="icon-btn framed danger-text" aria-label="删除用户" title="删除用户" @click="removeUser(u)"><Trash2 :size="15" /></button></div></td></tr></tbody></table><div v-if="!users.length" class="empty-state">还没有注册用户。选手可在 OJ 首页注册。</div></div></main>

      <main v-else-if="showHonors" class="history-page"><div class="page-heading"><div><div class="eyebrow">HONORS · ACTIVITIES</div><h1>荣誉与活动管理</h1><p class="muted">管理员定制勋章与头衔目录，并管理「每日一题」活动。内测勋章（参加训练赛自动授予 + 贡献值 +2）、年度勋章（自然年内正赛/月赛/娱乐赛各有有效过题）、打卡/里程碑/一血/AK 勋章与小丑头衔（娱乐赛处罚）由系统自动创建，可改名换图标；授予与撤销在「用户管理」每行的「荣誉·处罚」中操作。</p></div><button class="button primary" @click="editHonor()"><Plus :size="15" />新建荣誉</button></div><div class="table-wrap"><table><thead><tr><th>类型</th><th>图标</th><th>名称</th><th>说明</th><th></th></tr></thead><tbody><tr v-for="h in honorDefs" :key="h.id"><td><span class="chip">{{ h.type === 'medal' ? '勋章' : '头衔' }}</span></td><td><span class="medal-item" :style="{color:h.color,borderColor:h.color+'55'}"><span class="medal-icon">{{ h.icon }}</span></span></td><td><strong>{{ h.name }}</strong></td><td class="muted">{{ h.description || '—' }}</td><td><div class="heading-actions"><button class="button secondary" @click="editHonor(h)"><Pencil :size="14" />编辑</button><button class="icon-btn framed danger-text" aria-label="删除荣誉" title="删除荣誉" @click="removeHonorDef(h)"><Trash2 :size="15" /></button></div></td></tr></tbody></table><div v-if="!honorDefs.length" class="empty-state">还没有荣誉。系统会在首次触发规则时自动创建内测勋章、年度勋章、打卡/里程碑/一血/AK 勋章与小丑头衔。</div></div>
        <div class="section-toolbar" style="margin-top:22px"><h3><CalendarDays :size="16" /> 每日一题</h3></div>
        <div class="daily-form">
          <input type="date" v-model="dailyAdmin.date" aria-label="活动日期" style="width:170px" @change="loadDaily" />
          <select v-model="dailyAdmin.problemId" aria-label="指定题目"><option value="">（选择已发布的题目…）</option><option v-for="p in problems.filter(p=>p.published)" :key="p.id" :value="p.id">{{ p.title }}</option></select>
          <button class="button primary" :disabled="busy || !dailyAdmin.problemId" @click="saveDaily"><Check :size="14" />保存指定</button>
          <button class="button secondary" :disabled="busy" @click="clearDaily">清除并回退自动</button>
        </div>
        <p class="muted">当前设置：<b>{{ dailyCurrent?.title ?? '—' }}</b>（{{ dailyCurrent?.manual ? '手动指定' : '自动轮换' }}）。未指定的日期按日期哈希从已发布题库自动轮换，同一天所有选手看到同一题；当天完成不加贡献值，仅计入打卡。</p>
      </main>

      <main v-else-if="showContests" class="history-page"><div class="page-heading"><div><div class="eyebrow">CONTESTS</div><h1>比赛管理</h1><p class="muted">为比赛设置时间窗（AtCoder 式）：未开赛的题目对选手隐藏；勾选 rated 的比赛结束后，选手首次访问排行榜即自动结算校内 rating。</p></div><button class="button primary" @click="editContest()"><Plus :size="15" />新建比赛</button></div><div class="table-wrap"><table><thead><tr><th>比赛</th><th>阶段</th><th>时间窗</th><th>题目数</th><th>主页信息</th><th></th></tr></thead><tbody><tr v-for="c in contests" :key="c.id"><td><strong>{{ c.title }}</strong><span class="kind-badge" :class="'kind-' + (c.kind ?? 'formal')">{{ kindLabel(c.kind ?? 'formal') }}</span><span v-if="c.rated" class="rated-chip">RATED</span><span v-if="c.rated && c.settled" class="muted">（已结算）</span></td><td><span class="phase-badge" :class="c.phase">{{ phaseText(c.phase) }}</span></td><td class="muted">{{ c.startsAt ? fmtTime(c.startsAt) + ' – ' + fmtTime(c.endsAt) : '长期开放' }}</td><td class="muted">{{ c.count }} 道题</td><td class="muted">出题 {{ c.setterCount ?? 0 }} 人 · 内测 {{ c.testerCount ?? 0 }} 人<span v-if="c.hasDescription"> · 有简介</span></td><td><div class="heading-actions"><button class="button secondary" @click="editContest(c); contestPreview=true"><Eye :size="14" />预览</button><button class="button secondary" @click="editContest(c)"><Pencil :size="14" />编辑</button><button class="icon-btn framed danger-text" aria-label="解散比赛" title="解散比赛" @click="removeContest(c)"><Trash2 :size="15" /></button></div></td></tr></tbody></table><div v-if="!contests.length" class="empty-state">还没有比赛，点击右上角新建，然后把题目加入其中。</div></div></main>

      <main v-else-if="showHistory" class="history-page"><div class="set-bar"><div class="search-box"><Search :size="15" /><input v-model="historySearch" autocomplete="off" placeholder="搜索题目、提交者或提交编号" aria-label="搜索提交记录" /></div><select v-model="historyVerdict" aria-label="筛选提交状态"><option value="all">全部状态</option><option v-for="state in ['AC','WA','CE','RE','TLE','MLE','OLE','PE','Judge Error','Queued','Compiling','Running','Cancelled','Interrupted']" :key="state">{{ state }}</option></select><button class="button secondary" @click="loadHistory">刷新记录</button></div><div class="page-heading"><div><div class="eyebrow">SUBMISSIONS</div><h1>每一次运行，都有记录。</h1><p class="muted">保留源码、题目快照与逐测试点评测结果。</p></div></div><div class="table-wrap"><table><thead><tr><th>状态</th><th>题目</th><th>作者</th><th>类型</th><th>提交时间</th><th></th></tr></thead><tbody><tr v-for="s in visibleHistory" :key="s.id" tabindex="0" @keydown.enter="openSubmission(s.id)" @click="openSubmission(s.id)"><td><span class="verdict" :class="s.status==='AC'?'success':active(s.status)?'pending':'failed'">{{ s.status }}</span></td><td>{{ s.title }}</td><td>{{ s.userName || '—' }}</td><td>{{ modeInfo(s.mode).label }}</td><td class="muted">{{ new Date(s.createdAt).toLocaleString('zh-CN') }}</td><td><ArrowUpRight :size="16" /></td></tr></tbody></table><div v-if="!history.length" class="empty-state">还没有提交记录。选择一道题，先做一次验证。</div></div></main>

      <main v-else-if="selected" class="workspace">
        <div class="page-heading"><div><div class="eyebrow">VERIFY WORKBENCH <span class="tiny-rule"></span> {{ info.short }}</div><h1>{{ selected.title }}</h1><div class="problem-meta"><span class="mode-badge" :style="{color:info.color,background:info.color+'12'}">{{ info.label }}</span><span class="rating-chip" :style="{color:ratingColor(selected.rating),borderColor:ratingColor(selected.rating)}">{{ selected.rating ? selected.rating : '未评级' }}</span><span>{{ selected.limits.cpuMs }} ms</span><span>{{ selected.limits.memoryMiB }} MiB</span><span>{{ selected.tests.length }} 个测试点</span></div></div><div class="heading-actions"><button class="button secondary" @click="selected=undefined"><ArrowLeft :size="15" />返回列表</button><button class="button secondary" @click="edit(selected)"><Pencil :size="15" />编辑题目</button><a class="icon-btn framed" :href="'/api/problems/'+selected.id+'/export'" aria-label="导出题目包" title="导出题目包"><Download :size="17" /></a><button class="icon-btn framed danger-text" aria-label="删除题目" title="删除题目" @click="remove"><Trash2 :size="16" /></button></div></div>
        <PreparationChecklist :problem="selected" :verification="verifyOf(selected.id)" @edit="editSection" /><AiPipelinePanel v-if="pipelineOpen" :problem="draft ?? selected" :ai-configured="aiConfigured" @apply-source="applyPipelineSource" @apply-tests="applyPipelineTests" @apply-rating="applyPipelineRating" @close="pipelineOpen=false" /><div class="publish-bar">
          <span class="publish-state" :class="selected.published ? 'live' : 'off'"><span class="local-dot"></span>{{ selected.published ? '已发布 · 选手端可见' : '草稿 · 选手不可见' }}</span>
          <button class="button secondary" :disabled="!selected.rating && !selected.published" :title="selected.rating ? '' : '评级后才能发布，可先用 AI 助手建议'" @click="togglePublish"><component :is="selected.published ? EyeOff : Eye" :size="15" />{{ selected.published ? '下架' : '发布' }}</button>
          <span v-if="!selected.rating && !selected.published" class="publish-warn">评级后才能发布</span>
          <span class="publish-label">所属比赛</span>
          <template v-if="contests.length"><button v-for="c in contests" :key="c.id" class="contest-chip" :class="{in:c.problemIds.includes(selected.id)}" :title="c.problemIds.includes(selected.id) ? '点击移出该比赛' : '点击加入该比赛'" @click="toggleContest(c, !c.problemIds.includes(selected.id))">{{ c.title }}</button></template>
          <span v-else class="muted">暂无比赛，可在「比赛管理」新建后加入</span>
        </div>
        <div class="publish-bar" style="border-top:0;padding-top:0">
          <button class="button secondary" :disabled="busy" title="复制本题为一份新草稿（含题面/数据/判题程序/标程，不含发布状态与出题人）" @click="cloneProblem"><Plus :size="15" />克隆为新草稿</button>
          <button class="button secondary" :disabled="busy" title="按题目对全部选手提交两两比对（归一化 4-gram Jaccard），发现疑似抄袭后可在此警告或按所属比赛处罚" @click="runPlagiarism"><Fingerprint :size="15" />代码查重</button>
        </div>
        <div class="ai-bar">
          <span class="ai-label">AI 助手</span>
          <button class="button secondary" :disabled="!aiConfigured || aiBusy" title="根据题面与类型建议 CF 风格难度" @click="aiRate"><Sparkles :size="14" />建议评级</button>
          <button class="button secondary" :disabled="!aiConfigured || aiBusy || !selected.exampleSource.trim()" title="在题目约束内生成最严苛的测试输入（由标准答案自动计算答案后入库），卡掉高复杂度提交" @click="aiHarden"><Sparkles :size="14" />生成强化数据</button><button class="button primary" :disabled="!aiConfigured || busy" title="AI 出题流水线：起草标程 → 验证（失败自动修正）→ 强化数据 → 评级建议，逐步可视化" @click="pipelineOpen=true"><Play :size="14" />AI 出题流水线</button>
          <template v-if="aiSuggestion"><span class="ai-suggestion">建议 <b :style="{color:ratingColor(aiSuggestion.rating)}">{{ aiSuggestion.rating }}</b> · {{ aiSuggestion.reason }}</span><button class="button primary" @click="aiAdoptRating"><Check :size="14" />采用</button><button class="icon-btn" aria-label="忽略建议" @click="aiSuggestion=undefined"><X :size="15" /></button></template>
          <span v-else-if="aiBusy" class="muted">AI 正在分析题目…（强化数据需在服务端编译标准答案逐条运行，请稍候）</span>
          <span v-else-if="!aiConfigured" class="muted">在「运行环境」中配置 AI 后，可一键建议评级、生成卡高复杂度的强化数据</span>
        </div>
        <div class="work-grid">
          <section class="work-panel">
            <div class="statement-area"><div class="mode-callout" :style="{'--mode':info.color}"><span class="callout-icon"><FlaskConical :size="19" /></span><div><strong>{{ info.label }}</strong><p>{{ info.description }}</p></div></div><article class="markdown" v-html="rendered" v-math></article><FlowPreview v-if="selected.mode==='Multiprocess' && selected.flow" :flow="selected.flow" :test="selected.tests[0]" /><div v-if="selected.protocol" class="protocol-note"><strong>读写约定</strong><p>{{ selected.protocol }}</p></div><div class="sample-grid" v-if="selected.tests[0]"><div><div class="sample-label">{{ selected.mode === 'Multiprocess' ? '测试数据（仅调度器读取）' : '示例输入' }}</div><pre>{{ selected.tests[0].input || '（由评测程序提供）' }}</pre></div><div><div class="sample-label">{{ selected.mode === 'Multiprocess' ? '参考判定（仅调度器读取）' : '参考答案' }}</div><pre>{{ selected.tests[0].answer || '（由判题程序决定）' }}</pre></div></div></div>
            <div class="submit-bar verify-bar"><div><span class="language-pill">验题</span><span class="muted">运行标准答案源码，检验全部测试点（含强化数据）</span></div><div class="verify-actions"><button v-if="running" class="button secondary" @click="cancel"><Square :size="14" />取消验证</button><button v-else class="button primary" :disabled="busy || !selected.exampleSource.trim() || !selected.tests.length" @click="verify"><Play :size="15" fill="currentColor" />用标准答案验证</button><button v-if="!running" class="button secondary" :disabled="busy || !selected.tests.length" title="把该题历史提交按当前测试数据全部重新评测" @click="rejudgeAll"><RefreshCw :size="14" />整题重测</button><button v-if="!running" class="button secondary" :disabled="busy || !selected.exampleSource.trim() || !selected.tests.some(t=>!t.sampleOnly && !t.answer.trim())" title="对答案为空的测试点，用标准答案沙箱运行后回填答案（不改变测试点名称与数量）" @click="fillAnswers"><Sparkles :size="14" />标程补全答案</button></div></div>
            <p v-if="!selected.exampleSource.trim()" class="muted verify-hint">还没有标准答案源码：在「编辑题目 → 标准答案」中填写后即可一键验证，强化数据的答案也由它计算。</p>
            <details v-else class="brute-panel"><summary>暴力对拍<span class="muted"> —— 粘贴一段复杂度不达标的程序，确认强化数据能卡掉它</span></summary>
              <textarea v-model="bruteSource" rows="5" placeholder="#include <bits/stdc++.h> ... int main(){ /* O(n²) 暴力 */ }"></textarea>
              <div class="brute-actions"><button class="button primary" :disabled="busy || !bruteSource.trim() || !selected.tests.length" @click="runBrute"><Play :size="14" />运行对拍</button><span class="muted">按题目限制逐测试点运行，遇到首个非 AC 即停止</span></div>
              <div v-if="bruteResult" class="brute-result"><div class="brute-cases"><span v-for="r in bruteResult.results" :key="r.name" class="brute-case"><b>#{{ r.name }}</b><span :class="r.verdict==='AC'?'success-text':'danger-text'">{{ r.verdict }}</span><small>{{ r.cpuMs.toFixed(0) }} ms</small></span></div><p :class="bruteEvidence.tone">{{ bruteEvidence.text }}</p></div>
            </details>
          </section>
          <JudgeResult :result="result" :submission="submission" :limits="submissionContext?.limits" :total="submissionContext?.testCount ?? result?.cases.length ?? 0" :mode="submissionContext?.mode ?? submission?.mode ?? selected?.mode" :connection="connection" :memory-metric="environment?.memoryMetric" source-visible title="验证结果" @inspect="expanded=$event" @source="showSnapshot=true" @refresh="submission && openSubmission(submission.id)"><template #actions><button class="text-link" :disabled="busy||!!running" @click="rejudge">原快照重评</button></template></JudgeResult>
        </div>
      </main>
      <main v-else class="history-page">
        <div class="page-heading"><div><div class="eyebrow">VERIFY WORKBENCH</div><h1>验题工作台</h1><p class="muted">全部题目一屏评审：评级、测试点、最近验证与发布状态一目了然；点击任意一行进入单题验证。</p></div><div class="heading-actions"><div class="search-box"><Search :size="15" /><input v-model="search" autocomplete="off" placeholder="搜索题名…" aria-label="搜索题名" /></div><button class="button primary" @click="edit()"><Plus :size="15" />新建题目</button></div></div>
        <div v-if="batchSelected.length" class="batch-bar" role="toolbar" aria-label="批量操作">
          <b>已选 {{ batchSelected.length }} 题</b>
          <label>评级<input type="number" v-model.number="batchRating" min="0" max="3500" step="100" placeholder="800–3500" /></label>
          <button class="button secondary" :disabled="busy || !batchRating" @click="batchApplyRating">批量评级</button>
          <select v-model="batchSetter" aria-label="批量指定出题人"><option value="">指定出题人…</option><option v-for="u in users" :key="u.id" :value="u.id">{{ u.name }}（{{ u.studentId }}）</option></select>
          <button class="button secondary" :disabled="busy || !batchSetter" @click="batchApplySetter">批量指定</button>
          <input v-model="batchTags" placeholder="批量打标签：DP, 图论" style="width:170px" aria-label="批量标签" />
          <button class="button secondary" :disabled="busy || !batchTags.trim()" @click="batchApplyTags">批量打标</button>
          <button class="button primary" :disabled="busy" @click="batchPublish(true)"><Eye :size="14" />批量发布</button>
          <button class="button secondary" :disabled="busy" @click="batchPublish(false)"><EyeOff :size="14" />批量下架</button>
          <button class="text-link" @click="batchSelected=[]">清空选择</button>
        </div><div class="admin-overview"><div><span class="eyebrow">PROBLEM OPERATIONS</span><h2>把一道好题，变成一次好训练。</h2><p>从数据与协议，到验证与发布，每一步都有依据。</p></div><dl><div><dt>全部题目</dt><dd>{{ problems.length }}</dd></div><div><dt>草稿</dt><dd>{{ problems.filter(p=>!p.published).length }}</dd></div><div><dt>待评级</dt><dd>{{ problems.filter(p=>!p.rating).length }}</dd></div><div><dt>已发布</dt><dd>{{ problems.filter(p=>p.published).length }}</dd></div></dl></div><div class="set-bar"><select v-model="adminFilter" aria-label="题目准备筛选"><option value="all">全部题目</option><option value="draft">草稿</option><option value="published">已发布</option><option value="unrated">待评级</option><option value="untested">没有验证记录</option></select><span class="muted">{{ visible.length }} / {{ problems.length }} 题</span></div><DraftShelf :entries="localDrafts" @restore="restoreDraft" @discard="discardDraft" /><div class="table-wrap compact"><table><thead><tr><th><input type="checkbox" aria-label="全选" :checked="batchCheckedAll" @change="toggleBatchAll(($event.target as HTMLInputElement).checked)" /></th><th>编号</th><th>题目</th><th>出题人</th><th>难度</th><th>类型</th><th>测试点</th><th>最近验证</th><th>状态</th><th></th></tr></thead><tbody>
          <tr v-for="(p,i) in visible" :key="p.id" tabindex="0" @keydown.enter="select(p.id)" @click="select(p.id)">
            <td><input type="checkbox" :aria-label="'选中 '+p.title" :checked="batchSelected.includes(p.id)" @click.stop @change="toggleBatchRow(p.id, ($event.target as HTMLInputElement).checked)" /></td><td><span class="problem-index">{{ String(i+1).padStart(2,'0') }}</span></td>
            <td class="set-title"><strong>{{ p.title }}</strong><em v-if="!p.published" class="draft-flag">草稿</em></td>
            <td><span v-if="p.authorName">{{ p.authorName }}</span><span v-else class="roster-unrated" style="margin-left:0">未指定</span></td>
            <td><b :style="{color:ratingColor(p.rating)}">{{ p.rating || '—' }}</b></td>
            <td>{{ modeInfo(p.mode).label }}</td>
            <td class="muted">{{ p.testCount }}</td>
            <td><span v-if="verifyOf(p.id)" class="verdict" :class="verifyOf(p.id)!.status==='AC'?'success':active(verifyOf(p.id)!.status)?'pending':'failed'">{{ verifyOf(p.id)!.status==='AC'?'通过':statusLabel(verifyOf(p.id)!.status) }}</span><span v-else class="muted">未验证</span></td>
            <td><span class="publish-state" :class="p.published?'live':'off'"><span class="local-dot"></span>{{ p.published ? '已发布' : '草稿' }}</span></td>
            <td><button class="button secondary" @click.stop="openEditor(p)"><Pencil :size="14" />编辑</button></td>
          </tr>
        </tbody></table><div v-if="!visible.length" class="empty-state">{{ search ? '没有匹配的题目。' : '还没有题目。点击右上角「新建题目」，或导入题目包开始。' }}</div></div>
      </main>
    </div>

    <div v-if="draft" class="modal-backdrop"><section class="modal edit-modal" role="dialog" aria-modal="true" aria-labelledby="edit-title"><header class="modal-header"><div><span class="eyebrow">PROBLEM BUILDER</span><h2 id="edit-title">{{ draft.id?'编辑题目':'新建题目' }}</h2></div><button class="icon-btn" aria-label="关闭编辑" @click="closeEdit"><X :size="21" /></button></header><div v-if="error" class="alert" role="alert">{{ error }}</div><div class="draft-save-line">{{ draftStatus || '修改会自动保留本机恢复点' }}</div><div class="panel-tabs"><button v-for="t in [{id:'basic',name:'题面与限制'},{id:'tests',name:'测试数据'},{id:'judge',name:'判题程序'}]" :class="{active:editTab===t.id}" @click="editTab=t.id">{{ t.name }}</button><button v-if="draft.mode==='Multiprocess'" :class="{active:editTab==='flow'}" @click="openFlow">成员与通信</button></div><div class="modal-body">
      <div v-if="editTab==='basic'" class="form-grid"><label class="span-2">题目标题<input v-model="draft.title" placeholder="例如：A + B" /></label><label>评测类型<select v-model="draft.mode"><option v-for="m in modes" :value="m.value">{{ m.label }}</option></select></label><label>难度 Rating<input type="number" v-model.number="draft.rating" min="0" max="3500" step="100" placeholder="0 = 未评级" /><small>100–3500；发布与加入比赛前必须评级，可在工作台用 AI 建议</small></label><label>出题人<select v-model="draft.authorId"><option value="">（未指定）</option><option v-for="u in users" :key="u.id" :value="u.id">{{ u.name }}（{{ u.studentId }}）</option></select><small>绑定到出题人的注册账号；加入比赛前必须指定</small></label><label class="span-2">训练标签<input v-model="tagsDraft" placeholder="逗号分隔，如：DP, 图论, 数据结构（最多 8 个，每个 ≤16 字符）" /><small>OJ 题库可按标签筛选；保存时自动去重与规范化</small></label><label v-if="draft.mode==='Multiprocess'">进程数<input type="number" v-model.number="draft.processCount" min="2" max="16" :disabled="!!draft.flow" /><small v-if="draft.flow">在「成员与通信」中添加或删除成员</small></label><label>CPU 时间 / ms<input type="number" v-model.number="draft.limits.cpuMs" /></label><label>墙钟时间 / ms<input type="number" v-model.number="draft.limits.wallMs" /></label><label>内存 / MiB<input type="number" v-model.number="draft.limits.memoryMiB" /></label><label>输出上限 / KiB<input type="number" v-model.number="draft.limits.outputKiB" /></label><div class="span-2"><div class="section-toolbar"><h3>题面 · Markdown</h3><button class="button secondary" @click="previewStatement=!previewStatement">{{ previewStatement?'继续编辑':'预览题面' }}</button></div><article v-if="previewStatement" class="markdown statement-preview" v-html="draftRendered" v-math></article><textarea v-else v-model="draft.statement" rows="12" class="full-width" aria-label="题目描述 Markdown"></textarea></div><div class="span-2"><div class="section-toolbar"><h3>题解 · Editorial（Markdown）</h3><label class="checkbox"><input type="checkbox" v-model="draft.editorialPublic" />公开题解（比赛未结束时也对选手可见）</label></div><p class="muted">不公开时，题解在所属比赛结束后自动对选手可见；无所属比赛则必须手动公开。</p><textarea v-model="draft.editorial" rows="8" class="full-width" aria-label="题解 Markdown"></textarea></div><div class="ai-draft span-2"><label>AI 起草题面 · 主题或要求<input v-model="aiTopic" placeholder="例如：树上带修改的两点最短路（结合当前评测类型）" /></label><button class="button secondary" :disabled="!aiConfigured || aiBusy" :title="aiConfigured ? '按主题生成完整 Markdown 题面草稿，填入后请人工核对' : '在「运行环境」中配置 AI 后可用'" @click="aiDraftStatement"><Sparkles :size="14" />{{ aiBusy ? 'AI 起草中…' : 'AI 起草题面' }}</button></div><label v-if="draft.mode!=='Standard' && draft.mode!=='Special'" class="span-2">读写协议<textarea v-model="draft.protocol" rows="2" placeholder="说明选手程序的输入输出约定"></textarea></label><template v-if="draft.mode==='Communication'"><label>第一轮标记<input v-model="draft.firstMarker" /></label><label>第二轮标记<input v-model="draft.secondMarker" /></label><label class="checkbox span-2"><input type="checkbox" v-model="draft.managedCommunication" />使用 manager 驱动双轮交互</label></template></div>
      <TestDataWorkbench v-else-if="editTab==='tests'" v-model="draft.tests" :mode="draft.mode" :statement="draft.statement" />
      <FlowEditor v-else-if="editTab==='flow' && draft.flow" v-model="draft.flow" :test="draft.tests[0]" @members-changed="draft.processCount=$event" /><JudgeToolEditor v-else v-model="draft" :ai-configured="aiConfigured" :ai-busy="aiBusy || cfTranslating" @ai-error="e => { error = e; }" />
    </div><footer class="modal-footer"><span class="muted">修改不会影响已提交的评测快照。</span><button class="button secondary" @click="closeEdit">取消</button><button class="button primary" :disabled="busy" @click="save"><Check :size="16" />保存题目</button></footer></section></div>

    <CaseInspector :value="currentCase" @close="expanded=undefined" />

    <div v-if="importDialog" class="modal-backdrop"><section class="modal" role="dialog" aria-modal="true" aria-labelledby="import-title"><header class="modal-header"><div><span class="eyebrow">IMPORT</span><h2 id="import-title">导入题目包</h2></div><button class="icon-btn" aria-label="关闭导入" @click="importDialog=false"><X :size="20" /></button></header><div class="modal-body"><div v-if="error" class="alert" role="alert">{{ error }}</div><p class="muted">支持下面两类 ZIP（每个 ZIP 一道题）。上传后先预览识别结果，确认后才会创建为新草稿；现有题目不会被覆盖。</p><div class="import-formats"><article><h4>① 本系统题包（「导出 ZIP」得到的格式）</h4><pre>problem.json          ← 含 formatVersion: 1
statement.md          ← 题面
checker.cpp           ← 特判 / 交互后置校验，可选
interactor.cpp        ← 交互题，可选
manager.cpp           ← 通信 / 多进程题，可选
tests/01.in  tests/01.ans
tests/02.in  tests/02.ans  …</pre><ul><li>用于在不同测评机之间迁移题目，题面、限制、判题程序、测试数据与标准答案源码全部保留。</li></ul></article><article><h4>② PTA / 出题工具题包（单题）</h4><pre>纯数据包  X_data.zip
  0.in 0.out 1.in 1.out … scores.txt

出题文件夹包（整个题目目录直接打包）
  statement.md     题面（含限制表）
  std.cpp          标准答案源码
  checker.cpp 或 interactor.cpp
  X_data/ 或 X_data.zip（0.in / 0.out …）
  gen.py validator.py points.md …</pre><ul><li><b>scores.txt、points.md、gen.py、validator.py 等辅助文件自动忽略</b>（本系统不支持部分分）。</li><li>题面取 <code>statement.md</code>（自动去掉「7-13」式题号），尾部限制表自动转为 CPU / 内存限制；<code>std.cpp</code> 作为标准答案源码。</li><li>PTA 协议的 checker（工作目录 input / output + argv[1]）会自动加参数适配层；interactor 直接可用。</li><li><b>纯数据包只含测试点</b>，导入后是标准比较题——特判 / 交互题请连 checker / interactor 一起打包，或导入后到「判题程序」补充。</li><li>整场比赛的多题包请按单题拆分后分别导入。</li></ul></article></div><div class="cf-import"><div class="section-toolbar"><h3>从 Codeforces 抓取题目</h3></div><div class="cf-import-row"><input v-model="cfQuery" autocomplete="off" placeholder="2280B 或 https://codeforces.com/contest/2280/problem/B" aria-label="CF 题号或 URL" @keyup.enter="scrapeCodeforces" /><button class="button primary" :disabled="busy || !cfQuery.trim()" @click="scrapeCodeforces"><Download :size="15" />{{ cfTranslating ? 'AI 翻译中…' : '抓取并预览' }}</button><label class="checkbox" style="align-self:center;white-space:nowrap"><input type="checkbox" v-model="cfTranslate" :disabled="!aiConfigured" />AI 翻译并排版{{ aiConfigured ? '' : '（未配置 AI，保留原文）' }}</label></div><p class="muted">题面、限制与官方样例自动入库，样例直接成为测试点（第 1 个公开为选手样例）；更多测试请先填标程，再用「AI 强化数据」生成。行内公式以 LaTeX 原样保留，可在题面编辑中调整。</p></div><p class="muted">只想给现有题目补测试数据：打开题目 →「测试数据」→「批量载入」，同样可以直接选择数据 zip 或 .in / .out / .ans 文件。</p></div><footer class="modal-footer"><span class="muted">单个 ZIP 不超过 64 MiB，测试数据总量不超过 60 MiB。</span><label class="button primary"><Upload :size="15" />选择 ZIP 文件<input type="file" accept=".zip" hidden @change="importZip" /></label></footer></section></div>
    <div v-if="importPreview" class="modal-backdrop"><section class="modal small-modal" role="dialog" aria-modal="true" aria-label="导入题目包"><header class="modal-header"><h2>题目包预览</h2><button class="icon-btn" aria-label="关闭导入" @click="importPreview=undefined"><X :size="20" /></button></header><div class="modal-body"><div v-if="error" class="alert">{{ error }}</div><h3>{{ importPreview.title }}</h3><div v-if="importPreview.packageFormat==='cf'" class="section-toolbar" style="margin-top:8px"><h3>题面预览</h3><button v-if="aiConfigured" class="button secondary" :disabled="busy || cfTranslating" @click="retranslateImport"><Sparkles :size="14" />{{ cfTranslating ? 'AI 翻译中…' : 'AI 重新翻译/排版' }}</button></div><article v-if="importPreview.packageFormat==='cf'" class="markdown import-statement" v-html="importStatementRendered" v-math></article><p>{{ modeInfo(importPreview.mode).label }} · {{ importPreview.tests.length }} 个测试点 · 难度 <b :style="{color:ratingColor(importPreview.rating)}">{{ importPreview.rating || '未评级' }}</b> · CPU {{ importPreview.limits.cpuMs }}ms / {{ importPreview.limits.memoryMiB }}MiB</p><p class="import-format">识别格式：<b>{{ importFormatLabel }}</b><span v-if="importPreview.packageFormat==='pta-data'"> — 只含测试数据，已按标准比较配置；若是特判 / 交互题，请导入后在「判题程序」补充，或改为连同 checker / interactor 的文件夹包重新导入。</span><span v-else-if="importPreview.packageFormat==='pta-folder'&&importPreview.checker"> — checker 已自动套上 PTA 参数协议适配层。</span><span v-if="importPreview.packageFormat&&importPreview.packageFormat!=='native'&&!importPreview.statement"> 包内没有题面，导入后请补充。</span></p><p class="muted">校验完成。将创建新草稿，现有题目不会被覆盖。核对数据并用标准答案验证后再发布。</p><div class="import-summary"><span>题面 {{ importPreview.statement.length }} 字符</span><span>{{ importPreview.exampleSource ? '包含标准答案源码' : '尚无标准答案源码' }}</span><span v-if="importPreview.flow">{{ importPreview.flow.members.length }} 位成员 · {{ importPreview.flow.steps.length }} 个通信步骤</span><span>工具：{{ [importPreview.checker?'checker':'',importPreview.interactor?'interactor':'',importPreview.manager?'manager':''].filter(Boolean).join(' / ')||'引擎内置判定' }}</span></div><div class="import-files"><span v-for="t in importPreview.tests"><FileCode2 :size="14" />{{ t.name }}.in / .ans</span></div></div><footer class="modal-footer"><button class="button primary" :disabled="busy" @click="confirmImport"><Upload :size="15" />导入为草稿</button></footer></section></div>

    <div v-if="aiPreview" class="modal-backdrop"><section class="modal" role="dialog" aria-modal="true" aria-label="AI 测试数据预览"><header class="modal-header"><div><span class="eyebrow">AI PROPOSAL</span><h2>检查输入，再计算答案</h2></div><button class="icon-btn" aria-label="关闭预览" :disabled="busy" @click="aiPreview=undefined"><X :size="20" /></button></header><div class="modal-body"><p class="protocol-note">以下是 AI 提出的输入，尚未写入题目。请检查规模与约束；应用后由标准答案计算答案。可删除不合法的数据。</p><article v-for="(t,i) in aiPreview.tests" :key="i" class="test-editor"><div class="section-toolbar"><b>建议 {{ i+1 }}</b><button class="text-link danger-text" :disabled="busy" @click="aiPreview.tests.splice(i,1)">移除此项</button></div><textarea v-model="t.input" :readonly="busy" rows="6" class="full-width" :aria-label="'建议输入 '+(i+1)"></textarea></article></div><footer class="modal-footer"><button class="button secondary" :disabled="busy" @click="aiPreview=undefined">取消</button><button class="button primary" :disabled="busy||!aiPreview.tests.length" @click="applyAiTests">计算答案并追加 {{ aiPreview.tests.length }} 个测试点</button></footer></section></div>
    <div v-if="statementSuggestion && draft" class="modal-backdrop"><section class="modal" role="dialog" aria-modal="true" aria-label="AI 题面预览"><header class="modal-header"><h2>AI 题面建议</h2><button class="icon-btn" aria-label="关闭题面建议" @click="statementSuggestion=''"><X :size="20" /></button></header><div class="modal-body"><p class="protocol-note">建议尚未覆盖原稿。应用后请核对约束、协议与样例。</p><pre>{{ statementSuggestion }}</pre></div><footer class="modal-footer"><button class="button secondary" @click="statementSuggestion=''">保留原稿</button><button class="button primary" @click="draft.statement=statementSuggestion; statementSuggestion=''">应用到草稿</button></footer></section></div>
    <div v-if="showSnapshot" class="modal-backdrop"><section class="modal" role="dialog" aria-modal="true" aria-label="提交源码"><header class="modal-header"><h2>本次验证源码 · {{ submission?.title }}</h2><button class="icon-btn" aria-label="关闭源码" @click="showSnapshot=false"><X :size="20" /></button></header><CodeEditor v-model="snapshotSource" read-only /></section></div>
    <div v-if="settings" class="modal-backdrop"><section class="modal small-modal" role="dialog" aria-modal="true" aria-label="运行环境"><header class="modal-header"><h2>运行环境</h2><button class="icon-btn" aria-label="关闭设置" @click="settings=false"><X :size="20" /></button></header><div class="modal-body"><div v-if="error" class="alert">{{ error }}</div><div class="environment-status"><span class="local-dot"></span>{{ osName }} · C++23</div><p>编译器 {{ environment?.compilerExists?'已找到':'未找到' }} · Worker {{ environment?.workerReady?'就绪':'需要构建' }}</p><label>G++ 编译器完整路径<input v-model="compiler" /></label><p class="muted">默认参数：-std=c++23 -O2 -pipe</p><label>并行评测数（1–8）<input type="number" v-model.number="parallelism" min="1" max="8" /></label>
<h3>站点形态</h3><label>站点名称（登录页副标题与浏览器标题，留空用默认）<input v-model="siteTitle" autocomplete="off" placeholder="如：我的训练 OJ" /></label>
<label class="checkbox"><input type="checkbox" v-model="personalMode" /> 个人训练站模式（OJ 页隐藏比赛/排行榜入口，注册通道只保留首个账号）</label>
<p class="muted">切回比赛形态：取消勾选并保存，刷新 OJ 页面即恢复。比赛数据与题库完全不受影响。</p>
<h3>回解联动</h3><label>回解地址（本机运行的回解，留空关闭联动）<input v-model="reviewBridgeUrl" autocomplete="off" placeholder="http://127.0.0.1:3210" /></label>
<label class="checkbox"><input type="checkbox" v-model="reviewBridgeAuto" /> AC 后自动把回解复习标记为完成（关闭则只记一次做题尝试）</label>
<p class="muted">联动开启后：OJ 自动探测并拉取回解的每日计划（CF 题抓题入库、题单「回解·每日计划」滚动更新）；在 OJ 里 AC 后自动回写重做结果。回解与 OJ 需在同一台机器运行。</p>
<h3>CF 抓取回退（web-scraper）</h3><label>回退启动器（如 py，留空关闭）<input v-model="cfScraper" autocomplete="off" placeholder="py" /></label>
<p class="muted">curl 抓取失败（403 反爬/JS 挑战/重定向）时，用本机 Python 抓取库 web-scraper 二次尝试并升级无头浏览器渲染。需先 <code>py -m pip install web_scraper</code>；JS 渲染层另需 <code>py -m playwright install chromium</code>。未配置或库未安装时行为不变。</p><p class="muted">同时评测的提交数，保存后立即生效。当前评测中 {{ environment?.judging ?? 0 }} · 排队 {{ environment?.queued ?? 0 }} · 每 IP 提交限流 {{ environment?.rateLimit ?? '—' }} 次/分钟（0 = 关闭）。</p><div class="ai-config"><h3>AI 助手（LangChain）</h3><div class="form-grid"><label>API Base URL<input v-model="ai.base" autocomplete="off" placeholder="https://api.deepseek.com/v1" /></label><div class="model-field"><label class="grow">模型<input v-model="ai.model" autocomplete="off" list="ai-model-options" placeholder="deepseek-chat" /><datalist id="ai-model-options"><option v-for="m in aiModels" :key="m" :value="m" /></datalist></label><button class="button secondary" :disabled="busy || aiLoadingModels || !ai.base.trim() || !ai.key.trim()" title="从服务拉取可用模型列表（GET /models）" @click="aiLoadModels">{{ aiLoadingModels ? '获取中…' : '获取模型' }}</button></div><!-- type=text + 圆点掩码：不用 type=password，避免 Edge 把「模型名 + API Key」当作登录凭据存进密码管理器， -->
<!-- 之后在 OJ 页出现密码框时把模型名当用户名回填（autocomplete=off 对密码管理器无效）。 -->
<label class="span-2">API Key<input v-model="ai.key" type="text" class="text-key" spellcheck="false" autocomplete="off" placeholder="sk-…" /></label></div><p class="muted">兼容 OpenAI 接口的服务（DeepSeek / Kimi / 通义 / Ollama 等）。配置仅保存在本浏览器，输入后自动保存并立即生效。</p><p v-if="aiFeedback" class="notice ai-feedback" role="status">{{ aiFeedback }}</p><div class="ai-config-actions"><button class="button secondary" :disabled="busy || !ai.base.trim() || !ai.key.trim() || !ai.model.trim()" @click="aiTest"><Check :size="14" />测试连接</button><span class="muted">点「测试连接」验证 Base URL / Key / 模型与跨域是否可用</span></div></div><div class="protocol-note">仅用于可信代码。远程部署时请经反向代理启用 HTTPS，并妥善保管访问令牌；进程资源限制不等于完整文件和网络隔离。</div></div><footer class="modal-footer"><button class="button primary" @click="saveSettings" :disabled="busy">保存设置</button></footer></section></div>
    <div v-if="contestDraft" class="modal-backdrop"><section class="modal" role="dialog" aria-modal="true" aria-label="比赛编辑"><header class="modal-header"><div><span class="eyebrow">CONTEST</span><h2>{{ contestDraft.id ? '编辑比赛' : '新建比赛' }}</h2></div><button class="icon-btn" aria-label="关闭" @click="closeContestDraft"><X :size="20" /></button></header><div class="modal-body"><div v-if="error" class="alert">{{ error }}</div><label>比赛类型<select v-model="contestDraft.kind"><option v-for="k in contestKinds" :key="k" :value="k">{{ kindLabel(k) }}</option></select><small>娱乐赛/训练赛不计 rating；训练赛不提供排行榜</small></label><label>比赛标题<input v-model="contestDraft.title" placeholder="例如：2026 校赛初赛" /></label><div class="form-grid" style="margin-top:14px"><label>开始时间（留空 = 长期开放）<input type="datetime-local" v-model="contestDraft.startsAt" /></label><label>结束时间<input type="datetime-local" v-model="contestDraft.endsAt" :disabled="!contestDraft.startsAt" /></label><label v-if="!noLeaderboardKind">封榜规则<select v-model="contestDraft.freezeRule"><option value="icpc">ICPC 规则：结束前 N 分钟统一封榜</option><option value="ccpc">CCPC 规则：逐步揭晓题号，结束前 1 小时封榜</option></select><small>{{ contestDraft.freezeRule === 'ccpc' ? 'AC≥50 人或 ≥20% 参赛选手做出即揭晓该题题号（未揭晓的题在选手排行榜隐藏题号并打乱列序）；封榜后显示所有题号，但判定仍冻结隐藏' : '0 = 不封榜；进行中排行榜在结束前 N 分钟对选手冻结（管理端始终实时）' }}</small></label><label v-if="!noLeaderboardKind">封榜（分钟）<input type="number" v-model.number="contestDraft.freezeMinutes" min="0" max="240" :disabled="!contestDraft.endsAt || contestDraft.freezeRule === 'ccpc'" /><small>{{ contestDraft.freezeRule === 'ccpc' ? 'CCPC 固定为结束前 60 分钟封榜' : '0 = 不封榜；进行中排行榜在结束前 N 分钟对选手冻结（管理端始终实时）' }}</small></label></div><label class="checkbox" style="margin-top:14px"><input type="checkbox" v-model="contestDraft.rated" :disabled="noRatingKind" /> Rated：结束后按排名结算校内 rating（需设置结束时间）{{ noRatingKind ? '——娱乐赛/训练赛不计 rating' : '' }}</label><p class="muted">设置了开始时间的比赛在开赛前对选手隐藏题目；结束时间到后比赛转为「已结束」，题目仍可练习。</p><label style="margin-top:14px">比赛简介（Markdown，显示在选手端比赛主页）<textarea v-model="contestDraft.description" rows="5" placeholder="比赛说明、赛制、奖项与注意事项……" spellcheck="false"></textarea></label><div class="roster-cols"><div class="roster-people"><h4>出题人员名单 · {{ contestDraft.setterIds.length }}</h4><div class="chips"><span v-for="id in contestDraft.setterIds" :key="id" class="chip">{{ userName(id) }}<button class="chip-remove" aria-label="移除出题人员" @click="contestDraft!.setterIds=contestDraft!.setterIds.filter(x=>x!==id)"><X :size="12" /></button></span><span v-if="!contestDraft.setterIds.length" class="muted">尚未添加</span></div><select v-model="rosterPick.setter" aria-label="添加出题人员" @change="addPerson('setterIds',rosterPick.setter); rosterPick.setter=''"><option value="">＋ 从注册用户中添加…</option><option v-for="u in users.filter(u=>!contestDraft!.setterIds.includes(u.id))" :key="u.id" :value="u.id">{{ u.name }}（{{ u.studentId }}）</option></select></div><div class="roster-people"><h4>内测人员名单 · {{ contestDraft.testerIds.length }}</h4><div class="chips"><span v-for="id in contestDraft.testerIds" :key="id" class="chip">{{ userName(id) }}<button class="chip-remove" aria-label="移除内测人员" @click="contestDraft!.testerIds=contestDraft!.testerIds.filter(x=>x!==id)"><X :size="12" /></button></span><span v-if="!contestDraft.testerIds.length" class="muted">尚未添加</span></div><select v-model="rosterPick.tester" aria-label="添加内测人员" @change="addPerson('testerIds',rosterPick.tester); rosterPick.tester=''"><option value="">＋ 从注册用户中添加…</option><option v-for="u in users.filter(u=>!contestDraft!.testerIds.includes(u.id))" :key="u.id" :value="u.id">{{ u.name }}（{{ u.studentId }}）</option></select></div></div><h4 class="roster-heading">比赛题目 · {{ contestDraft.problemIds.length }}</h4><p class="muted">编号留空按顺序自动为 A、B、C…，也可改成任意不含空格的文本（≤16 字符）；用箭头调整顺序。每道题都必须已评级并指定出题人。</p><div class="contest-roster"><div v-for="(id,i) in contestDraft.problemIds" :key="id" class="contest-roster-row"><input class="label-input" v-model="contestDraft.labels[id]" :placeholder="autoLabel(i)" maxlength="16" :aria-label="'第 '+(i+1)+' 题编号'" /><span class="roster-title"><strong>{{ problemOf(id)?.title ?? '（题目已删除）' }}</strong><em v-if="problemOf(id)?.rating" class="roster-rating" :style="{color:ratingColor(problemOf(id)!.rating)}">{{ problemOf(id)!.rating }}</em><em v-else class="roster-unrated">未评级</em><em v-if="problemOf(id)?.authorName" class="roster-author">出题：{{ problemOf(id)!.authorName }}</em><em v-else class="roster-unrated">未指定出题人</em></span><span class="roster-actions"><button class="icon-btn" aria-label="上移" :disabled="i===0" @click="rosterShift(i,-1)"><ArrowUp :size="14" /></button><button class="icon-btn" aria-label="下移" :disabled="i===contestDraft!.problemIds.length-1" @click="rosterShift(i,1)"><ArrowDown :size="14" /></button><button class="icon-btn danger-text" aria-label="移出比赛" @click="rosterMove(id,false)"><X :size="14" /></button></span></div><p v-if="!contestDraft.problemIds.length" class="muted empty-small">尚未加入题目，从下方列表添加</p></div><label style="margin-top:14px">添加题目（按题名过滤）<input v-model="rosterSearch" autocomplete="off" placeholder="输入关键字…" /></label><div class="roster"><button v-for="p in problems.filter(p=>!contestDraft!.problemIds.includes(p.id)&&p.title.toLowerCase().includes(rosterSearch.toLowerCase()))" :key="p.id" @click="rosterMove(p.id,true)"><Plus :size="13" class="success-text" />{{ p.title }}<em v-if="p.authorName" class="roster-author">{{ p.authorName }}</em><em v-else class="roster-unrated">未指定出题人</em><em v-if="!p.rating" class="roster-unrated">未评级</em><em v-else class="roster-rating" :style="{color:ratingColor(p.rating)}">{{ p.rating }}</em></button></div></div><footer class="modal-footer"><span class="muted">保存后选手端题库立即按比赛分组展示。</span><button v-if="contestDraft.id" class="button secondary" @click="openClarifications({ id: contestDraft.id, title: contestDraft.title })"><MessageSquare :size="15" />公告与提问</button><button class="button secondary" @click="contestPreview=true"><Eye :size="15" />预览主页</button><button class="button secondary" @click="closeContestDraft">取消</button><button class="button primary" :disabled="busy" @click="saveContest"><Check :size="16" />保存比赛</button></footer></section></div>
    <div v-if="contestPreview && contestDraft" class="modal-backdrop"><section class="modal preview-modal" role="dialog" aria-modal="true" aria-label="比赛主页预览"><header class="modal-header"><div><span class="eyebrow">PREVIEW · 选手视角</span><h2>比赛主页预览</h2></div><button class="icon-btn" aria-label="关闭预览" @click="contestPreview=false"><X :size="20" /></button></header><div class="modal-body contest-home"><p class="preview-note"><Eye :size="13" /> 这是选手在「比赛」页点进本场比赛后看到的主页；包含尚未保存的修改，阶段按当前时间计算。</p><div class="page-heading"><div><div class="eyebrow">CONTEST</div><h1>{{ contestDraft.title.trim() || '（未命名比赛）' }}<span v-if="contestDraft.rated" class="rated-chip" title="结束后结算校内 rating">RATED</span><span class="phase-badge" :class="contestPreviewPhase">{{ phaseText(contestPreviewPhase) }}</span></h1><p class="muted"><template v-if="contestDraft.startsAt">{{ fmtTime(toIso(contestDraft.startsAt)) }}<template v-if="contestDraft.endsAt"> – {{ fmtTime(toIso(contestDraft.endsAt)) }}</template> · </template>{{ contestPreviewPhase==='upcoming' ? contestDraft.problemIds.length + ' 道题，开赛后公布' : contestDraft.problemIds.length + ' 道题' }}<template v-if="contestPreviewPhase!=='upcoming'"> · 排行榜入口在此处显示</template></p></div></div><article v-if="contestDraft.description.trim()" class="markdown contest-description" v-html="contestDescriptionPreview" v-math></article><p v-else class="muted">（尚未填写简介，选手端不显示该区块）</p><div class="contest-staff"><div><h4><Users :size="14" /> 出题人员</h4><div class="chips"><span v-for="id in contestDraft.setterIds" :key="id" class="chip">{{ userName(id) }}</span><span v-if="!contestDraft.setterIds.length" class="muted">未公布</span></div></div><div><h4><Check :size="14" /> 内测人员</h4><div class="chips"><span v-for="id in contestDraft.testerIds" :key="id" class="chip">{{ userName(id) }}</span><span v-if="!contestDraft.testerIds.length" class="muted">未公布</span></div></div></div><div v-if="contestPreviewPhase==='upcoming'" class="empty-state">选手此时只能看到上面的信息：题目将在开赛时公布。下表是开赛后的效果，供核对编号与署名。</div><div class="table-wrap compact"><table><thead><tr><th>编号</th><th>题目</th><th>出题人</th><th>难度</th><th>类型</th><th>通过</th><th>状态</th></tr></thead><tbody><tr v-for="p in contestPreviewProblems" :key="p.id"><td><span class="problem-index">{{ p.label }}</span></td><td class="set-title"><strong>{{ p.title }}</strong><em v-if="!p.published" class="draft-flag">草稿 · 选手不可见</em></td><td class="muted">{{ p.authorName || '未指定' }}</td><td><b :style="{color:ratingColor(p.rating)}">{{ p.rating || '—' }}</b></td><td>{{ modeInfo(p.mode).label }}</td><td class="muted">0 人</td><td class="muted">—</td></tr></tbody></table><div v-if="!contestPreviewProblems.length" class="empty-state">尚未加入题目。</div></div></div><footer class="modal-footer"><span class="muted">预览不会保存；回到编辑器点「保存比赛」后才对选手生效。</span><button class="button primary" @click="contestPreview=false"><Pencil :size="15" />继续编辑</button></footer></section></div>
    <div v-if="importMulti" class="modal-backdrop"><section class="modal" role="dialog" aria-modal="true" aria-label="多题包预览"><header class="modal-header"><div><span class="eyebrow">IMPORT · 多题包</span><h2>识别到 {{ importMulti.length }} 道题</h2></div><button class="icon-btn" aria-label="关闭多题导入" @click="importMulti=undefined"><X :size="20" /></button></header><div class="modal-body"><p class="muted">按出题文件夹逐题解析完成。勾选要导入的题目，导入后均为草稿；请逐题评级并用标准答案验证后再发布。</p><div class="multi-import-list"><label v-for="(x,i) in importMulti" :key="i" class="multi-import-row"><input type="checkbox" v-model="x.chosen" /><span class="problem-index">{{ String(i+1).padStart(2,'0') }}</span><span class="multi-import-main"><strong>{{ x.problem.title }}</strong><em class="muted">{{ modeInfo(x.problem.mode).label }} · {{ x.problem.tests.length }} 测试点 · CPU {{ x.problem.limits.cpuMs }}ms · {{ { native:'本系统题包', 'pta-data':'PTA 数据包', 'pta-folder':'PTA 文件夹包' }[x.problem.packageFormat ?? ''] ?? '未知格式' }}</em></span><span class="muted">{{ x.problem.exampleSource ? '含标程' : '无标程' }}</span></label></div></div><footer class="modal-footer"><span class="muted">所选 {{ importMulti.filter(x=>x.chosen).length }} / {{ importMulti.length }} 道题</span><button class="button secondary" @click="importMulti=undefined">取消</button><button class="button primary" :disabled="busy || !importMulti.some(x=>x.chosen)" @click="confirmMultiImport"><Upload :size="15" />导入所选为草稿</button></footer></section></div>
    <div v-if="clarifyPanel" class="modal-backdrop"><section class="modal" role="dialog" aria-modal="true" aria-label="公告与提问管理"><header class="modal-header"><div><span class="eyebrow">CLARIFICATIONS</span><h2>公告与提问 · {{ clarifyPanel.title }}</h2></div><button class="icon-btn" aria-label="关闭公告提问" @click="clarifyPanel=undefined"><X :size="20" /></button></header><div class="modal-body"><div class="section-toolbar"><h3>发公告（所有登录选手可见）</h3></div><div class="announce-form"><textarea v-model="announcementDraft" rows="2" placeholder="比赛说明、勘误、提醒……" aria-label="公告内容"></textarea><button class="button primary" :disabled="busy || !announcementDraft.trim()" @click="postAnnouncement"><Send :size="14" />发布公告</button></div><div class="section-toolbar" style="margin-top:16px"><h3>提问与公告 · {{ clarifications.length }}</h3><button class="button secondary" @click="reloadClarifications"><RefreshCw :size="14" />刷新</button></div><div class="clarify-list"><div v-for="row in clarifications" :key="row.id" class="clarify-row" :class="{'clarify-official': row.official}"><div class="clarify-head"><span class="chip" :class="{announcement: row.isAnnouncement, 'official-chip': !row.isAnnouncement && row.kind==='discussion'}">{{ row.isAnnouncement ? '公告' : row.kind==='discussion' ? (row.official ? '官方讨论 · 声明/题解' : '讨论') : '提问' }}<span v-if="row.kind==='discussion' && row.comments.length" class="muted">&nbsp;· {{ row.comments.length }} 评论</span></span><span v-if="row.problemId" class="muted">关联题 {{ problemOf(row.problemId)?.title ?? row.problemId }}</span><span class="muted">{{ row.asker }} · {{ new Date(row.createdAt).toLocaleString('zh-CN') }}</span><span v-if="row.public && !row.isAnnouncement" class="verdict success">已公开</span><span v-else-if="!row.isAnnouncement && row.kind!=='discussion'" class="verdict pending">未公开</span></div><p class="clarify-question">{{ row.question }}</p><div v-if="row.answer" class="clarify-answer"><b>回复：</b>{{ row.answer }}</div><div v-if="row.kind!=='discussion'" class="clarify-actions"><input v-model="replyDrafts[row.id]" placeholder="填写回复后公开…" aria-label="回复内容" /><button class="button secondary" :disabled="busy || !(replyDrafts[row.id] ?? '').trim()" @click="replyClarification(row)"><Check :size="14" />回复并公开</button><button v-if="row.answer" class="button secondary" @click="toggleClarificationPublic(row)">{{ row.public ? '取消公开' : '设为公开' }}</button><button class="icon-btn framed danger-text" aria-label="删除" @click="removeClarification(row)"><Trash2 :size="14" /></button></div><div v-else class="clarify-actions"><input v-model="replyDrafts[row.id]" placeholder="官方回复（可选，回车保存）…" aria-label="官方回复" /><button class="button secondary" :disabled="busy || !(replyDrafts[row.id] ?? '').trim()" @click="replyClarification(row)"><Check :size="14" />保存回复</button><button class="icon-btn framed danger-text" aria-label="删除讨论帖" @click="removeClarification(row)"><Trash2 :size="14" /></button></div></div><p v-if="!clarifications.length" class="muted empty-small">还没有公告、讨论或提问。</p></div></div><footer class="modal-footer"><span class="muted">未公开的提问仅提问者与管理员可见；回复并公开后所有登录选手可见。</span><button class="button primary" @click="clarifyPanel=undefined">完成</button></footer></section></div>
    <div v-if="honorDraft" class="modal-backdrop"><section class="modal small-modal" role="dialog" aria-modal="true" aria-label="荣誉编辑"><header class="modal-header"><div><span class="eyebrow">HONOR</span><h2>{{ honorDraft.id ? '编辑荣誉' : '新建荣誉' }}</h2></div><button class="icon-btn" aria-label="关闭荣誉编辑" @click="honorDraft=undefined"><X :size="20" /></button></header><div class="modal-body"><div v-if="error" class="alert">{{ error }}</div><div class="form-grid"><label>类型<select v-model="honorDraft.type"><option value="medal">勋章（展示在勋章墙与排行榜行）</option><option value="title">头衔（展示在名字旁）</option></select></label><label>名称<input v-model="honorDraft.name" placeholder="例如：内测勋章、首席修复官" maxlength="40" /></label><label>图标（emoji）<input v-model="honorDraft.icon" placeholder="🏅" maxlength="4" /></label><label>颜色<input type="color" v-model="honorDraft.color" /></label><label class="span-2">说明<input v-model="honorDraft.description" placeholder="获得条件或授予原因，展示在荣誉管理列表" maxlength="200" /></label></div><p class="muted">系统自动维护：内测勋章（训练赛参与 + 贡献值 +2）、{年份} 年度勋章（三类比赛各有有效过题）、小丑头衔（娱乐赛处罚）。同名荣誉被自动规则引用，改名后规则会重建默认定义。</p></div><footer class="modal-footer"><button class="button secondary" @click="honorDraft=undefined">取消</button><button class="button primary" :disabled="busy" @click="saveHonor"><Check :size="16" />保存荣誉</button></footer></section></div>

    <div v-if="userOps" class="modal-backdrop"><section class="modal" role="dialog" aria-modal="true" aria-label="荣誉与处罚"><header class="modal-header"><div><span class="eyebrow">HONORS · SANCTIONS</span><h2>{{ userOps.name }}（{{ userOps.studentId }}）</h2></div><button class="icon-btn" aria-label="关闭" @click="userOps=undefined"><X :size="20" /></button></header><div class="modal-body"><div v-if="error" class="alert">{{ error }}</div>
        <div class="roster-cols">
          <div class="roster-people"><h4>展示头衔</h4>
            <div class="chips"><span v-if="opsTitle" class="title-chip">{{ opsTitle }}</span><span v-else class="muted">无</span></div>
            <div class="announce-form" style="margin-top:8px"><input v-model="opsTitle" placeholder="头衔文本（留空清除，≤40 字符）" aria-label="展示头衔" maxlength="40" /><button class="button secondary" :disabled="busy" @click="saveOpsTitle"><Check :size="14" />保存头衔</button></div>
            <p class="muted">头衔类荣誉被授予时，若当前无头衔会自动设置为该荣誉名；排行榜行与选手名片会展示。</p>
          </div>
          <div class="roster-people"><h4>贡献值 · {{ userOps.contribution ?? 0 }}</h4>
            <div class="announce-form" style="margin-top:8px"><input type="number" v-model.number="opsDelta" min="1" aria-label="贡献值步长" style="width:90px" /><button class="button secondary" :disabled="busy" @click="applyContribution(1)"><Plus :size="14" />增加</button><button class="button secondary" :disabled="busy" @click="applyContribution(-1)">减少</button></div>
            <p class="muted">内测参与由系统每次 +2（每场一次）；此处手动加减，下限 0。</p>
          </div>
        </div>
        <h4 class="roster-heading">授予荣誉</h4>
        <div class="announce-form"><select v-model="grantPick" aria-label="选择荣誉"><option value="">选择荣誉目录中的勋章或头衔…</option><option v-for="h in honorDefs" :key="h.id" :value="h.id">{{ h.type === 'medal' ? '勋章' : '头衔' }} · {{ h.icon }} {{ h.name }}</option></select><button class="button primary" :disabled="busy || !grantPick" @click="grantHonor"><Medal :size="14" />授予</button></div>
        <div class="chips" style="margin-top:10px"><span v-for="row in userOpsHonors" :key="row.id" class="chip" :style="{color:row.color,borderColor:row.color+'55'}">{{ row.icon }} {{ row.name }}<button class="chip-remove" aria-label="撤销该荣誉" :title="'撤销 ' + row.name" @click="revokeHonor(row)"><X :size="12" /></button></span><span v-if="!userOpsHonors.length" class="muted">还没有荣誉记录</span></div>
        <h4 class="roster-heading" style="margin-top:16px">警告与处罚</h4>
        <div class="announce-form"><input v-model="opsReason" placeholder="原因（可选，默认按类型填写）" aria-label="处罚原因" maxlength="200" /><button class="button secondary" :disabled="busy" @click="addSanction('warn')"><ShieldAlert :size="14" />记录警告</button></div>
        <p class="muted">查重处罚（rated 比赛扣分 / 娱乐赛小丑头衔）请在题目工作台的「代码查重」报告中按所属比赛执行，便于对照源码判断。</p>
        <div class="clarify-list" style="margin-top:10px"><div v-for="row in userOpsSanctions" :key="row.id" class="clarify-row"><div class="clarify-head"><span class="chip">{{ ({warn:'警告',rating:'rating 处罚',clown:'小丑头衔'} as Record<string,string>)[row.kind] ?? row.kind }}</span><span v-if="row.ratingDelta" class="danger-text">{{ row.ratingDelta }}</span><span class="muted">{{ new Date(row.createdAt).toLocaleString('zh-CN') }}</span><button class="icon-btn framed danger-text" aria-label="撤销处罚记录" title="撤销处罚记录" @click="revokeSanction(row)"><Trash2 :size="14" /></button></div><p class="clarify-question">{{ row.reason || '（无说明）' }}</p></div><p v-if="!userOpsSanctions.length" class="muted empty-small">没有警告或处罚记录。</p></div>
      </div><footer class="modal-footer"><span class="muted">荣誉与处罚立即生效；排行榜行会展示头衔、小丑标记与勋章图标。</span><button class="button primary" @click="userOps=undefined">完成</button></footer></section></div>

    <div v-if="plagiarism" class="modal-backdrop"><section class="modal" role="dialog" aria-modal="true" aria-label="代码查重报告"><header class="modal-header"><div><span class="eyebrow">PLAGIARISM</span><h2>代码查重 · {{ selected?.title }}</h2></div><button class="icon-btn" aria-label="关闭查重报告" @click="plagiarism=undefined"><X :size="20" /></button></header><div class="modal-body">
        <div class="announce-form"><label style="display:flex;align-items:center;gap:8px;white-space:nowrap">相似阈值<input type="number" v-model.number="plagiarism.threshold" min="0.5" max="0.99" step="0.01" style="width:90px" aria-label="相似阈值" /></label><button class="button secondary" :disabled="busy" @click="runPlagiarism"><RefreshCw :size="14" />重新比对</button><span class="muted">每名选手取信息量最大的一份提交，去掉注释与字符串后按 4-gram Jaccard 两两比对。</span></div>
        <div class="table-wrap compact" style="margin-top:12px"><table><thead><tr><th>选手 A</th><th>选手 B</th><th>相似度</th><th>处理</th></tr></thead><tbody>
          <tr v-for="(pair,i) in plagiarism.pairs" :key="i">
            <td><strong>{{ pair.userA.name }}</strong><button class="text-link" @click="openSubmission(pair.userA.submissionId)">看提交</button></td>
            <td><strong>{{ pair.userB.name }}</strong><button class="text-link" @click="openSubmission(pair.userB.submissionId)">看提交</button></td>
            <td><b :class="pair.similarity >= 0.95 ? 'danger-text' : ''">{{ (pair.similarity * 100).toFixed(1) }}%</b></td>
            <td><div class="heading-actions">
              <button class="button secondary" :disabled="busy" title="给两人各记一条警告" @click="sanctionFromReport(pair.userA.userId,pair.userA.name,'warn'); sanctionFromReport(pair.userB.userId,pair.userB.name,'warn')"><ShieldAlert :size="14" />警告两人</button>
              <template v-for="c in problemContests" :key="c.id">
                <button v-if="(c.kind ?? 'formal') === 'fun'" class="button secondary" :disabled="busy" :title="'娱乐赛处罚：警告并授予小丑头衔（' + c.title + ' 排行榜显示 🤡）'" @click="sanctionFromReport(pair.userA.userId,pair.userA.name,'clown',c.id,c.title); sanctionFromReport(pair.userB.userId,pair.userB.name,'clown',c.id,c.title)">🤡 {{ c.title }}</button>
                <button v-else-if="c.rated && c.settled" class="button secondary" :disabled="busy" :title="'rating 处罚：扣除本场加分后再 -200（' + c.title + '）'" @click="sanctionFromReport(pair.userA.userId,pair.userA.name,'rating',c.id,c.title); sanctionFromReport(pair.userB.userId,pair.userB.name,'rating',c.id,c.title)">扣分·{{ c.title }}</button>
              </template>
            </div></td>
          </tr>
        </tbody></table><div v-if="!plagiarism.pairs.length" class="empty-state">未发现超过阈值的相似提交对。可降低阈值后重新比对。</div></div>
      </div><footer class="modal-footer"><span class="muted">处罚规则：rated 比赛扣除本场加分后再 -200（没有加分只扣 200）；娱乐赛记警告并授予小丑头衔。请先点「看提交」人工比对源码再处罚。</span><button class="button primary" @click="plagiarism=undefined">关闭</button></footer></section></div>
    <div v-if="needsToken" class="modal-backdrop"><section class="modal small-modal" role="dialog" aria-modal="true" aria-label="访问令牌"><header class="modal-header"><h2>输入访问令牌</h2><button class="icon-btn" aria-label="关闭" @click="needsToken=false"><X :size="20" /></button></header><div class="modal-body"><div v-if="error" class="alert">{{ error }}</div><p class="muted">这台测评机的 API 需要访问令牌。请向管理员索取启动日志中打印的令牌。</p><label>访问令牌<input v-model="token" type="password" autocomplete="off" @keyup.enter="login" /></label></div><footer class="modal-footer"><button class="button primary" :disabled="busy || !token.trim()" @click="login"><Check :size="16" />登录</button></footer></section></div>
  </div>
</template>
