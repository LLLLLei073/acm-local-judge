# ACM Local Judge 安全模型（SECURITY.md）

本文件是 Mimosa 分层威胁模型的项目级上下文，描述信任边界与"看似危险实则设计"的模式，供门禁与人工评审使用。

## 系统是什么

一台 C++23 在线评测机：选手提交代码 → 服务端派发独立 Worker → Worker 在**受限沙箱会话**内编译并运行选手程序（Windows Job Objects / Linux rlimit+cgroups v2），判题并返回结果。

## 信任边界

| 边界 | 说明 |
|---|---|
| 选手浏览器 → 服务端 API | 管理 API（题目/比赛/用户列表/设置/导出/重评）无条件要求管理员令牌；选手 API 需注册用户会话（HMAC 签名 Cookie），全部输入有长度/格式校验。写接口归入哪一类集中在 `src/Judge.Server/ApiGates.cs`，服务启动时与已注册路由逐条对账，未归类的写接口直接拒绝启动 |
| 服务端 → Worker | Worker 由服务端进程启动，输入是不可变快照 `request.json`（GUID 目录 + 固定文件名），带父进程看门狗与 cancel 哨兵 |
| Worker → 选手代码 | 选手代码**只在沙箱会话内**运行：进程数/内存/CPU/墙钟/输出五重限额，超限整树击杀；Windows 挂起创建进 Job，Linux rlimit+进程组/cgroup |

## 用户账号（2026-10 新增）

- 注册字段为真实姓名、学号、邮箱、密码；学号与邮箱大小写不敏感唯一（代码级检查 + `users.studentId` NOCASE UNIQUE 索引兜底）。
- 口令仅存 **PBKDF2-SHA256（10 万次迭代、16B 随机盐、32B 派生值）**，常数时间比较；登录对不存在学号做等时哈希以抹平时序差。
- 会话为无状态签名 Cookie `acm_user = userId.过期.HMAC-SHA256`，密钥 `sessionSecret` 与令牌同存 `data/settings.json`（仅 `data/` 写入根内）；Cookie HttpOnly + SameSite=Strict + 30 天。
- Codeforces 绑定走**挑战验证**：服务端签发验证码，用户把 CF 资料 Last name 临时改为验证码，服务端出网调用 `https://codeforces.com/api/user.info` 核对后才绑定；同一 handle 全站唯一。测试通过 `ACM_CF_API` 指向本地桩，不产生真实外呼。
- 排行榜匿名是展示层脱敏：保留名次，姓名/学号/CF handle 不下发；邮箱永远不下发榜单，口令哈希永不出服务端（`PublicViews.User`）。
- 会驱动服务端出网抓取 Codeforces 并写入题库的接口（抓题预览、AC 历史同步与导入、回解联动）只对管理员与个人训练站开放；比赛模式下选手调用返回 403。
- 审计：登录成功与失败（只记「账号不存在 / 口令错误」，不记学号与口令）、管理端登录尝试、管理端的每次写操作（方法、路径、状态码）各记一行到 `data/logs/judge-YYYYMMDD.log`。

## 设计固有的"敏感模式"（本项目的正常工作方式，非遗漏）

1. **`System.Diagnostics.Process.Start`（CWE-78 标记）** — 判题机的核心职责就是启动进程：
   - `JudgeQueue` 启动 Worker（`dotnet` + `ArgumentList`，固定文件名参数，从不经过 shell）；
   - `LinuxProcessSession` 启动 g++/选手程序（`ArgumentList` 传参 + rlimits + 会话隔离）；
   - 测试程序启动被测服务器。
   以上均不使用 shell 拼接，参数一律走 `ArgumentList`。策略文件 `command.allowedBinaries` 已列出全部合法可执行体（dotnet/g++/setsid/unshare/solution/checker/interactor/manager）。
2. **管理员配置的编译器路径** — `PUT /api/settings` 校验绝对路径与存在性；这是管理员专属配置（令牌保护），不是攻击者输入。
3. **`ACM_ROOT` / `ACM_DATA` 环境变量** — 服务器部署配置（systemd unit / 管理员设置），非 HTTP 可达输入；启动时经 `Path.GetFullPath` 规范化。
4. **提交目录** — 目录名由服务端生成并经 `Guid.TryParseExact` 严格校验后才参与路径拼接。

## 数据流不变量

- 选手产物（stdout/stderr/编译日志）回传前截断（输出限额），题库展示经 `PublicViews` 脱敏（测试答案与判题器源码不下发）；他人的提交只下发判定与资源读数，stdout/stderr/编译日志/通信记录仅本人与管理员可见。
- 写入点共三处：`data/`（题库版本、提交目录、共享 toolkit 快照、日志、`settings.json`）；系统临时目录下的 `acm-<GUID>`（对拍 / 强化数据 / 补全答案在进程内跑沙箱时使用，systemd 下落在 `PrivateTmp`，结束即删）；`artifacts/`（只有测试与构建写入）。提交/题目/比赛/用户 id 在参与路径拼接前均经 GUID 或正则校验。
- 传给 Worker 的环境变量会先清掉全部 `ACM_*`（只留父进程看门狗与沙箱相关的四个），选手程序里读不到令牌；Worker 结束后删除工作目录。

## 已知边界（如实声明）

沙箱以资源限制与进程树管理为目标，面向校队/班级等可信群体；不承诺对抗定向恶意代码（README「边界」一节同此声明）。账号体系覆盖身份区分：注册开放、无邮箱验证，不承诺抵御公网定向攻击。HTTPS 由前置反向代理终结。

**沙箱不隔离文件系统。** 选手程序与测评服务同账号运行（Linux 部署下是 `judge`），能顺着工作目录读到：

- 本次评测的完整题目快照与测试点答案（题目快照里有全部测试数据；特判 / 交互 / 通信题的工作目录里另有答案文件）；
- `data/settings.json`，即管理令牌与会话签名密钥。

后果：任何能提交代码的登录选手，都可以用一段程序拿到管理令牌，等于交出题库与全部提交源码；清环境变量、不下发他人提交的输出，都挡不住这一条。个人训练站只有站长一个账号，可以接受；**比赛模式给班级或校队的多人使用前，必须先做独立沙箱账号或 bubblewrap 一类的文件系统隔离**。代码目录归 root、只有 `data/` 归服务账号，挡住的是改写服务端二进制，不是读取。

## 项目级安全策略摘要

以下内容由原 `.mimosa/security-policy.json` 改写并入本文件，作为仓库内可读的安全策略基线。

### 受保护资产

- 题库与测试数据（`data/problems`）
- 提交源码与评测结果（`data/submissions`）
- SQLite 数据库（`data/judge.db`，含 users 表）
- 访问令牌与会话签名密钥（`data/settings.json`）

### 攻击者可控输入

- 选手提交的 C++ 源码（≤1 MiB，仅在受限沙箱会话内编译执行）
- 题目包 ZIP（≤64 MiB，导入前做路径穿越 / 绝对路径 / 解压炸弹校验）
- 测试数据（≤60 MiB，名称经正则与保留设备名校验）
- 注册与登录表单（学号 / 姓名 / 邮箱 / 密码，正则与长度校验，口令只存 PBKDF2 哈希）

### 信任边界

- 选手浏览器 → 反向代理 → 服务端 API：管理 API 一律令牌；选手 API 需 HMAC 签名的注册用户会话 Cookie
- 服务端 → 独立 Worker 进程：`request.json` 不可变快照 + 父进程看门狗 + cancel 哨兵
- Worker → 沙箱会话：Windows Job Objects / Linux rlimit+cgroups v2，整树击杀
- 服务端 → `codeforces.com` 公开 `user.info` API：仅 CF 绑定验证与 rating 刷新；测试经 `ACM_CF_API` 指向本地桩

### 安全不变量

- 选手代码只在受限会话内运行：进程数 / 内存 / CPU / 墙钟 / 输出限额，超限整树击杀
- 管理 API（题目 / 比赛 / 用户列表 / 设置 / 导出 / 重评）无条件要求管理员令牌
- 选手端题目详情经 `PublicViews` 脱敏：答案、判题器源码、通信流程期望值不下发
- 口令仅存 PBKDF2-SHA256 哈希且永不下发；会话为 HMAC 签名 Cookie；榜单匿名是展示层脱敏，邮箱不进榜单

### 边界与豁免说明

- 编译器路径由管理员在设置页配置（服务端校验绝对路径与存在性），属可信部署配置而非攻击者输入
- `ACM_ROOT` / `ACM_DATA` 为服务器部署环境变量，非 HTTP 可达输入
- 提交按注册用户归属（`submissions.userId`）；排行榜匿名由用户自主切换，属展示层约定（`data.requireOwnerScope=false` 指扫描工具无需按属主过滤数据文件）
- Worker 的 `request.json` 路径由服务端进程构造（GUID 目录 + 固定文件名），非外部输入
- CF 绑定的出网目标固定为 `codeforces.com` 的公开只读接口；自动化测试用本地 HTTP 桩替代真实外呼

### 策略参数

| 范畴 | 规则 |
|---|---|
| 网络 | 仅允许 `https:`；禁止访问私有网段；不跟随重定向（`maxRedirects = 0`） |
| 命令 | 禁止 shell；仅允许 `dotnet`、`g++`、`gcc`、`setsid`、`unshare`、`solution(.exe)`、`checker(.exe)`、`interactor(.exe)`、`manager(.exe)` |
| 路径 | 允许写入根为 `data`、`artifacts`；路径拼接要求使用基名（`requireBasename = true`） |
| 数据查询 | 允许排序字段仅 `createdAt`；`requireOwnerScope = false`（匿名排行榜为展示层约定） |
