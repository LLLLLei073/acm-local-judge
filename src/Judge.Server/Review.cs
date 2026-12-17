// 错题本与间隔复习：一人一题一条；复习时 AC 推进间隔阶段，阶段走完即「已掌握」。
// 已掌握的条目不再删除而是标记保留（Status="mastered"），供成效统计与复习历史回看；
// 同步逻辑沿用 HonorsAuto 的读路径幂等先例（GET /api/review、/api/users/me、/api/activities 触发）。
namespace Judge.Server;

// 一条复习记录：登记时间、结果与当时所处阶段（阶段推进前）。倒序保存在 item.Log 里，上限 30 条。
public record ReviewLogEntry(DateTimeOffset At, string Result, int Stage);

public record ReviewItem
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string ProblemId { get; set; } = "";
    // active=在学；mastered=已走完间隔阶梯的存档。旧数据无此字段时反序列化为空串，读取按 active 处理。
    public string Status { get; set; } = "active";
    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.UtcNow;
    // 下次该复习的时间；<= now 即「今日到期」。新加入按首档间隔顺延一天。
    public DateTimeOffset NextDueAt { get; set; } = DateTimeOffset.UtcNow.AddDays(1);
    public int StageIndex { get; set; }
    public int ReviewCount { get; set; }
    public DateTimeOffset? LastReviewedAt { get; set; }
    // 最近一次复习结果：AC / WA；null = 从未登记（只到期未复习）。
    public string? LastResult { get; set; }
    // 错因标注（多选，白名单 ReviewAuto.ErrorReasons）：入本/登记复习时可记，弱项分析按错因聚合分布。
    public List<string> Reasons { get; set; } = [];
    // 到期提醒的幂等标记：站点时区下的今天提醒过就不再发（站内信 type=review）。
    public DateTimeOffset? LastNotifiedAt { get; set; }
    // 复习历史（最新在前，上限 30 条）：手动登记与读路径自动推进共用。
    public List<ReviewLogEntry> Log { get; set; } = [];
    public DateTimeOffset MasteredAt { get; set; }
}

public static class ReviewSchedule
{
    // 间隔阶梯（天）：每次复习 AC 后按下一档顺延；走完最后一档视为已掌握。
    public static readonly int[] IntervalDays = [1, 2, 4, 7, 15];
    public static DateTimeOffset NextDue(int stageIndex, DateTimeOffset from) =>
        from.AddDays(IntervalDays[Math.Clamp(stageIndex, 0, IntervalDays.Length - 1)]);
}

public static class ReviewAuto
{
    // 错因白名单：前端 chips 与服务端校验共用；统计（reasonCounts）按这些口径聚合。
    public static readonly string[] ErrorReasons = ["看错题意", "贪快没想清", "算法不会", "实现bug", "边界没卡", "其他"];

    // 清洗多选错因：去空白、去重、只留白名单内的值；非法值直接拒绝（防脏数据进统计）。
    public static List<string> CleanReasons(IEnumerable<string>? reasons)
    {
        var cleaned = (reasons ?? []).Select(r => r.Trim()).Where(r => r.Length > 0).Distinct().ToList();
        if (cleaned.Any(r => !ErrorReasons.Contains(r))) throw new InvalidDataException("错因标注包含未定义的选项");
        if (cleaned.Count > ErrorReasons.Length) throw new InvalidDataException("错因标注数量超出上限");
        return cleaned;
    }

    public static bool IsActive(ReviewItem item) => item.Status != "mastered";

    // 幂等同步：active 条目在 LastReviewedAt 之后出现新 AC → 推进阶段；今日到期且今天未提醒 → 发站内信。
    // 手动登记（POST .../review）已推进过的不会重复推进（以 LastReviewedAt 为界）。
    public static void Sync(Store store, string userId)
    {
        var acs = store.QuerySubmissions(userId: userId, status: "AC", limit: null).ToList();
        var now = DateTimeOffset.UtcNow;
        int dueToday = 0;
        foreach (var item in store.ReviewItems(userId))
        {
            if (!IsActive(item)) continue;
            var last = item.LastReviewedAt ?? item.AddedAt;
            if (acs.Any(a => a.ProblemId == item.ProblemId && a.CreatedAt > last))
                Advance(store, item, "AC", now);
            // 到期提醒（按条幂等：LastNotifiedAt 记录的是日期粒度）。Advance 后可能已顺延，重读最新状态判断。
            var fresh = store.ReviewItem(item.Id);
            if (fresh is null || !IsActive(fresh) || fresh.NextDueAt > now) continue;
            if (fresh.LastNotifiedAt is { } notified && SiteClock.DayOf(store.Data, notified) == SiteClock.Today(store.Data)) continue;
            fresh.LastNotifiedAt = now;
            store.SaveReviewItem(fresh);
            dueToday++;
        }
        if (dueToday > 0)
            store.AddNotification(new Notification { UserId = userId, Type = "review", Title = "错题复习提醒", Body = $"有 {dueToday} 道错题今日到期——复习时 AC 会顺延间隔，WA 保持逾期。" });
    }

    // 推进一次复习登记（提交 AC 自动触发或手动登记共用）。result=AC 推阶段；WA 只记结果。
    // 已掌握（阶段走完）保留条目并置 Status="mastered"——返回 true 表示刚掌握。
    public static bool Advance(Store store, ReviewItem item, string result, DateTimeOffset now)
    {
        item.ReviewCount++;
        item.LastReviewedAt = now;
        item.LastResult = result;
        item.Log.Insert(0, new ReviewLogEntry(now, result, item.StageIndex));
        if (item.Log.Count > 30) item.Log.RemoveRange(30, item.Log.Count - 30);
        if (result == "AC")
        {
            item.StageIndex++;
            if (item.StageIndex >= ReviewSchedule.IntervalDays.Length)
            {
                item.Status = "mastered";
                item.MasteredAt = now;
                store.SaveReviewItem(item);
                return true; // 已掌握
            }
            item.NextDueAt = ReviewSchedule.NextDue(item.StageIndex, now);
        }
        store.SaveReviewItem(item);
        return false;
    }
}
