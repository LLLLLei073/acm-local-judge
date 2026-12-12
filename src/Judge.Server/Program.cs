using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Judge.Core;
using Judge.Server;

var root = Path.GetFullPath(Environment.GetEnvironmentVariable("ACM_ROOT") ?? Directory.GetCurrentDirectory());
var data = Path.GetFullPath(Environment.GetEnvironmentVariable("ACM_DATA") ?? Path.Combine(root, "data"));
Directory.CreateDirectory(data);
using var instanceLock = new FileStream(Path.Combine(data, "server.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
int port = int.TryParse(Environment.GetEnvironmentVariable("ACM_PORT"), out var configuredPort) ? configuredPort : 27123;
if (port is < 1024 or > 65535) throw new InvalidDataException("ACM_PORT 必须是 1024–65535");
var host = ServerSettings.NormalizeHost(Environment.GetEnvironmentVariable("ACM_HOST") ?? "127.0.0.1");
var bindHost = host.Contains(':') ? $"[{host}]" : host;
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, WebRootPath = Path.Combine(root, "web", "dist") });
builder.WebHost.UseUrls($"http://{bindHost}:{port}");
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 90 * 1024 * 1024);
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.MultipartBodyLengthLimit = Packages.MaxBytes);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSingleton(new Store(root, data)); builder.Services.AddSingleton<JudgeQueue>(); builder.Services.AddHostedService(sp => sp.GetRequiredService<JudgeQueue>()); builder.Services.AddHostedService<Retention>(); builder.Services.AddHostedService<ReviewBridgeWatcher>();
builder.Logging.AddProvider(new FileLoggerProvider(Path.Combine(data, "logs")));
var app = builder.Build();
var token = ServerSettings.Token(data);
var sessionSecret = ServerSettings.SessionSecret(data);
var store = app.Services.GetRequiredService<Store>();
// 一血只认比赛窗口内的 AC：启动时清理旧口径（练习首杀）遗留的过期授予。
HonorsAuto.NormalizeFirstBloods(store);
// Hashing a decoy password once at startup keeps login timing flat whether or not a student id exists.
var dummyHash = PasswordHasher.Hash("acm-decoy-password");
Console.WriteLine($"ACM Local Judge: http://{bindHost}:{port}");
Console.WriteLine($"API 访问令牌：{token}");
Console.WriteLine("管理端 /admin 与管理接口使用此令牌；选手在 OJ 页面注册登录后使用。");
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
    bool admin = IsAdminRequest(ctx.Request);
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
    // /api/features 同样开放：登录页要据此决定显示注册页签与否（个人站初始化后关闭注册）。
    // /api/review-bridge/judge-data 开放但自带专用令牌校验（回解侧无 AcM 会话，用 Bearer reviewBridgeToken 反向拉数据）。
    bool open = path.StartsWithSegments("/api/auth") || path.StartsWithSegments("/api/users/register") || path.StartsWithSegments("/api/users/login") || path.StartsWithSegments("/api/users/logout") || path.Value == "/api/users/me" && HttpMethods.IsGet(ctx.Request.Method) || path.Value == "/api/features" || path.Value == "/api/review-bridge/judge-data";
    if (path.StartsWithSegments("/api") && admin && !tokenOk)
    {
        ctx.Response.StatusCode = 401;
        await ctx.Response.WriteAsJsonAsync(new { error = "需要访问令牌" }, ctx.RequestAborted);
        return;
    }
    if (path.StartsWithSegments("/api") && !admin && !open && !tokenOk && user == null)
    {
        ctx.Response.StatusCode = 401;
        await ctx.Response.WriteAsJsonAsync(new { error = "请先登录" }, ctx.RequestAborted);
        return;
    }
    ctx.Items["acmAdmin"] = tokenOk;
    if (path.Value == "/api/submissions" && ctx.Request.Method == HttpMethods.Post && ServerSettings.RateLimit(data) is > 0 and var limit && !SubmitLimiter.TryAccept(remote?.ToString() ?? "?", limit))
    {
        ctx.Response.StatusCode = 429;
        await ctx.Response.WriteAsJsonAsync(new { error = "提交过于频繁，请稍后再试" }, ctx.RequestAborted);
        return;
    }
    try { await next(); }
    catch (Exception ex) when (ex is InvalidDataException or JsonException or ArgumentException or KeyNotFoundException)
    {
        if (ctx.Response.HasStarted) throw;
        ctx.Response.StatusCode = ex is KeyNotFoundException ? 404 : 400; await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
});
static bool FixedTimeEquals(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
// 荣誉墙行的统一投影：目录定义缺失（被删除）时字段降级为空串。
static object HonorRow(UserHonor uh, IReadOnlyDictionary<string, HonorDef> defs) => new
{
    id = uh.Id, honorId = uh.HonorId, contestId = uh.ContestId, source = uh.Source, grantedAt = uh.GrantedAt,
    name = defs.TryGetValue(uh.HonorId, out var d) ? d.Name : "",
    type = defs.TryGetValue(uh.HonorId, out var d2) ? d2.Type : "",
    icon = defs.TryGetValue(uh.HonorId, out var d3) ? d3.Icon : "",
    color = defs.TryGetValue(uh.HonorId, out var d4) ? d4.Color : "#5b6472",
};

// Judge-tool management surface: always token-guarded, even on an opened OJ.
static bool IsAdminRequest(HttpRequest request)
{
    var path = request.Path.Value ?? "";
    var method = request.Method;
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
    if (path.StartsWith("/api/clarifications") && path.EndsWith("/comments", StringComparison.Ordinal) && method == HttpMethods.Post) return false;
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
app.UseDefaultFiles(); app.UseStaticFiles();
app.MapGet("/healthz", (JudgeQueue q) => Results.Ok(new { app = "acm-local-judge", status = "ok", judging = q.Running, queued = q.Queued }));
app.MapPost("/api/auth", (AuthBody body, HttpContext ctx) =>
{
    if (body.Token == null || !FixedTimeEquals(body.Token, token)) { ctx.Response.StatusCode = 401; return Results.Json(new { error = "令牌不正确" }, statusCode: 401); }
    ctx.Response.Cookies.Append(ServerSettings.CookieName, token, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, MaxAge = TimeSpan.FromDays(30) });
    return Results.Ok();
});
// —— 用户系统：注册 / 登录 / 个人设置 / Codeforces 绑定 / 校内排行榜 ——
static User CurrentUser(HttpContext ctx) => ctx.Items["acmUser"] as User ?? throw new InvalidDataException("请先登录");
static void IssueSession(HttpContext ctx, string secret, User user) => ctx.Response.Cookies.Append(UserSessions.CookieName, UserSessions.Issue(secret, user.Id), new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, MaxAge = TimeSpan.FromDays(UserSessions.LifetimeDays) });
app.MapPost("/api/users/register", (RegisterBody body, Store s, HttpContext ctx) =>
{
    // 个人训练站：首个注册者即站长账号，此后注册通道关闭（切回比赛模式不受影响）。
    if (ServerSettings.PersonalMode(data) && s.Users().Count > 0) throw new InvalidDataException("个人训练站已初始化，请直接登录");
    var user = new User { StudentId = (body.StudentId ?? "").Trim(), Name = (body.Name ?? "").Trim(), Email = (body.Email ?? "").Trim().ToLowerInvariant() };
    User.ValidatePassword(body.Password ?? "");
    user.PasswordHash = PasswordHasher.Hash(body.Password ?? "");
    s.SaveUser(user, true);
    IssueSession(ctx, sessionSecret, user);
    return Results.Ok(new { user = PublicViews.User(user) });
});
app.MapPost("/api/users/login", (LoginBody body, Store s, HttpContext ctx) =>
{
    var user = s.UserByStudentId((body.StudentId ?? "").Trim());
    if (user == null) PasswordHasher.Verify(body.Password ?? "", dummyHash); // 抹平“学号是否存在”的时序差
    if (user == null || !PasswordHasher.Verify(body.Password ?? "", user.PasswordHash)) return Results.Json(new { error = "学号或密码不正确" }, statusCode: 401);
    IssueSession(ctx, sessionSecret, user);
    return Results.Ok(new { user = PublicViews.User(user) });
});
app.MapPost("/api/users/logout", (HttpContext ctx) => { ctx.Response.Cookies.Delete(UserSessions.CookieName); return Results.Ok(); });
app.MapGet("/api/users/me", (HttpContext ctx, Store s) =>
{
    var u = ctx.Items["acmUser"] as User;
    if (u != null) { HonorsAuto.GrantStreakMedals(s, u.Id); HonorsAuto.GrantMilestones(s, u.Id); ReviewAuto.Sync(s, u.Id); }
    var defs = s.HonorDefs().ToDictionary(h => h.Id);
    return new
    {
        user = PublicViews.User(u),
        // 本人勋章墙与警告数（资料弹窗展示）；匿名探测时为空。
        honors = u == null ? Array.Empty<object>() : s.UserHonors(u.Id).Select(uh => HonorRow(uh, defs)),
        warnings = u == null ? 0 : s.Sanctions(u.Id).Count(x => x.Kind == "warn"),
    };
});
app.MapPut("/api/users/me", (ProfileBody body, Store s, HttpContext ctx) =>
{
    var user = CurrentUser(ctx);
    if (body.Name != null) user.Name = body.Name.Trim();
    if (body.Email != null) user.Email = body.Email.Trim().ToLowerInvariant();
    if (body.Anonymous.HasValue) user.Anonymous = body.Anonymous.Value;
    // 周目标（可单独提交）：0 = 关闭目标；上限 100 防「目标 99999」式噪声。
    if (body.WeeklyGoalAc is { } goal) user.WeeklyGoalAc = Math.Clamp(goal, 0, 100);
    s.SaveUser(user, false);
    return new { user = PublicViews.User(user) };
});
app.MapPost("/api/users/me/password", (PasswordBody body, Store s, HttpContext ctx) =>
{
    var user = CurrentUser(ctx);
    if (!PasswordHasher.Verify(body.CurrentPassword ?? "", user.PasswordHash)) throw new InvalidDataException("当前密码不正确");
    User.ValidatePassword(body.NewPassword ?? "");
    user.PasswordHash = PasswordHasher.Hash(body.NewPassword ?? "");
    s.SaveUser(user, false);
    return Results.Ok();
});
app.MapPost("/api/users/me/codeforces", (CfBody body, Store s, HttpContext ctx) =>
{
    var user = CurrentUser(ctx);
    var handle = (body.Handle ?? "").Trim();
    if (!User.IsValidCodeforcesHandle(handle)) throw new InvalidDataException("Codeforces handle 应为 1–24 位字母、数字或下划线");
    if (user.CodeforcesHandle.Equals(handle, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("你已绑定该 Codeforces 账号");
    if (s.Users().Any(u => u.Id != user.Id && u.CodeforcesHandle.Equals(handle, StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("该 Codeforces 账号已被其他用户绑定");
    return new { code = Codeforces.IssueChallenge(user.Id, handle), minutes = Codeforces.ChallengeMinutes };
});
app.MapPost("/api/users/me/codeforces/verify", async (CfVerifyBody body, Store s, HttpContext ctx, CancellationToken ct) =>
{
    var user = CurrentUser(ctx);
    var (handle, expected) = Codeforces.TakeChallenge(user.Id);
    if (!string.Equals((body.Code ?? "").Trim(), expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("验证码不正确");
    var info = (await Codeforces.FetchAsync([handle], ct)).FirstOrDefault(i => i.Handle.Equals(handle, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidDataException("Codeforces 上未找到该 handle");
    if (!string.Equals((info.LastName ?? "").Trim(), expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("验证失败：请确认已把 Codeforces 资料的 Last name 修改为验证码并保存后重试");
    user.CodeforcesHandle = info.Handle; user.CodeforcesRating = info.Rating; user.CodeforcesRank = info.Rank; user.RatingUpdatedAt = DateTimeOffset.UtcNow;
    s.SaveUser(user, false);
    Codeforces.ClearChallenge(user.Id);
    return new { user = PublicViews.User(user) };
});
app.MapDelete("/api/users/me/codeforces", (Store s, HttpContext ctx) =>
{
    var user = CurrentUser(ctx);
    user.CodeforcesHandle = ""; user.CodeforcesRating = null; user.CodeforcesRank = ""; user.RatingUpdatedAt = null;
    s.SaveUser(user, false);
    return new { user = PublicViews.User(user) };
});
app.MapGet("/api/leaderboard", async (Store s, CancellationToken ct) =>
{
    var users = s.Users();
    // Refresh bindings older than an hour in one batched CF call; an unreachable CF API keeps the
    // cached values (with their timestamps) instead of failing the whole board.
    var stale = users.Where(u => u.CodeforcesHandle != "" && (u.RatingUpdatedAt == null || DateTimeOffset.UtcNow - u.RatingUpdatedAt > TimeSpan.FromHours(1))).ToList();
    if (stale.Count > 0)
    {
        try
        {
            var infos = await Codeforces.FetchAsync(stale.Select(u => u.CodeforcesHandle), ct);
            foreach (var user in stale)
            {
                var info = infos.FirstOrDefault(i => i.Handle.Equals(user.CodeforcesHandle, StringComparison.OrdinalIgnoreCase));
                if (info == null) continue;
                user.CodeforcesRating = info.Rating; user.CodeforcesRank = info.Rank; user.RatingUpdatedAt = DateTimeOffset.UtcNow;
                s.SaveUser(user, false);
            }
        }
        catch (InvalidDataException) { /* CF 不可达时沿用缓存 */ }
    }
    var stats = new Dictionary<string, (HashSet<string> Problems, int Submissions, DateTimeOffset? LastAc)>();
    foreach (var sub in s.AllSubmissions())
    {
        if (sub.UserId == null) continue;
        if (!stats.TryGetValue(sub.UserId, out var stat)) { stat.Problems = []; stat.Submissions = 0; stat.LastAc = null; }
        stat.Submissions++;
        if (sub.Status == "AC") { stat.Problems.Add(sub.ProblemId); if (stat.LastAc == null || sub.CreatedAt > stat.LastAc) stat.LastAc = sub.CreatedAt; }
        stats[sub.UserId] = stat;
    }
    // Anonymous entries keep their rank but lose name / student id / CF handle everywhere.
    (string? Name, string? StudentId, string Handle, int Solved, int Submissions, DateTimeOffset? LastAc) Fields(User u)
    {
        (HashSet<string> Problems, int Submissions, DateTimeOffset? LastAc) stat = stats.TryGetValue(u.Id, out var value) ? value : (new HashSet<string>(), 0, null);
        return (u.Anonymous ? null : u.Name, u.Anonymous ? null : u.StudentId, u.Anonymous ? "" : u.CodeforcesHandle, stat.Problems.Count, stat.Submissions, stat.LastAc);
    }
    var cf = users.Where(u => u.CodeforcesHandle != "")
        .OrderByDescending(u => u.CodeforcesRating ?? -1).ThenBy(u => u.Name)
        .Select((u, i) => new { rank = i + 1, userId = u.Id, f = Fields(u), cfRating = u.CodeforcesRating, cfRank = u.CodeforcesRank, ratingUpdatedAt = u.RatingUpdatedAt })
        .Select(x => new { x.rank, x.userId, x.cfRating, x.cfRank, x.ratingUpdatedAt, solvedCount = x.f.Solved, submissionCount = x.f.Submissions, lastAcAt = x.f.LastAc, name = x.f.Name ?? "", studentId = x.f.StudentId ?? "", anonymous = x.f.Name == null, cfHandle = x.f.Handle }).ToList();
    var solved = users.Select(u =>
        {
            (HashSet<string> Problems, int Submissions, DateTimeOffset? LastAc) stat = stats.TryGetValue(u.Id, out var value) ? value : (new HashSet<string>(), 0, null);
            return (User: u, Stat: stat);
        })
        .OrderByDescending(x => x.Stat.Problems.Count).ThenBy(x => x.Stat.Submissions).ThenBy(x => x.Stat.LastAc ?? DateTimeOffset.MaxValue)
        .Select((x, i) => new { rank = i + 1, x.User.Id, f = Fields(x.User), cfRating = x.User.CodeforcesRating, cfRank = x.User.CodeforcesRank, ratingUpdatedAt = x.User.RatingUpdatedAt })
        .Select(x => new { x.rank, userId = x.Id, x.cfRating, x.cfRank, x.ratingUpdatedAt, solvedCount = x.f.Solved, submissionCount = x.f.Submissions, lastAcAt = x.f.LastAc, name = x.f.Name ?? "", studentId = x.f.StudentId ?? "", anonymous = x.f.Name == null, cfHandle = x.f.Handle }).ToList();
    // 校内 rating 榜：只在 rated 比赛结算后上榜；匿名选手保留名次但隐藏身份。
    var site = users.Where(u => u.SiteRating != null)
        .OrderByDescending(u => u.SiteRating).ThenBy(u => u.Name)
        .Select((u, i) => new { rank = i + 1, userId = u.Id, f = Fields(u), siteRating = u.SiteRating, contestsPlayed = s.Ratings(u.Id).Count })
        .Select(x => new { x.rank, x.userId, x.siteRating, x.contestsPlayed, name = x.f.Name ?? "", studentId = x.f.StudentId ?? "", anonymous = x.f.Name == null }).ToList();
    return new { cf, solved, site };
});
app.MapGet("/api/users", (Store s) => s.Users().Select(u => new { u.Id, u.StudentId, u.Name, u.Email, cfHandle = u.CodeforcesHandle, cfRating = u.CodeforcesRating, cfRank = u.CodeforcesRank, siteRating = u.SiteRating, u.Contribution, u.DisplayedTitle, u.Anonymous, u.CreatedAt }));
app.MapDelete("/api/users/{id}", (string id, Store s) => s.DeleteUser(id) ? Results.NoContent() : Results.NotFound());
app.MapGet("/api/environment", (JudgeQueue q, HttpContext ctx) =>
{
    string compiler = ServerSettings.Compiler(data);
    bool admin = ctx.Items["acmAdmin"] is true;
    return new { app = "acm-local-judge", os = System.Runtime.InteropServices.RuntimeInformation.OSDescription, compiler = admin ? compiler : "", compilerExists = admin && File.Exists(compiler), workerReady = File.Exists(Path.Combine(root, "artifacts/worker/Judge.Worker.dll")), standard = "C++23", memoryMetric = OperatingSystem.IsWindows() ? "Windows 提交内存峰值" : "Linux RSS 峰值", trustedOnly = true, parallelism = ServerSettings.Parallelism(data), rateLimit = admin ? ServerSettings.RateLimit(data) : 0, judging = q.Running, queued = q.Queued, reviewBridgeUrl = admin ? ServerSettings.ReviewBridgeUrl(data) : "", reviewBridgeAutoComplete = admin && ServerSettings.ReviewBridgeAutoComplete(data), cfScraper = admin ? ServerSettings.CfScraper(data) : "" };
});
// 站点特性（登录页即用，开放端点）：个人模式开关、站点显示名、注册通道是否还开着。
app.MapGet("/api/features", (Store s) =>
{
    bool personal = ServerSettings.PersonalMode(data);
    return new { personalMode = personal, siteTitle = ServerSettings.SiteTitle(data), canRegister = !personal || s.Users().Count == 0 };
});
app.MapPut("/api/settings", (Dictionary<string,string> values) =>
{
    if (!values.TryGetValue("compiler", out var path) || !Path.IsPathFullyQualified(path) || !File.Exists(path) || OperatingSystem.IsWindows() && !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("请填写现有编译器的绝对路径");
    if (!values.TryGetValue("parallelism", out var raw) || !int.TryParse(raw, out var parallelism) || parallelism is < 1 or > ServerSettings.MaxParallelism) throw new InvalidDataException("并行评测数必须是 1–8 的整数");
    // 个人训练站扩展键：个人模式开关与站点显示名（可选键，缺省保持原值不动）。
    bool? personalMode = null;
    if (values.TryGetValue("personalMode", out var pm))
    {
        if (pm is not ("true" or "false")) throw new InvalidDataException("personalMode 必须是 true 或 false");
        personalMode = pm == "true";
    }
    string? siteTitle = null;
    if (values.TryGetValue("siteTitle", out var st))
    {
        st = st.Trim();
        if (st.Length > 60) throw new InvalidDataException("站点名称不能超过 60 字符");
        siteTitle = st;
    }
    // 回解联动扩展键：桥地址（空 = 关闭联动）与 AC 自动完成开关（可选键，缺省保持原值不动）。
    string? reviewBridgeUrl = null;
    if (values.TryGetValue("reviewBridgeUrl", out var rb)) reviewBridgeUrl = rb;
    bool? reviewBridgeAutoComplete = null;
    if (values.TryGetValue("reviewBridgeAutoComplete", out var rba))
    {
        if (rba is not ("true" or "false")) throw new InvalidDataException("reviewBridgeAutoComplete 必须是 true 或 false");
        reviewBridgeAutoComplete = rba == "true";
    }
    // CF 抓取回退启动器（可选键，缺省保持原值不动）。
    string? cfScraper = null;
    if (values.TryGetValue("cfScraper", out var cs)) cfScraper = cs;
    ServerSettings.Save(data, path, parallelism, siteTitle, personalMode, reviewBridgeUrl, reviewBridgeAutoComplete, cfScraper); return Results.Ok();
});
app.MapGet("/api/problems", (Store s, HttpContext ctx) =>
{
    bool admin = ctx.Items["acmAdmin"] is true;
    var contests = s.Contests();
    var now = DateTimeOffset.UtcNow;
    var names = s.Users().ToDictionary(u => u.Id, u => u.Name);
    Contest? ContestOf(string problemId) => contests.FirstOrDefault(c => c.ProblemIds.Contains(problemId));
    string LabelOf(string problemId) { var c = ContestOf(problemId); return c == null ? "" : c.Label(c.ProblemIds.IndexOf(problemId), problemId); }
    // CF-style gate: a problem whose contest has not started yet is invisible to contestants.
    bool HiddenByUpcomingContest(string problemId) => contests.Any(c => c.ProblemIds.Contains(problemId) && c.Phase(now) == "upcoming");
    var solvedBy = new Dictionary<string, HashSet<string>>();
    foreach (var sub in s.AllSubmissions())
        if (sub.UserId != null && sub.Status == "AC")
        {
            if (!solvedBy.TryGetValue(sub.ProblemId, out var set)) solvedBy[sub.ProblemId] = set = [];
            set.Add(sub.UserId);
        }
    return s.ProblemSummaries().Where(p => admin || p.Published).Where(p => admin || !HiddenByUpcomingContest(p.Id))
        .Select(p => new { p.Id, p.Title, p.Mode, p.Limits, testCount = p.TestCount, contestTitle = ContestOf(p.Id)?.Title ?? "", contestLabel = LabelOf(p.Id), published = p.Published, p.Rating, p.Tags, authorId = admin ? p.AuthorId : "", authorName = names.GetValueOrDefault(p.AuthorId, ""), solvedBy = solvedBy.TryGetValue(p.Id, out var set) ? set.Count : 0 });
});
app.MapGet("/api/contests", (Store s, HttpContext ctx) =>
{
    bool admin = ctx.Items["acmAdmin"] is true;
    var me = ctx.Items["acmUser"] as User;
    var now = DateTimeOffset.UtcNow;
    var allProblems = s.ProblemSummaries();
    var published = admin ? null : allProblems.Where(p => p.Published).Select(p => p.Id).ToHashSet();
    // 个人模拟赛（mock）是私人练习：不进公共比赛列表，只有创建者（与 admin）可见。
    return s.Contests().Where(c => c.Kind != "mock" || admin || (me != null && c.SetterIds.Contains(me.Id))).Select(c =>
    {
        var ids = published == null ? c.ProblemIds : c.ProblemIds.Where(published.Contains).ToList();
        // problemCount 是真实的已发布题数（未开赛也返回），count 沿用旧语义：未开赛对选手为 0。
        int problemCount = ids.Count;
        if (!admin && c.Phase(now) == "upcoming") ids = []; // 题目开赛后才公布
        // 简介、编号与人员名单的原始编辑态只给管理端；选手端走比赛主页接口拿渲染后的信息。
        return new { c.Id, c.Title, c.Kind, count = ids.Count, problemCount, problemIds = ids, startsAt = c.StartsAt, endsAt = c.EndsAt, rated = c.Rated, settled = c.Settled, phase = c.Phase(now),
            c.FreezeMinutes, c.FreezeRule, hasDescription = c.Description.Length > 0, setterCount = c.SetterIds.Count, testerCount = c.TesterIds.Count,
            description = admin ? c.Description : null, labels = admin ? c.Labels : null, setterIds = admin ? c.SetterIds : null, testerIds = admin ? c.TesterIds : null };
    });
});
// 比赛主页：简介、出题 / 内测人员名单与带编号的题目表。开赛前选手只能看到简介与人员，题目列表为空。
app.MapGet("/api/contests/{id}", (string id, Store s, HttpContext ctx) =>
{
    var contest = s.Contest(id) ?? throw new KeyNotFoundException("比赛不存在");
    bool admin = ctx.Items["acmAdmin"] is true;
    var now = DateTimeOffset.UtcNow; var phase = contest.Phase(now);
    var users = s.Users().ToDictionary(u => u.Id);
    // 只公开姓名：署名是管理员分配的角色，不受排行榜匿名影响，但学号属于受匿名开关保护的信息。
    object Person(string userId) => users.TryGetValue(userId, out var u) ? new { userId = u.Id, name = u.Name } : new { userId, name = "（账号已删除）" };
    var byId = s.ProblemSummaries().ToDictionary(p => p.Id);
    var solvedBy = new Dictionary<string, HashSet<string>>();
    foreach (var sub in s.AllSubmissions())
        if (sub.UserId != null && sub.Status == "AC")
        {
            if (!solvedBy.TryGetValue(sub.ProblemId, out var set)) solvedBy[sub.ProblemId] = set = [];
            set.Add(sub.UserId);
        }
    // 一血（幂等授予）：该场比赛每道题在时间窗内的首个 AC。标识只属于这场比赛——比赛主页问题列表与
    // 比赛内题目页在比赛结束后展示（避免进行中泄露谁已过题）；出了这场比赛不显示。
    foreach (var pid in contest.ProblemIds) HonorsAuto.GrantFirstBlood(s, contest, pid);
    var firstBloods = phase == "finished"
        ? contest.ProblemIds.ToDictionary(pid => pid, pid => HonorsAuto.FirstBlood(s, contest, pid)?.UserId is { } fbUid && users.TryGetValue(fbUid, out var fu) ? fu.Name : "")
        : new Dictionary<string, string>();
    var problems = contest.ProblemIds.Select((pid, index) => (pid, index)).Where(x => byId.ContainsKey(x.pid) && (admin || byId[x.pid].Published))
        .Select(x => { var p = byId[x.pid]; return new { problemId = p.Id, label = contest.Label(x.index, p.Id), p.Title, mode = p.Mode.ToString(), p.Rating, p.Published, authorName = users.TryGetValue(p.AuthorId, out var author) ? author.Name : "", solvedBy = solvedBy.TryGetValue(p.Id, out var set) ? set.Count : 0, firstBlood = firstBloods.TryGetValue(p.Id, out var fbName) && fbName.Length > 0 ? new { name = fbName } : null }; }).ToList();
    int problemCount = problems.Count;
    if (!admin && phase == "upcoming") problems.Clear();
    bool frozen = Standings.FrozenNow(contest, now);
    return new { contest.Id, contest.Title, contest.Kind, contest.Description, startsAt = contest.StartsAt, endsAt = contest.EndsAt, rated = contest.Rated, settled = contest.Settled, phase, problemCount,
        contest.FreezeMinutes, frozen, setters = contest.SetterIds.Select(Person).ToList(), testers = contest.TesterIds.Select(Person).ToList(), problems };
});
// 比赛排行榜（ICPC 赛制）：进行中实时更新；已结束的 rated 比赛在首次访问时结算校内 rating。
app.MapGet("/api/contests/{id}/standings", (string id, Store s, HttpContext ctx) =>
{
    var contest = s.Contest(id) ?? throw new KeyNotFoundException("比赛不存在");
    bool admin = ctx.Items["acmAdmin"] is true;
    var now = DateTimeOffset.UtcNow;
    if (!admin && contest.Phase(now) == "upcoming") throw new InvalidDataException("比赛尚未开始，排行榜将在开赛后开放");
    // 个人模拟赛（赛后总结制）：进行中不对任何人开放排行榜（admin 例外观战），结束后出总结。
    if (!admin && contest.Kind == "mock" && contest.Phase(now) == "running") throw new InvalidDataException("模拟赛进行中不开放排行榜，结束后出赛后总结");
    Standings.SettleIfDue(contest, s);
    contest = s.Contest(id) ?? throw new KeyNotFoundException("比赛不存在");
    var allProblems = s.ProblemSummaries();
    var byId = allProblems.ToDictionary(p => p.Id);
    // 未发布的题目不出现在选手榜单里：标题与难度在题库/主页都不可见，这里同样不可见。
    if (!admin)
    {
        var visible = contest.ProblemIds.Where(pid => byId.ContainsKey(pid) && byId[pid].Published).ToList();
        if (visible.Count != contest.ProblemIds.Count) contest = contest with { ProblemIds = visible };
    }
    // 封榜：进行中且开启 FreezeMinutes 时，选手视图按冻结时刻切分提交——本人格子显示真实判定，他人冻结「?」；管理端始终实时。
    var me = (ctx.Items["acmUser"] as User)?.Id;
    bool frozen = !admin && Standings.FrozenNow(contest, now);
    DateTimeOffset? cutoff = frozen && contest.EndsAt != null ? contest.EndsAt.Value.AddMinutes(-contest.FreezeMinutes) : null;
    var response = Standings.Build(contest, allProblems, s.Users(), s.AllSubmissions(), cutoff, me);
    // 滚榜数据源：已结束的封榜赛附带揭榜前公开榜（viewer=null 的冻结视图排名）。
    List<StandingsRow>? frozenRows = contest.FreezeMinutes > 0 && contest.EndsAt != null && contest.Phase(now) == "finished"
        ? Standings.Build(contest, allProblems, s.Users(), s.AllSubmissions(), contest.EndsAt.Value.AddMinutes(-contest.FreezeMinutes)).Rows
        : null;
    // 荣誉自动规则（幂等）：内测参与勋章/贡献值、年度勋章（正/月/娱乐各 ≥1 有效 AC 的自然年）。
    if (me != null)
    {
        HonorsAuto.GrantTrainingParticipation(s, contest, me);
        HonorsAuto.GrantYearMedal(s, me, now.Year);
    }
    // AK 勋章（幂等）：已结算的 rated 比赛，全 AC（通过数 = 题目数）的选手自动授予。
    if (contest.Rated && contest.Settled && response.Problems.Count > 0)
        foreach (var row in response.Rows.Where(r => r.Solved == response.Problems.Count))
            HonorsAuto.GrantAk(s, contest, row.UserId);
    // 一血（幂等）：该场比赛每道题在时间窗内的首个 AC，按「比赛 × 题目」作用域授予。
    foreach (var pid in contest.ProblemIds) HonorsAuto.GrantFirstBlood(s, contest, pid);
    // CCPC 封榜规则（选手进行中视图）：题号逐步揭晓——某题「窗口内 AC ≥ 50 人或 ≥ 20% 参赛选手做出」即揭晓；
    // 封榜（结束前 60 分钟）后显示所有题号（判定仍冻结隐藏）；管理端与已结束比赛始终完整题号。
    // 未揭晓阶段列顺序按比赛稳定打乱，避免选手按位置反推题号；cells 同步重排保持行列对齐。
    List<StandingsProblem> displayProblems = response.Problems;
    int[]? columnOrder = null;
    if (!admin && contest.FreezeRule == "ccpc" && contest.Phase(now) == "running" && response.Problems.Count > 0)
    {
        var (winFrom, winTo) = contest.Window();
        var windowSubs = s.AllSubmissions().Where(x => x.UserId != null && x.CreatedAt >= winFrom && x.CreatedAt <= winTo && contest.ProblemIds.Contains(x.ProblemId)).ToList();
        int participants = windowSubs.Select(x => x.UserId!).Distinct().Count();
        var acByProblem = windowSubs.Where(x => x.Status == "AC").GroupBy(x => x.ProblemId).ToDictionary(g => g.Key, g => g.Select(x => x.UserId!).Distinct().Count());
        bool allRevealed = frozen; // 封榜后显示所有题号
        var revealed = response.Problems.ToDictionary(p => p.ProblemId, p => allRevealed
            || (acByProblem.TryGetValue(p.ProblemId, out var ac) && (ac >= 50 || ac * 5 >= participants)));
        columnOrder = Enumerable.Range(0, response.Problems.Count).OrderBy(i => StableHash(response.Problems[i].ProblemId + ":" + contest.Id)).ToArray();
        displayProblems = columnOrder.Select(k => revealed[response.Problems[k].ProblemId]
            ? response.Problems[k]
            : new StandingsProblem(response.Problems[k].ProblemId, "?", "未揭晓", 0)).ToList();
    }
    // 已结算的比赛附带每个选手本场的 rating 变化（从 rating 历史回查）。
    var deltas = contest.Rated && contest.Settled
        ? response.Rows.ToDictionary(r => r.UserId, r => s.Ratings(r.UserId).LastOrDefault(e => e.ContestId == contest.Id))
        : [];
    // 排行榜行附带荣誉标识：勋章墙（图标/颜色）、展示头衔 chip、本场小丑标记（娱乐赛处罚）。
    var honorDefs = s.HonorDefs();
    var clownDefId = honorDefs.FirstOrDefault(h => h.Name == "小丑")?.Id;
    var defsById = honorDefs.ToDictionary(h => h.Id);
    var usersById = s.Users().ToDictionary(u => u.Id);
    var honorsByUser = s.AllUserHonors().GroupBy(uh => uh.UserId).ToDictionary(g => g.Key, g => g.ToList());
    return new { response.ContestId, response.Title, contest.Kind, response.Phase, response.Rated, response.Settled, response.StartsAt, response.EndsAt, contest.FreezeRule, problems = displayProblems, contest.FreezeMinutes, frozen, frozenRows, rows = response.Rows.Select(r =>
    {
        var rowUser = usersById.GetValueOrDefault(r.UserId);
        var rowHonors = honorsByUser.GetValueOrDefault(r.UserId) ?? [];
        var titleName = rowUser?.DisplayedTitle ?? "";
        var titleDef = titleName.Length > 0 ? defsById.Values.FirstOrDefault(h => h.Type == "title" && h.Name == titleName) : null;
        var cells = columnOrder == null ? r.Cells : columnOrder.Select(k => r.Cells[k]).ToList();
        return new { r.Rank, r.UserId, r.Name, r.StudentId, r.Anonymous, r.Solved, r.Penalty, r.LastAcAt, cells, delta = deltas.TryGetValue(r.UserId, out var e) ? e?.Delta : null,
            medals = rowHonors.Where(uh => defsById.TryGetValue(uh.HonorId, out var md) && md.Type == "medal").Select(uh => new { name = defsById[uh.HonorId].Name, icon = defsById[uh.HonorId].Icon, color = defsById[uh.HonorId].Color }),
            title = titleName.Length == 0 ? null : new { name = titleName, icon = titleDef?.Icon ?? "", color = titleDef?.Color ?? "#5b6472" },
            clown = clownDefId != null && rowHonors.Any(uh => uh.HonorId == clownDefId && uh.ContestId == contest.Id) };
    }) };
});
// CCPC 揭晓阈值：单题 AC ≥ 50 人，或 AC 数达到参赛选手的 20%（ac*5 ≥ participants）。
static int StableHash(string text) { unchecked { int h = 0; foreach (var ch in text) h = h * 31 + ch; return h; } }
app.MapPost("/api/contests", (Contest c, Store s) => { c.Settled = false; return s.SaveContest(c, true, enforceMembership: true); });
// 结算标记由服务端持有：编辑比赛不会把已结算的 rated 比赛重新置为未结算（否则会二次结算 rating）。
app.MapPut("/api/contests/{id}", (string id, Contest c, Store s) => { c.Id = id; c.Settled = (s.Contest(id) ?? throw new KeyNotFoundException("比赛不存在")).Settled; return s.SaveContest(c, false, enforceMembership: true); });
app.MapDelete("/api/contests/{id}", (string id, Store s) => s.DeleteContest(id) ? Results.NoContent() : Results.NotFound());
app.MapGet("/api/problems/{id}", (string id, Store s, HttpContext ctx) =>
{
    var p = s.Problem(id) ?? throw new KeyNotFoundException("题目不存在");
    var contests = s.Contests(); var contest = contests.FirstOrDefault(c => c.ProblemIds.Contains(id));
    if (ctx.Items["acmAdmin"] is not true && (!p.Published || contests.Any(c => c.ProblemIds.Contains(id) && c.Phase(DateTimeOffset.UtcNow) == "upcoming"))) throw new KeyNotFoundException("题目不存在");
    // 题解可见性：手动公开，或所属比赛已结束（含未入赛但手动公开的题）。
    bool editorialVisible = ctx.Items["acmAdmin"] is true || p.EditorialPublic || (contest != null && contest.Phase(DateTimeOffset.UtcNow) == "finished");
    // 一血不属于全局题目页：它只在该场比赛内展示（见 /api/contests/{id}）。
    return ctx.Items["acmAdmin"] is true
        ? p
        : PublicViews.Problem(p, s.Users().FirstOrDefault(u => u.Id == p.AuthorId)?.Name ?? "", contest == null ? "" : contest.Label(contest.ProblemIds.IndexOf(id), id), contest?.Title ?? "", editorialVisible ? p.Editorial : "");
});
app.MapPost("/api/problems", (Problem p, Store s) => s.Save(p, true));
app.MapPut("/api/problems/{id}", (string id, Problem p, Store s) => { p.Id = id; return s.Save(p, false); });
app.MapDelete("/api/problems/{id}", (string id, Store s) => s.Delete(id) ? Results.NoContent() : Results.NotFound());
app.MapGet("/api/problems/{id}/export", (string id, Store s) => Results.File(Packages.Export(s.Problem(id) ?? throw new KeyNotFoundException("题目不存在")), "application/zip", "problem-" + id + ".zip"));
app.MapPost("/api/packages/preview", async (HttpRequest req, CancellationToken ct) =>
{
    var form = await req.ReadFormAsync(ct); var file = form.Files.GetFile("file") ?? throw new InvalidDataException("请选择 ZIP");
    if (file.Length > Packages.MaxBytes) throw new InvalidDataException("题目包超过 64 MiB");
    await using var stream = file.OpenReadStream(); var imported = await Packages.ImportDetailed(stream, file.FileName, null, ct);
    // 预览即 Problem 本体，附带识别出的题包格式供管理端提示（创建时该字段会被忽略）。
    var preview = System.Text.Json.Nodes.JsonNode.Parse(Json.Write(imported.Problem))!; preview["packageFormat"] = imported.Format;
    return Results.Content(preview.ToJsonString(Json.Options), "application/json; charset=utf-8");
});
// 把外部数据 zip 解析成测试点列表，供「测试数据」面板批量载入（mode 为当前题目类型，可省略）。
app.MapPost("/api/packages/tests", async (HttpRequest req, CancellationToken ct) =>
{
    var form = await req.ReadFormAsync(ct); var file = form.Files.GetFile("file") ?? throw new InvalidDataException("请选择 ZIP");
    if (file.Length > Packages.MaxBytes) throw new InvalidDataException("题目包超过 64 MiB");
    // TryParse 对 "42" 这类数字串也返回 true，必须再用 IsDefined 卡住，否则未定义枚举会绕过答案校验。
    JudgeMode? mode = Enum.TryParse<JudgeMode>(form["mode"], true, out var hint) && Enum.IsDefined(hint) ? hint : null;
    await using var stream = file.OpenReadStream(); return await Packages.ImportTests(stream, file.FileName, mode, ct);
});
// 多题赛包预览：按顶层单题文件夹分组逐题解析，返回 [{problem, packageFormat}]；单题包返回长度 1。
app.MapPost("/api/packages/preview-multi", async (HttpRequest req, CancellationToken ct) =>
{
    var form = await req.ReadFormAsync(ct); var file = form.Files.GetFile("file") ?? throw new InvalidDataException("请选择 ZIP");
    if (file.Length > Packages.MaxBytes) throw new InvalidDataException("题目包超过 64 MiB");
    await using var stream = file.OpenReadStream();
    var imported = await Packages.ImportMulti(stream, file.FileName, null, ct);
    return Results.Content(System.Text.Json.Nodes.JsonNode.Parse(Json.Write(imported.Select(r => new { problem = r.Problem, packageFormat = r.Format })))!.ToJsonString(Json.Options), "application/json; charset=utf-8");
});
// 抓取 Codeforces 题目：题面 + 官方样例（样例即测试点）。query 支持「2280B」简写或完整题目 URL；
// 用户输入只用于提取题号，请求地址恒为 codeforces.com 规范化 URL（ACM_CF_PAGE 供测试打桩覆盖）。
app.MapPost("/api/packages/codeforces", async (CfScrapeBody body, CancellationToken ct) =>
{
    var p = await CodeforcesScrape.ScrapeAsync(body.Query ?? "", ct, data);
    var preview = System.Text.Json.Nodes.JsonNode.Parse(Json.Write(p))!; preview["packageFormat"] = "cf";
    return Results.Content(preview.ToJsonString(Json.Options), "application/json; charset=utf-8");
});
// —— 比赛公告与提问 ——
app.MapGet("/api/contests/{id}/clarifications", (string id, Store s, HttpContext ctx) =>
{
    var contest = s.Contest(id) ?? throw new KeyNotFoundException("比赛不存在");
    bool admin = ctx.Items["acmAdmin"] is true;
    var me = (ctx.Items["acmUser"] as User)?.Id;
    var names = s.Users().ToDictionary(u => u.Id, u => u.Name);
    // 官方身份动态判定：仅本场出题/内测名单成员（公告 UserId=null 由管理员发布，天然官方）。
    // 名单变动即时生效；不在本场名单中的发言一律普通样式。
    bool Staff(string? uid) => uid != null && (contest.SetterIds.Contains(uid) || contest.TesterIds.Contains(uid));
    return s.Clarifications(id)
        .Where(c => admin || c.Public || (c.UserId != null && c.UserId == me))
        .Select(c => new
        {
            c.Id, contestId = c.ContestId, c.ProblemId, userId = admin ? c.UserId : null,
            asker = c.UserId == null ? "（公告）" : names.GetValueOrDefault(c.UserId, "（账号已删除）"),
            c.Question, c.Answer, c.Public, c.Kind, c.CreatedAt, c.AnsweredAt, isAnnouncement = c.UserId == null,
            official = c.UserId == null || Staff(c.UserId),
            // 评论：公开内容，姓名对所有人可见；userId 下发用于「本人可删自己的评论」；官方身份同样动态判定。
            comments = c.Comments.Select(m => new { m.Id, m.ParentId, m.UserId, userName = names.GetValueOrDefault(m.UserId, "（账号已删除）"), m.Content, m.CreatedAt, official = Staff(m.UserId) }),
        });
});
app.MapPost("/api/contests/{id}/clarifications", (string id, ClarifyBody body, Store s, HttpContext ctx) =>
{
    var contest = s.Contest(id) ?? throw new KeyNotFoundException("比赛不存在");
    var me = (ctx.Items["acmUser"] as User) ?? throw new InvalidDataException("请先登录");
    var now = DateTimeOffset.UtcNow;
    var admin = ctx.Items["acmAdmin"] is true;
    // 讨论版：开赛前/结束后自由发言；赛时锁定（防讨论泄露题解），引导走问题反馈渠道。
    if (body.Kind == "discussion")
    {
        if (contest.Phase(now) == "running") throw new InvalidDataException("比赛进行中讨论版已锁定，请通过问题反馈提问");
        if (string.IsNullOrWhiteSpace(body.Question) || body.Question.Length > 2000) throw new InvalidDataException("请填写不超过 2000 字符的内容");
        bool official = admin || contest.SetterIds.Contains(me.Id) || contest.TesterIds.Contains(me.Id);
        return Results.Json(s.AddClarification(new Clarification { ContestId = id, UserId = me.Id, Question = body.Question.Trim(), Public = true, Kind = "discussion", Official = official }));
    }
    // 问题反馈（现状）：赛时向管理员提问，回复公开后所有人可见。
    if (!admin && contest.Phase(now) is not ("running" or "open")) throw new InvalidDataException("比赛进行中才能提问");
    if (string.IsNullOrWhiteSpace(body.Question) || body.Question.Length > 2000) throw new InvalidDataException("请填写不超过 2000 字符的问题");
    if (body.ProblemId != null && !contest.ProblemIds.Contains(body.ProblemId)) throw new InvalidDataException("提问关联的题目不在本场比赛中");
    return Results.Json(s.AddClarification(new Clarification { ContestId = id, UserId = me.Id, ProblemId = body.ProblemId, Question = body.Question.Trim(), Public = false }));
});
app.MapPost("/api/contests/{id}/announcements", (string id, ClarifyBody body, Store s, HttpContext ctx) =>
{
    if (ctx.Items["acmAdmin"] is not true) return Results.Unauthorized();
    if (s.Contest(id) == null) throw new KeyNotFoundException("比赛不存在");
    if (string.IsNullOrWhiteSpace(body.Question) || body.Question.Length > 2000) throw new InvalidDataException("公告内容不能超过 2000 字符");
    var c = new Clarification { ContestId = id, UserId = null, ProblemId = null, Question = body.Question.Trim(), Public = true };
    return Results.Json(s.AddClarification(c));
});
app.MapPut("/api/clarifications/{id}", (string id, ClarifyBody body, Store s, HttpContext ctx) =>
{
    var admin = ctx.Items["acmAdmin"] is true;
    var adminUid = (ctx.Items["acmUser"] as User)?.Id ?? "";
    if (!admin) return Results.Unauthorized();
    var c = s.Clarification(id) ?? throw new KeyNotFoundException("公告或提问不存在");
    if (body.Answer != null)
    {
        if (body.Answer.Length > 2000) throw new InvalidDataException("回答不能超过 2000 字符");
        c = c with { Answer = body.Answer.Trim(), AnsweredAt = body.Answer.Trim().Length == 0 ? null : DateTimeOffset.UtcNow, Public = body.Public ?? c.Public };
        // 消息通知：问题反馈的提问者 / 讨论帖作者收到官方回复提醒。
        if (c.Answer.Length > 0 && c.UserId != null)
            Notify(s, c.UserId, "answer", c.Kind == "discussion" ? "管理员回复了你的讨论帖" : "你的提问有了新回复", c.Answer, c.ContestId, actorId: adminUid);
    }
    else if (body.Public != null) c = c with { Public = body.Public.Value };
    s.SaveClarification(c); return Results.Json(c);
});
app.MapDelete("/api/clarifications/{id}", (string id, Store s, HttpContext ctx) =>
    ctx.Items["acmAdmin"] is true && s.DeleteClarification(id) ? Results.NoContent() : Results.NotFound());
// —— 讨论帖评论：登录选手可评论讨论帖与公告（赛时锁定，与发帖同规）；作者本人或管理员可删除。 ——
app.MapPost("/api/clarifications/{id}/comments", (string id, ClarifyBody body, Store s, HttpContext ctx) =>
{
    var me = (ctx.Items["acmUser"] as User) ?? throw new InvalidDataException("请先登录");
    var c = s.Clarification(id) ?? throw new KeyNotFoundException("帖子不存在");
    if (c.Kind != "discussion" && c.UserId != null) throw new InvalidDataException("只有讨论帖可以评论");
    var contest = s.Contest(c.ContestId) ?? throw new KeyNotFoundException("比赛不存在");
    if (contest.Phase(DateTimeOffset.UtcNow) == "running") throw new InvalidDataException("比赛进行中讨论版已锁定，无法评论");
    if (string.IsNullOrWhiteSpace(body.Question) || body.Question.Length > 1000) throw new InvalidDataException("请填写不超过 1000 字符的评论");
    // 层级回复（CF 式）：ParentId 指向本帖已有的评论；缺失或不存在按顶层处理。
    var parentId = (body.ParentId ?? "").Trim();
    if (parentId.Length > 0 && c.Comments.All(m => m.Id != parentId)) parentId = "";
    var comment = new ClarificationComment { Id = Guid.NewGuid().ToString("N"), ParentId = parentId, UserId = me.Id, Content = body.Question.Trim() };
    c.Comments.Add(comment);
    s.SaveClarification(c);
    // 消息通知：帖子作者 + 被回复评论的作者（排除自己，避免自评论自通知）。
    var names = s.Users().ToDictionary(u => u.Id, u => u.Name);
    var actor = names.GetValueOrDefault(me.Id, "有人");
    Notify(s, c.UserId ?? "", "comment", actor + " 评论了你的讨论帖", body.Question.Trim(), c.ContestId, actorId: me.Id);
    if (parentId.Length > 0)
    {
        var parentAuthor = c.Comments.FirstOrDefault(m => m.Id == parentId)?.UserId ?? "";
        Notify(s, parentAuthor, "reply", actor + " 回复了你的评论", body.Question.Trim(), c.ContestId, actorId: me.Id);
    }
    return Results.Json(new { id = comment.Id, parentId = comment.ParentId, comments = c.Comments.Count });
});
app.MapDelete("/api/clarifications/{id}/comments/{commentId}", (string id, string commentId, Store s, HttpContext ctx) =>
{
    var me = (ctx.Items["acmUser"] as User) ?? throw new InvalidDataException("请先登录");
    var c = s.Clarification(id) ?? throw new KeyNotFoundException("帖子不存在");
    var comment = c.Comments.FirstOrDefault(m => m.Id == commentId) ?? throw new KeyNotFoundException("评论不存在");
    if (ctx.Items["acmAdmin"] is not true && comment.UserId != me.Id) return Results.StatusCode(StatusCodes.Status403Forbidden);
    c.Comments.RemoveAll(m => m.Id == commentId);
    s.SaveClarification(c);
    return Results.NoContent();
});
// —— 站内消息：登录用户的收件箱（最新 50 条 + 未读数）与标记已读 ——
app.MapGet("/api/notifications/me", (Store s, HttpContext ctx) =>
{
    var me = (ctx.Items["acmUser"] as User)?.Id ?? throw new InvalidDataException("请先登录");
    return new { items = s.Notifications(me), unread = s.UnreadCount(me) };
});
app.MapPost("/api/notifications/read", (ReadNotificationsBody body, Store s, HttpContext ctx) =>
{
    var me = (ctx.Items["acmUser"] as User)?.Id ?? throw new InvalidDataException("请先登录");
    s.MarkNotificationsRead(me, body.Ids);
    return Results.Json(new { unread = s.UnreadCount(me) });
});
// 事件写入的统一入口：收件人去本人、无正文即跳过。
static void Notify(Store s, string userId, string type, string title, string body, string? contestId = null, string? actorId = null)
{
    if (userId.Length == 0 || userId == actorId) return;
    s.AddNotification(new Notification { UserId = userId, Type = type, Title = title, Body = body, ContestId = contestId });
}
// —— 荣誉目录（HonorDef）CRUD：管理员定制勋章/头衔 ——
app.MapGet("/api/honors", (Store s) => s.HonorDefs());
app.MapPost("/api/honors", (HonorDef def, Store s) => s.SaveHonorDef(def with { Id = "" }, true));
app.MapPut("/api/honors/{id}", (string id, HonorDef def, Store s) => { def.Id = id; return s.SaveHonorDef(def, false); });
app.MapDelete("/api/honors/{id}", (string id, Store s) => s.DeleteHonorDef(id) ? Results.NoContent() : Results.NotFound());
// —— 授予 / 撤销 ——
app.MapPost("/api/honors/grant", (GrantBody body, Store s) =>
{
    var def = s.HonorDefById(body.HonorId) ?? throw new KeyNotFoundException("荣誉不存在");
    var user = s.User(body.UserId) ?? throw new KeyNotFoundException("用户不存在");
    if (def.Type == "title" && user.DisplayedTitle.Length == 0) user.DisplayedTitle = def.Name;
    var uh = s.SaveUserHonor(new UserHonor { UserId = user.Id, HonorId = def.Id, ContestId = body.ContestId }, true);
    s.SaveUser(user, false);
    // 消息通知：手动授予勋章/头衔也提醒本人。
    Notify(s, user.Id, "honor", $"{(def.Type == "medal" ? "获得勋章" : "获得头衔")}：{def.Icon} {def.Name}", def.Description);
    return Results.Json(uh);
});
app.MapDelete("/api/userHonors/{id}", (string id, Store s) => s.DeleteUserHonor(id) ? Results.NoContent() : Results.NotFound());
// —— 展示头衔与贡献值（管理员） ——
app.MapPut("/api/users/{id}/title", (string id, TitleBody body, Store s) =>
{
    var user = s.User(id) ?? throw new KeyNotFoundException("用户不存在");
    user.DisplayedTitle = (body.Title ?? "").Trim();
    if (user.DisplayedTitle.Length > 40) throw new InvalidDataException("头衔不能超过 40 字符");
    s.SaveUser(user, false);
    return Results.Json(new { title = user.DisplayedTitle });
});
app.MapPost("/api/users/{id}/contribution", (string id, ContributionBody body, Store s) =>
{
    var user = s.User(id) ?? throw new KeyNotFoundException("用户不存在");
    var total = s.AddContribution(id, body.Delta);
    return Results.Json(new { contribution = total });
});
// —— 代码查重（管理员）：按题目对真实用户提交两两比对 ——
app.MapPost("/api/problems/{id}/plagiarism", async (string id, PlagiarismBody? body, Store s, CancellationToken ct) =>
{
    var pid = id;
    if (s.Problem(pid) == null) throw new KeyNotFoundException("题目不存在");
    double threshold = body?.Threshold is > 0 and < 1 ? body.Threshold.Value : 0.85;
    var subs = s.AllSubmissions().Where(x => x.ProblemId == pid && x.UserId != null && x.Status is "AC" or "WA").ToList();
    var pairs = new List<(string UserId, string SubId, string Source)>();
    foreach (var sub in subs)
    {
        var srcFile = Path.Combine(s.SubmissionDir(sub.Id), "source.cpp");
        if (!File.Exists(srcFile)) continue;
        pairs.Add((sub.UserId!, sub.Id, await File.ReadAllTextAsync(srcFile, ct)));
    }
    var report = Plagiarism.FindPairs(pairs, threshold);
    var names = s.Users().ToDictionary(u => u.Id, u => u.Name);
    return Results.Ok(new { threshold, pairs = report.Select(r => new {
        userA = new { userId = r.Item1, name = names.GetValueOrDefault(r.Item1, ""), submissionId = r.Item2 },
        userB = new { userId = r.Item3, name = names.GetValueOrDefault(r.Item3, ""), submissionId = r.Item4 },
        similarity = r.Item5,
    }) });
});
// —— 警告与处罚（管理员）：warn 警告 / rating 处罚 / clown 小丑头衔 ——
app.MapGet("/api/users/{id}/sanctions", (string id, Store s) => s.Sanctions(id));
// 撤销处罚记录（管理员误操作 / 申诉通过）。rating 与小丑头衔的数值副作用不自动回滚，需另行调整。
app.MapDelete("/api/sanctions/{id}", (string id, Store s) => s.DeleteSanction(id) ? Results.NoContent() : Results.NotFound());
// 用户荣誉墙：管理员可查任意用户（管理端用户行），字段含目录图标/颜色。
app.MapGet("/api/users/{id}/honors", (string id, Store s) =>
{
    var defs = s.HonorDefs().ToDictionary(h => h.Id);
    return s.UserHonors(id).Select(uh => HonorRow(uh, defs));
});
app.MapPost("/api/sanctions", (SanctionBody body, Store s, JudgeQueue queue) =>
{
    var user = s.User(body.UserId) ?? throw new KeyNotFoundException("用户不存在");
    var kind = body.Kind ?? throw new InvalidDataException("缺少处罚类型");
    var contest = body.ContestId != null ? s.Contest(body.ContestId) : null;
    var sanction = new Sanction { UserId = body.UserId, Kind = kind, Reason = body.Reason ?? "", ContestId = body.ContestId };
    switch (kind)
    {
        case "warn": break;
        case "clown":
            if (contest == null || contest.Kind != "fun") throw new InvalidDataException("小丑头衔仅适用于娱乐赛作弊");
            var clownDef = s.HonorDefs().FirstOrDefault(h => h.Name == "小丑") ?? s.SaveHonorDef(new HonorDef { Type = "title", Name = "小丑", Icon = "🤡", Color = "#d97a1a", Description = "娱乐赛作弊" }, true);
            s.SaveUserHonor(new UserHonor { UserId = body.UserId, HonorId = clownDef.Id, ContestId = body.ContestId, Source = "auto" }, true);
            break;
        case "rating":
            if (contest == null || !contest.Rated) throw new InvalidDataException("rating 处罚仅适用于 rated 比赛");
            if (contest.Phase(DateTimeOffset.UtcNow) != "finished") throw new InvalidDataException("比赛须已结束才能执行 rating 处罚");
            var deltaEntry = s.Ratings(body.UserId).LastOrDefault(e => e.ContestId == contest.Id);
            var gained = deltaEntry?.Delta ?? 0;
            var deduction = (gained > 0 ? gained : 0) + 200;
            var penaltyUser = s.User(body.UserId) ?? throw new KeyNotFoundException("用户不存在");
            var newRating = Math.Max(100, (penaltyUser.SiteRating ?? 1500) - deduction);
            penaltyUser.SiteRating = newRating;
            s.SaveUser(penaltyUser, false);
            s.AddRating(body.UserId, new RatingEntry(contest.Id, contest.Title, newRating, -deduction, DateTimeOffset.UtcNow));
            sanction.RatingDelta = -deduction;
            break;
        default: throw new InvalidDataException("未知处罚类型");
    }
    s.AddSanction(sanction with { Reason = body.Reason ?? "" });
    // 消息通知：被处罚人收到处罚提醒。
    var sanctionText = kind switch
    {
        "warn" => "警告：" + (body.Reason ?? ""),
        "clown" => "娱乐赛作弊处罚：已授予 🤡小丑头衔",
        _ => sanction.RatingDelta is { } d ? $"rating 处罚：本场共扣 {-d} 分" : "rating 处罚",
    };
    Notify(s, body.UserId, "sanction", sanctionText, body.Reason ?? "", body.ContestId);
    return Results.Json(sanction);
});

// —— 活动中心：每日一题 + 打卡日历 + 里程碑进度 + 荣誉目录（一次取全；读时幂等授予，与 standings 先例一致） ——
app.MapGet("/api/activities", (Store s, HttpContext ctx) =>
{
    var u = ctx.Items["acmUser"] as User;
    var now = DateTimeOffset.UtcNow;
    var today = now.UtcDateTime.Date.ToString("yyyy-MM-dd");
    var daily = HonorsAuto.ResolveDaily(s, today);
    var problem = s.Problem(daily.ProblemId);
    var myRows = u == null ? [] : s.QuerySubmissions(userId: u.Id, limit: null);
    string myStatus = "";
    if (u != null)
    {
        if (myRows.Any(x => x.ProblemId == daily.ProblemId && x.Status == "AC")) myStatus = "AC";
        else if (myRows.Any(x => x.ProblemId == daily.ProblemId && x.CreatedAt.UtcDateTime.Date == now.UtcDateTime.Date)) myStatus = "attempted";
    }
    var activeDays = Enumerable.Range(0, 30).Select(offset =>
    {
        var day = now.UtcDateTime.Date.AddDays(-offset);
        var dailyRows = myRows.Where(x => x.CreatedAt.UtcDateTime.Date == day).ToList();
        return new { date = day.ToString("yyyy-MM-dd"), submissions = dailyRows.Count, accepted = dailyRows.Count(x => x.Status == "AC") };
    });
    if (u != null) { HonorsAuto.GrantStreakMedals(s, u.Id); HonorsAuto.GrantMilestones(s, u.Id); ReviewAuto.Sync(s, u.Id); }
    var streak = u == null ? 0 : HonorsAuto.ComputeStreak(myRows.Select(x => x.CreatedAt), DateOnly.FromDateTime(now.UtcDateTime.Date));
    int solved = u == null ? 0 : HonorsAuto.SolvedProblemCount(s, u.Id);
    var myHonors = u == null ? [] : s.UserHonors(u.Id);
    var defs = s.HonorDefs();
    return new
    {
        daily = problem == null ? null : new { date = today, problemId = daily.ProblemId, title = problem.Title, rating = problem.Rating, mode = problem.Mode.ToString(), manual = daily.Source == "manual", myStatus },
        streak,
        activeDays,
        milestones = HonorsAuto.Milestones.Select(m => new { name = m.Name, target = m.Target, icon = m.Icon, color = m.Color, current = solved, earned = solved >= m.Target }),
        catalog = defs.Select(d => new { d.Id, d.Type, d.Name, d.Icon, d.Color, d.Description, earned = myHonors.Any(h => h.HonorId == d.Id), earnedCount = myHonors.Count(h => h.HonorId == d.Id) }),
    };
});
// —— 每日一题管理（admin）：手动指定某天的挑战题；problemId 留空 = 清除该日记录，回退自动轮换 ——
app.MapGet("/api/daily", (Store s, string? date) =>
{
    var resolved = HonorsAuto.ResolveDaily(s, (date ?? "").Trim().Length == 0 ? DateTimeOffset.UtcNow.UtcDateTime.Date.ToString("yyyy-MM-dd") : date!.Trim());
    var p = s.Problem(resolved.ProblemId);
    return Results.Json(new { date = resolved.Date, problemId = resolved.ProblemId, title = p?.Title ?? "（题目已删除）", manual = resolved.Source == "manual" });
});
app.MapPut("/api/daily", (DailyBody body, Store s) =>
{
    var date = (body.Date ?? "").Trim();
    if (date.Length == 0) date = DateTimeOffset.UtcNow.UtcDateTime.Date.ToString("yyyy-MM-dd");
    if (!System.Text.RegularExpressions.Regex.IsMatch(date, @"^\d{4}-\d{2}-\d{2}$")) throw new InvalidDataException("日期格式应为 yyyy-MM-dd");
    if (string.IsNullOrWhiteSpace(body.ProblemId)) { s.DailyDelete(date); return Results.Json(new { date, cleared = true }); }
    var p = s.Problem(body.ProblemId) ?? throw new KeyNotFoundException("题目不存在");
    if (!p.Published) throw new InvalidDataException("每日一题只能指定已发布的题目");
    s.DailySave(new DailyChallenge { Date = date, Id = date, ProblemId = p.Id, Source = "manual" });
    return Results.Json(new { date, problemId = p.Id, title = p.Title, manual = true });
});

// —— 错题本与间隔复习：GET 读路径幂等同步（先例 HonorsAuto / ReviewAuto）；已掌握条目保留为存档 ——
app.MapGet("/api/review", (Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    ReviewAuto.Sync(s, me.Id);
    var now = DateTimeOffset.UtcNow;
    var items = s.ReviewItems(me.Id);
    var problems = s.ProblemSummaries().ToDictionary(p => p.Id);
    object Row(ReviewItem item) => new
    {
        id = item.Id, problemId = item.ProblemId, status = item.Status == "mastered" ? "mastered" : "active",
        title = problems.TryGetValue(item.ProblemId, out var p) ? p.Title : "（题目已删除）",
        rating = problems.TryGetValue(item.ProblemId, out var p2) ? p2.Rating : 0,
        nextDueAt = item.NextDueAt, stageIndex = item.StageIndex, reviewCount = item.ReviewCount,
        lastReviewedAt = item.LastReviewedAt, lastResult = item.LastResult, due = item.NextDueAt <= now,
        reasons = item.Reasons,
        masteredAt = item.Status == "mastered" ? (DateTimeOffset?)item.MasteredAt : null,
        log = item.Log.Take(10).Select(l => new { at = l.At, result = l.Result, stage = l.Stage }),
    };
    var active = items.Where(ReviewAuto.IsActive).ToList();
    var mastered = items.Where(i => !ReviewAuto.IsActive(i)).OrderByDescending(i => i.MasteredAt).Take(20).ToList();
    // 建议加入：有提交、从未 AC、不在本本的已发布题；按尝试次数加权（错得越多越该进本），同级按难度升序。
    var inBook = items.Select(i => i.ProblemId).ToHashSet();
    var rows = s.QuerySubmissions(userId: me.Id, limit: null);
    var solvedIds = rows.Where(x => x.Status == "AC").Select(x => x.ProblemId).ToHashSet();
    var attemptsByProblem = rows.GroupBy(x => x.ProblemId).ToDictionary(g => g.Key, g => g.Count());
    var lastByProblem = new Dictionary<string, Submission>();
    foreach (var row in rows) if (!lastByProblem.ContainsKey(row.ProblemId)) lastByProblem[row.ProblemId] = row;
    var suggestions = lastByProblem.Values
        .Where(x => !solvedIds.Contains(x.ProblemId) && !inBook.Contains(x.ProblemId))
        .Where(x => problems.TryGetValue(x.ProblemId, out var p) && p.Published)
        .OrderByDescending(x => attemptsByProblem.GetValueOrDefault(x.ProblemId)).ThenBy(x => problems[x.ProblemId].Rating).Take(50)
        .Select(x => new { problemId = x.ProblemId, title = problems[x.ProblemId].Title, rating = problems[x.ProblemId].Rating, attempts = attemptsByProblem.GetValueOrDefault(x.ProblemId), lastStatus = x.Status });
    // 复习成效：阶段漏斗（在学条目分布）与各阶段 AC 率（全部复习历史聚合）。
    var stageCounts = new int[ReviewSchedule.IntervalDays.Length];
    foreach (var item in active) if (item.StageIndex < stageCounts.Length) stageCounts[item.StageIndex]++;
    var logAll = items.SelectMany(i => i.Log).ToList();
    var passRateByStage = Enumerable.Range(0, ReviewSchedule.IntervalDays.Length).Select(stage =>
    {
        var at = logAll.Count(l => l.Stage == stage);
        var ac = logAll.Count(l => l.Stage == stage && l.Result == "AC");
        return new { stage, reviews = at, accepted = ac, rate = at == 0 ? 0 : Math.Round(ac * 100.0 / at) };
    });
    return new
    {
        due = active.Where(i => i.NextDueAt <= now).Select(Row),
        upcoming = active.Where(i => i.NextDueAt > now).Select(Row),
        mastered = mastered.Select(Row),
        suggestions,
        errorReasons = ReviewAuto.ErrorReasons,
        stats = new { activeCount = active.Count, masteredCount = items.Count - active.Count, totalReviews = items.Sum(i => i.ReviewCount), stageCounts, passRateByStage, reasonCounts = items.SelectMany(i => i.Reasons).GroupBy(r => r).ToDictionary(g => g.Key, g => g.Count()) },
    };
});
// 加入错题本：已在本内视为「立即到期」；已掌握的重新加入则回到第 0 阶段重走间隔（历史保留）。
// nextDueAt 仅管理端可传（测试/自定义首期）。
app.MapPost("/api/review", (ReviewBody body, Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    var pid = (body.ProblemId ?? "").Trim();
    var p = s.Problem(pid) ?? throw new KeyNotFoundException("题目不存在");
    if (!p.Published && ctx.Items["acmAdmin"] is not true) throw new KeyNotFoundException("题目不存在");
    var now = DateTimeOffset.UtcNow;
    var existing = s.ReviewItemFor(me.Id, pid);
    if (existing != null)
    {
        if (!ReviewAuto.IsActive(existing)) { existing.Status = "active"; existing.StageIndex = 0; existing.MasteredAt = default; existing.NextDueAt = now; }
        else existing.NextDueAt = now;
        if (body.Reasons != null) existing.Reasons = ReviewAuto.CleanReasons(body.Reasons);
        s.SaveReviewItem(existing);
        return Results.Json(existing);
    }
    var item = new ReviewItem { UserId = me.Id, ProblemId = pid, AddedAt = now, NextDueAt = now.AddDays(ReviewSchedule.IntervalDays[0]), Reasons = ReviewAuto.CleanReasons(body.Reasons) };
    if (ctx.Items["acmAdmin"] is true && body.NextDueAt is { } due) item.NextDueAt = due;
    s.SaveReviewItem(item);
    return Results.Json(item);
});
// 手动登记一次复习（AC 推进间隔阶段 / WA 只记结果；无需重新提交评测）。已掌握存档不可登记。
app.MapPost("/api/review/{id}/review", (string id, ReviewResultBody body, Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    var item = s.ReviewItem(id) ?? throw new KeyNotFoundException("复习条目不存在");
    if (item.UserId != me.Id && ctx.Items["acmAdmin"] is not true) return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (!ReviewAuto.IsActive(item)) throw new InvalidDataException("该题已掌握（存档中）；如需重新练习，请从题目页再次加入错题本");
    if (body.Reasons != null) item.Reasons = ReviewAuto.CleanReasons(body.Reasons);
    var result = (body.Result ?? "").Trim().ToUpperInvariant();
    if (result is not ("AC" or "WA")) throw new InvalidDataException("result 必须是 AC 或 WA");
    bool mastered = ReviewAuto.Advance(s, item, result, DateTimeOffset.UtcNow);
    var updated = s.ReviewItem(id);
    return Results.Json(new { mastered, item = updated });
});
// 移出错题本（本人或管理端）。
app.MapDelete("/api/review/{id}", (string id, Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    var item = s.ReviewItem(id) ?? throw new KeyNotFoundException("复习条目不存在");
    if (item.UserId != me.Id && ctx.Items["acmAdmin"] is not true) return Results.StatusCode(StatusCodes.Status403Forbidden);
    return s.DeleteReviewItem(id) ? Results.NoContent() : Results.NotFound();
});

// —— 题目笔记：一人一题一条；清空正文即删除 ——
app.MapGet("/api/problems/{id}/note", (string id, Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    if (s.Problem(id) == null) throw new KeyNotFoundException("题目不存在");
    return Results.Json(s.Note(me.Id, id));
});
app.MapPut("/api/problems/{id}/note", (string id, NoteBody body, Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    if (s.Problem(id) == null) throw new KeyNotFoundException("题目不存在");
    var text = (body.Body ?? "").Trim();
    var existing = s.Note(me.Id, id);
    if (text.Length == 0)
    {
        if (existing != null) s.DeleteNote(existing.Id);
        return Results.NoContent();
    }
    if (text.Length > 50000) throw new InvalidDataException("笔记不能超过 50000 字符");
    var note = existing ?? new Note { UserId = me.Id, ProblemId = id };
    note.Body = text;
    note.UpdatedAt = DateTimeOffset.UtcNow;
    s.SaveNote(note);
    return Results.Json(note);
});
// 全部笔记（最新更新在前），错题本页的「笔记」页签用；AI 周报以 weekly-、模拟赛复盘以 mock- 伪题目 id 存进同一张表。
app.MapGet("/api/notes", (Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    var names = s.ProblemSummaries().ToDictionary(p => p.Id, p => p.Title);
    string TitleOf(string problemId) => problemId.StartsWith("weekly-", StringComparison.Ordinal) ? "训练周报 " + problemId["weekly-".Length..]
        : problemId.StartsWith("mock-", StringComparison.Ordinal) ? "模拟赛复盘" : names.GetValueOrDefault(problemId, "（题目已删除）");
    return s.Notes(me.Id).Select(n => new { n.Id, n.ProblemId, title = TitleOf(n.ProblemId), weekly = n.ProblemId.StartsWith("weekly-", StringComparison.Ordinal), mockReview = n.ProblemId.StartsWith("mock-", StringComparison.Ordinal), n.Body, n.CreatedAt, n.UpdatedAt });
});
// 直接写笔记（AI 周报等非题目笔记的唯一入口；题目笔记仍走 PUT /api/problems/{id}/note）。
app.MapPost("/api/notes", (NewNoteBody body, Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    var pid = (body.ProblemId ?? "").Trim();
    var text = (body.Body ?? "").Trim();
    if (text.Length == 0) throw new InvalidDataException("笔记内容不能为空");
    if (text.Length > 50000) throw new InvalidDataException("笔记不能超过 50000 字符");
    bool weekly = pid.StartsWith("weekly-", StringComparison.Ordinal);
    // mock- 前缀是模拟赛 AI 复盘的伪题目 id（后缀为比赛 id），与题目笔记互不冲突。
    bool pseudo = weekly || pid.StartsWith("mock-", StringComparison.Ordinal);
    if (!pseudo && s.Problem(pid) == null) throw new KeyNotFoundException("题目不存在");
    var existing = s.Note(me.Id, pid);
    var note = existing ?? new Note { UserId = me.Id, ProblemId = pid };
    note.Body = text;
    note.UpdatedAt = DateTimeOffset.UtcNow;
    s.SaveNote(note);
    return Results.Json(note);
});

// —— 题单/收藏夹：个人自建练习清单（归属校验在端点层；题目必须存在） ——
app.MapGet("/api/lists", (Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    return s.Lists(me.Id).Select(ToListRow);
});
app.MapPost("/api/lists", (ListBody body, Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    var list = new ProblemList { UserId = me.Id, Title = (body.Title ?? "").Trim(), Description = (body.Description ?? "").Trim(), ProblemIds = body.ProblemIds ?? [] };
    ValidateListProblems(s, list.ProblemIds);
    s.SaveList(list);
    return Results.Json(ToListRow(list));
});
app.MapPut("/api/lists/{id}", (string id, ListBody body, Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    var list = s.List(id) ?? throw new KeyNotFoundException("题单不存在");
    if (list.UserId != me.Id && ctx.Items["acmAdmin"] is not true) return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (body.Title != null) list.Title = body.Title.Trim();
    if (body.Description != null) list.Description = body.Description.Trim();
    if (body.ProblemIds != null) list.ProblemIds = body.ProblemIds;
    list.UpdatedAt = DateTimeOffset.UtcNow;
    ValidateListProblems(s, list.ProblemIds);
    s.SaveList(list);
    return Results.Json(ToListRow(list));
});
app.MapDelete("/api/lists/{id}", (string id, Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    var list = s.List(id) ?? throw new KeyNotFoundException("题单不存在");
    if (list.UserId != me.Id && ctx.Items["acmAdmin"] is not true) return Results.StatusCode(StatusCodes.Status403Forbidden);
    return s.DeleteList(id) ? Results.NoContent() : Results.NotFound();
});
static object ToListRow(ProblemList l) => new { l.Id, l.Title, l.Description, problemIds = l.ProblemIds, count = l.ProblemIds.Count, l.CreatedAt, l.UpdatedAt };
static void ValidateListProblems(Store s, List<string> ids)
{
    var known = s.ProblemSummaries().Select(p => p.Id).ToHashSet();
    var missing = ids.Where(x => !known.Contains(x)).ToList();
    if (missing.Count > 0) throw new InvalidDataException("题单包含不存在的题目");
}

// —— 个人模拟赛（VP，mock 类型比赛）：登录即可创建/管理自己的赛后总结制练习赛 ——
// 复用比赛域（计时窗/排行榜/题目门禁），但强制不计 rating、不发一血、不进公共比赛列表。
static object MockRow(Contest c, List<Store.ProblemSummary> problems, List<User> users, List<Submission> subs, DateTimeOffset now)
{
    int duration = c.StartsAt is { } st && c.EndsAt is { } en ? (int)Math.Round((en - st).TotalMinutes) : 0;
    int solved = 0, penalty = 0;
    if (c.Phase(now) != "upcoming" && c.ProblemIds.Count > 0)
    {
        var board = Standings.Build(c, problems, users, subs);
        var row = board.Rows.FirstOrDefault(r => c.SetterIds.Contains(r.UserId)) ?? board.Rows.FirstOrDefault();
        solved = row?.Solved ?? 0; penalty = row?.Penalty ?? 0;
    }
    return new { c.Id, c.Title, problemIds = c.ProblemIds, problemCount = c.ProblemIds.Count, startsAt = c.StartsAt, endsAt = c.EndsAt, durationMinutes = duration, phase = c.Phase(now), solved, penalty };
}
app.MapPost("/api/mock-contests", (MockBody body, Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    if (body.ProblemIds is not { Count: > 0 } ids) throw new InvalidDataException("请为模拟赛选择至少一道题");
    int minutes = Math.Clamp(body.DurationMinutes ?? 120, 10, 300);
    var now = DateTimeOffset.UtcNow;
    var c = new Contest
    {
        Title = string.IsNullOrWhiteSpace(body.Title) ? $"模拟赛 {now.ToLocalTime():MM-dd HH:mm}" : body.Title!.Trim(),
        ProblemIds = ids.Distinct().ToList(),
        Kind = "mock",
        SetterIds = [me.Id],
        StartsAt = now,
        EndsAt = now.AddMinutes(minutes),
    };
    // enforceMembership:false——个人自选题组绕过「已评级+出题人」门禁；Validate 的题目存在性/时间窗校验仍生效。
    s.SaveContest(c, true);
    var problems = s.ProblemSummaries(); var users = s.Users(); var subs = s.AllSubmissions();
    return Results.Json(MockRow(c, problems, users, subs, now));
});
app.MapGet("/api/mock-contests", (Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    bool admin = ctx.Items["acmAdmin"] is true;
    var now = DateTimeOffset.UtcNow;
    var mine = s.Contests().Where(c => c.Kind == "mock" && (admin || c.SetterIds.Contains(me.Id))).OrderByDescending(c => c.StartsAt).ToList();
    if (mine.Count == 0) return Results.Json(Array.Empty<object>());
    var problems = s.ProblemSummaries(); var users = s.Users(); var subs = s.AllSubmissions();
    return Results.Json(mine.Select(c => MockRow(c, problems, users, subs, now)).ToList());
});
app.MapDelete("/api/mock-contests/{id}", (string id, Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    bool admin = ctx.Items["acmAdmin"] is true;
    var c = s.Contest(id) ?? throw new KeyNotFoundException("模拟赛不存在");
    if (c.Kind != "mock" || (!admin && !c.SetterIds.Contains(me.Id))) return Results.StatusCode(StatusCodes.Status403Forbidden);
    return s.DeleteContest(id) ? Results.NoContent() : Results.NotFound();
});
// 赛后总结：Standings.Build 出成绩面（通过/罚时/每题格子），再按时间窗拼逐提交判定序列。
app.MapGet("/api/mock-contests/{id}/summary", (string id, Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    bool admin = ctx.Items["acmAdmin"] is true;
    var c = s.Contest(id) ?? throw new KeyNotFoundException("模拟赛不存在");
    if (c.Kind != "mock" || (!admin && !c.SetterIds.Contains(me.Id))) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var now = DateTimeOffset.UtcNow;
    if (c.Phase(now) == "running") throw new InvalidDataException("模拟赛进行中，结束后开放总结");
    var (from, to) = c.Window();
    var problems = s.ProblemSummaries();
    var users = s.Users();
    var subs = s.AllSubmissions()
        .Where(x => x.UserId != null && c.ProblemIds.Contains(x.ProblemId) && x.CreatedAt >= from && x.CreatedAt <= to)
        .OrderBy(x => x.CreatedAt).ToList();
    var board = Standings.Build(c, problems, users, s.AllSubmissions());
    var row = board.Rows.FirstOrDefault(r => c.SetterIds.Contains(r.UserId)) ?? board.Rows.FirstOrDefault();
    var byId = problems.ToDictionary(p => p.Id);
    var perProblem = c.ProblemIds.Select((pid, i) =>
    {
        var attempts = subs.Where(x => x.ProblemId == pid).ToList();
        var ac = attempts.FirstOrDefault(x => x.Status == "AC");
        byId.TryGetValue(pid, out var ps);
        return new
        {
            problemId = pid, label = c.Label(i, pid), title = ps?.Title ?? "", rating = ps?.Rating ?? 0,
            attempts = attempts.Count, accepted = ac != null,
            acMinute = ac == null ? (int?)null : (int)Math.Floor((ac.CreatedAt - from).TotalMinutes),
            lastStatus = attempts.LastOrDefault()?.Status ?? "",
            verdicts = attempts.Select(x => x.Status).ToList(),
        };
    }).ToList();
    return Results.Json(new
    {
        c.Id, c.Title, startsAt = c.StartsAt, endsAt = c.EndsAt,
        durationMinutes = c.StartsAt is { } st && c.EndsAt is { } en ? (int)Math.Round((en - st).TotalMinutes) : 0,
        solved = row?.Solved ?? 0, problemCount = board.Problems.Count, penalty = row?.Penalty ?? 0, perProblem,
    });
});

// —— CF 真赛一键 VP：拉官方题集（不抓页面），标记已入库/已刷，前端逐题走 cf-history/import 后组装模拟赛 ——
app.MapGet("/api/cf-contests/{contestId}/preview", async (int contestId, Store s, HttpContext ctx, CancellationToken ct) =>
{
    var me = CurrentUser(ctx);
    var cf = await Codeforces.FetchContestAsync(contestId, ct);
    var summaries = s.ProblemSummaries();
    var solvedKeys = s.CfAcItems(me.Id).Select(x => x.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
    var problems = cf.Problems.Select(p => new
    {
        p.Key,
        p.Index,
        p.Name,
        rating = p.Rating ?? 0,
        inLibrary = summaries.Any(x => x.Tags.Contains("CF" + p.Key, StringComparer.OrdinalIgnoreCase)),
        solved = solvedKeys.Contains(p.Key),
    }).ToList();
    var minutes = Math.Clamp(cf.DurationMinutes, 10, 300);
    return Results.Json(new { contestId, name = cf.Name, durationMinutes = minutes, problems });
});

// —— CF AC 历史导入（先清单后导入）：同步已刷清单防重复刷，按需批量抓题入库 ——
app.MapPost("/api/cf-history/sync", async (CfSyncBody body, Store s, HttpContext ctx, CancellationToken ct) =>
{
    var me = CurrentUser(ctx);
    var handle = (body.Handle ?? me.CodeforcesHandle).Trim();
    if (handle.Length == 0) throw new InvalidDataException("请填写 CF handle，或先在个人设置绑定 Codeforces 账号");
    if (!User.IsValidCodeforcesHandle(handle)) throw new InvalidDataException("CF handle 格式不正确");
    var acs = await Codeforces.FetchAcHistoryAsync(handle, ct);
    s.ClearCfAc(me.Id);
    foreach (var a in acs) s.SaveCfAc(new CfAcRecord(me.Id, a.Key, a.Name, a.ContestId, a.Index, a.Rating, a.AcCount, a.LastAcAt));
    return Results.Json(new { handle, count = acs.Count });
});
// 清单 + 题库覆盖：libraryKeys 是题库中已存在（CF{key} 标签）的键集合，前端据此显示「已在题库」。
app.MapGet("/api/cf-history", (Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    var libraryKeys = s.ProblemSummaries()
        .SelectMany(p => p.Tags)
        .Where(t => t.StartsWith("CF", StringComparison.Ordinal))
        .Select(t => t["CF".Length..])
        .Where(k => k.Length > 0 && k.Contains(':'))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    return Results.Json(new { items = s.CfAcItems(me.Id), libraryKeys });
});
// 单题导入（客户端循环驱动 + 进度展示；ScrapeAsync 自带 3s 节流与挑战重试）。
app.MapPost("/api/cf-history/import", async (CfImportBody body, Store s, HttpContext ctx, CancellationToken ct) =>
{
    CurrentUser(ctx);
    var key = (body.Key ?? "").Trim();
    if (!ReviewBridge.IsBridgeKey(key)) throw new InvalidDataException("题号格式应为 contestId:index（如 1234:A）");
    var known = s.ProblemSummaries().FirstOrDefault(p => p.Tags.Contains("CF" + key, StringComparer.OrdinalIgnoreCase));
    if (known != null) return Results.Json(new { status = "exists", problemId = known.Id, title = known.Title });
    var p = await CodeforcesScrape.ScrapeAsync(key.Replace(":", ""), ct, s.Data);
    p.Tags = ["CF" + key];
    // 交互题（无批量测试点）与 unrated 题（无法过发布校验）不入库，如实返回原因。
    if (p.Tests.Count == 0) return Results.Json(new { status = "interactive", title = p.Title });
    if (p.Rating is < 100 or > 3500) return Results.Json(new { status = "unrated", title = p.Title });
    p.Published = true;
    s.Save(p, true);
    return Results.Json(new { status = "imported", problemId = p.Id, title = p.Title });
});

// —— 个人数据备份：导出/恢复（错题本、笔记、题单、CF 清单；daily 仅个人模式恢复） ——
app.MapGet("/api/users/me/backup", (Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    return Results.Json(new
    {
        generatedAt = DateTimeOffset.UtcNow,
        // 剥离 PasswordHash 等敏感字段：备份文件只含展示与训练数据。
        user = PublicViews.User(me),
        reviewItems = s.ReviewItems(me.Id),
        notes = s.Notes(me.Id),
        lists = s.Lists(me.Id),
        cfAc = s.CfAcItems(me.Id),
        dailies = s.AllDailies(),
    });
});
app.MapPost("/api/users/me/backup/restore", (BackupBody body, Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    int notes = 0, reviews = 0, lists = 0, dailies = 0;
    foreach (var n in (body.Notes ?? []).Take(2000))
    {
        if (string.IsNullOrWhiteSpace(n.Id) || string.IsNullOrWhiteSpace(n.ProblemId) || n.Body.Length > 50000) continue;
        s.SaveNote(new Note { Id = n.Id, UserId = me.Id, ProblemId = n.ProblemId, Body = n.Body, CreatedAt = n.CreatedAt, UpdatedAt = n.UpdatedAt });
        notes++;
    }
    foreach (var r in (body.ReviewItems ?? []).Take(2000))
    {
        if (string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.ProblemId)) continue;
        r.UserId = me.Id;
        s.SaveReviewItem(r);
        reviews++;
    }
    foreach (var l in (body.Lists ?? []).Take(500))
    {
        if (string.IsNullOrWhiteSpace(l.Id)) continue;
        l.UserId = me.Id;
        try { s.SaveList(l); lists++; } catch (InvalidDataException) { /* 题目已不存在的旧题单跳过 */ }
    }
    foreach (var c in (body.CfAc ?? []).Take(20000)) s.SaveCfAc(c with { UserId = me.Id });
    // daily 是全局表（非按用户）：仅个人训练站（单账号）恢复，多用户部署忽略。
    if (ServerSettings.PersonalMode(s.Data))
        foreach (var d in (body.Dailies ?? []).Take(400)) { s.DailySave(d); dailies++; }
    return Results.Json(new { restored = new { notes, reviewItems = reviews, lists, dailies } });
});

// —— 回解（contest-review）本地联动桥：状态 / 手动同步 / 今日计划视图 / 手动回写 / 反向数据面 ——
app.MapGet("/api/review-bridge/status", (Store s) =>
{
    var (connected, lastCheckAt, lastSyncAt, lastError, planDate, _) = ReviewBridgeWatcher.Snapshot();
    var url = ServerSettings.ReviewBridgeUrl(s.Data);
    return new
    {
        configured = url.Length > 0,
        url = url.Length > 0 ? url : null,
        connected, lastCheckAt, lastSyncAt, lastError, planDate,
        autoComplete = ServerSettings.ReviewBridgeAutoComplete(s.Data),
        judgeToken = ServerSettings.ReviewBridgeToken(s.Data),
        listTitle = ReviewBridge.PlanListTitle,
    };
});
// 手动立即同步：与自动探测（ReviewBridgeWatcher，60s 周期）走同一入口；计划题单归属调用者。
app.MapPost("/api/review-bridge/sync", async (Store s, HttpContext ctx) =>
{
    var me = CurrentUser(ctx);
    var result = await ReviewBridgeWatcher.TickAsync(s, CancellationToken.None, me.Id);
    var snapshot = ReviewBridgeWatcher.Snapshot();
    return Results.Json(new { result, connected = snapshot.Connected, lastError = snapshot.LastError, planDate = snapshot.PlanDate, summary = snapshot.Summary });
});
// 今日计划视图：回解 training/day 的展平 + AcM 侧导入映射（problemId 供「去做题」直跳）。
app.MapGet("/api/review-bridge/plan", async (Store s, HttpContext ctx, CancellationToken ct) =>
{
    CurrentUser(ctx);
    var url = ServerSettings.ReviewBridgeUrl(s.Data);
    if (url.Length == 0) throw new InvalidDataException("回解桥未配置：请在管理端「运行环境」填写回解地址");
    var day = await ReviewBridge.FetchDayAsync(url, ct) ?? throw new InvalidDataException("回解未返回每日计划");
    var summaries = s.ProblemSummaries();
    string? ProblemIdOf(string tag) => summaries.FirstOrDefault(p => p.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))?.Id;
    var items = ReviewBridge.PlanItems(day).Select(pair =>
    {
        var (node, kind) = pair;
        var key = node["key"]!.GetValue<string>();
        var source = node["source"]?.GetValue<string>() ?? "cf";
        var importable = source == "cf" && ReviewBridge.IsBridgeKey(key);
        var problemId = importable ? ProblemIdOf(ReviewBridge.TagFromKey(key)) : null;
        return new
        {
            key, source, kind, importable, problemId,
            name = node["name"]?.GetValue<string>() ?? key,
            rating = node["rating"] is { } rn && rn.GetValueKind() != System.Text.Json.JsonValueKind.Null ? rn.GetValue<int>() : 0,
            phase = node["phase"]?.GetValue<string>() ?? "",
            completed = node["completed"]?.GetValue<bool>() ?? false,
            attempted = node["attempted"]?.GetValue<bool>() ?? false,
            url = node["url"]?.GetValue<string>() ?? "",
            reason = node["recommendationReason"]?.GetValue<string>() ?? "",
        };
    }).ToList();
    var snapshot = ReviewBridgeWatcher.Snapshot();
    return Results.Json(new { date = day["date"]?.GetValue<string>() ?? "", items, summary = snapshot.Summary, connected = snapshot.Connected, lastError = snapshot.LastError });
});
// 手动回写（兜底）：对该题最近一次 AC 执行回解回写；回解侧 mastered 时返回 already-mastered（幂等）。
app.MapPost("/api/review-bridge/writeback", async (WritebackBody body, Store s, HttpContext ctx, CancellationToken ct) =>
{
    var me = CurrentUser(ctx);
    var url = ServerSettings.ReviewBridgeUrl(s.Data);
    if (url.Length == 0) throw new InvalidDataException("回解桥未配置");
    var p = s.Problem(body.ProblemId ?? "") ?? throw new KeyNotFoundException("题目不存在");
    var result = await ReviewBridge.WritebackAsync(s, url, me.Id, p, ServerSettings.ReviewBridgeAutoComplete(s.Data), ct);
    return Results.Json(new { result });
});
// 反向数据面：回解侧用 Bearer reviewBridgeToken 拉取测评机的提交/AC 汇总（开放路径 + 专用令牌，不共享管理令牌）。
app.MapGet("/api/review-bridge/judge-data", (Store s, HttpContext ctx, string? since) =>
{
    var token = ServerSettings.ReviewBridgeToken(s.Data);
    var provided = ctx.Request.Headers.Authorization.ToString();
    if (!provided.StartsWith("Bearer ", StringComparison.Ordinal) || !FixedTimeEquals(provided[7..].Trim(), token))
    {
        ctx.Response.StatusCode = 401;
        return Results.Json(new { error = "回解数据令牌不正确" }, statusCode: 401);
    }
    var sinceAt = DateTimeOffset.TryParse(since, out var parsed) ? parsed : (DateTimeOffset?)null;
    return Results.Json(ReviewBridge.JudgeData(s, sinceAt));
});

// 强化测试数据：AI（或管理员）给出极端输入，服务端用沙箱编译标准答案逐条运行生成答案后入库。
// body.source 可携带编辑中尚未保存的标程，免去「先保存再强化」的往返；缺省用已保存的标程。
app.MapPost("/api/problems/{id}/harden", async (string id, HardenBody body, Store s, CancellationToken ct) =>
{
    var p = s.Problem(id) ?? throw new KeyNotFoundException("题目不存在");
    var inputs = (body.Tests ?? []).Select(t => (t.Input ?? "").TrimEnd() + "\n").Where(x => x.Trim().Length > 0).ToList();
    if (inputs.Count == 0) throw new InvalidDataException("请提供要强化测试的输入数据");
    if (inputs.Count > 20) throw new InvalidDataException("单次最多强化 20 个测试点");
    if (inputs.Any(x => x.Length > 1024 * 1024)) throw new InvalidDataException("单个输入不能超过 1 MiB");
    var stdSource = body.Source is { Length: > 0 } ? body.Source : p.ExampleSource;
    if (string.IsNullOrWhiteSpace(stdSource)) throw new InvalidDataException("请先在「编辑题目 → 标准答案」中填写标准答案源码");
    var dir = Path.Combine(Path.GetTempPath(), "acm-harden-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "sol.exe" : "sol");
        var compileLog = await CompileSource(ServerSettings.Compiler(data), stdSource, dir, exe, ct);
        if (compileLog != null) throw new InvalidDataException("标准答案源码编译失败：" + Truncate(compileLog, 800));
        var used = p.Tests.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < inputs.Count; i++)
        {
            var run = await RunSandboxed(exe, dir, inputs[i], p.Limits, ct);
            if (run.Verdict == "TLE") throw new InvalidDataException($"第 {i + 1} 条输入：标准答案运行超时，数据可能超出题目约束");
            if (run.Verdict == "OLE") throw new InvalidDataException($"第 {i + 1} 条输入：答案超过题目输出上限");
            if (run.Verdict != "AC") throw new InvalidDataException($"第 {i + 1} 条输入：标准答案运行异常（{run.Verdict}），数据可能违反输入约束");
            int n = p.Tests.Count;
            string name;
            do { n++; name = "h" + n.ToString("00"); } while (!used.Add(name));
            // Windows 管道文本模式会把 \n 转成 \r\n；答案统一归一化为 LF，与手写测试数据一致。
            p.Tests.Add(new TestData(name, inputs[i], run.Stdout.Replace("\r\n", "\n")));
        }
        return s.Save(p, false);
    }
    finally { try { Directory.Delete(dir, true); } catch { /* 临时目录失败时留给系统清理 */ } }
});
// 暴力对拍：编译管理员粘贴的暴力程序，按题目限额逐测试点运行，遇到首个非 AC 即停，用于确认强化数据的强度。
app.MapPost("/api/problems/{id}/brute", async (string id, BruteBody body, Store s, CancellationToken ct) =>
{
    var p = s.Problem(id) ?? throw new KeyNotFoundException("题目不存在");
    if (string.IsNullOrWhiteSpace(body.Source)) throw new InvalidDataException("请粘贴暴力程序源码");
    if (p.Tests.Count == 0) throw new InvalidDataException("该题目还没有测试点");
    var dir = Path.Combine(Path.GetTempPath(), "acm-brute-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "brute.exe" : "brute");
        var compileLog = await CompileSource(ServerSettings.Compiler(data), body.Source, dir, exe, ct);
        if (compileLog != null) throw new InvalidDataException("暴力程序编译失败：" + Truncate(compileLog, 800));
        var results = new List<object>(p.Tests.Count);
        // 展示型样例（SampleOnly，如交互时序）不是标准输入数据，不参与对拍评判。
        foreach (var test in p.Tests.Where(t => !t.SampleOnly))
        {
            var r = await RunSandboxed(exe, dir, test.Input, p.Limits, ct);
            // NativeRunner 只给沙箱级判定（正常退出=AC）；答案比对在这里按 judge 的 token 语义完成。
            var verdict = r.Verdict != "AC" ? r.Verdict : Tokens(r.Stdout).SequenceEqual(Tokens(test.Answer)) ? "AC" : "WA";
            results.Add(new { name = test.Name, verdict, cpuMs = Math.Round(r.Usage.CpuMs) });
            if (verdict != "AC") return Results.Ok(new { results, stopped = true });
        }
        return Results.Ok(new { results, stopped = false });
    }
    finally { try { Directory.Delete(dir, true); } catch { /* 临时目录失败时留给系统清理 */ } }
});
// 用标准答案对已有测试点补全答案（不追加新点、命名不变）：缺省处理所有 answer 为空的
// Standard/Special 测试点，body.names 可显式指定要重算的点（显式点名时允许展示型样例——
// 题面样例区需要真实答案）。交互/通信/多进程题的答案由判题程序语义决定，标程输出没有意义，明确拒绝。
app.MapPost("/api/problems/{id}/answers", async (string id, AnswersBody body, Store s, CancellationToken ct) =>
{
    var p = s.Problem(id) ?? throw new KeyNotFoundException("题目不存在");
    if (p.Mode is JudgeMode.Interactive or JudgeMode.Communication or JudgeMode.Multiprocess)
        throw new InvalidDataException("交互 / 通信 / 多进程题的判定由判题程序完成，标程输出不能作为答案");
    if (string.IsNullOrWhiteSpace(p.ExampleSource)) throw new InvalidDataException("请先在「编辑题目 → 标准答案」中填写标准答案源码");
    var targets = p.Tests
        .Where(t => !t.SampleOnly || (body.Names != null && body.Names.Contains(t.Name, StringComparer.OrdinalIgnoreCase)))
        .Where(t => body.Names != null ? body.Names.Contains(t.Name, StringComparer.OrdinalIgnoreCase) : t.Answer.Trim().Length == 0)
        .ToList();
    if (targets.Count == 0) throw new InvalidDataException(body.Names != null ? "指定的测试点不存在或不缺答案" : "没有缺答案的测试点（展示型样例不参与）");
    var dir = Path.Combine(Path.GetTempPath(), "acm-answers-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "sol.exe" : "sol");
        var compileLog = await CompileSource(ServerSettings.Compiler(data), p.ExampleSource, dir, exe, ct);
        if (compileLog != null) throw new InvalidDataException("标准答案源码编译失败：" + Truncate(compileLog, 800));
        for (int i = 0; i < targets.Count; i++)
        {
            var run = await RunSandboxed(exe, dir, targets[i].Input, p.Limits, ct);
            if (run.Verdict == "TLE") throw new InvalidDataException($"测试点 {targets[i].Name}：标准答案运行超时，数据可能超出题目约束");
            if (run.Verdict == "OLE") throw new InvalidDataException($"测试点 {targets[i].Name}：答案超过题目输出上限");
            if (run.Verdict != "AC") throw new InvalidDataException($"测试点 {targets[i].Name}：标准答案运行异常（{run.Verdict}）");
            var index = p.Tests.FindIndex(t => t.Name == targets[i].Name);
            // Windows 管道文本模式会把 \n 转成 \r\n；答案统一归一化为 LF，与手写测试数据一致。
            p.Tests[index] = targets[i] with { Answer = run.Stdout.Replace("\r\n", "\n") };
        }
        return s.Save(p, false);
    }
    finally { try { Directory.Delete(dir, true); } catch { /* 临时目录失败时留给系统清理 */ }
    }
});
// 整题重测：与单提交 rejudge 用旧快照不同，这里用当前题目对象（含刚强化的测试点）重建快照，
// 该题全部历史提交按新数据重新入队，作者归属保持不变。
app.MapPost("/api/problems/{id}/rejudge-all", (string id, Store s, JudgeQueue q) =>
{
    var p = s.Problem(id) ?? throw new KeyNotFoundException("题目不存在");
    int count = 0;
    foreach (var sid in s.SubmissionIdsForProblem(id))
    {
        var old = s.Submission(sid);
        var requestFile = Path.Combine(s.SubmissionDir(sid), "request.json");
        if (old == null || !File.Exists(requestFile)) continue;
        var request = Json.Read<JudgeRequest>(File.ReadAllText(requestFile));
        var submission = s.AddSubmission(p, request.Source, request.Compiler, old.UserId, request.ToolkitPath);
        q.Add(submission.Id); count++;
    }
    return Results.Ok(new { requeued = count });
});
static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";
static string[] Tokens(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

// 用沙箱编译一份 C++ 源码；成功返回 null，失败返回编译日志。
static async Task<string?> CompileSource(string compiler, string source, string workDir, string outputExe, CancellationToken ct)
{
    var src = Path.Combine(workDir, "sol.cpp");
    await File.WriteAllTextAsync(src, source, new UTF8Encoding(false), ct);
    string[] args = ["-std=c++23", "-O2", "-pipe", src, "-o", outputExe];
    await using var runner = new NativeRunner(compiler, args, workDir, new() { CpuMs = 60000, WallMs = 60000, MemoryMiB = 1024, OutputKiB = 1024 }, ct, processLimit: 32);
    await runner.CloseInput();
    var r = await runner.Completion;
    return r.Verdict == "AC" ? null : r.Stdout + r.Stderr;
}
// 在题目限额下用沙箱运行已编译程序。
static async Task<RunResult> RunSandboxed(string exe, string workDir, string input, Limits limits, CancellationToken ct)
{
    await using var runner = new NativeRunner(exe, [], workDir, limits, ct);
    var feed = Task.Run(async () => { await runner.Send(input); await runner.CloseInput(); });
    var r = await runner.Completion; await feed;
    return r;
}
app.MapWorkspaceEndpoints();
app.MapGet("/api/submissions", (Store s, HttpContext ctx) =>
{
    // 可选筛选：mine=1 只看自己、status=判定、problemId=题目 —— 提交记录页的 CF 式过滤器。
    var query = ctx.Request.Query;
    bool mine = query["mine"] == "1";
    var me = ctx.Items["acmUser"] as User;
    int take = int.TryParse(query["take"], out var requested) ? Math.Clamp(requested, 1, 500) : 200;
    var rows = mine && me == null ? [] : s.QuerySubmissions(mine ? me?.Id : null,query["status"],query["problemId"],take);
    var names = s.Users().Select(u => (u.Id, u.Name)).ToDictionary(x => x.Id, x => x.Name);
    return rows.Select(x => new { x.Id, x.ProblemId, x.Title, x.Mode, x.Status, x.CreatedAt, x.UserId, userName = x.UserId != null && names.TryGetValue(x.UserId, out var name) ? name : "" });
});
app.MapPost("/api/submissions", (SubmitBody body, Store s, JudgeQueue q, HttpContext ctx) =>
{
    var p = s.Problem(body.ProblemId) ?? throw new KeyNotFoundException("题目不存在");
    if (ctx.Items["acmAdmin"] is not true && (!p.Published || s.Contests().Any(c => c.ProblemIds.Contains(p.Id) && c.Phase(DateTimeOffset.UtcNow) == "upcoming"))) throw new KeyNotFoundException("题目不存在");
    bool verification = ctx.Items["acmAdmin"] is true && body.Purpose == "verify";
    var submission = s.AddSubmission(p, body.Source, ServerSettings.Compiler(data), verification ? null : (ctx.Items["acmUser"] as User)?.Id); q.Add(submission.Id); return submission;
});
app.MapGet("/api/submissions/{id}", (string id, Store s, HttpContext ctx) =>
{
    var submission = s.Submission(id) ?? throw new KeyNotFoundException("提交不存在");
    var name = submission.UserId == null ? "" : s.Users().FirstOrDefault(u => u.Id == submission.UserId)?.Name ?? "";
    // 源码只对作者本人与管理员可见（CF 语义：练习期可看自己的，别人的只有结果行）。
    bool canViewSource = ctx.Items["acmAdmin"] is true || submission.UserId != null && submission.UserId == (ctx.Items["acmUser"] as User)?.Id;
    // 回解联动：AC 且题带回解桥标签 → 后台幂等回写（review/mastered 校验在回解侧，重复触发自动跳过）。
    if (submission.Status == "AC") ReviewBridgeWatcher.TryWriteback(s, submission);
    return new { submission, result = s.Result(id), context = SubmissionViews.Context(s,id), source = canViewSource ? File.ReadAllText(Path.Combine(s.SubmissionDir(id), "source.cpp")) : "", userName = name, canViewSource };
});
app.MapPost("/api/submissions/{id}/cancel", (string id, JudgeQueue q, Store s, HttpContext ctx) =>
{
    var submission=s.Submission(id) ?? throw new KeyNotFoundException("提交不存在");
    if(ctx.Items["acmAdmin"] is not true && (submission.UserId==null || submission.UserId!=(ctx.Items["acmUser"] as User)?.Id)) return Results.Json(new {error="只能取消自己的提交"},statusCode:403);
    q.Cancel(id); return Results.Ok();
});
app.MapPost("/api/submissions/{id}/rejudge", (string id, Store s, JudgeQueue q) =>
{
    var oldSubmission = s.Submission(id) ?? throw new KeyNotFoundException("提交不存在");
    var old = Json.Read<JudgeRequest>(File.ReadAllText(Path.Combine(s.SubmissionDir(id), "request.json")));
    // Rejudging keeps the original author so per-user stats stay consistent.
    var submission = s.AddSubmission(old.Problem, old.Source, old.Compiler, oldSubmission.UserId, old.ToolkitPath); q.Add(submission.Id); return submission;
});
app.MapGet("/api/submissions/{id}/events", async (string id, HttpContext ctx, Store s) =>
{
    if (s.Submission(id) == null) throw new KeyNotFoundException("提交不存在");
    var context=SubmissionViews.Context(s,id);
    ctx.Response.ContentType = "text/event-stream"; ctx.Response.Headers.CacheControl = "no-cache";
    string previous = "";
    while (!ctx.RequestAborted.IsCancellationRequested)
    {
        var submission = s.Submission(id)!; var result = s.Result(id);
        string value = JsonSerializer.Serialize(new { submission, result, context }, Json.Compact);
        if (value != previous) { await ctx.Response.WriteAsync("data: " + value + "\n\n", ctx.RequestAborted); await ctx.Response.Body.FlushAsync(ctx.RequestAborted); previous = value; }
        if (!JudgeQueue.IsActive(submission.Status)) { if (submission.Status == "AC") ReviewBridgeWatcher.TryWriteback(s, submission); break; }
        await Task.Delay(300, ctx.RequestAborted);
    }
});
app.MapFallbackToFile("index.html");
await app.RunAsync();
record SubmitBody(string ProblemId, string Source, string? Purpose = null);
record HardenBody(List<TestInput>? Tests, string? Source = null);
record AnswersBody(List<string>? Names = null);
record GrantBody(string HonorId, string UserId, string? ContestId);
record DailyBody(string? Date, string? ProblemId);
record ReviewBody(string? ProblemId, DateTimeOffset? NextDueAt, List<string>? Reasons = null);
record ReviewResultBody(string? Result, List<string>? Reasons = null);
record NoteBody(string? Body);
record PlagiarismBody(double? Threshold);
record TitleBody(string? Title, string? UserId, string? Kind, string? Reason, string? ContestId);
record ContributionBody(int Delta);
record SanctionBody(string UserId, string? Kind, string? Reason, string? ContestId);
record ClarifyBody(string? Question, string? Answer, string? ProblemId, bool? Public, string? Kind, string? ParentId);
record ReadNotificationsBody(List<string>? Ids);
record CfScrapeBody(string? Query);
record TestInput(string Input);
record BruteBody(string? Source);
record AuthBody(string? Token);
record RegisterBody(string? StudentId, string? Name, string? Email, string? Password);
record LoginBody(string? StudentId, string? Password);
record ProfileBody(string? Name, string? Email, bool? Anonymous, int? WeeklyGoalAc = null);
record ListBody(string? Title, string? Description, List<string>? ProblemIds);
record WritebackBody(string? ProblemId);
record MockBody(string? Title, List<string>? ProblemIds, int? DurationMinutes);
record CfSyncBody(string? Handle);
record CfImportBody(string? Key);
record NewNoteBody(string? ProblemId, string? Body);
record BackupBody(List<Note>? Notes, List<ReviewItem>? ReviewItems, List<ProblemList>? Lists, List<CfAcRecord>? CfAc, List<DailyChallenge>? Dailies);
record PasswordBody(string? CurrentPassword, string? NewPassword);
record CfBody(string? Handle);
record CfVerifyBody(string? Code);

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
