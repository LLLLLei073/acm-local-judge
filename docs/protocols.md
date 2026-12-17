# 题目包与判题协议 v1

多进程题支持可选的 `flow.version=1` 成员与步骤配置。`flow.enabled=true` 时不要求 manager.cpp，执行可视化流程；未启用时原协议不变。字段、行边界和校验规则见 [可视化通信流程](communication-flow.md)。

## ZIP 题目包

```text
problem.json
statement.md
checker.cpp       # 可选，特判必需
interactor.cpp    # 交互必需
manager.cpp       # 多进程/管理器通信必需
tests/01.in
tests/01.ans
```

所有文本 UTF-8。`problem.json` 最小示例（省略字段使用默认值）：

```json
{
  "formatVersion": 1,
  "title": "A + B",
  "mode": "Standard",
  "limits": { "cpuMs": 2000, "wallMs": 10000, "memoryMiB": 256, "outputKiB": 16384 },
  "judgeLimits": { "cpuMs": 10000, "wallMs": 60000, "memoryMiB": 512, "outputKiB": 16384 },
  "firstMarker": "first",
  "secondMarker": "second",
  "processCount": 2,
  "managedCommunication": false,
  "protocol": "从标准输入读两个整数，输出它们的和。",
  "exampleSource": "#include <iostream>\nint main(){int a,b;std::cin>>a>>b;std::cout<<a+b;}",
  "wrongSource": "int main(){}"
}
```

`mode` 只能是 `Standard / Special / Interactive / Communication / Multiprocess`。题面、判题源码和 tests 从包内文件读取，不从 manifest 的同名内嵌字段读取。导入忽略旧 id，始终创建新题。

压缩包及解压总量上限 64MiB，最多 2100 项；测试数据合计最多 60MiB、最多 1000 点。拒绝绝对路径、`..`、符号链接、重名文件、Windows 设备名及缺失答案。交互、多进程题允许省略 `.ans`，管理器自行定义参考数据需求。测试点名称允许文字、数字、下划线、点和横线，长度 1–80。

## checker / interactor

checker 命令参数顺序是输入、选手输出、标准答案，stdin 关闭。退出 0=AC，1=WA，2=PE，其他=Judge Error，stderr 为判题说明。工具超限也是 Judge Error。

interactor 参数为输入、交互记录文件、标准答案。stdin 接收选手 stdout，stdout 写给选手 stdin；两边的 stderr 独立捕获。使用 `registerInteraction(argc, argv)` 后，`inf` 是输入文件，`ouf` 是选手回答流，`tout` 写交互记录。若配置 checker，则成功交互后将 `transcript.txt` 作为 checker 的选手输出参数。

通信是原始字节流，不按行缓存、不替选手 flush。使用 `std::endl` 或 `std::flush`。某一端结束后，另一端会收到 EOF；未响应或互相等待由墙钟限时收尾。正常的非零选手退出属于 RE；若交互器先明确给出 WA/PE/系统错误，该判定保留。

## 简单双轮通信

第一轮 stdin = `firstMarker + "\n" + 测试输入`。第二轮 stdin = `secondMarker + "\n" + 第一轮 stdout 原始字节`。评测器不会自动给中间输出补换行。两轮 stdin 都在输入发完后关闭。

第二轮最终输出按标准 token 比较，或使用可选 checker。任一轮超限或非正常退出失败。两轮使用不同工作目录，不复制临时文件；最终 CPU 和内存分别取两轮最大值。

## manager 通道

manager 是可信 C++23 判题程序，使用 `#include "acm_manager.hpp"`。manager 的 stdin/stdout 是 **UTF-8 JSON Lines 控制通道**，stderr 用作诊断；不要向 stdout 打印调试文字。SDK 提供 JSON 解析、Base64 和显式 flush。每条内部 JSON 消息最多 64KiB；acm::send 自动按 8KiB 原始字节分块。选手的一行可以远超 64KiB，分块不会添加换行或修改内容。

manager 从工作目录运行，命令参数为输入和答案文件。首个 stdin 事件：

```json
{"type":"init","version":1,"mode":"Multiprocess","processCount":2,"inputPath":"input.txt","answerPath":"answer.txt"}
```

路径相对于 manager 当前工作目录，以避免 Windows C++ 窄字符路径对中文目录的编码差异。请检查读取成功，不要依赖未初始化数值。

引擎 → manager：

| 事件 | 字段 | 含义 |
|---|---|---|
| init | version, mode, processCount, inputPath, answerPath | 协议和测试数据 |
| started | id, round | 已启动通信轮次 |
| output | id, round, data | 某实例 stdout 的 Base64 字节片段 |
| exit | id, round, verdict, exitCode | 该实例退出且 stdout 已读完 |

manager → 引擎：

| 命令 | 字段 | 含义 |
|---|---|---|
| start | 无 | 仅通信模式，启动下一轮 |
| send | id, data | Base64 解码后写入实例 stdin |
| close | id | 关闭实例 stdin，后续不再发送 |
| verdict | verdict, message | AC / WA / PE / Judge Error |

多进程模式在 init 后由引擎自动启动 N 个实例，round 恒为 1。选手 `argv[1]` 为编号（0…N-1），`argv[2]` 为总数；stdin/stdout 保持普通题目协议，不要求选手使用 JSON。

通信 manager 的 processCount 为 1、id 恒为 0；先 `start` 第一轮，再收集输出和 exit，然后 `start` 第二轮。不允许同时启动两轮或第三次启动。引擎自动向每轮 stdin 写入其轮次标记与换行，其他输入由 manager 的 send 提供。只有完成两轮才允许 AC。无需第二轮读取第一轮目录；manager 应显式转发其需要的字节。

不能假定一次 output 是完整的一行或一个 token。对每个 id/round 拼接片段，**实时解析题目协议所需的行或字段并转发**；exit 只表示该实例全部输出已结束。不要等进程退出才转发：进程可能正在等另一角色的回复。多进程事件可以交错。发送最终判定后 manager 应正常退出。引擎仍检查选手正常退出与资源限制，不接受忽略选手超限的 AC。



完整的角色间往返通信见内置「双泊对照」题目的判题程序页，以及 [MultisetExample.cs](../src/Judge.Core/MultisetExample.cs)：

1. manager 读取测试文件，分别向角色 0/1 发送 n+a / n+b，保持两边输入打开。
2. 收到角色 0 的两行输出后，校验 n 与排序后的 a，并原样转发给角色 1。
3. 收到角色 1 的最终 0/1 后校验正确性，原样转发给角色 0。
4. 收到角色 0 的最终 0/1 后，确认它与角色 1 一致且正确。
5. 检查两边完整输出、正常退出及资源限制。缺失结果、额外输出、排序错误或答案错误均不能通过。

这是同时运行的两个进程，通过调度器双向通信；与通信题依次启动两轮不同。无需选手包含 manager SDK，也不会向选手 stdin 注入 JSON。Windows 文本模式可能输出 CRLF，转发保留实际字节。该示例支持 n=200000、64 位数值和跨多个 output 事件的长行，测试位于 tests/Judge.MultiprocessTests。

## HTTP API

同源 JSON 接口，默认 `http://127.0.0.1:27123`；错误返回 `{ "error": "说明" }`。浏览器跨站 Origin 被拒绝；未知的 `/api/*` 路径返回 404 JSON，不会落到前端首页。

**访问控制**。接口归入哪一类集中在 `src/Judge.Server/ApiGates.cs`，服务启动时与已注册路由逐条对账，没归类的写接口直接拒绝启动。

- 匿名可访问：`POST /api/auth`、`POST /api/users/register|login|logout`、`GET /api/users/me`、`GET /api/features`；`GET /api/review-bridge/judge-data` 另凭回解专用令牌。
- 其余 `/api` 接口需要登录（会话 Cookie `acm_user`）或管理员令牌（`Authorization: Bearer` / Cookie `acm_access`）。未登录返回 401，响应体带 `code`（`login_required` 或 `admin_token_required`）。
- 管理面只认管理员令牌：题目与题包、比赛、用户管理、荣誉与处罚、设置、重评、CF 抓题预览。
- 登录即可调用：提交、对拍、题目笔记、错题本、题单、模拟赛、站内信、比赛提问与讨论评论、个人资料 / 密码 / CF 绑定 / 备份。CF 历史同步与导入、回解联动另有「管理员或个人训练站」门禁，比赛模式下选手调用返回 403。

| 方法 | 路径 | 行为 |
|---|---|---|
| GET | `/healthz` | 存活探针（无认证） |
| POST | `/api/auth` | 管理端登录 `{token}`，成功后下发令牌 Cookie；错误令牌返回 401 |
| GET | `/api/features` | 站点特性：个人模式、站点名、注册通道是否开放、站点时区偏移 `tzOffsetMinutes` |
| GET / PUT | `/api/environment` / `/api/settings` | 查询环境（编译器路径等仅管理员可见）/ 设置 `{compiler:绝对路径, parallelism}`，可选 `siteTitle`、`personalMode`、`reviewBridgeUrl`、`reviewBridgeAutoComplete`、`cfScraper` |
| POST | `/api/users/register` / `login` / `logout` | 选手注册、登录、登出 |
| GET / PUT | `/api/users/me` | 当前用户（含勋章与警告数）/ 资料与匿名开关、周目标 |
| POST / DELETE | `/api/users/me/password`，`/api/users/me/codeforces`（及 `/verify`） | 改密码；发起 / 完成 CF 绑定挑战、解绑 |
| GET / POST | `/api/users/me/backup`，`/api/users/me/backup/restore` | 个人数据导出 / 恢复（错题本、笔记、题单、CF 清单） |
| GET / DELETE | `/api/users`，`/api/users/{id}` | 用户列表 / 删除账号（管理员；删除后其提交保留但不再显示姓名） |
| PUT / POST / GET | `/api/users/{id}/title`、`…/contribution`、`…/sanctions`、`…/honors` | 头衔、贡献值、处罚记录、荣誉墙（管理员） |
| GET | `/api/leaderboard` | CF rating 榜、解题榜、校内 rating 榜 |
| GET / POST | `/api/problems` | 列表 / 新建完整题目对象。未发布、以及所属比赛未开赛的题目对选手不可见 |
| GET / PUT / DELETE | `/api/problems/{id}` | 查询 / 更新 / 删除题目，历史保留；选手拿到的是脱敏视图 |
| GET / PUT | `/api/problems/{id}/note` | 题目笔记 `{body}`，清空正文即删除 |
| POST | `/api/problems/{id}/harden` | 强化测试数据：`{tests:[{input}]}`（≤20 条），沙箱编译标准答案逐条运行生成答案，以 `h01…` 追加为测试点；任一条超时/异常/答案超限则整体拒绝 |
| POST | `/api/problems/{id}/answers` | 标程补全答案 `{names}`：对答案为空的测试点用标准答案沙箱运行后回填 |
| POST | `/api/problems/{id}/brute` | 暴力对拍：`{source}` 编译后按题目限额逐测试点运行，遇首个非 AC 即停，返回 `{results,stopped}`；与提交同一可见性门，限流与提交分开计 |
| POST | `/api/problems/{id}/plagiarism` | 代码查重 `{threshold}`（管理员） |
| POST | `/api/problems/{id}/rejudge-all` | 整题重测：该题全部历史提交按**当前**题目快照（含强化数据）重新入队，返回 `{requeued}` |
| GET | `/api/problems/{id}/export` | ZIP 下载 |
| POST | `/api/packages/preview`，`/preview-multi` | multipart `file`，返回验证后的题目对象（单题 / 整赛逐题）；POST 到 problems 完成导入 |
| POST | `/api/packages/tests` | multipart `file`，把外部数据 zip 解析成测试点列表 |
| POST | `/api/packages/codeforces` | `{query}`（题号或题目页 URL），抓取 CF 题面与官方样例 |
| GET / POST | `/api/contests` | 比赛列表 / 新建（成员题须已评级并绑定出题人） |
| GET / PUT / DELETE | `/api/contests/{id}` | 比赛主页（简介、人员、带编号的题目表）/ 修改 / 删除 |
| GET | `/api/contests/{id}/standings` | ICPC 排行榜；已结束的 rated 比赛首次访问时结算校内 rating |
| GET / POST | `/api/contests/{id}/clarifications`，`/announcements` | 提问与公告列表 / 选手提问（管理员可发公告） |
| PUT / DELETE | `/api/clarifications/{id}` | 回复、公开、删除提问或讨论帖（管理员） |
| POST / DELETE | `/api/clarifications/{id}/comments`，`…/comments/{commentId}` | 评论讨论帖 / 删除评论（本人或管理员） |
| GET / POST | `/api/submissions` | 最近 200 条 / `{problemId,source}` 创建提交（未发布题目仅管理员可提交；每 IP 每分钟限流） |
| GET | `/api/submissions/{id}` | 提交、结果、原始源码；他人的提交只给判定与资源读数 |
| GET | `/api/submissions/{id}/events` | SSE JSON 帧，最终状态后关闭 |
| POST | `/api/submissions/{id}/cancel` | 取消排队或运行任务 |
| POST | `/api/submissions/{id}/rejudge` | 用原题目、源码、工具快照创建新提交（管理员） |
| GET | `/api/training` | 训练统计（可带 `?days=N`）：解题、趋势、热力图、周目标、成长值 |
| GET | `/api/activities` | 活动中心：每日一题、打卡日历、里程碑、荣誉目录 |
| GET / PUT | `/api/daily` | 每日一题管理 `{date?, problemId}`（管理员；`problemId` 留空 = 清除该日，回退自动轮换） |
| GET / POST | `/api/review`，`/api/review/{id}/review` | 错题本 / 加入错题本、登记一次复习 `{result, reasons}` |
| DELETE | `/api/review/{id}` | 移出错题本 |
| GET / POST | `/api/notes` | 全部笔记 / 直接写笔记（AI 周报、模拟赛复盘） |
| GET / POST / PUT / DELETE | `/api/lists`，`/api/lists/{id}` | 题单 / 收藏夹 |
| GET / POST / DELETE | `/api/mock-contests`，`/api/mock-contests/{id}`，`…/summary` | 模拟赛列表 / 新建 `{title, problemIds, durationMinutes}` / 删除；赛后总结 |
| GET | `/api/cf-contests/{contestId}/preview` | CF 真赛题集预览（标记已入库 / 已刷） |
| GET / POST | `/api/cf-history`，`/api/cf-history/sync`，`/api/cf-history/import` | AC 历史清单 / 同步 `{handle?}` / 单题导入 `{key}` |
| GET / POST | `/api/review-bridge/status`、`sync`、`plan`、`writeback` | 回解联动：状态（`judgeToken` 仅管理员可见）、手动同步、今日计划视图、手动回写 |
| GET | `/api/review-bridge/judge-data` | 回解侧凭专用令牌反向拉取提交与 AC 汇总 |
| GET / POST / PUT / DELETE | `/api/honors`，`/api/honors/grant`，`/api/userHonors/{id}` | 荣誉目录增删改、授予、撤销（管理员） |
| GET / POST / DELETE | `/api/users/{id}/sanctions`，`/api/sanctions`，`/api/sanctions/{id}` | 处罚记录、发起处罚（警告 / rating / 小丑）、撤销（管理员） |
| GET / POST | `/api/notifications/me`，`/api/notifications/read` | 站内消息收件箱 / 标记已读 |

题目对象带 `published` 与 `rating` 标志：`rating` 为 CF 风格 100–3500（0=未评级），**发布与加入比赛都要求已评级**（服务端在保存题目与保存比赛时分别校验）；题目新建默认为草稿，由管理员在验题工作台评级、验证后显式发布。题目的 `exampleSource` 是标准答案源码：一键验题运行它校验全部测试点，强化数据端点也用它计算新增输入的答案。管理端内置 AI 助手（浏览器直连用户配置的 OpenAI 兼容服务，请求不经过测评机服务端），用于评级建议、强化数据输入生成与标程起草。

日历口径（「今天」、连续打卡、周目标、每月趋势、年度勋章）都按**站点时区**切分，默认 UTC+8，由环境变量 `ACM_TZ_OFFSET` 或 `settings.json` 的 `tzOffsetMinutes`（分钟）修改；前端经 `/api/features` 取同一个偏移量。

源码快照与结果文件位于 submission id 对应目录。程序 stdout 以可读 UTF-8（替换非法字节）供 UI 展示，同时 `stdoutBase64` 保存原始字节；判题和双轮转发不使用有损展示文本。trace 的 dataBase64 保留方向、时间戳及原始字节。
