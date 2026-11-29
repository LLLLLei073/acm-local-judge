# 回解（contest-review）本地联动

AcM测评机与 [回解](https://github.com/LLLLLei073/contest-review)（Codeforces 错题复盘/间隔复习系统）在本机组成闭环：**回解当复习调度大脑，AcM 当判题执行器**。

```
回解（127.0.0.1:3210）                       AcM测评机（127.0.0.1:27123）
      │ ▲ ① 探测 /api/health（60s 周期）           │
      │ │  ② 拉取每日计划 /api/training/day        │
      │ │ ── CF 题自动抓题入库 ──────────────────→ 题单「回解·每日计划」
      │ │                                          │
      │ └── ◀── ③ AC 回写（attempts + review）─────┘  真实判题重做
      └──── ④ 反向拉取 /api/review-bridge/judge-data ┘  （Bearer 专用令牌）
```

**分工原则**：复习调度权在回解。回解导入的题（tag `CF{key}`）**不进 AcM 错题本**；AcM 只负责呈现「今天做哪些题」、真实判题、把结果回传。复盘与错因分析留在回解做。

**运行前提**：两个系统在同一台机器运行（回解仅接受本机回环访问）。AcM 部署到云服务器后桥自动降级为「未运行」，其余功能不受影响。

---

## 1. AcM 侧已实现的改动

### 1.1 配置（settings.json，管理端「运行环境」弹窗可改）

| 键 | 环境变量 | 默认 | 说明 |
|---|---|---|---|
| `reviewBridgeUrl` | `ACM_REVIEW_BRIDGE` | 空（联动关闭） | 回解地址，如 `http://127.0.0.1:3210`；仅 http(s)，永不由用户输入 |
| `reviewBridgeAutoComplete` | `ACM_REVIEW_BRIDGE_AUTO` | `true` | AC 后是否自动把回解复习标记完成；`false` = 只记做题尝试 |
| `reviewBridgeToken` | `ACM_REVIEW_BRIDGE_TOKEN` | 自动生成持久化 | judge-data 专用令牌（`GET /api/review-bridge/status` 可查看） |

### 1.2 服务端（src/Judge.Server）

| 位置 | 内容 |
|---|---|
| `ReviewBridge.cs` | 桥模块：`SyncDailyAsync`（拉每日计划 → CF 题抓题入库 → 题单滚动）、`WritebackAsync`（AC 回写）、`JudgeData`（反向数据面）；出站请求固定带 `x-review-app: 1` 头、5s 超时 |
| `ReviewBridgeWatcher` | 60s `PeriodicTimer` 探测回解健康；在线且当日计划未同步 → 自动同步（后台探测以第一个账号=站长身份落题单；手动同步归属当前登录用户） |
| `Program.cs` | 端点（见 1.3）+ AC 回写挂点：`GET /api/submissions/{id}` 与 SSE 事件循环结束时 fire-and-forget |
| `ServerSettings.cs` | 三个配置项的读取/持久化 |

### 1.3 AcM 新增端点（选手面登录即可；judge-data 除外）

| 端点 | 用途 |
|---|---|
| `GET /api/review-bridge/status` | `{configured, connected, lastCheckAt, lastSyncAt, lastError, planDate, autoComplete, judgeToken, listTitle}` |
| `POST /api/review-bridge/sync` | 手动立即同步（与自动探测同一入口），返回 `{result: synced/already-synced/unreachable/not-configured, summary}` |
| `GET /api/review-bridge/plan` | 今日计划视图：`{date, items:[{key, source, kind, importable, problemId, name, rating, phase, completed, attempted, url, reason}], summary, connected}` |
| `POST /api/review-bridge/writeback` | `{problemId}` → 手动回写兜底，返回 `{result: completed/already-mastered/attempt-recorded}` |
| `GET /api/review-bridge/judge-data?since=` | **供回解反向拉取**（开放路径 + `Authorization: Bearer {reviewBridgeToken}`，不共享管理令牌） |

### 1.4 前端（web/src）

- 错题本页顶部「回解联动」卡（`ReviewBridgeCard.vue`）：连接状态、今日计划各项（kind 徽章 + 去做题/原题链接）、立即同步、打开题单。
- 题目工作台：回解题显示「回解 · 重做」chip；heading-actions「回写回解」手动兜底按钮。
- 管理端「运行环境」：回解地址 + AC 自动完成开关。

### 1.5 AcM 对回解题的处理规则

- 导入：`CodeforcesScrape.ScrapeAsync(key 冒号转简写)` → `Tags=["CF"+key]`、`Published=true` 入库；已存在（按 tag 查重）则复用。
- 题单「回解·每日计划」：每次同步把 `problemIds` 重置为当日计划中的 CF 题（滚动，题目本体常驻题库）。
- 节流：逐题抓取撞 CF 3s 节流时等 3.3s 重试一次；交互题/非 CF 题记 skipped 原因。

---

## 2. 接口契约

### 2.1 AcM → 回解（回解侧需保证的现有接口）

| 方法 | 路径 | AcM 的用法 | 回解侧验收要点 |
|---|---|---|---|
| GET | `/api/health` | 存活探测（60s 周期） | 返回 `{ok:true}` |
| GET | `/api/training/day` | 每日计划来源 | 消费字段：`date`、`review[]`/`newProblems[]` 的 `key / source / name / rating / kind(due/pending/reflection/evaluation/new) / phase / completed / attempted / nextReview / url / recommendationReason`；**只消费 `source=='cf'` 的项** |
| GET | `/api/problems/{key}` | 回写前读取当前 review | 返回体含 `review` 完整对象（reviewSchema） |
| PUT | `/api/problems/{key}/review` | 回写完成 | 体 `{review: 完整对象(status 已改 mastered, nextReview=null, awaitingEvaluation=null), action:"complete"}`；**AcM 做的是读-改-写**，回解侧需确认 complete 不会二次改写/报错 |
| POST | `/api/problems/{key}/attempts` | 记一次重做尝试 | 体 `{result:"independent", minutes:int≥1, note}`；需确认对 failures/排期的副作用口径 |

注意：key 形如 `1900:1A`（`contestId:index`），URL 传输时已做 `Uri.EscapeDataString`；AcM 侧调抓题时会把冒号转成简写（`1234:A` → `1234A`）。

### 2.2 回解 → AcM（judge-data 数据面）

**请求**：`GET {acm}/api/review-bridge/judge-data?since={ISO 时间}`，头 `Authorization: Bearer {reviewBridgeToken}`。

**响应**：

```json
{
  "generatedAt": "2026-11-29T12:00:00+00:00",
  "problems": [
    { "problemId": "…", "title": "Secret String Patterns（CF2280B）", "cfKey": "2280:B",
      "submissions": 4, "acCount": 1, "firstAcAt": "…", "lastAcAt": "…", "lastStatus": "AC", "lastSubmittedAt": "…" }
  ],
  "recent": [ { "id": "…", "problemId": "…", "title": "…", "status": "AC", "createdAt": "…", "userName": "…", "cfKey": "2280:B" } ]
}
```

- `problems`：按题目聚合（回解题靠 `cfKey` 对齐回解 problem key；非回解题 `cfKey=null`）。
- `recent`：最近 50 条提交摘要。
- `since` 缺省 = 全量；建议回解侧用 `lastSyncAt` 作游标增量拉取。
- 无令牌/错令牌 → 401。

---

## 3. 回解侧联动开发计划

### 阶段 0：零改动跑通（仅验收，不需要写代码）

AcM 已经只依赖回解的**现有**接口。回解侧逐项确认：

1. 回解本地版（`npm start`，3210）运行中，绑定 CF 账号并完成一次同步（题库非空）。
2. AcM 管理端填 `http://127.0.0.1:3210` → 错题本页「回解联动」卡 1 分钟内显示「已连接」，题单「回解·每日计划」出现当日 CF 题。
3. 在 AcM 重做其中一题并 AC → 回解题目详情：出现一条 `independent` 尝试、复习状态变 `mastered`（若开启 autoComplete）。
4. 确认口径（对照 2.1 表格）：`PUT review action=complete` 是否接受外部传入的 mastered；`POST attempts` 对 failures/排期的影响是否符合预期；`training/day` 的 `completed/phase` 在 AcM AC 后是否正确翻转。
5. 多账号绑定时的 key→profile 选择策略需明确（AcM 回写只按 key，不含账号）。

### 阶段 1：新增「测评机数据源」（核心增量）

1. **设置**：新增「测评机联动」区——AcM 地址 + judge-data 令牌（从 AcM 状态卡复制）+ 同步开关；令牌隐私级与 AI key 一致（仅本地）。
2. **同步器**：定时/手动 `GET {acm}/judge-data?since=游标`；游标存 `lastSyncAt`。
3. **落库口径（关键设计）**：
   - AcM 的重做 AC 不存在于 Codeforces 公开 API——**不要伪造 CF 提交**；建议落为 `attempt`（result=independent）或新的 `localEvidence(source:'acm')` 类型挂在对应题上。
   - 用途：重做评估（`awaitingEvaluation`）证据、成长系统「重做通过」统计（显式标来源，与 CF 口径统计区分）。
4. **对齐**：以 `cfKey` 匹配回解 problem key；`cfKey=null` 的 AcM 题（自建题）忽略。

### 阶段 2：重做闭环自动化

1. 每日计划中 `kind=evaluation`（待评价）项：judge-data 显示该题在 AcM 已 AC（时间晚于排期）→ 生成**待确认卡片**（符合回解「需确认」权限模型）由用户一键完成评价，或按用户设置自动完成。
2. 无需反向推送：AcM 每 60s 轮询 `training/day`，计划变更天然被拉取。

### 阶段 3：体验增强（可选）

1. 题目详情页展示「AcM 重做记录」（时间/用时；如需提交详情链接，由 AcM 侧提供令牌化只读链接，当前不做）。
2. 星澪智能体新增「测评机数据」知识源（固定工具集中加一个只读工具，grounding 用）。
3. 桌面版（Electron）自动发现本机 AcM（探测 `http://127.0.0.1:27123/healthz`）。

### 验收清单与测试建议

- [ ] 绑定 AcM 后同步，AcM 的 AC 落到对应 CF 题的 attempt/evidence，`cfKey` 全部对齐
- [ ] 重做 AC 后回解 review 状态与统计推进正确，且与手动复盘不冲突（重复同步幂等）
- [ ] 备份 v12 兼容：新增数据源字段在备份/恢复/旧版本导入中不破坏
- [ ] 测试：AcM judge-data 桩（固定 JSON）+ 口径测试 + 断线重连（AcM 未运行时同步报错不崩溃）
- [ ] 安全：令牌不进备份明文提示/日志；AcM 地址仅 http(s)

---

## 4. AcM 侧注意事项（回解开发者须知）

- 回解接口不可用时 AcM 全部功能照常（桥降级为「未运行」状态提示，60s 后自动重试）。
- AcM 的 judge-data 令牌在「运行环境」弹窗（管理端）可查；泄露后在 AcM 的 settings.json 删除 `reviewBridgeToken` 键重启即重新生成。
- 桥地址由操作员配置（settings.json / `ACM_REVIEW_BRIDGE`），用户输入不参与出站 URL 拼接（SSRF 防线）。
- AcM 侧测试基线：ApiTests 454 项（含 26 项桥用例，回解桩模拟 health/training-day/problems/attempts/review）。
