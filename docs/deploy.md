# 服务器部署指南（Linux）

从「Windows 本机工作台」到「校队/班级使用的服务器测评机」。目标形态：Linux 服务器 + systemd 常驻 + nginx 反向代理 + 用户账号体系。使用对象是校队/班级等**可信群体**——选手用真实姓名、学号、邮箱注册登录后使用 OJ，提交与排行榜按人归属；这套部署不追求对抗公网恶意攻击（注册开放、无邮箱验证，强沙箱仍然只针对资源限制），目标是防误操作、防资源滥用、防令牌外泄后的随手破坏。

个人训练站的低价公网部署（阿里云 99 计划）见 [lowcost-deploy.md](lowcost-deploy.md)，那条路线用脚本完成了本文的全部步骤。

## 前置要求

- Ubuntu 22.04 / Debian 12 或更新的主流发行版（x64）；建议 Ubuntu 24.04（g++ 13+ 对 C++23 标准库支持完整）
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（构建）与 ASP.NET Core 运行时 10
- `g++` 13+，`unshare`/`setsid` 来自 util-linux（发行版默认自带）
- Node.js 22+ 与 pnpm 11（仅构建前端时需要）
- systemd（用于 `Delegate=yes` 的 cgroup 委托）
- nginx（公网入口；也可换成 Caddy，见第 4 节）

## 1. 创建专用用户与目录

```bash
sudo useradd -r -m -s /usr/sbin/nologin judge
sudo install -d -m 0755 /opt/acm-judge
sudo install -d -o judge -g judge -m 0750 /opt/acm-judge/data
```

代码目录归 root，只有 `data/` 归服务账号 `judge`：选手程序以 `judge` 身份运行，拿不到服务端二进制的写权限。`scripts/vps-setup.sh` 做的就是这几步（外加运行时、nginx 与内核参数）。

## 2. 构建

推荐在开发机上构建后上传产物，服务器只需要运行时：

```bash
# Windows 开发机：交叉发布 linux-x64 并打包（含前端）
powershell -File scripts\publish-linux.ps1        # → artifacts/vps-bundle.tar.gz
```

`scripts/deploy-vps.ps1` 会完成上传与安装（见 [lowcost-deploy.md](lowcost-deploy.md)）。

也可以在服务器上构建（需 SDK + Node/pnpm），用于排查问题：

```bash
git clone <repo> /opt/acm-src && cd /opt/acm-src
scripts/start.sh                      # 构建并前台运行，Ctrl+C 停止
```

产物布局是 `artifacts/server`、`artifacts/worker`、`web/dist`、`toolkit`：服务端从 `<ACM_ROOT>/web/dist` 提供前端页面，部署包必须保持这个结构。

## 3. systemd 常驻

```bash
sudo install -D -m 0644 deploy/judge.service /etc/systemd/system/judge.service
sudo systemctl daemon-reload && sudo systemctl enable --now judge
```

`deploy/judge.service` 已声明 `Delegate=yes`：评测会话能在服务自己的 cgroup 子树内创建独立组，获得树级内存峰值统计、pids 上限和 `cgroup.kill` 整树击杀。没有委托权限时测评机自动退化为 rlimit + /proc 测量，功能可用但内存口径改为 RSS 峰值采样。

**更新版本后必须 `systemctl restart judge`**：`enable --now` 对已经在运行的服务不做任何事，不会加载新代码。

环境变量可写入 `deploy/judge.env`（首次部署由脚本生成，之后保留你手工添加的条目）：

```ini
ACM_ALLOWED_HOSTS=oj.example.edu
ACM_PARALLELISM=2
ACM_RETAIN_SUBMISSIONS=300
# 可选：固定访问令牌（默认每台机器首次启动自动生成并写入 data/settings.json）
# ACM_TOKEN=please-change-me
```

### 运行时配置（环境变量一览）

大部分键的优先级是 `data/settings.json` 高于环境变量（管理端「运行环境」保存的值会覆盖 `judge.env`）；`ACM_TOKEN` 与 `ACM_REVIEW_BRIDGE_TOKEN` 相反，环境变量优先。

| 变量 | 默认 | 说明 |
|---|---|---|
| `ACM_ROOT` | 当前目录 | 内容根：前端、toolkit、Worker 的所在目录 |
| `ACM_DATA` | `<ACM_ROOT>/data` | 数据目录（SQLite、题库、提交、日志、settings.json） |
| `ACM_HOST` | `127.0.0.1` | 监听地址；反代部署保持回环，仅本机调试时可改 |
| `ACM_PORT` | `27123` | 监听端口 |
| `ACM_ALLOWED_HOSTS` | 空 | 额外放行的 Host/Origin，逗号分隔；回环地址恒放行 |
| `ACM_TOKEN` | 自动生成 | 管理端访问令牌；留空则首次启动生成并写入 settings.json |
| `ACM_RATE_LIMIT` | `30` | 每 IP 每分钟可提交次数，`0` 关闭限流；对拍接口单独按同一数值计 |
| `ACM_PARALLELISM` | `2` | 同时评测的提交数（1–8） |
| `ACM_COMPILER` | 平台默认 | g++ 路径，默认 `/usr/bin/g++`，可被设置页覆盖 |
| `ACM_TZ_OFFSET` | `480` | 站点时区相对 UTC 的偏移（分钟）；「今天」、打卡、周目标、每日一题都按它切分 |
| `ACM_RETAIN_PROBLEM_VERSIONS` | `0` | 保留的题目历史版本数，`0` 不清理 |
| `ACM_RETAIN_SUBMISSIONS` | `0` | 保留的已完结提交目录数，`0` 不清理 |
| `ACM_PERSONAL_MODE` | `false` | 个人训练站模式：注册通道只对第一个账号开放 |
| `ACM_SITE_TITLE` | 空 | 站点显示名（登录页副标题与浏览器标题） |
| `ACM_CF_API` | `https://codeforces.com/api` | Codeforces API 基址；仅测试打桩时覆盖 |
| `ACM_CF_PAGE` | `https://codeforces.com` | Codeforces 题目页基址；仅测试打桩时覆盖 |
| `ACM_SCRAPER` | 空 | CF 抓取回退启动器（如 `py`）；空 = 关闭 web-scraper 第二梯队 |
| `ACM_REVIEW_BRIDGE` | 空 | 回解联动地址；空 = 关闭联动 |
| `ACM_REVIEW_BRIDGE_AUTO` | `true` | AC 后是否自动把回解复习标记为完成 |
| `ACM_REVIEW_BRIDGE_TOKEN` | 自动生成 | 回解侧反向拉取数据用的专用令牌 |
| `ACM_CGROUP` | 开 | `0` 禁用 cgroup 会话（仅 rlimit） |
| `ACM_CGROUP_DIR` | 自动探测 | 指定可写的 cgroup v2 委托目录 |
| `ACM_NETWORK_ISOLATION` | 开 | `0` 关闭无特权网络 namespace 探测 |

> 曾经的 `ACM_OJ_OPEN`（开放匿名浏览/提交）与 `ACM_AUTH=required`（选手端强制令牌）已随账号体系移除：选手端现在一律需要注册登录。

## OJ 端与管理员端

页面按路径分两端，**完全独立**：`/` 是选手 OJ 端（注册登录、看题、提交、查结果、排行榜），`/admin` 是管理控制台（建题、测试数据、判题程序、用户管理、导入导出、运行环境）。选手页面没有管理入口；`/admin` 由服务端把守，未持令牌只会看到登录页——**本机回环也一样**。

- **管理员**：首次访问 `/admin` 输入令牌（见 `data/settings.json` 的 `token`；在终端里启动服务时启动日志也会打印），Cookie 保持 30 天；管理 API（题目/比赛/用户列表/设置/导出/重评）无论本机远程一律要求令牌。
- **选手**：全站强制登录——用真实姓名、学号、邮箱注册（学号与邮箱唯一），学号 + 密码登录，HttpOnly 签名 Cookie 保持 30 天。密码只存 PBKDF2-SHA256 哈希；会话签名密钥 `sessionSecret` 首次启动生成并写入 `data/settings.json`，删除该键重启即强制全员重新登录。选手看到的题目同样是脱敏视图；`/api/environment` 不暴露编译器路径。
- **Codeforces 绑定**：个人设置中发起绑定 → 把 CF 资料 Last name 临时改为验证码 → 服务端调用 `codeforces.com/api/user.info` 核对后绑定并拉取 rating。服务器需能出网访问 codeforces.com（HTTPS）；CF 不可达时绑定失败，榜单沿用缓存的 rating（超过 1 小时自动重试刷新）。
- 提交记录与解题榜按注册用户归属（历史遗留的无归属提交显示「—」）；排行榜支持用户自主匿名（保留名次、隐藏姓名/学号/CF 账号）。删除用户后其提交保留但不再显示姓名。
- **Codeforces 抓题与回解联动**只对管理员和个人训练站开放（比赛模式下选手调用返回 403）。

## 4. 反向代理 HTTPS

Kestrel 只监听回环，TLS 由反代终结。`scripts/vps-setup.sh` 已装好 nginx 并写入 80 端口的站点
（`/etc/nginx/sites-available/acm-judge`），此时站点是明文 HTTP。站点文件只在服务器首次初始化时写入，
之后重复部署不会覆盖它，所以可以直接在里面加证书：

```nginx
server {
    listen 443 ssl http2;
    server_name oj.example.edu;
    # ssl_certificate     /etc/letsencrypt/live/oj.example.edu/fullchain.pem;
    # ssl_certificate_key /etc/letsencrypt/live/oj.example.edu/privkey.pem;
    client_max_body_size 90m;
    location / {
        proxy_pass http://127.0.0.1:27123;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_http_version 1.1;
        proxy_set_header Connection "";
        proxy_buffering off;          # SSE 实时结果需要关闭缓冲
        proxy_read_timeout 3600s;
    }
}
```

或改用 Caddy（自动证书；先 `systemctl disable --now nginx` 腾出 80/443）：

```caddyfile
oj.example.edu {
    reverse_proxy 127.0.0.1:27123
}
```

服务器把 `oj.example.edu` 加入 `ACM_ALLOWED_HOSTS`（或 `data/settings.json` 的 `allowedHosts`），否则中间件的 Host 白名单会拒绝该域名。防火墙只放行 80/443 与 SSH，**不要**对外暴露 27123 端口。

## 5. 部署后验收

```bash
scripts/verify.sh        # 全量回归：四个测试项目 + 前端测试与构建（含认证/限流/Host 白名单）
```

从开发机对线上实例做冒烟验收：

```powershell
powershell -File scripts\verify-vps.ps1 -Server <公网IP> -Key <密钥.pem路径>
```

再从浏览器走一遍远程链路：打开域名 → 输入令牌 → 建题 → 提交 → 看 SSE 实时结果。

## 平台语义差异（跨平台复用题目须知）

- **内存口径**：Windows 报提交内存峰值（commit），Linux 报 RSS 峰值。同一题目两侧判定强度不同，迁移题目建议内存限制留 1.2–1.5 倍余量。
- **编译器版本**：Linux g++ 与 MinGW 行为差异（头文件、内建宏、链接行为）可能影响个别代码，题面示例建议在目标环境重验一遍。
- **联网**：启用网络 namespace 时选手程序在新网络栈中运行（回环不可达外部）；探测失败自动退化，可用 `ACM_NETWORK_ISOLATION=0` 显式关闭。

## 已知边界

- 注册开放且无邮箱验证：任何能访问站点的人可注册账号。适合内网/可信群体；公开部署需自行在前置层限制注册。
- 令牌即管理员权限：泄露令牌等于交出题库和全部提交源码。定期轮换（改 `ACM_TOKEN` 或删掉 `settings.json` 里的 `token` 重启）；需要强制全员下线时删除 `settings.json` 里的 `sessionSecret` 重启。systemd 托管下启动日志只在首次生成令牌时打印一次。
- **沙箱不做文件系统隔离**：选手程序与测评服务同账号运行，可以读到同一次评测里的测试点答案，也可以读 `data/settings.json`（管理令牌）。个人训练站（只有站长一个账号）可以接受；要给班级或校队多账号使用前，需要先做独立沙箱账号或 bubblewrap 隔离。
- 测评机允许选手代码运行几分钟量级的编译与执行，可抵御课程规模的滥用；不抵御定向资源攻击。
