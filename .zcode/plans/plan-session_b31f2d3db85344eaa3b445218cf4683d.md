# 前端设计评审整改计划：3 个阻塞项 + 低成本快赢

## Context

上一轮设计自查（全量只读取证，见评审报告）确认了 3 个阻塞项（B1 判定徽章对比度、B2 处罚操作无确认、B3 首载欺骗性空态）和若干低成本建议项。本计划**只修阻塞项与改动成本 ≤ 半小时的快赢项**；明确延后：token 收口（526 处裸色值变量化）、双全局 CSS 同名类合并、katex 懒加载、组件级测试——这些留到下次大改样式时一并做。

全部为前端改动（`web/`），无服务端变更。

## 一、B1：判定徽章与状态小字对比度（style.css）

目标：状态/判定类文字 ≥12px 且对比度 ≥4.5:1（执行时用对比度工具复核选定色值，候选 #5b6b57——同系已有的弱化文字色）。

- `.verdict`（style.css:866-870）：`font:10px Consolas` → `12px`；`color:#87997b` → 弱化但达标色
- `.calendar-cell`（style.css:2955-2963）：`color:#9aa5b1` → 同上达标色；`font-size:10px` → `12px`
- `.cell-head-masked`（style.css:2416）、`.streak-count`（style.css:2942）：文字色 #9aa5b1 → 同达标色（CCPC 掩码刻意弱化的语义保留，只提对比度）
- `#bcccb0` 仅作边框用的两处（style.css:1862、2009）**不动**

## 二、B2：处罚类操作补二次确认（App.vue）

照抄现有 confirm 风格（参照 `App.vue:218` 撤销处罚的文案写法——讲清后果与不可回滚点）：

- `addSanction()`（App.vue:207-215）：按 kind 分支文案——警告「对「X」记一次警告？」；rating「对「X」执行 rating 处罚？撤销记录不会自动回滚 rating」；clown「对「X」授予 🤡 小丑头衔？」
- `sanctionFromReport()`（App.vue:227-233）：确认文案点明**两名**选手与操作类型、rating 不回滚
- `revokeHonor()`（App.vue:183-189）：「撤销「X」的这份荣誉记录？」

## 三、B3：首载加载态（OjPage.vue + SkillTree.vue）

- OjPage.vue `boot()`（:276）：加 `try/finally`，`finally { booted.value = true }`；新增 `const booted = ref(false)`
- `boot()` 的 `catch {}`（:284）不再静默：非 401（即 `needsAuth/needsToken` 未被置位）时 `error.value = '加载失败：' + e.message`
- 五处列表空态改为两态：题库（:622 及侧栏 :447）、比赛（:588）、排行榜（:557）、提交记录（:567）的 `v-if="空条件"` 改为 `v-if="booted && 空条件"`，并在同容器前置 `<div v-if="!booted" class="empty-state"><RefreshCw :size="16" class="spin" /> 正在加载…</div>`（复用现有 `.spin`，style.css:95）
- SkillTree.vue：新增 `loading?: boolean` prop；卡片 `.skill-count`（SkillTree.vue:89 附近）在 loading 时显示「题目加载中…」；OjPage 传参 `:loading="!booted"`

## 四、快赢项

1. **ESC 关闭统一**：`useModalAccessibility.ts` 增加第二可选参数 `onClose?: () => void`，count>0 时挂 window keydown（复用现有 capture 监听模式），Esc 触发 onClose；卸载时移除。
   - OjPage.vue:396 传入链式关闭（showProfile→showSnapshot→currentCase(expanded)→notifOpen→revealOpen）
   - App.vue:583 传入其 16 个弹窗状态的链式关闭
   - **两个遗漏弹窗纳入计数**：SkillTree 的 pathFor（SkillTree 内部自建一个 `useModalAccessibility(computed(()=>pathFor.value?1:0), close)`）；OjPage 的 `revealOpen`（:44，现不在 :396 数组里）补进数组
2. **双 primary 修正**：`ScoreboardReveal.vue:65`「关闭」→ secondary；`OjPage.vue:519` 讨论版「发言」入口 → secondary（保留 :521 发布为唯一 primary）
3. **SkillTree reduced-motion**：`jumpTo`（SkillTree.vue:40 附近）照抄 `FlowEditor.vue:14` 的 matchMedia 模式，reduce 时 `behavior:'auto'`
4. **noscript 兜底**：`web/index.html` 与 `web/admin.html` 各加 `<noscript>本评测站需要启用 JavaScript。</noscript>`
5. **兜底错误文案**：`client.ts:23` `` `请求失败 (${response.status})` `` → `` `请求失败 (${response.status})，请检查网络后重试` ``

## 明确不做（已记录，留待后续）

token 变量化与语义色收敛、双全局 CSS 同名类合并、katex 按需加载、表格 `table-layout:fixed`、字级收敛（19 种→5 种）、组件级测试。这些是结构性改动，混进本次会稀释回归重点。

## 验证

1. `cd web && pnpm build` + `node --test tests/*.test.mjs`（51 项应全过；skillTree.test.mjs 若因 loading prop 需补一条断言则一并加）
2. 重启服务端（TEMP 指 data/tmp），浏览器（agent-browser）验收：
   - **B3**：重启后冷启动首屏应显示「正在加载…」而非「没有匹配的题目」；数据到达后切换正常；登录页不受影响
   - **B1**：题库/提交记录页抽查 `.verdict` 徽章 computed style 为新字号/色值；打卡日历格文字可读
   - **B2**：管理端令牌登录 → 用户管理执行一次警告处罚，应弹出 confirm，取消不改数据；查重报告内双人处罚同样有确认
   - **快赢**：任意弹窗按 ESC 关闭且焦点返还；滚榜「关闭」为次要按钮样式；技能树跳转在 reduce 模式下无平滑滚动；断网请求错误文案含「请检查网络」
3. 无服务端改动，ApiTests 不需重跑（上轮 374 全过仍有效）。