namespace Judge.Server;

// A contest groups problems for the problemset browsing UI. The contest owns its problem list;
// deleting a problem removes it from every contest, deleting a contest never touches problems.
// A contest without a start time is an always-open practice set (CF "gym"-like); with a window it
// behaves like an AtCoder round: problems stay hidden until the start, and a rated contest settles
// an in-site Elo rating for its participants once it finishes.
// The contest also carries its public homepage: a markdown description, the setter / tester rosters
// (registered accounts), and a per-problem label (A, B, C… by default, editable by the admin).
public record Contest
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> ProblemIds { get; set; } = [];
    // problemId → 比赛内编号；缺省或留空时按顺序自动给 A、B、C…。
    public Dictionary<string, string> Labels { get; set; } = [];
    public List<string> SetterIds { get; set; } = [];
    public List<string> TesterIds { get; set; } = [];
    // 封榜：进行中排行榜在结束前 N 分钟对选手冻结（0 = 不封榜）。管理端始终实时。
    public int FreezeMinutes { get; set; }
    // 封榜规则：icpc = 结束前 N 分钟统一封榜（默认）；ccpc = 题号随「AC≥50 或 ≥20% 参赛选手做出」
    // 逐步揭晓、封榜固定为结束前 60 分钟且封榜后显示所有题号（判定仍隐藏）。
    public string FreezeRule { get; set; } = "icpc";
    // 比赛类型：formal 正赛（默认，ICPC 全功能）/ monthly 月赛 / fun 娱乐赛 / training 训练赛 /
    // mock 个人模拟赛（VP：由 /api/mock-contests 创建，赛后总结制——强制不计 rating、不发一血、不进公共列表）。
    // 娱乐赛与训练赛不计 rating；训练赛不提供排行榜。呈现按类型着色。
    public string Kind { get; set; } = "formal";

    public static readonly string[] Kinds = ["formal", "monthly", "fun", "training", "mock"];
    public DateTimeOffset? StartsAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public bool Rated { get; set; }
    public bool Settled { get; set; }

    public void Validate(IReadOnlySet<string> knownProblemIds, IReadOnlySet<string> knownUserIds)
    {
        if (Description is null || Labels is null || SetterIds is null || TesterIds is null || ProblemIds is null) throw new InvalidDataException("比赛字段不能为 null");
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > 100) throw new InvalidDataException("比赛标题应为 1–100 字符");
        if (Description.Length > 20000) throw new InvalidDataException("比赛简介不能超过 20000 字符");
        if (ProblemIds.Count > 1000) throw new InvalidDataException("一场比赛最多 1000 道题");
        if (ProblemIds.Distinct().Count() != ProblemIds.Count) throw new InvalidDataException("比赛内题目重复");
        if (ProblemIds.Any(id => !knownProblemIds.Contains(id))) throw new InvalidDataException("比赛包含不存在的题目");
        // 编号只保留比赛内题目的；允许留空表示自动编号。
        foreach (var stale in Labels.Keys.Where(k => !ProblemIds.Contains(k)).ToList()) Labels.Remove(stale);
        foreach (var (problemId, label) in Labels)
            if (label is null || label.Length > 16 || label.Any(char.IsWhiteSpace)) throw new InvalidDataException("题目编号应为不含空白、不超过 16 字符的文本（留空则自动编号）");
        var resolved = ProblemIds.Select((id, i) => Label(i, id)).ToList();
        if (resolved.Distinct(StringComparer.OrdinalIgnoreCase).Count() != resolved.Count) throw new InvalidDataException("比赛内题目编号重复：" + string.Join("、", resolved.GroupBy(x => x, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key)));
        foreach (var (roster, name) in new[] { (SetterIds, "出题人员"), (TesterIds, "内测人员") })
        {
            if (roster.Count > 200) throw new InvalidDataException(name + "名单最多 200 人");
            if (roster.Distinct().Count() != roster.Count) throw new InvalidDataException(name + "名单中有重复账号");
            if (roster.Any(id => !knownUserIds.Contains(id))) throw new InvalidDataException(name + "名单中包含不存在的账号");
        }
        if (EndsAt != null && StartsAt == null) throw new InvalidDataException("设置了结束时间但没有开始时间");
        if (StartsAt != null && EndsAt != null && EndsAt <= StartsAt) throw new InvalidDataException("结束时间必须晚于开始时间");
        if (FreezeMinutes is < 0 or > 240) throw new InvalidDataException("封榜时长应为 0–240 分钟（0 = 不封榜）");
        // 类型规范化：未知类型拒绝；娱乐赛/训练赛/个人模拟赛不计 rating；训练赛不提供排行榜（无封榜意义）。
        Kind = (Kind ?? "formal").Trim().ToLowerInvariant();
        if (!Kinds.Contains(Kind)) throw new InvalidDataException("未知比赛类型：应为 正赛 / 月赛 / 娱乐赛 / 训练赛 / 模拟赛");
        if (Kind is "fun" or "training" or "mock") Rated = false;
        if (Kind == "training") FreezeMinutes = 0;
        if (Kind == "mock") FreezeMinutes = 0;
        // 封榜规则规范化：ccpc 固定结束前 60 分钟封榜（封榜后显示所有题号）。
        FreezeRule = (FreezeRule ?? "icpc").Trim().ToLowerInvariant();
        if (FreezeRule is not ("icpc" or "ccpc")) throw new InvalidDataException("未知封榜规则：应为 ICPC 规则 或 CCPC 规则");
        if (FreezeRule == "ccpc") FreezeMinutes = 60;
    }

    // 第 index 题（0 起）的比赛内编号：管理员填写的优先，否则 A、B…Z、AA、AB…。
    public string Label(int index, string problemId)
        => Labels.TryGetValue(problemId, out var label) && !string.IsNullOrWhiteSpace(label) ? label.Trim() : AutoLabel(index);
    public static string AutoLabel(int index)
    {
        var text = "";
        for (int n = index; n >= 0; n = n / 26 - 1) text = (char)('A' + n % 26) + text;
        return text;
    }

    public string Phase(DateTimeOffset now) => StartsAt == null ? "open" : now < StartsAt ? "upcoming" : EndsAt != null && now >= EndsAt ? "finished" : "running";

    // Standing / rating computations only consider submissions inside this window.
    public (DateTimeOffset From, DateTimeOffset To) Window()
    {
        var from = StartsAt ?? DateTimeOffset.MinValue;
        var to = EndsAt ?? DateTimeOffset.MaxValue;
        return (from, to);
    }
}
