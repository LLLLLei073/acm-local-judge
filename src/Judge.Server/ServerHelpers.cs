using System.Security.Cryptography;
using System.Text;
using Judge.Core;
using static Judge.Server.ServerContext;

namespace Judge.Server;

// 各端点文件与门禁共用的辅助函数（端点文件用 using static Judge.Server.ServerHelpers 引入）。
// 拆分前是 Program.cs 里的顶层局部函数，函数体原样搬过来。
public static class ServerHelpers
{
    public static bool FixedTimeEquals(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));

    // 荣誉墙行的统一投影：目录定义缺失（被删除）时字段降级为空串。
    public static object HonorRow(UserHonor uh, IReadOnlyDictionary<string, HonorDef> defs) => new
    {
        id = uh.Id, honorId = uh.HonorId, contestId = uh.ContestId, source = uh.Source, grantedAt = uh.GrantedAt,
        name = defs.TryGetValue(uh.HonorId, out var d) ? d.Name : "",
        type = defs.TryGetValue(uh.HonorId, out var d2) ? d2.Type : "",
        icon = defs.TryGetValue(uh.HonorId, out var d3) ? d3.Icon : "",
        color = defs.TryGetValue(uh.HonorId, out var d4) ? d4.Color : "#5b6472",
    };

    public static User CurrentUser(HttpContext ctx) => ctx.Items["acmUser"] as User ?? throw new InvalidDataException("请先登录");

    // 选手面可见性（CF 式门禁）：未发布的题、以及所属比赛尚未开赛的题，对非管理员一律「不存在」。
    // 题目详情、提交、对拍共用同一判定，新增选手面接口时不要各写一份。
    public static void RequireVisible(Store s, HttpContext ctx, Problem p)
    {
        if (ctx.Items["acmAdmin"] is true) return;
        if (!p.Published || s.Contests().Any(c => c.ProblemIds.Contains(p.Id) && c.Phase(DateTimeOffset.UtcNow) == "upcoming")) throw new KeyNotFoundException("题目不存在");
    }

    // 会驱动服务端出网抓取 Codeforces 并写入题库的接口只属于管理员与个人训练站（单账号）：
    // 比赛模式下不能让任意选手往公共题库里发布题目，或反复触发抓取。
    public static void RequireAdminOrPersonal(Store s, HttpContext ctx, string what)
    {
        if (ctx.Items["acmAdmin"] is not true && !ServerSettings.PersonalMode(s.Data)) throw new ForbiddenException(what + "仅管理员或个人训练站可用");
    }

    // 经反向代理上 HTTPS 后（UseForwardedHeaders 已信任回环代理）Cookie 带 Secure；纯 HTTP 部署下不带。
    public static void IssueSession(HttpContext ctx, string secret, User user) => ctx.Response.Cookies.Append(UserSessions.CookieName, UserSessions.Issue(secret, user.Id), new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, MaxAge = TimeSpan.FromDays(UserSessions.LifetimeDays), Secure = ctx.Request.IsHttps });

    public static int StableHash(string text) { unchecked { int h = 0; foreach (var ch in text) h = h * 31 + ch; return h; } }

    // 事件写入的统一入口：收件人去本人、无正文即跳过。
    public static void Notify(Store s, string userId, string type, string title, string body, string? contestId = null, string? actorId = null)
    {
        if (userId.Length == 0 || userId == actorId) return;
        s.AddNotification(new Notification { UserId = userId, Type = type, Title = title, Body = body, ContestId = contestId });
    }

    // 「缺省 = 今天」按站点时区取（SiteClock），否则必须是真实日期。
    // 日期串会直接成为 daily 表的主键：GET 与 PUT 共用同一套校验。
    public static string DailyDate(string? raw)
    {
        var date = (raw ?? "").Trim();
        if (date.Length == 0) date = SiteClock.TodayKey(data);
        if (!System.Text.RegularExpressions.Regex.IsMatch(date, @"^\d{4}-\d{2}-\d{2}$") || !DateOnly.TryParseExact(date, "yyyy-MM-dd", out _)) throw new InvalidDataException("日期格式应为 yyyy-MM-dd");
        return date;
    }

    public static object ToListRow(ProblemList l) => new { l.Id, l.Title, l.Description, problemIds = l.ProblemIds, count = l.ProblemIds.Count, l.CreatedAt, l.UpdatedAt };

    public static void ValidateListProblems(Store s, List<string> ids)
    {
        var known = s.ProblemSummaries().Select(p => p.Id).ToHashSet();
        var missing = ids.Where(x => !known.Contains(x)).ToList();
        if (missing.Count > 0) throw new InvalidDataException("题单包含不存在的题目");
    }

    // 个人模拟赛（VP，mock 类型比赛）：登录即可创建/管理自己的赛后总结制练习赛。
    // 复用比赛域（计时窗/排行榜/题目门禁），但强制不计 rating、不发一血、不进公共比赛列表。
    public static object MockRow(Contest c, List<Store.ProblemSummary> problems, List<User> users, List<Submission> subs, DateTimeOffset now)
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

    public static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    // 他人的提交只给「结果行」：逐测试点的输出、编译日志与通信记录是提交者本人的调试材料
    // （选手可以让程序回显隐藏测试数据，再从别人的提交详情里读走），对非作者与非管理员一律清空。
    public static JudgeResult VisibleResult(JudgeResult result, bool canView)
    {
        if (canView) return result;
        return new JudgeResult
        {
            Status = result.Status, Message = result.Message, CompilerVersion = result.CompilerVersion, CompileArgs = result.CompileArgs,
            Cases = [.. result.Cases.Select(c => c with { Trace = [], Instances = [.. c.Instances.Select(i => i with { Run = i.Run with { Stdout = "", Stderr = "", StdoutBase64 = "" } })] })],
        };
    }
}
