using Judge.Core;

namespace Judge.Server;

public static class WorkspaceViews
{
    // 个人成长值定级阈值（XP = 10×去重 AC + 5×已掌握复习 + 2×活跃天 + 当前连击）；等级名称在前端 domain/stats.ts。
    public static readonly int[] XpThresholds = [0, 100, 300, 700, 1500, 3000, 6000];
    // 周一为一周起点（周目标与周聚合统一口径）；入参是站点时区下的日历日。
    public static DateOnly WeekStart(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    public static void MapWorkspaceEndpoints(this WebApplication app)
    {
        app.MapGet("/api/training", (Store s, HttpContext ctx) =>
        {
            var user = ctx.Items["acmUser"] as User;
            var rows = user == null ? [] : s.QuerySubmissions(userId: user.Id, limit: null);
            var now = DateTimeOffset.UtcNow;
            // 日历口径（日 / 周 / 月）一律按站点时区：提交时刻先换算到站点本地时间再取日期。
            var tz = SiteClock.Offset(s.Data);
            DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.ToOffset(tz).DateTime);
            var today = DayOf(now);
            var hidden = s.Contests().Where(c => c.Phase(now) == "upcoming").SelectMany(c => c.ProblemIds).ToHashSet();
            var visible = s.ProblemSummaries().Where(p => p.Published && !hidden.Contains(p.Id)).Select(p => p.Id).ToHashSet();
            var solved = rows.Where(x => x.Status == "AC" && visible.Contains(x.ProblemId)).Select(x => x.ProblemId).Distinct().ToArray();
            var attempted = rows.Where(x => visible.Contains(x.ProblemId)).Select(x => x.ProblemId).Distinct().Except(solved).ToArray();
            // 可选时间窗口（?days=N）：只窗口化统计字段；solved/attempted 恒全量（技能树与推荐依赖）。
            int? days = int.TryParse(ctx.Request.Query["days"], out var d) && d is >= 1 and <= 3650 ? d : null;
            var windowRows = days == null ? rows : rows.Where(x => x.CreatedAt >= now.AddDays(-days.Value)).ToList();
            // —— 难度分布（阈值与前端 ratingBands 一致）/ 判定分布 / 月度趋势 ——
            var summaries = s.ProblemSummaries().ToDictionary(p => p.Id);
            static int BucketOf(int rating) => rating < 100 ? 0 : rating < 1200 ? 1 : rating < 1600 ? 2 : rating < 1900 ? 3 : rating < 2400 ? 4 : 5;
            var difficultyBuckets = new int[6];
            foreach (var pid in solved)
                if (summaries.TryGetValue(pid, out var sp)) difficultyBuckets[BucketOf(sp.Rating)]++;
            var verdictCounts = windowRows.GroupBy(x => x.Status).ToDictionary(g => g.Key, g => g.Count());
            var monthly = Enumerable.Range(0, 12).Select(offset =>
            {
                var month = now.ToOffset(tz).AddMonths(offset - 11);
                var monthRows = rows.Where(x => { var local = x.CreatedAt.ToOffset(tz).DateTime; return local.Year == month.Year && local.Month == month.Month; }).ToList();
                return new { month = month.ToString("yyyy-MM"), submissions = monthRows.Count, accepted = monthRows.Count(x => x.Status == "AC") };
            });
            // 按日期分组一次，近 7 天条 / 年热力图 / 活跃天数共用。
            var byDate = rows.GroupBy(x => DayOf(x.CreatedAt)).ToDictionary(g => g.Key, g => g.ToList());
            var activity = Enumerable.Range(0, 7).Select(offset =>
            {
                var day = today.AddDays(offset - 6);
                var daily = byDate.GetValueOrDefault(day) ?? [];
                return new { date = day.ToString("yyyy-MM-dd"), submissions = daily.Count, accepted = daily.Count(x => x.Status == "AC") };
            });
            var yearActivity = Enumerable.Range(0, 365).Select(offset =>
            {
                var day = today.AddDays(-offset);
                var daily = byDate.GetValueOrDefault(day) ?? [];
                return new { date = day.ToString("yyyy-MM-dd"), submissions = daily.Count, accepted = daily.Count(x => x.Status == "AC") };
            });
            var activeDays = byDate.Count;
            var windowActiveDays = windowRows.Select(x => DayOf(x.CreatedAt)).Distinct().Count();
            var streak = HonorsAuto.ComputeStreak(rows.Select(x => x.CreatedAt), today, SiteClock.OffsetMinutes(s.Data));
            // 最长连续提交天数：去重日期升序后线性扫描（打断了就重数）。
            int longestStreak = 0, run = 0;
            DateOnly? previous = null;
            foreach (var day in byDate.Keys.OrderBy(d => d))
            {
                run = previous.HasValue && day == previous.Value.AddDays(1) ? run + 1 : 1;
                if (run > longestStreak) longestStreak = run;
                previous = day;
            }
            // —— AC 难度成长曲线：可见题的首次 AC 时间 + 当时 rating（按时间升序） ——
            var firstAc = new Dictionary<string, DateTimeOffset>();
            foreach (var row in rows)
                if (row.Status == "AC" && visible.Contains(row.ProblemId) && (!firstAc.TryGetValue(row.ProblemId, out var t) || row.CreatedAt < t))
                    firstAc[row.ProblemId] = row.CreatedAt;
            var ratingTimeline = firstAc.OrderBy(kv => kv.Value).Select(kv => new { problemId = kv.Key, title = summaries.GetValueOrDefault(kv.Key)?.Title ?? "（题目已删除）", rating = summaries.GetValueOrDefault(kv.Key)?.Rating ?? 0, firstAcAt = kv.Value });
            // —— 周聚合（周一为界，近 8 周，最新在前）与周目标进度 ——
            var weekStart = WeekStart(today);
            var weekly = Enumerable.Range(0, 8).Select(offset =>
            {
                var ws = weekStart.AddDays(-offset * 7);
                var accepted = rows.Where(x => x.Status == "AC" && DayOf(x.CreatedAt) >= ws && DayOf(x.CreatedAt) < ws.AddDays(7))
                    .Select(x => x.ProblemId).Distinct().Count();
                return new { weekStart = ws.ToString("yyyy-MM-dd"), accepted };
            }).ToArray();
            // —— 成长值：纯派生，不落库（去重 AC / 已掌握复习 / 活跃天 / 连击） ——
            int masteredCount = user == null ? 0 : s.ReviewItems(user.Id).Count(i => !ReviewAuto.IsActive(i));
            int xp = solved.Length * 10 + masteredCount * 5 + activeDays * 2 + streak;
            int level = XpThresholds.Count(t => xp >= t);
            return Results.Ok(new
            {
                solvedProblemIds = solved, attemptedProblemIds = attempted,
                submissionCount = rows.Count, acceptedSubmissionCount = rows.Count(x => x.Status == "AC"),
                runningCount = rows.Count(x => JudgeQueue.IsActive(x.Status)),
                recent = rows.Where(x => visible.Contains(x.ProblemId)).Take(12),
                activity, difficultyBuckets, verdictCounts, monthly, activeDays, streak, longestStreak,
                yearActivity, ratingTimeline, weekly,
                goal = new { target = user?.WeeklyGoalAc ?? 0, thisWeek = weekly[0].accepted },
                xp, level, masteredCount,
                window = days == null ? null : (object?)new { days, submissionCount = windowRows.Count, acceptedSubmissionCount = windowRows.Count(x => x.Status == "AC"), verdictCounts, activeDays = windowActiveDays },
            });
        });
    }
}
