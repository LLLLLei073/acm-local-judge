export type Mode = 'Standard' | 'Special' | 'Interactive' | 'Communication' | 'Multiprocess';
export interface Limits { cpuMs: number; wallMs: number; memoryMiB: number; outputKiB: number }
export interface TestData { name: string; input: string; answer: string; sampleOnly?: boolean }
export interface FlowData { source: 'literal' | 'input' | 'answer' | 'message'; text: string; stepId: string; startLine: number; lineCount: number }
export interface FlowStep { id: string; kind: 'send' | 'receive' | 'close'; from: number; to: number; lines: number; data: FlowData; additionalData: FlowData[]; check: boolean; expected: FlowData; sample: string }
export interface CommunicationFlow { version: number; enabled: boolean; members: string[]; steps: FlowStep[] }
export interface PublicCommunicationSample { members: string[]; steps: { id: string; kind: FlowStep['kind']; from: number; to: number; content: string }[] }
export interface Problem { id: string; title: string; statement: string; editorial?: string; editorialPublic?: boolean; mode: Mode; limits: Limits; judgeLimits: Limits; checker: string; interactor: string; manager: string; managedCommunication: boolean; firstMarker: string; secondMarker: string; processCount: number; protocol: string; revealExpected: boolean; tests: TestData[]; exampleSource: string; flow?: CommunicationFlow | null; communicationSample?: PublicCommunicationSample | null; contestTitle?: string; contestLabel?: string; authorId?: string; authorName?: string; tags?: string[]; published: boolean; rating: number }
export interface ProblemSummary { id: string; title: string; mode: Mode; limits: Limits; testCount: number; contestTitle: string; contestLabel?: string; authorId?: string; authorName?: string; tags?: string[]; published: boolean; rating: number; solvedBy?: number }
export interface Submission { id: string; problemId: string; title: string; mode: Mode; status: string; createdAt: string; userId?: string | null; userName?: string }
export interface SubmissionContext { title: string; mode: Mode; limits: Limits; testCount: number }
export interface TrainingData { solvedProblemIds: string[]; attemptedProblemIds: string[]; submissionCount: number; acceptedSubmissionCount: number; runningCount: number; recent: Submission[]; activity: { date: string; submissions: number; accepted: number }[]; difficultyBuckets?: number[]; verdictCounts?: Record<string, number>; monthly?: { month: string; submissions: number; accepted: number }[]; activeDays?: number; streak?: number; longestStreak?: number; ratingTimeline?: { problemId: string; title: string; rating: number; firstAcAt: string }[]; yearActivity?: { date: string; submissions: number; accepted: number }[]; weekly?: { weekStart: string; accepted: number }[]; goal?: { target: number; thisWeek: number }; xp?: number; level?: number; masteredCount?: number; window?: { days: number; submissionCount: number; acceptedSubmissionCount: number; verdictCounts: Record<string, number>; activeDays: number } | null }
export interface UserInfo { id: string; studentId: string; name: string; email: string; cfHandle: string; cfRating: number | null; cfRank: string; ratingUpdatedAt: string | null; siteRating: number | null; contribution: number; displayedTitle: string; anonymous: boolean; createdAt: string }
// —— 荣誉 / 头衔 / 处罚 ——
export interface HonorDef { id: string; type: 'medal' | 'title'; name: string; icon: string; color: string; description: string }
export interface UserHonorRow { id: string; honorId: string; contestId?: string | null; source: string; grantedAt: string; name: string; type: string; icon: string; color: string }
// —— 个人训练：站点特性 / 错题本与复习 / 题目笔记 / 题单 ——
// tzOffsetMinutes：站点时区相对 UTC 的偏移，前后端的「今天」共用（见 domain/siteClock.ts 与服务端 SiteClock）。
export interface FeatureInfo { personalMode: boolean; siteTitle: string; canRegister: boolean; tzOffsetMinutes: number }
export interface ReviewLogEntryView { at: string; result: string; stage: number }
export interface ReviewItemView { id: string; problemId: string; status: 'active' | 'mastered'; title: string; rating: number; nextDueAt: string; stageIndex: number; reviewCount: number; lastReviewedAt: string | null; lastResult: string | null; due: boolean; reasons?: string[]; masteredAt?: string | null; log?: ReviewLogEntryView[] }
export interface ReviewSuggestion { problemId: string; title: string; rating: number; attempts: number; lastStatus: string }
export interface ReviewStats { activeCount: number; masteredCount: number; totalReviews: number; stageCounts: number[]; passRateByStage: { stage: number; reviews: number; accepted: number; rate: number }[]; reasonCounts?: Record<string, number> }
export interface ReviewData { due: ReviewItemView[]; upcoming: ReviewItemView[]; mastered: ReviewItemView[]; suggestions: ReviewSuggestion[]; errorReasons?: string[]; stats: ReviewStats }
export interface NoteView { id: string; problemId: string; title: string; body: string; createdAt: string; updatedAt: string; weekly?: boolean; mockReview?: boolean }
export interface ListInfo { id: string; title: string; description: string; problemIds: string[]; count: number; createdAt: string; updatedAt: string }
// —— 个人模拟赛 / CF AC 历史 ——
export interface MockInfo { id: string; title: string; problemIds: string[]; problemCount: number; startsAt: string | null; endsAt: string | null; durationMinutes: number; phase: ContestPhase; solved: number; penalty: number }
export interface MockSummaryProblem { problemId: string; label: string; title: string; rating: number; attempts: number; accepted: boolean; acMinute: number | null; lastStatus: string; verdicts: string[] }
export interface MockSummary { id: string; title: string; startsAt: string | null; endsAt: string | null; durationMinutes: number; solved: number; problemCount: number; penalty: number; perProblem: MockSummaryProblem[] }
export interface CfAcItemView { userId: string; key: string; name: string; contestId: number; index: string; rating: number | null; acCount: number; lastAcAt: string }
export interface CfHistoryData { items: CfAcItemView[]; libraryKeys: string[] }
// —— CF 真赛一键 VP：官方题集预览（纯 API 不抓页面；逐题走 cf-history/import 后组装模拟赛） ——
export interface CfContestPreviewProblem { key: string; index: string; name: string; rating: number; inLibrary: boolean; solved: boolean }
export interface CfContestPreview { contestId: number; name: string; durationMinutes: number; problems: CfContestPreviewProblem[] }
// —— 回解（contest-review）本地联动桥 ——
// judgeToken（反向拉取测评机数据的专用令牌）只对管理员下发；选手侧字段缺省（服务端省略 null）。
export interface BridgeStatus { configured: boolean; url?: string | null; connected: boolean; lastCheckAt: string | null; lastSyncAt: string | null; lastError: string | null; planDate: string | null; autoComplete: boolean; judgeToken?: string | null; listTitle: string }
export interface BridgePlanItem { key: string; source: string; kind: string; importable: boolean; problemId: string | null; name: string; rating: number; phase: string; completed: boolean; attempted: boolean; url: string; reason: string }
export interface BridgeSyncItem { key: string; kind: string; problemId: string | null; action: 'imported' | 'existing' | 'skipped'; reason?: string | null }
export interface BridgeSyncSummary { planDate: string; items: BridgeSyncItem[]; listId: string; listCount: number }
export interface BridgePlanView { date: string; items: BridgePlanItem[]; summary?: BridgeSyncSummary | null; connected: boolean; lastError?: string | null }
export interface SanctionRow { id: string; userId: string; contestId?: string | null; kind: 'warn' | 'rating' | 'clown'; reason: string; ratingDelta?: number | null; createdAt: string }
export interface PlagiarismPair { userA: { userId: string; name: string; submissionId: string }; userB: { userId: string; name: string; submissionId: string }; similarity: number }
// 站内消息：事件通知（comment/reply/answer/rating/sanction/honor），contestId 用于点击跳转。
export interface NotificationItem { id: string; type: string; title: string; body: string; contestId?: string | null; read: boolean; createdAt: string }
// —— 活动中心：每日一题 / 打卡 / 里程碑 / 荣誉目录 ——
export interface DailyInfo { date: string; problemId: string; title: string; rating: number; mode: Mode; manual: boolean; myStatus: string }
export interface ActivityDay { date: string; submissions: number; accepted: number }
export interface MilestoneInfo { name: string; target: number; icon: string; color: string; current: number; earned: boolean }
export interface CatalogEntry { id: string; type: string; name: string; icon: string; color: string; description: string; earned: boolean; earnedCount: number }
export interface ActivityData { daily: DailyInfo | null; streak: number; activeDays: ActivityDay[]; milestones: MilestoneInfo[]; catalog: CatalogEntry[] }
// 校内 rating 段位（纯展示映射，不进荣誉库）：阈值与 ratingColor 分档呼应。
export interface SiteTier { name: string; icon: string; color: string }
export const siteTier = (rating: number | null | undefined): SiteTier =>
  rating == null ? { name: '未定级', icon: '', color: '#a2ada2' }
  : rating < 1300 ? { name: '青铜', icon: '🥉', color: '#a06a3a' }
  : rating < 1500 ? { name: '白银', icon: '🥈', color: '#7d8b9d' }
  : rating < 1700 ? { name: '黄金', icon: '🥇', color: '#c9962e' }
  : rating < 1900 ? { name: '铂金', icon: '💎', color: '#03a89d' }
  : rating < 2100 ? { name: '大师', icon: '🔥', color: '#ff8c00' }
  : { name: '王者', icon: '👑', color: '#ff0000' };
export type ContestPhase = 'open' | 'upcoming' | 'running' | 'finished';
export type ContestKind = 'formal' | 'monthly' | 'fun' | 'training' | 'mock';
export const contestKinds: ContestKind[] = ['formal', 'monthly', 'fun', 'training'];
export const kindLabel = (kind: ContestKind | string) => ({ formal: '正赛', monthly: '月赛', fun: '娱乐赛', training: '训练赛', mock: '模拟赛' } as Record<string, string>)[kind] ?? kind;
export interface ContestInfo { kind?: ContestKind; id: string; title: string; count: number; problemCount?: number; freezeMinutes?: number; freezeRule?: string; problemIds: string[]; startsAt: string | null; endsAt: string | null; rated: boolean; settled: boolean; phase: ContestPhase; hasDescription?: boolean; setterCount?: number; testerCount?: number; description?: string | null; labels?: Record<string, string> | null; setterIds?: string[] | null; testerIds?: string[] | null }
export interface ContestPerson { userId: string; name: string; studentId: string }
export interface ContestProblem { problemId: string; label: string; title: string; mode: Mode; rating: number; published: boolean; authorName: string; solvedBy: number; firstBlood?: { name: string } | null }
// 比赛主页：简介、出题 / 内测人员与带编号的题目表；开赛前 problems 为空但 problemCount 可见
export interface ContestDetail { id: string; title: string; kind?: ContestKind; description: string; startsAt: string | null; endsAt: string | null; rated: boolean; settled: boolean; phase: ContestPhase; problemCount: number; freezeMinutes: number; frozen: boolean; setters: ContestPerson[]; testers: ContestPerson[]; problems: ContestProblem[] }
export interface ClarificationCommentView { id: string; parentId: string; userId: string; userName: string; content: string; createdAt: string; official: boolean }
export interface ClarificationView { id: string; contestId: string; problemId?: string | null; userId?: string | null; asker: string; question: string; answer: string; public: boolean; createdAt: string; answeredAt?: string | null; isAnnouncement: boolean; kind: string; official: boolean; comments: ClarificationCommentView[] }
export interface StandingsProblem { problemId: string; letter: string; title: string; rating: number }
export interface StandingsCell { attempts: number; accepted: boolean; acMinutes: number; pending: boolean; frozen?: boolean }
export interface StandingsRow { rank: number; userId: string; name: string; studentId: string; anonymous: boolean; solved: number; penalty: number; lastAcAt: string | null; cells: StandingsCell[]; delta?: number | null; medals?: { name: string; icon: string; color: string }[]; title?: { name: string; icon: string; color: string } | null; clown?: boolean }
export interface StandingsData { contestId: string; title: string; kind?: ContestKind; phase: ContestPhase; rated: boolean; settled: boolean; startsAt: string | null; endsAt: string | null; freezeMinutes?: number; frozen?: boolean; problems: StandingsProblem[]; rows: StandingsRow[]; frozenRows?: StandingsRow[] | null }
export interface LeaderboardEntry { rank: number; userId: string; name: string; studentId: string; anonymous: boolean; cfHandle: string; cfRating: number | null; cfRank: string; ratingUpdatedAt: string | null; solvedCount: number; submissionCount: number; lastAcAt: string | null }
export interface SiteLeaderboardEntry { rank: number; userId: string; siteRating: number; contestsPlayed: number; name: string; studentId: string; anonymous: boolean }
export const phaseLabel = (phase: ContestPhase) => ({ open: '长期开放', upcoming: '未开始', running: '进行中', finished: '已结束' }[phase]);
export const cfRankColor = (rank: string): string => ({ newbie: '#808080', pupil: '#008000', specialist: '#03a89d', expert: '#0000ff', 'candidate master': '#aa00aa', master: '#ff8c00', 'international master': '#ff8c00', grandmaster: '#ff0000', 'international grandmaster': '#ff0000', 'legendary grandmaster': '#ff0000' } as Record<string, string>)[rank] ?? '#829087';
export interface Run { verdict: string; message: string; exitCode: number; usage: { cpuMs: number; wallMs: number; memoryBytes: number }; stdout: string; stderr: string }
export interface Case { name: string; verdict: string; message: string; cpuMs: number; memoryBytes: number; instances: { id: number; round: number; run: Run }[]; trace: { ms: number; from: string; to: string; dataBase64: string }[] }
export interface Result { status: string; message: string; compilerVersion: string; compileArgs: string; compileLog: string; cases: Case[] }
export const modes: { value: Mode; label: string; short: string; color: string; description: string }[] = [
  { value: 'Standard', label: '标准评测', short: 'STD', color: '#3267cd', description: '按空白拆分 token，逐个精确比较。不提供浮点容差。' },
  { value: 'Special', label: '特判评测', short: 'SPJ', color: '#b76219', description: '由 checker 判断答案，支持浮点容差、多解和格式检查。' },
  { value: 'Interactive', label: '交互评测', short: 'INT', color: '#17836d', description: '与 interactor 实时问答。每次输出后 flush，不要等待 EOF。' },
  { value: 'Communication', label: '通信评测', short: 'COM', color: '#8556ba', description: '同一程序依次启动两次。新进程、新目录，两轮资源取最大值。' },
  { value: 'Multiprocess', label: '多进程评测', short: 'MUL', color: '#bb4878', description: '同一程序同时运行多个角色，argv[1] 为角色编号。调度器分发各自输入、实时转发消息并判定；每步输出需 flush。分别限额，资源取最大值。' },
];
export const modeInfo = (m: Mode) => modes.find(x => x.value === m)!;
export const active = (status: string) => ['Queued', 'Compiling', 'Running'].includes(status);
export const statusLabel = (s: string) => ({ Queued: '等待评测', Compiling: '正在编译', Running: '正在运行', AC: '全部通过', WA: '答案错误', CE: '编译错误', RE: '运行错误', TLE: '时间超限', MLE: '内存超限', OLE: '输出超限', PE: '格式错误', 'Judge Error': '判题程序错误', Cancelled: '已取消', Interrupted: '已中断' }[s] ?? s);
export const memory = (bytes: number) => (bytes / 1048576).toFixed(1) + ' MiB';
// CF 配色分档的难度 rating；0 = 未评级返回灰色。
export const ratingColor = (rating: number): string => rating < 100 ? '#a2ada2' : rating < 1200 ? '#808080' : rating < 1400 ? '#008000' : rating < 1600 ? '#03a89d' : rating < 1900 ? '#0000ff' : rating < 2100 ? '#aa00aa' : rating < 2400 ? '#ff8c00' : '#ff0000';
export const blankProblem = (): Problem => ({ id: '', title: '', statement: '## 题目描述\n\n## 输入格式\n\n## 输出格式\n', editorial: '', editorialPublic: false, mode: 'Standard', limits: { cpuMs: 2000, wallMs: 10000, memoryMiB: 256, outputKiB: 16384 }, judgeLimits: { cpuMs: 10000, wallMs: 60000, memoryMiB: 512, outputKiB: 16384 }, checker: '', interactor: '', manager: '', managedCommunication: false, firstMarker: 'first', secondMarker: 'second', processCount: 2, protocol: '', revealExpected: false, tests: [], exampleSource: '', published: false, rating: 0, authorId: '' });
