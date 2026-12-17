// 荣誉自动规则：内测参与勋章+贡献值、年度勋章、打卡/里程碑/一血/AK、每日一题轮换。
// 全部幂等（重复触发不重复授予/加分）。触发时机：standings 与 activities/me 读取路径（仓库既有先例）。
namespace Judge.Server;

public static class HonorsAuto
{
    public const int TrainingContribution = 2;
    public const string TrainingMedalName = "内测勋章";
    public const string YearMedalSuffix = "年度勋章";

    // 确保 HonorDef 存在（缺则用默认值创建，管理员可后续改名/换图标）。
    public static HonorDef EnsureDef(Store store, string type, string name, string icon, string color, string description)
    {
        var existing = store.HonorDefs().FirstOrDefault(h => h.Type == type && h.Name == name);
        if (existing != null) return existing;
        return store.SaveHonorDef(new HonorDef { Type = type, Name = name, Icon = icon, Color = color, Description = description }, true);
    }

    // 内测参与：training 类型比赛有该用户的任意提交（任意判定）= 参加 → 内测勋章 + 贡献值 +2（每场一次）。
    public static bool GrantTrainingParticipation(Store store, Contest contest, string userId)
    {
        if (contest.Kind != "training") return false;
        var def = EnsureDef(store, "medal", TrainingMedalName, "🧪", "#1f8a8a", "参加一次内测（training 比赛）即可获得");
        if (store.UserHonors(userId).Any(uh => uh.HonorId == def.Id && uh.ContestId == contest.Id)) return false;
        store.SaveUserHonor(new UserHonor { UserId = userId, HonorId = def.Id, ContestId = contest.Id, Source = "auto" }, true);
        store.AddContribution(userId, TrainingContribution);
        store.AddNotification(new Notification { UserId = userId, Type = "honor", Title = "获得勋章：内测勋章", Body = "参加内测训练赛 + 贡献值 +2", ContestId = contest.Id });
        return true;
    }

    // 年度勋章：自然年内 formal+monthly+fun 三类比赛各 ≥1 场有该用户的有效 AC → 授予「{Y} 年度勋章」（每用户每年一枚）。
    // 「自然年」按站点时区切分（开赛时间换算到站点本地日历后再取年份）。
    public static bool GrantYearMedal(Store store, string userId, int year)
    {
        var def = EnsureDef(store, "medal", $"{year} {YearMedalSuffix}", "🏅", "#d97a1a", $"{year} 年度：正赛、月赛、娱乐赛各至少一场有有效过题");
        if (store.UserHonors(userId).Any(uh => store.HonorDefById(uh.HonorId) is { } d && d.Name == $"{year} {YearMedalSuffix}")) return false;
        // 三类（正赛/月赛/娱乐赛）各需一场该用户的有效 AC（比赛窗口内提交 AC）。
        var acs = store.AllSubmissions().Where(x => x.UserId == userId && x.Status == "AC").ToList();
        var offset = SiteClock.Offset(store.Data);
        bool HasValidAc(Contest c) => c.StartsAt is { } from && c.EndsAt is { } to && DateOnly.FromDateTime(from.ToOffset(offset).DateTime).Year == year
            && acs.Any(a => c.ProblemIds.Contains(a.ProblemId) && a.CreatedAt >= from && a.CreatedAt <= to);
        foreach (var kind in new[] { "formal", "monthly", "fun" })
            if (!store.Contests().Any(c => c.Kind == kind && HasValidAc(c))) return false;
        store.SaveUserHonor(new UserHonor { UserId = userId, HonorId = def.Id, Source = "auto" }, true);
        store.AddNotification(new Notification { UserId = userId, Type = "honor", Title = $"获得勋章：{year} 年度勋章", Body = "正赛、月赛、娱乐赛各有一场有效过题" });
        return true;
    }

    // —— 打卡 streak：连续站点自然日有任意提交；今天无提交则从昨天回数（断档归零，勋章不回收）。 ——
    // today 是站点时区下的今天（SiteClock.Today）；提交时刻按 offsetMinutes 换算到站点本地日后再比。
    public static int ComputeStreak(IEnumerable<DateTimeOffset> createdAts, DateOnly today, int offsetMinutes)
    {
        var offset = TimeSpan.FromMinutes(offsetMinutes);
        var days = createdAts.Select(x => DateOnly.FromDateTime(x.ToOffset(offset).DateTime)).ToHashSet();
        var cursor = days.Contains(today) ? today : today.AddDays(-1);
        int streak = 0;
        while (days.Contains(cursor)) { streak++; cursor = cursor.AddDays(-1); }
        return streak;
    }

    // 打卡勋章：连续天数达到阈值即发（7/30/100），按 HonorId 幂等。
    public static void GrantStreakMedals(Store store, string userId)
    {
        int streak = ComputeStreak(store.QuerySubmissions(userId: userId, limit: null).Select(x => x.CreatedAt), SiteClock.Today(store.Data), SiteClock.OffsetMinutes(store.Data));
        foreach (var (days, icon, color, desc) in new[] {
            (7, "📅", "#3267cd", "连续 7 天在测评机提交"),
            (30, "🔥", "#d97a1a", "连续 30 天在测评机提交"),
            (100, "🌟", "#aa00aa", "连续 100 天在测评机提交"),
        })
            if (streak >= days && !store.UserHonors(userId).Any(uh => store.HonorDefById(uh.HonorId) is { } d && d.Name == $"连续打卡 {days} 天"))
            {
                var def = EnsureDef(store, "medal", $"连续打卡 {days} 天", icon, color, desc);
                store.SaveUserHonor(new UserHonor { UserId = userId, HonorId = def.Id, Source = "auto" }, true);
                store.AddNotification(new Notification { UserId = userId, Type = "honor", Title = $"获得勋章：连续打卡 {days} 天", Body = desc });
            }
    }

    // 里程碑勋章：累计去重 AC 题数达到阈值，按 HonorId 幂等。
    public static readonly (int Target, string Name, string Icon, string Color)[] Milestones =
    [
        (10, "初露锋芒 · 10 AC", "🎯", "#008000"),
        (30, "渐入佳境 · 30 AC", "🚀", "#03a89d"),
        (100, "百题斩 · 100 AC", "💯", "#0000ff"),
        (300, "题海遨游 · 300 AC", "🌊", "#aa00aa"),
    ];
    public static int SolvedProblemCount(Store store, string userId) =>
        store.AllSubmissions().Where(x => x.UserId == userId && x.Status == "AC").Select(x => x.ProblemId).Distinct().Count();
    public static void GrantMilestones(Store store, string userId)
    {
        int solved = SolvedProblemCount(store, userId);
        foreach (var (target, name, icon, color) in Milestones)
            if (solved >= target && !store.UserHonors(userId).Any(uh => store.HonorDefById(uh.HonorId) is { } d && d.Name == name))
            {
                var def = EnsureDef(store, "medal", name, icon, color, $"累计通过 {target} 道不同的题目");
                store.SaveUserHonor(new UserHonor { UserId = userId, HonorId = def.Id, Source = "auto" }, true);
                store.AddNotification(new Notification { UserId = userId, Type = "honor", Title = $"获得勋章：{name}", Body = $"已累计通过 {target} 道不同的题目" });
            }
    }

    // 一血：按「比赛 × 题目」作用域——只有某场比赛时间窗内该题的首个 AC 才是这场比赛这道题的首杀。
    // 标识只在该场比赛内展示（比赛主页/比赛内题目页），出了这场比赛就不是首杀；非赛时练习 AC 不参与。
    // 比赛无时间窗（长期开放练习赛）不产生一血；个人模拟赛（mock）是单人 VP，一血没有比较意义，同样不发。
    public static Submission? FirstBlood(Store store, Contest contest, string problemId)
    {
        if (contest.Kind == "mock") return null;
        if (contest.StartsAt is not { } from || contest.EndsAt is not { } to) return null;
        return store.AllSubmissions()
            .Where(x => x.ProblemId == problemId && x.UserId != null && x.Status == "AC"
                && x.CreatedAt >= from && x.CreatedAt <= to)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).FirstOrDefault();
    }
    public static bool GrantFirstBlood(Store store, Contest contest, string problemId)
    {
        var first = FirstBlood(store, contest, problemId);
        if (first?.UserId == null) return false;
        var def = EnsureDef(store, "medal", "一血", "🩸", "#c23a3a", "在比赛中率先通过一道题目（该场比赛该题的首个 AC）");
        if (store.UserHonors(first.UserId).Any(uh => uh.HonorId == def.Id && uh.ContestId == contest.Id && uh.ProblemId == problemId)) return false;
        store.SaveUserHonor(new UserHonor { UserId = first.UserId, HonorId = def.Id, ContestId = contest.Id, ProblemId = problemId, Source = "auto" }, true);
        store.AddNotification(new Notification { UserId = first.UserId, Type = "honor", Title = "获得勋章：一血 🩸", Body = "你在比赛中率先通过了 " + (store.Problem(problemId)?.Title ?? "一道题目"), ContestId = contest.Id });
        return true;
    }

    // 一血规范化清扫：删除不再匹配「某场比赛该题窗口内首个 AC」的旧授予（旧口径练习首杀、题目移出比赛等）。
    // 启动时执行一次；授予本身在读路径幂等触发，无需周期清扫。
    public static void NormalizeFirstBloods(Store store)
    {
        var def = store.HonorDefs().FirstOrDefault(h => h.Name == "一血");
        if (def == null) return;
        var valid = new HashSet<(string UserId, string ContestId, string ProblemId)>(
            store.Contests().SelectMany(c => c.ProblemIds.Select(pid => (C: c, Pid: pid)))
                .Select(x => (Fb: FirstBlood(store, x.C, x.Pid), x.C.Id, x.Pid))
                .Where(x => x.Fb?.UserId != null)
                .Select(x => (x.Fb!.UserId!, x.Id, x.Pid)));
        foreach (var uh in store.AllUserHonors().Where(uh => uh.HonorId == def.Id))
            if (!valid.Contains((uh.UserId, uh.ContestId ?? "", uh.ProblemId))) store.DeleteUserHonor(uh.Id);
    }

    // AK 勋章：rated 比赛结算后全 AC 者，按 (userId, honorId, contestId) 幂等。
    public static bool GrantAk(Store store, Contest contest, string userId)
    {
        var def = EnsureDef(store, "medal", "AK 勋章", "👑", "#d97a1a", "在 rated 比赛中通过全部题目");
        if (store.UserHonors(userId).Any(uh => uh.HonorId == def.Id && uh.ContestId == contest.Id)) return false;
        store.SaveUserHonor(new UserHonor { UserId = userId, HonorId = def.Id, ContestId = contest.Id, Source = "auto" }, true);
        store.AddNotification(new Notification { UserId = userId, Type = "honor", Title = "获得勋章：AK 勋章 👑", Body = $"在 rated 比赛「{contest.Title}」中通过全部题目", ContestId = contest.Id });
        return true;
    }

    // —— 每日一题：手动优先；未指定的日期按日期哈希从已发布题库稳定轮换（同一天同一题，落库后不变）。 ——
    public static DailyChallenge ResolveDaily(Store store, string date)
    {
        var existing = store.DailyGet(date);
        if (existing != null) return existing;
        var published = store.ProblemSummaries().Where(p => p.Published).Select(p => p.Id).ToList();
        if (published.Count == 0) throw new InvalidDataException("题库中还没有已发布的题目，无法生成每日一题");
        var used = store.AllDailies().Select(d => d.ProblemId).ToHashSet();
        var candidates = published.Where(pid => !used.Contains(pid)).ToList();
        if (candidates.Count == 0) candidates = published;
        candidates.Sort(StringComparer.Ordinal);
        int hash = 0; unchecked { foreach (var ch in date) hash = hash * 31 + ch; }
        var pick = candidates[Math.Abs(hash) % candidates.Count];
        return store.DailySave(new DailyChallenge { Date = date, Id = date, ProblemId = pick, Source = "auto" });
    }
}
