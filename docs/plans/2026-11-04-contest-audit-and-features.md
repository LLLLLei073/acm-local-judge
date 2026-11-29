# 比赛系统体检修复与新功能 Implementation Plan

**Goal:** 修复 2026-11-04 双端审计确认的 16 项缺陷（1 项数据丢失、2 项信息泄漏、1 项结算卡死等），实现封榜、比赛公告与提问、多题赛包一键导入、题解字段四个新功能，清理库内遗留脏数据。新生赛 5 题的出题人绑定由管理员在管理端完成，不在本计划内代做。

**Architecture:** 不改变现有分层——`Judge.Core` 引擎与模型、`Judge.Server` 存储/接口、`Judge.Worker` 独立评测、Vue 3 双端页面。新字段全部走既有 SQLite body-JSON 与 `Store.Init` 建表模式；新接口沿用令牌把守的 `IsAdminRequest` 中间件。不自动提交 git（Mimosa 钩子拦截，由管理员在插件停用或终端外提交）。

**Tech Stack:** Vue 3 / TypeScript / CSS / ASP.NET Core 10 / SQLite。

## 审计结论（已确认，修复项按此执行）

| # | 严重度 | 问题 | 位置 |
|---|---|---|---|
| 1 | 高 | 比赛发布栏 chip 加入/移出只回传部分字段，整体覆盖语义下一次点击清空简介/题号/两份名单 | `App.vue toggleContest` |
| 2 | 高 | 比赛主页「在题库中筛选」死链（未清 `contestHome`，视图停在主页） | `OjPage.vue openContest` |
| 3 | 中 | 退出登录不清 `standings/contestHome`，换号登录落在上一会话视图 | `OjPage.vue doLogout/submitAuth` |
| 4 | 中 | 比赛主页无刷新入口、返回不重拉，阶段徽章僵死 | `OjPage.vue backToContest/主页 heading` |
| 5 | 中 | 结算落盘被「成员题必须已评级」门禁卡死：成员题被取消发布并置 Rating=0 后该赛排行榜永久 400 | `Standings.cs:146` + `Store.cs SaveContest` |
| 6 | 中 | 排行榜向选手泄漏未发布题目的标题与难度 | `Standings.cs Build` |
| 7 | 中 | 比赛主页人员接口向所有登录选手下发学号（绕过匿名开关） | `Program.cs Person()` |
| 8 | 中 | 内嵌 zip 解压无逐块限额、total 记账错误（第二层炸弹面，管理面可达） | `Packages.cs ImportExternal` |
| 9 | 中 | AdaptChecker 的 main 正则误配：注释含 main、未命名 `int main(int,char**)`、testlib checker 必崩 | `Packages.cs AdaptChecker` |
| 10 | 中 | `/api/packages/tests` 的 mode 传数字（"42"）绕过答案校验 | `Program.cs packages/tests` |
| 11 | 低 | `ParseLimits` 内存列只识别 MB（KB 静默回落默认）；`DeriveTitle` 不清字母章节前缀、节标题误作题名 | `Packages.cs` |
| 12 | 低 | POST 建赛接受客户端 `Settled=true`（新建即永不结算） | `Program.cs POST /api/contests` |
| 13 | 低 | `DeleteContest`/`DeleteUser` 不清理 ratings，孤儿行推高 `contestsPlayed`（库中已实测存在） | `Store.cs` |
| 14 | 低 | 列表 `count=0` 与主页 `problemCount>0` 对 upcoming 口径分裂 | `Program.cs contests 列表/主页` |
| 15 | 低 | 多题包检测只数 statement/checker，不含 std.cpp；死 CSS 与未用导入 | `Packages.cs`、`style.css`、`App.vue` |
| 16 | 卫生 | 遗留草稿「M Alin 的数学王国」（0 提交）、冒烟比赛「主页冒烟测试」、孤儿 rating 行 | `data/`、judge.db |

### Task 1: 缺陷修复——前端（App.vue / OjPage.vue / style.css）
- [x] `toggleContest`：PUT 从 `contests` 列表现有值带回 `description/labels/setterIds/testerIds`；复用 `rosterMove` 的评级/出题人预检，未绑出题人时前端给出明确提示。（修 #1）
- [x] `openContest()` 增加 `contestHome=undefined`。（修 #2）
- [x] `doLogout`/`submitAuth` 成功后清 `standings/contestHome` 并重置 `nav='set'`。（修 #3）
- [x] 比赛主页：heading 加「刷新」按钮；`backToContest` 重新拉取；`nowMs` 时钟检测越过 `startsAt/endsAt` 自动重拉。（修 #4）
- [x] 比赛编辑器关闭加未保存确认（对齐 `closeEdit`）；排行榜「返回比赛」按钮按来源显示「返回比赛主页/返回比赛列表」。
- [x] 清理死 CSS（`.side-rating/.problems-meta/.contest-grid/.contest-card`、重复 `.side-import`）与未用的 `Code2` 导入。（修 #15 前半）

### Task 2: 缺陷修复——后端（Judge.Server / Judge.Core）
- [x] `SaveContest(contest, create, enforceMembership)`：把「评级 100–3500」与出题人检查合并进该参数；仅管理端 POST/PUT `/api/contests` 传 true，`SettleIfDue` 与示例播种走默认 false。（修 #5）
- [x] standings endpoint 对非管理员先 `contest with { ProblemIds = 过滤草稿题 }` 再 `Build`。（修 #6）
- [x] 比赛主页 `Person()` 只返回 `userId + name`。（修 #7）
- [x] `ImportExternal` 内层 zip 改 8KiB 循环解压、实时累计 `total`（外层文件计入）、超 64 MiB 拒绝。（修 #8）
- [x] `AdaptChecker`：正则收紧 `\bint\s+main\s*\(`；含 `argc` 或 `,` 判定为带参；源码含 `registerTestlibCmd` 直接拒绝并提示手动适配。（修 #9）
- [x] `/api/packages/tests` 的 mode 解析加 `Enum.IsDefined`，未定义按 null。（修 #10）
- [x] `ParseLimits` 支持 KB 内存列；`DeriveTitle` 清字母章节前缀、节标题（题目描述/输入格式/输出格式等）不作为标题回退文件名。（修 #11）
- [x] POST `/api/contests` 强制 `Settled=false`。（修 #12）
- [x] 新增 `Store.DeleteRating`；`DeleteContest` 级联清理指向该赛的 rating 行。（修 #13）
- [x] 列表接口增加 `problemCount`（真实已发布数，upcoming 也返回；`count` 语义不变），前端 upcoming 文案改用 `problemCount`；多题包检测补计 `std.cpp` 数量。（修 #14、#15 后半）

### Task 3: 新功能 A——封榜
- [x] `Contest.FreezeMinutes`（0–240，默认 0=不封），`Validate` 校验范围。
- [x] `Standings.Build` 增加 `freezeCutoff` 参数：选手视图（管理端始终实时）把冻结时刻后的提交全部按 pending `?` 显示且不计入排名；`phase=finished` 自动解冻。
- [x] standings/列表/主页响应带 `freezeMinutes` 与 `frozen`；管理端比赛编辑器加输入框；OJ 排行榜加「已封榜」徽章（复用现有 pending 渲染）。

### Task 4: 新功能 B——公告与提问区
- [x] `Store.Init` 建表 `clarifications(id, contestId, userId, problemId, question, answer, public, createdAt, answeredAt)`；配套增删查方法。
- [x] 接口：`GET/POST /api/contests/{id}/clarifications`（选手见自己的+公开的，running 阶段可提问，可关联题目）、`PUT/DELETE /api/clarifications/{id}`（管理员回答/公开/删除）；管理员可发全局公告（`userId=null, public=true`）。
- [x] 前端：比赛主页加「公告与提问」卡片（公告列表 + 提问入口 + 我的问答）；比赛编辑器 footer 加「公告与提问管理」面板（回复/公开/删除/发公告）。

### Task 5: 新功能 C——多题赛包导入
- [x] `Packages` 抽出单题提取私有方法（接收文件子集），新增 `ImportMulti`：检测多个 `statement.md/checker.cpp/std.cpp` 时按顶层单题文件夹分组逐题解析。
- [x] 新接口 `POST /api/packages/preview-multi` 返回 `[{problem, packageFormat}]`（单题包长度 1；现有 `/preview` 保留兼容）。
- [x] 前端导入流程改走 `preview-multi`：单题沿用现有预览弹窗，多题显示列表（标题/类型/测试点/格式）逐项勾选，批量创建草稿。

### Task 6: 新功能 D——题解字段
- [x] `Problem.Editorial`（markdown，≤200KB）+ `EditorialPublic` 开关；`Validate` 补上限。
- [x] 可见性：管理员始终可见；选手仅在 `EditorialPublic` 或所属比赛 `finished` 时经 `PublicViews.Problem` 下发。
- [x] `Packages.Export` 写 `editorial.md`、导入读取（公开标志随 problem.json 往返）。
- [x] 管理端题目编辑器「题面与限制」加题解编辑区与公开开关；选手端题目页可见时渲染「题解」区块。

### Task 7: 数据清理（执行期一次性，先备份再动）
- [x] 删除重复草稿 `ab8c0bd3be7b4dfe89e3b2e4f1e7d6a2`「M Alin 的数学王国」（API DELETE + 磁盘目录移入 `D:\Desktop\acm-cleanup-backup-2026-11-01`）。
- [x] 删除冒烟比赛「主页冒烟测试」；用 Task 2 的级联逻辑清洗现存孤儿 rating 行。
- [x] 新生赛「浙江科技大学2026ACM新生赛」5 题出题人不动——管理员后续在题目编辑里逐题绑定（编辑器显示「未指定」），绑定前保存该比赛会被拒属预期行为。

### Task 8: 测试与文档
- [x] ApiTests 新增约 14 条：结算降级路径（成员题 Rating=0 后 standings 仍可用）、standings 不泄漏草稿题、主页无 studentId、PUT 后 `settled` 保持 / POST 强制 false、`packages/tests` 非法 mode 400、内嵌 zip 炸弹拒绝、封榜冻结/解冻、公告提问权限、多题包 preview、题解可见性三态、`problemCount` 字段、`toggleContest` 等价的整字段 PUT 保留。
- [x] README 更新：结算不再受评级门禁影响、封榜、公告提问、多题导入、题解可见性规则、限制表支持 KB、PTA 适配层不支持 testlib checker。

### Task 9: 全量验证与交付
- [x] `taskkill` 清掉占用 `artifacts/server` DLL 的进程 → `dotnet publish` Server + Worker（Release）。
- [x] `TMP/TEMP=artifacts\tmp` 绕过本机 Temp 目录问题，跑 `dotnet run --project tests/Judge.ApiTests`：现有 192 条 + 新增全部 PASS；`pnpm build` 同样带 TMP 绕过。
- [x] 重启服务线上冒烟：新生赛主页读数与封榜字段；临时建赛验证公告提问/封榜后删除；`Favorys_extracted` 多题目录打 zip 验证 `preview-multi`（只预览不导入）；题解三态可见性。
- [x] 不代为 git 提交；由管理员在 Mimosa 停用或终端外提交 14+ 个变更文件。
