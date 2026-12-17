# 低价公网部署方案（阿里云 99 计划 ECS）

> 本文件是公网部署方案的权威文档。ZCode Sites 云运行时无 g++/无 unshare 沙箱/存储易失，
> 不适合承载测评机本体，只适合挂前端静态演示（见 2026-12-09 会话结论）。

## 选型结论

- **阿里云 99 计划 ECS**：2 核 2G、3M 固定带宽，**99 元/年，续费同价锁定至 2029-03-31**。
  自判题形态（本仓库的 Linux 服务器版），本地 SQLite 持久化，不依赖外部数据库/对象存储。
- 此前验证过的免费 PaaS（Render / Back4app / Northflank / HF）全部受阻：要么不给编译器，
  要么不给 unshare 沙箱，要么冷启动丢数据。Cloudflare Quick Tunnel 仅作临时回退。

## 购买清单（一次性）

1. 阿里云控制台完成**实名认证**。
2. 购买 99 计划 ECS：地域选离用户最近的（如华东），镜像 **Ubuntu 24.04 64位**，
   登录方式选 **SSH 密钥对**（先在 ECS 控制台创建密钥对并绑定实例，下载 .pem 保存好）。
3. **安全组**放行入方向 TCP：22（SSH）、80、443。27123 不要放行（Kestrel 只听回环，由 nginx 转发）。
4. 记下公网 IP。带宽 3M 够一个班级使用（提交源码很小，题面为纯文本）。

## 一键部署（本地 Windows 开发机）

```powershell
powershell -File scripts\deploy-vps.ps1 -Server <公网IP> -Key <密钥.pem路径>
# 可选：-Domain oj.example.edu（把 ACM_ALLOWED_HOSTS 改成域名），-SkipPublish（复用上次产物）
```

远端逻辑在两个脚本里，`deploy-vps.ps1` 只负责构建、上传和调用：

1. `scripts/publish-linux.ps1`：linux-x64 交叉发布并打包成 `artifacts/vps-bundle.tar.gz`
   （服务端、Worker、`web/dist` 前端、`toolkit`、unit 文件）。
2. 上传 `vps-setup.sh`、`vps-install.sh`、`judge.service`、`judge.env` 模板和部署包。
3. `scripts/vps-setup.sh`（幂等的服务器初始化）：apt 装 g++ / curl / util-linux / nginx →
   装 ASP.NET Core 10 运行时 → 建 `judge` 用户与 `/opt/acm-judge/data` → 放宽 24.04 的
   userns 限制 → 写入 nginx 80 端口反代 → ufw 激活时放行 80/443。
4. `scripts/vps-install.sh`（每次部署都执行）：先把部署包解到 `/opt/acm-judge.new` 并校验
   完整性，再逐个替换 `artifacts`、`web`、`toolkit`；`data/` 与 `deploy/judge.env` 不动；
   然后 `systemctl restart judge`，等待 `/healthz` 与首页恢复。
5. 打印管理令牌（读自服务器的 `data/settings.json`）。

**更新代码**就是重跑同一条命令：服务每次都会重启到新版本。

**失败会自动回滚**：新版本 30 秒内没有通过健康检查时，脚本打印最近 40 行服务日志，
并把保存在 `/opt/acm-judge.prev` 的上一版恢复回去。首次部署没有上一版可回退。

**目录权限**：代码目录归 root，只有 `data/` 归 `judge`。选手程序以 `judge` 身份运行，
因此改不了服务端二进制。

验收（nginx 入口 + 健康 + 三张页面 + 五题型真判：标准/特判/交互/通信/多进程各提交参考答案断言 AC，外加一个必然 WA 的负样本）：

```powershell
powershell -File scripts\verify-vps.ps1 -Server <公网IP> -Key <密钥.pem路径>
# 令牌由 ACM_TOKEN 环境变量提供时，加 -Token <令牌>
```

Windows OpenSSH 报私钥权限过宽时：`icacls <密钥.pem> /inheritance:r /grant:r "$env:USERNAME:R"`。

改过 `scripts/vps-setup.sh` 之后，可以先在本机跑一条不需要服务器、root、nginx 或联网的检查：

```bash
bash scripts/tests/vps-steps.sh
```

它把「写 nginx 站点」和「下载运行时」两步的原文抽到临时目录里执行（nginx、systemctl、curl 用桩代替），
断言 46 项逻辑，例如重复部署不会覆盖手工加的证书、下载失败会重试三次并给出下一步提示。它**不**检查
nginx 配置本身写得对不对，那要靠部署到服务器之后的 `verify-vps.ps1`。

## 运维要点

- 服务：`systemctl status judge`；日志：`journalctl -u judge -f`；文件日志在 `/opt/acm-judge/data/logs/`。
- 入口：`systemctl status nginx`，站点配置在 `/etc/nginx/sites-available/acm-judge`（首次初始化时生成，之后的部署不会再改动它，可以放心手工加证书）。
- 数据：全部在 `/opt/acm-judge/data/`（SQLite + 提交记录 + 题库）。**备份即打包这个目录**。
- 令牌：保存在 `data/settings.json` 的 `token` 字段。服务由 systemd 托管时启动日志**不再打印令牌**
  （journal 可能被主机上的其他账号读取），只有首次生成的那一刻会打印一次。轮换令牌：改 `token` 后重启；
  强制全员下线：删 `sessionSecret` 重启。
- 配置文件：`deploy/judge.env` 只在首次部署时生成，之后保留你手工添加的条目
  （默认写入 `ACM_ALLOWED_HOSTS`、`ACM_PARALLELISM=2`、`ACM_RETAIN_SUBMISSIONS=300`）。
- 磁盘：`ACM_RETAIN_SUBMISSIONS=300` 让服务器只保留最近 300 次提交的目录（服务启动时与每 6 小时各清理一次）。
  想全部保留就把它改成 `0` 并保证磁盘够用。

## 数据迁移（本机 → 服务器）

本机的 `data/` 可能有几十 GB（历史提交每次都带完整题目快照），不要原样照搬：

1. 先在本机用新版本启动一次服务，让它完成题库摘要列的一次性回填：只发生在升级后的第一次启动，
   期间服务进程内存会升到 1 GB 左右，所以放在本机做，不要留到服务器上。实测 275 道题、题体 2.7 GB
   的库约 40 秒；之后再启动不到 1 秒、内存 75 MB，题库列表接口在 20 毫秒以内。
2. 需要保留的只有题库和账号：`judge.db` 与 `data/problems/`。停服后打包这两个部分上传到
   `/opt/acm-judge/data/`，并把属主改成 `judge`（`sudo chown -R judge:judge /opt/acm-judge/data`）。
   正常停服后不应残留 `judge.db-wal`；如果有，把它一起带上。
3. `data/submissions/`（历史提交目录）不必上传。库里的提交记录行引用这些目录，**首次启动前**把它们清掉，
   否则打开这些提交的详情会报错：

   ```bash
   sudo apt install -y sqlite3
   sudo -u judge sqlite3 /opt/acm-judge/data/judge.db "DELETE FROM submissions;"
   ```

   做题统计、技能树进度与打卡都由提交记录推导，服务器上会从零开始累积。

## HTTPS 升级路径（后续可选）

有域名后：A 记录指向服务器 → **先停掉 nginx 腾出 80/443**（`systemctl disable --now nginx`）→
装 Caddy（自动证书）→ 重跑 `deploy-vps.ps1 -Domain <域名>`（只改写 `judge.env` 里的 `ACM_ALLOWED_HOSTS`）→ Caddyfile：

```caddyfile
oj.example.edu {
    reverse_proxy 127.0.0.1:27123
}
```

也可以继续用 nginx 并在站点配置里加证书（模板见 `docs/deploy.md` 第 4 节）。防火墙/安全组保持只开 80/443/22。

## 续费与成本提醒

- 99 元/年，**续费同价至 2029-03-31**；到期前阿里云控制台手动续费（无自动续费时注意短信提醒）。
- 2 核 2G 对应 `ACM_PARALLELISM=2`（deploy 脚本已写入 judge.env）；并发排队是预期行为。
