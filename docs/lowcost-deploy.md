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
3. **安全组**放行入方向 TCP：22（SSH）、80、443。27123 不要放行（Kestrel 只听回环）。
4. 记下公网 IP。带宽 3M 够一个班级使用（提交源码很小，题面为纯文本）。

## 一键部署（本地 Windows 开发机）

```powershell
powershell -File scripts\deploy-vps.ps1 -Server <公网IP> -Key <密钥.pem路径>
# 可选：-Domain oj.example.edu（写入 ACM_ALLOWED_HOSTS），-SkipPublish（复用上次产物）
```

脚本依次完成：linux-x64 交叉发布打包（约 30MB）→ scp 上传 → 服务器初始化
（apt 装 g++、装 ASP.NET Core 10 运行时、建 judge 用户、放行防火墙、放宽 24.04 userns 限制）
→ 解包到 /opt/acm-judge → systemd 启动 → 打印管理令牌。

验收（五题型真判：标准/特判/交互/通信/多进程各提交参考答案断言 AC，外加一个必然 WA 的负样本）：

```powershell
powershell -File scripts\verify-vps.ps1 -Server <公网IP> -Key <密钥.pem路径>
```

Windows OpenSSH 报私钥权限过宽时：`icacls <密钥.pem> /inheritance:r /grant:r "$env:USERNAME:R"`。

## 运维要点

- 服务：`systemctl status judge`；日志：`journalctl -u judge -f`；文件日志在 `/opt/acm-judge/data/logs/`。
- 数据：全部在 `/opt/acm-judge/data/`（SQLite + 提交记录 + 题库）。**备份即打包这个目录**。
- 令牌轮换：改 `data/settings.json` 的 `token` 后重启；强制全员下线：删 `sessionSecret` 重启。
- 更新代码：重跑 `deploy-vps.ps1`（幂等，data 目录不会被覆盖）。
- 磁盘告急：设置页或 `settings.json` 配 `retainSubmissions`/`retainProblemVersions` 开启保留策略。

## HTTPS 升级路径（后续可选）

有域名后：A 记录指向服务器 → 装 Caddy（自动证书）→ `ACM_ALLOWED_HOSTS` 加域名
（`deploy-vps.ps1 -Domain` 即可）→ Caddyfile：

```caddyfile
oj.example.edu {
    reverse_proxy 127.0.0.1:27123
}
```

nginx 配置模板见 `docs/deploy.md` 第 4 节。防火墙/安全组保持只开 80/443/22。

## 续费与成本提醒

- 99 元/年，**续费同价至 2029-03-31**；到期前阿里云控制台手动续费（无自动续费时注意短信提醒）。
- 2 核 2G 对应 `ACM_PARALLELISM=2`（deploy 脚本已写入 judge.env）；并发排队是预期行为。
