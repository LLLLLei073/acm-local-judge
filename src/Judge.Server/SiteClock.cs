namespace Judge.Server;

// 站点时区：所有面向用户的「日 / 周 / 月 / 年」口径都从这里取，前端经 /api/features 拿到同一个偏移量
// （web/src/domain/siteClock.ts）。此前全站按 UTC 自然日切分，在 UTC+8 下凌晨 0–8 点的提交会算到前一天。
// 偏移用「分钟」而不是时区名：不依赖服务器的 tzdata，也不受系统时区设置影响。
public static class SiteClock
{
    public const int DefaultOffsetMinutes = 8 * 60;

    // settings.json 的 tzOffsetMinutes 优先，其次环境变量 ACM_TZ_OFFSET；超出常规范围视为未配置。
    public static int OffsetMinutes(string data)
    {
        var settings = ServerSettings.Read(data);
        var raw = settings.TryGetValue("tzOffsetMinutes", out var value) && value.Trim().Length > 0 ? value.Trim() : Environment.GetEnvironmentVariable("ACM_TZ_OFFSET");
        return int.TryParse(raw, out var minutes) && minutes is >= -12 * 60 and <= 14 * 60 ? minutes : DefaultOffsetMinutes;
    }

    // 批量处理时间戳时取一次偏移，逐条 ToOffset。
    public static TimeSpan Offset(string data) => TimeSpan.FromMinutes(OffsetMinutes(data));

    // 站点时区下的「现在」（带偏移的 DateTimeOffset，DateTime 部分即站点本地时间）。
    public static DateTimeOffset Now(string data) => DateTimeOffset.UtcNow.ToOffset(Offset(data));

    // 某个时刻在站点时区下的自然日。
    public static DateOnly DayOf(string data, DateTimeOffset moment) => DateOnly.FromDateTime(moment.ToOffset(Offset(data)).DateTime);

    public static DateOnly Today(string data) => DayOf(data, DateTimeOffset.UtcNow);

    // daily 表与每日一题使用的日期键（yyyy-MM-dd）。
    public static string TodayKey(string data) => Today(data).ToString("yyyy-MM-dd");
}
