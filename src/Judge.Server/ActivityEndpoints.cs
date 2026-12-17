using Judge.Core;
using static Judge.Server.ServerContext;
using static Judge.Server.ServerHelpers;

namespace Judge.Server;

// 站内消息；活动中心（每日一题 + 打卡 + 里程碑 + 荣誉目录）；每日一题管理。
// 从 Program.cs 按业务域拆出（纯搬移）：处理器代码与拆分前逐字相同；启动期的取值经 ServerContext，
// 共享的辅助函数在 ServerHelpers。
public static class ActivityEndpoints
{
    public static void MapActivityEndpoints(this WebApplication app)
    {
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
        // —— 活动中心：每日一题 + 打卡日历 + 里程碑进度 + 荣誉目录（一次取全；读时幂等授予，与 standings 先例一致） ——
        app.MapGet("/api/activities", (Store s, HttpContext ctx) =>
        {
            var u = ctx.Items["acmUser"] as User;
            // 「今天」「这一天有没有提交」都按站点时区切分：UTC+8 下凌晨 0–8 点的提交不再算到前一天。
            var tz = SiteClock.Offset(s.Data);
            DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.ToOffset(tz).DateTime);
            var today = DayOf(DateTimeOffset.UtcNow);
            var todayKey = today.ToString("yyyy-MM-dd");
            var daily = HonorsAuto.ResolveDaily(s, todayKey);
            // 活动页只需要标题 / 难度 / 类型：走摘要缓存，不为这几项把整条题体（含测试数据）读进内存。
            var problem = s.ProblemSummaries().FirstOrDefault(p => p.Id == daily.ProblemId);
            var myRows = u == null ? [] : s.QuerySubmissions(userId: u.Id, limit: null);
            string myStatus = "";
            if (u != null)
            {
                if (myRows.Any(x => x.ProblemId == daily.ProblemId && x.Status == "AC")) myStatus = "AC";
                else if (myRows.Any(x => x.ProblemId == daily.ProblemId && DayOf(x.CreatedAt) == today)) myStatus = "attempted";
            }
            var activeDays = Enumerable.Range(0, 30).Select(offset =>
            {
                var day = today.AddDays(-offset);
                var dailyRows = myRows.Where(x => DayOf(x.CreatedAt) == day).ToList();
                return new { date = day.ToString("yyyy-MM-dd"), submissions = dailyRows.Count, accepted = dailyRows.Count(x => x.Status == "AC") };
            });
            if (u != null) { HonorsAuto.GrantStreakMedals(s, u.Id); HonorsAuto.GrantMilestones(s, u.Id); ReviewAuto.Sync(s, u.Id); }
            var streak = u == null ? 0 : HonorsAuto.ComputeStreak(myRows.Select(x => x.CreatedAt), today, (int)tz.TotalMinutes);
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
        // 日期串会直接成为 daily 表的主键：GET 与 PUT 共用同一套「缺省 = 今天、否则必须是真实日期」的校验。
        // 「缺省 = 今天」按站点时区取（SiteClock），否则必须是真实日期。
        app.MapGet("/api/daily", (Store s, string? date) =>
        {
            var requested = DailyDate(date);
            var resolved = HonorsAuto.ResolveDaily(s, requested);
            var p = s.ProblemSummaries().FirstOrDefault(x => x.Id == resolved.ProblemId);
            return Results.Json(new { date = resolved.Date, problemId = resolved.ProblemId, title = p?.Title ?? "（题目已删除）", manual = resolved.Source == "manual" });
        });
        app.MapPut("/api/daily", (DailyBody body, Store s) =>
        {
            var date = DailyDate(body.Date);
            if (string.IsNullOrWhiteSpace(body.ProblemId)) { s.DailyDelete(date); return Results.Json(new { date, cleared = true }); }
            var p = s.ProblemSummaries().FirstOrDefault(x => x.Id == body.ProblemId) ?? throw new KeyNotFoundException("题目不存在");
            if (!p.Published) throw new InvalidDataException("每日一题只能指定已发布的题目");
            s.DailySave(new DailyChallenge { Date = date, Id = date, ProblemId = p.Id, Source = "manual" });
            return Results.Json(new { date, problemId = p.Id, title = p.Title, manual = true });
        });
    }
}
