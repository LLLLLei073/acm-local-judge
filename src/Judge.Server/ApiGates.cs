using System.Net;
using System.Text.Json;
using static Judge.Server.ServerContext;
using static Judge.Server.ServerHelpers;

namespace Judge.Server;

// 请求门禁的单一事实来源：哪些接口属于管理面（必须持访问令牌）、哪些匿名可访问、哪些是登录选手可写。
// IsAdminRequest 对写接口默认从严：/api 下的非 GET 请求先一律当作管理面，只有写明属于选手面的才放行。
// VerifyRoutesClassified 在启动时把「已注册的路由」和这里的名单对一遍账：新增写接口落进了默认放行
// 却没有登记时，服务直接起不来并列出该路由，不靠人记得回来改中间件。
public static class ApiGates
{
    // Judge-tool management surface: always token-guarded, even on an opened OJ.
    // 入参可以是实际请求路径，也可以是路由模板（/api/problems/{id}/brute），启动自检按模板对账。
    public static bool IsAdminRequest(HttpRequest request) => IsAdminRequest(request.Method, request.Path.Value ?? "");

    public static bool IsAdminRequest(string method, string path)
    {
        if (path == "/api/problems") return method != HttpMethods.Get;
        if (path.StartsWith("/api/problems/"))
        {
            // 题目笔记是选手面接口（一人一题一条）：GET/PUT /api/problems/{id}/note 不走管理门。
            if (path.EndsWith("/note", StringComparison.Ordinal)) return false;
            // 对拍（brute）是选手面接口：只对已有测试跑用户贴的暴力程序并返回判定，不暴露答案/判题逻辑。
            if (path.EndsWith("/brute", StringComparison.Ordinal) && method == HttpMethods.Post) return false;
            if (method is "POST" or "PUT" or "DELETE") return true;
            if (path.EndsWith("/export", StringComparison.Ordinal)) return true;
        }
        if (path.StartsWith("/api/packages")) return true;
        if (path.EndsWith("/rejudge", StringComparison.Ordinal)) return true;
        // 选手提问走 /api/contests/{id}/clarifications 的 POST，属于登录用户接口，不算管理面。
        if (path.StartsWith("/api/contests") && path.EndsWith("/clarifications", StringComparison.Ordinal) && method == HttpMethods.Post) return false;
        if (path.StartsWith("/api/contests")) return method != "GET";
        // 讨论帖评论：登录用户可评论、可删自己的评论（服务端校验归属）；回复/公开/删帖仍是管理面。
        if (path.StartsWith("/api/clarifications") && path.EndsWith("/comments", StringComparison.Ordinal) && method == "POST") return false;
        if (path.StartsWith("/api/clarifications") && path.Contains("/comments/")) return false;
        if (path.StartsWith("/api/clarifications")) return method != "GET";
        if (path.StartsWith("/api/sanctions") || path.StartsWith("/api/honors") || path.StartsWith("/api/userHonors")) return true;
        if (path.StartsWith("/api/daily")) return method != HttpMethods.Get;
        if (path.StartsWith("/api/users/") && (path.EndsWith("/title") || path.EndsWith("/contribution"))) return true;
        if (path == "/api/settings") return true;
        // User administration (list / delete accounts) is token-only; self-service user paths are not.
        if (path == "/api/users") return true;
        if (path.StartsWith("/api/users/"))
        {
            var rest = path["/api/users/".Length..];
            if (rest == "me" || rest.StartsWith("me/", StringComparison.Ordinal) || rest is "register" or "login" or "logout") return false;
            return true;
        }
        return false;
    }

    // 匿名可访问（不需要登录）：管理端登录本身、选手注册 / 登录 / 登出、探测登录态的 me、
    // 登录页要用的站点特性（个人站初始化后关闭注册）。
    // /api/review-bridge/judge-data 自带专用令牌校验：回解侧没有 AcM 会话，用 Bearer reviewBridgeToken 反向拉数据。
    private static readonly HashSet<string> AnonymousOpen =
    [
        "POST /api/auth", "POST /api/users/register", "POST /api/users/login", "POST /api/users/logout",
        "GET /api/users/me", "GET /api/features", "GET /api/review-bridge/judge-data",
    ];
    public static bool IsAnonymousOpen(string method, string path) => AnonymousOpen.Contains(method + " " + path);

    // 登录选手可写（不需要管理令牌；没登录由中间件拦成 401）。方法 + 路由模板，启动时与已注册路由对账。
    // CF 抓题与回解联动虽然不要求管理令牌，处理函数里另有「管理员或个人训练站」的门禁。
    private static readonly HashSet<string> ContestantWritable =
    [
        "PUT /api/users/me", "POST /api/users/me/password",
        "POST /api/users/me/codeforces", "POST /api/users/me/codeforces/verify", "DELETE /api/users/me/codeforces",
        "POST /api/users/me/backup/restore",
        "PUT /api/problems/{id}/note", "POST /api/problems/{id}/brute",
        "POST /api/contests/{id}/clarifications",
        "POST /api/clarifications/{id}/comments", "DELETE /api/clarifications/{id}/comments/{commentId}",
        "POST /api/notifications/read",
        "POST /api/review", "POST /api/review/{id}/review", "DELETE /api/review/{id}",
        "POST /api/notes",
        "POST /api/lists", "PUT /api/lists/{id}", "DELETE /api/lists/{id}",
        "POST /api/mock-contests", "DELETE /api/mock-contests/{id}",
        "POST /api/cf-history/sync", "POST /api/cf-history/import",
        "POST /api/review-bridge/sync", "POST /api/review-bridge/writeback",
        "POST /api/submissions", "POST /api/submissions/{id}/cancel",
    ];

    // 已注册的 /api 路由（方法 + 模板）。/api/{**rest} 是未知接口的 404 兜底，不承载业务，不参与归类。
    private static IEnumerable<(string Method, string Template)> Routes(IEndpointRouteBuilder app)
    {
        foreach (var endpoint in app.DataSources.SelectMany(source => source.Endpoints))
        {
            if (endpoint is not RouteEndpoint route || route.RoutePattern.RawText is not { } template || !template.StartsWith("/api") || template.StartsWith("/api/{**")) continue;
            foreach (var method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []) yield return (method, template);
        }
    }

    // 路由这一侧的问题：每条非 GET 的 /api 路由必须恰好归入一类（管理面 / 匿名开放 / 选手可写）。
    public static List<string> ClassificationProblems(IEndpointRouteBuilder app)
    {
        var problems = new List<string>();
        foreach (var (method, template) in Routes(app))
        {
            if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method)) continue;
            var key = method + " " + template;
            int groups = (IsAdminRequest(method, template) ? 1 : 0) + (IsAnonymousOpen(method, template) ? 1 : 0) + (ContestantWritable.Contains(key) ? 1 : 0);
            if (groups == 0) problems.Add(key + "：未归类（会被当成登录用户接口放行）");
            else if (groups > 1) problems.Add(key + "：同时归入了多类");
        }
        return problems;
    }

    // 启动自检：没归类的写接口直接拒绝启动；名单里也不能留服务端已经不存在的路由。
    public static void VerifyRoutesClassified(IEndpointRouteBuilder app)
    {
        var problems = ClassificationProblems(app);
        var registered = Routes(app).Select(route => route.Method + " " + route.Template).ToHashSet();
        foreach (var key in AnonymousOpen.Concat(ContestantWritable))
            if (!registered.Contains(key)) problems.Add(key + "：名单里有，但服务端没有这条路由");
        if (problems.Count > 0)
            throw new InvalidOperationException("写接口门禁归类有误，拒绝启动：\n" + string.Join("\n", problems) + "\n请在 ApiGates 里登记为选手可写 / 匿名开放，或归入管理面（IsAdminRequest）。");
    }

    // 请求管线，Program.cs 在构建应用后第一个挂载：
    // ① 信任同机反向代理传来的客户端 IP 与协议；② Host / Origin 白名单；③ 管理页面与管理 API 要令牌、其余 /api 要登录；
    // ④ 提交与对拍限流；⑤ 业务异常转 JSON；⑥ 管理端写操作审计。接口归哪一类见上方的名单与启动自检。
    public static void UseApiGates(this WebApplication app)
    {
        // Served for /admin until the visitor presents a valid token; the admin console itself never
        // reaches an unauthenticated browser.
        // A reverse proxy on the same host is the expected TLS terminus; trust it for client IPs only.
        app.UseForwardedHeaders(new Microsoft.AspNetCore.Builder.ForwardedHeadersOptions { ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto, KnownProxies = { IPAddress.Loopback, IPAddress.IPv6Loopback } });
        app.Use(async (ctx, next) =>
        {
            // Host/origin allowlist replaces the old loopback-only wall; token auth guards remote API use.
            var allowed = ServerSettings.AllowedHosts(data);
            if (!allowed.Contains(ServerSettings.NormalizeHost(ctx.Request.Host.Host), StringComparer.Ordinal)) { ctx.Response.StatusCode = 403; return; }
            if (ctx.Request.Headers.Origin is { Count: > 0 } origins)
                foreach (var origin in origins)
                    if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !allowed.Contains(ServerSettings.NormalizeHost(uri.Host), StringComparer.Ordinal)) { ctx.Response.StatusCode = 403; return; }
            var remote = ctx.Connection.RemoteIpAddress;
            var path = ctx.Request.Path;
            bool admin = ApiGates.IsAdminRequest(ctx.Request);
            string header = ctx.Request.Headers.Authorization.ToString();
            string? provided = header.StartsWith("Bearer ") ? header[7..].Trim() : ctx.Request.Cookies[ServerSettings.CookieName];
            bool tokenOk = provided != null && FixedTimeEquals(provided, token);
            // Contestant identity: verify the signed session cookie, then load the account fresh so
            // deletions and profile changes apply on the very next request.
            User? user = null;
            if (ctx.Request.Cookies.TryGetValue(UserSessions.CookieName, out var session) && UserSessions.Resolve(sessionSecret, session) is { } userId)
                user = store.User(userId);
            ctx.Items["acmUser"] = user;
            // The admin console is a separate, always-token-guarded surface: both /admin itself and every
            // management API demand the token, loopback included. The OJ requires a signed-in user instead.
            if (path.Value is "/admin" or "/admin/")
            {
                if (ctx.Request.Method != HttpMethods.Get) { ctx.Response.StatusCode = 405; return; }
                var adminPage = Path.Combine(root, "web", "dist", "admin.html");
                if (!tokenOk) { ctx.Response.ContentType = "text/html; charset=utf-8"; await ctx.Response.WriteAsync(AdminGate.Html, ctx.RequestAborted); return; }
                if (!File.Exists(adminPage)) { ctx.Response.StatusCode = 503; await ctx.Response.WriteAsync("管理端前端尚未构建：请在 web 目录执行 pnpm build", ctx.RequestAborted); return; }
                ctx.Response.ContentType = "text/html; charset=utf-8";
                await ctx.Response.SendFileAsync(adminPage, ctx.RequestAborted);
                return;
            }
            if (path == "/admin.html") { ctx.Response.Redirect("/admin"); return; }
            // Register/login/logout and the anonymous me-probe are open; everything else under /api needs a
            // user session (or the admin token, which also grants contestant access).
            // 匿名名单见上方 AnonymousOpen（/api/features 供登录页使用，/api/review-bridge/judge-data 自带专用令牌）。
            bool open = ApiGates.IsAnonymousOpen(ctx.Request.Method, path.Value ?? "");
            if (path.StartsWithSegments("/api") && admin && !tokenOk)
            {
                ctx.Response.StatusCode = 401;
                await ctx.Response.WriteAsJsonAsync(new { error = "需要访问令牌", code = "admin_token_required" }, ctx.RequestAborted);
                return;
            }
            if (path.StartsWithSegments("/api") && !admin && !open && !tokenOk && user == null)
            {
                ctx.Response.StatusCode = 401;
                await ctx.Response.WriteAsJsonAsync(new { error = "请先登录", code = "login_required" }, ctx.RequestAborted);
                return;
            }
            ctx.Items["acmAdmin"] = tokenOk;
            // 提交与对拍都会让服务端跑一次编译 + 运行，都按「每 IP 每分钟」限流；对拍单独记账，不挤占提交预算。
            if (ctx.Request.Method == HttpMethods.Post && ServerSettings.RateLimit(data) is > 0 and var limit)
            {
                string? bucket = path.Value == "/api/submissions" ? "" : path.Value?.EndsWith("/brute", StringComparison.Ordinal) == true ? "brute " : null;
                if (bucket != null && !SubmitLimiter.TryAccept(bucket + (remote?.ToString() ?? "?"), limit))
                {
                    ctx.Response.StatusCode = 429;
                    await ctx.Response.WriteAsJsonAsync(new { error = "提交过于频繁，请稍后再试" }, ctx.RequestAborted);
                    return;
                }
            }
            // 管理端的每次写操作在事后记一行审计日志（方法、路径、状态码），新增管理接口无需逐个埋点。
            bool adminWrite = admin && ctx.Request.Method != HttpMethods.Get;
            try { await next(); }
            catch (ForbiddenException ex)
            {
                if (ctx.Response.HasStarted) throw;
                ctx.Response.StatusCode = 403; await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or ArgumentException or KeyNotFoundException)
            {
                if (ctx.Response.HasStarted) throw;
                ctx.Response.StatusCode = ex is KeyNotFoundException ? 404 : 400; await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
            }
            finally { if (adminWrite) Audit.Write(ctx, "admin-write", ctx.Request.Method + " " + path.Value + " -> " + ctx.Response.StatusCode); }
        });

        // index.html 每次都重新验证（bundle 文件名带 hash 不受影响）：不发 no-cache 时浏览器会启发式缓存
        // 旧页面，前端发版后用户仍加载旧 JS，修过的 bug（如搜索框被浏览器自动填充污染）看起来「还是这样」。
        app.Use(async (ctx, next) =>
        {
            ctx.Response.OnStarting(() =>
            {
                if (ctx.Response.ContentType is not null && ctx.Response.ContentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
                    ctx.Response.Headers["Cache-Control"] = "no-cache";
                return Task.CompletedTask;
            });
            await next();
        });
    }
}

// Fixed-window per-IP limiter for submission floods; entries age out lazily.
internal static class SubmitLimiter
{
    private static readonly Dictionary<string, (DateTime Window, int Count)> windows = [];
    public static bool TryAccept(string key, int limitPerMinute)
    {
        lock (windows)
        {
            var now = DateTime.UtcNow;
            if (windows.Count > 10_000) foreach (var k in windows.Where(w => now - w.Value.Window >= TimeSpan.FromMinutes(1)).Select(w => w.Key).ToList()) windows.Remove(k);
            if (!windows.TryGetValue(key, out var entry) || now - entry.Window >= TimeSpan.FromMinutes(1)) { windows[key] = (now, 1); return true; }
            if (entry.Count >= limitPerMinute) return false;
            windows[key] = (entry.Window, entry.Count + 1);
            return true;
        }
    }
}
