using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Judge.Core;

namespace Judge.Server;

// 回解（contest-review）本地联动桥：AcM 自动拉取回解「每日计划」（GET /api/training/day），
// 对其中的 CF 题自动抓题入库并挂进题单「回解·每日计划」（滚动更新为当日内容）；AC 后把重做结果
// 回写回解（attempts + review complete）。功能分散原则：复习调度权在回解——回解题不进 AcM 错题本。
// 回解仅接受本机回环访问（非 GET 需 x-review-app: 1 头），因此桥只在 AcM 与回解同机运行时可用；
// 上云后探测自然失败、功能降级，不影响其它模块。
// 出站安全（先例 CodeforcesScrape.PageBase）：桥地址仅来自操作员配置（settings.json / ACM_REVIEW_BRIDGE），
// 永不由用户输入；仅 http/https；回环地址仅因显式配置出现。
public static class ReviewBridge
{
    public const string PlanListTitle = "回解·每日计划";
    // 回解题的结构化映射标签：CF + 回解 key（key 形如 contestId:index，如 1900:1A），双向可逆；
    // 严格匹配数字:题号形态，避免与用户自起的 "CFxxx" 普通标签混淆。
    private static readonly Regex BridgeTagRegex = new(@"^CF(\d{1,6}:[A-Za-z]\d?)$", RegexOptions.Compiled);
    private static readonly Regex BridgeKeyRegex = new(@"^\d{1,6}:[A-Za-z]\d?$", RegexOptions.Compiled);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    public static bool IsBridgeKey(string key) => BridgeKeyRegex.IsMatch(key);
    public static string TagFromKey(string key) => "CF" + key;
    public static string? BridgeTag(Problem p) => BridgeTag(p.Tags);
    public static string? BridgeTag(IEnumerable<string>? tags) => (tags ?? []).FirstOrDefault(t => BridgeTagRegex.IsMatch(t));
    public static string? BridgeKey(Problem p) => BridgeTag(p) is { } tag ? tag["CF".Length..] : null;
    public static string? BridgeKey(IEnumerable<string>? tags) => BridgeTag(tags) is { } tag ? tag["CF".Length..] : null;

    // —— 低层请求：统一带 x-review-app 应用标识头（回解对非 GET 请求的硬性要求） ——
    private static async Task<JsonNode?> SendAsync(string url, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, url + path);
        req.Headers.Add("x-review-app", "1");
        if (body != null) req.Content = new StringContent(Json.Write(body), Encoding.UTF8, "application/json");
        using var res = await Http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new InvalidDataException($"回解接口 {path} 返回 {(int)res.StatusCode}：{Truncate(text, 200)}");
        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
    }
    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    public static async Task<bool> HealthAsync(string url, CancellationToken ct)
    {
        var node = await SendAsync(url, HttpMethod.Get, "/api/health", null, ct);
        return node?["ok"]?.GetValue<bool>() == true;
    }

    // 逐题抓取可能撞上 CF 抓取节流（3s/题）：等待一个间隔后重试一次，再失败才记 skipped。
    private static async Task<Problem> ScrapeWithRetryAsync(Store store, string key, CancellationToken ct)
    {
        try { return await CodeforcesScrape.ScrapeAsync(key, ct, store.Data); }
        catch (InvalidDataException ex) when (ex.Message.Contains("太频繁"))
        {
            await Task.Delay(3300, ct);
            return await CodeforcesScrape.ScrapeAsync(key, ct, store.Data);
        }
    }

    public static async Task<JsonNode?> FetchDayAsync(string url, CancellationToken ct)
        => await SendAsync(url, HttpMethod.Get, "/api/training/day", null, ct);

    // 展平每日计划：review[]（kind=due/pending/reflection/evaluation）+ newProblems[]（kind=new）。
    public static IEnumerable<(JsonObject Node, string Kind)> PlanItems(JsonNode day)
    {
        if (day["review"] is JsonArray review)
            foreach (var node in review.OfType<JsonObject>())
                if (node["key"] is { } k && k.GetValue<string>().Length > 0)
                    yield return (node, node["kind"]?.GetValue<string>() ?? "due");
        if (day["newProblems"] is JsonArray fresh)
            foreach (var node in fresh.OfType<JsonObject>())
                if (node["key"] is { } k2 && k2.GetValue<string>().Length > 0)
                    yield return (node, "new");
    }

    public sealed record SyncItem(string Key, string Kind, string? ProblemId, string Action, string? Reason);
    public sealed record SyncResult(string PlanDate, List<SyncItem> Items, string ListId, int ListCount);

    // 每日计划同步：CF 题自动抓题入库（已存在则复用），题单「回解·每日计划」滚动重置为当日内容。
    // 非 CF（AtCoder 等）或抓题失败（如交互题无测试点）的项记 skipped 原因，不中断整次同步。
    public static async Task<SyncResult> SyncDailyAsync(Store store, string url, string userId, CancellationToken ct)
    {
        var day = await FetchDayAsync(url, ct) ?? throw new InvalidDataException("回解未返回每日计划");
        var planDate = day["date"]?.GetValue<string>() ?? SiteClock.TodayKey(store.Data);
        var summaries = store.ProblemSummaries();
        var items = new List<SyncItem>();
        var planIds = new List<string>();
        foreach (var (node, kind) in PlanItems(day))
        {
            var key = node["key"]!.GetValue<string>();
            var source = node["source"]?.GetValue<string>() ?? "cf";
            if (source != "cf" || !IsBridgeKey(key))
            {
                items.Add(new SyncItem(key, kind, null, "skipped", source != "cf" ? "非 CF 题（AtCoder 等），暂不支持导入" : "key 格式无法识别"));
                continue;
            }
            var tag = TagFromKey(key);
            var existing = summaries.FirstOrDefault(p => p.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))?.Id;
            if (existing != null)
            {
                planIds.Add(existing);
                items.Add(new SyncItem(key, kind, existing, "existing", null));
                continue;
            }
            try
            {
                // 回解 key 是 contestId:index（1234:A），抓题解析器只认简写（1234A）——转换后复用现有抓题管线。
                var p = await ScrapeWithRetryAsync(store, key.Replace(":", ""), ct);
                p.Tags = [tag];
                p.Published = true;
                store.Save(p, true);
                planIds.Add(p.Id);
                items.Add(new SyncItem(key, kind, p.Id, "imported", null));
            }
            catch (Exception ex)
            {
                items.Add(new SyncItem(key, kind, null, "skipped", "抓题失败：" + Truncate(ex.Message, 120)));
            }
        }
        // find-or-create 题单并滚动重置为当日计划内容（题目本体常驻题库，题单只是「今天做这些」的呈现）。
        var list = store.Lists(userId).FirstOrDefault(l => l.Title == PlanListTitle)
            ?? new ProblemList { UserId = userId, Title = PlanListTitle, Description = "由回解每日计划自动同步，滚动更新为当日内容" };
        list.ProblemIds = planIds;
        list.UpdatedAt = DateTimeOffset.UtcNow;
        store.SaveList(list);
        return new SyncResult(planDate, items, list.Id, list.ProblemIds.Count);
    }

    // AC 回写：先记一次做题尝试（independent），autoComplete 再读-改-写标记复习完成（mastered）。
    // 回解侧已是 mastered 则直接跳过（幂等）；PUT review 要求完整 review 对象（reviewSchema 校验）。
    public static async Task<string> WritebackAsync(Store store, string url, string userId, Problem problem, bool autoComplete, CancellationToken ct)
    {
        var key = BridgeKey(problem) ?? throw new InvalidDataException("该题不是回解导入的题目（缺少 CF 桥标签）");
        var rows = store.QuerySubmissions(userId: userId, problemId: problem.Id).OrderBy(x => x.CreatedAt).ToList();
        var ac = rows.LastOrDefault(x => x.Status == "AC");
        var minutes = rows.Count == 0 || ac == null ? 1 : Math.Max(1, (int)Math.Round((ac.CreatedAt - rows[0].CreatedAt).TotalMinutes));
        var path = "/api/problems/" + Uri.EscapeDataString(key);
        var detail = await SendAsync(url, HttpMethod.Get, path, null, ct);
        var review = detail?["review"] as JsonObject ?? throw new InvalidDataException("回解题目缺少复习状态，无法回写");
        if (string.Equals(review["status"]?.GetValue<string>(), "mastered", StringComparison.OrdinalIgnoreCase)) return "already-mastered";
        await SendAsync(url, HttpMethod.Post, path + "/attempts", new { result = "independent", minutes, note = "AcM 重做 AC（AcM测评机）" }, ct);
        if (!autoComplete) return "attempt-recorded";
        review["status"] = "mastered";
        review["nextReview"] = null;
        review["awaitingEvaluation"] = null;
        if (review["firstRedoAt"] is not { } fr || fr.GetValue<string>() is not { Length: > 0 }) review["firstRedoAt"] = DateTimeOffset.UtcNow.ToString("O");
        await SendAsync(url, HttpMethod.Put, path + "/review", new { review, action = "complete" }, ct);
        return "completed";
    }

    // 从 AcM 全量提交生成供回解反向拉取的只读数据面（judge-data 端点）。
    public static object JudgeData(Store store, DateTimeOffset? since)
    {
        var summaries = store.ProblemSummaries().ToDictionary(p => p.Id);
        var users = store.Users().ToDictionary(u => u.Id, u => u.Name);
        var rows = store.AllSubmissions().Where(x => x.UserId != null && (since == null || x.CreatedAt >= since.Value)).ToList();
        var problems = rows.GroupBy(x => x.ProblemId).Select(g =>
        {
            summaries.TryGetValue(g.Key, out var summary);
            var acs = g.Where(x => x.Status == "AC").OrderBy(x => x.CreatedAt).ToList();
            var last = g.OrderByDescending(x => x.CreatedAt).First();
            return new
            {
                problemId = g.Key,
                title = summary?.Title ?? "",
                cfKey = summary == null ? null : BridgeKey(summary.Tags),
                submissions = g.Count(),
                acCount = acs.Count,
                firstAcAt = acs.FirstOrDefault()?.CreatedAt,
                lastAcAt = acs.LastOrDefault()?.CreatedAt,
                lastStatus = last.Status,
                lastSubmittedAt = last.CreatedAt,
            };
        }).OrderByDescending(p => p.lastSubmittedAt).ToList();
        var recent = rows.OrderByDescending(x => x.CreatedAt).Take(50).Select(x => new
        {
            id = x.Id,
            problemId = x.ProblemId,
            title = x.Title,
            status = x.Status,
            createdAt = x.CreatedAt,
            userName = users.GetValueOrDefault(x.UserId ?? "", ""),
            cfKey = summaries.TryGetValue(x.ProblemId, out var s2) ? BridgeKey(s2.Tags) : null,
        });
        return new { generatedAt = DateTimeOffset.UtcNow, problems, recent };
    }
}

// 本地自动探测：每 60s 探一次回解健康；在线且当日计划未同步 → 自动拉取（幂等：题按 tag 去重）。
// 状态保存在进程内存，供 /api/review-bridge/status 展示（仿 SubmitLimiter 的静态状态先例）。
public sealed class ReviewBridgeWatcher(Store store) : BackgroundService
{
    private static readonly object StateLock = new();
    private static bool connected;
    private static DateTimeOffset? lastCheckAt, lastSyncAt;
    private static string? lastError, lastSyncDate;
    private static ReviewBridge.SyncResult? lastSummary;

    public static (bool Connected, DateTimeOffset? LastCheckAt, DateTimeOffset? LastSyncAt, string? LastError, string? PlanDate, ReviewBridge.SyncResult? Summary) Snapshot()
    {
        lock (StateLock) return (connected, lastCheckAt, lastSyncAt, lastError, lastSyncDate, lastSummary);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
        while (true)
        {
            // 停机令牌一路传到 HTTP 调用：服务停止时在途的探测立刻取消，而不是跑完再退出。
            try { await TickAsync(store, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch { /* 状态已在 Tick 内记录，周期继续 */ }
            try { await timer.WaitForNextTickAsync(stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    // 探测 + 当日计划自动同步；手动 POST /api/review-bridge/sync 走同一入口（userId=调用者；后台探测传 null 回落第一个账号=站长）。
    // 返回机器可读结果字符串。
    public static async Task<string> TickAsync(Store store, CancellationToken ct, string? userId = null)
    {
        var url = ServerSettings.ReviewBridgeUrl(store.Data);
        if (url.Length == 0) { Record(false, "未配置回解桥地址（管理端「运行环境」可配置）"); return "not-configured"; }
        try
        {
            if (!await ReviewBridge.HealthAsync(url, ct)) throw new InvalidDataException("回解健康检查未通过 /api/health");
            var day = await ReviewBridge.FetchDayAsync(url, ct) ?? throw new InvalidDataException("回解未返回每日计划");
            var planDate = day["date"]?.GetValue<string>() ?? "";
            lock (StateLock) { connected = true; lastCheckAt = DateTimeOffset.UtcNow; lastError = null; }
            if (planDate.Length > 0 && lastSyncDate == planDate)
            {
                lock (StateLock) lastSyncAt = DateTimeOffset.UtcNow;
                return "already-synced";
            }
            var owner = (userId != null ? store.User(userId) : null) ?? store.Users().FirstOrDefault() ?? throw new InvalidDataException("还没有账号，请先在 OJ 页面注册后再同步");
            var result = await ReviewBridge.SyncDailyAsync(store, url, owner.Id, ct);
            lock (StateLock) { lastSyncAt = DateTimeOffset.UtcNow; lastSyncDate = result.PlanDate; lastSummary = result; }
            return "synced";
        }
        catch (Exception ex)
        {
            Record(false, ex.Message);
            return ex.Message.Contains("未配置") ? "not-configured" : "unreachable";
        }
    }

    private static void Record(bool ok, string? error)
    {
        lock (StateLock) { connected = ok; lastCheckAt = DateTimeOffset.UtcNow; lastError = error; }
    }

    // AC 回写挂点（读路径幂等惯例）：AC 且题带回解桥标签 → 后台 fire-and-forget；
    // 失败只静默（下次 AC 或手动「回写回解」再试；回解侧 mastered 状态保证幂等），绝不阻塞评测流。
    public static void TryWriteback(Store store, Submission submission)
    {
        try
        {
            var url = ServerSettings.ReviewBridgeUrl(store.Data);
            if (url.Length == 0 || submission.UserId == null) return;
            var problem = store.Problem(submission.ProblemId);
            if (problem == null || ReviewBridge.BridgeTag(problem) == null) return;
            var autoComplete = ServerSettings.ReviewBridgeAutoComplete(store.Data);
            _ = Task.Run(async () =>
            {
                try { await ReviewBridge.WritebackAsync(store, url, submission.UserId!, problem, autoComplete, CancellationToken.None); }
                catch { /* 回解未运行/网络失败：由手动回写或下次 AC 兜底 */ }
            });
        }
        catch { /* 挂点本身绝不抛出 */ }
    }
}
