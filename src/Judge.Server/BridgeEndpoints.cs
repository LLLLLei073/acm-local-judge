using Judge.Core;
using static Judge.Server.ServerContext;
using static Judge.Server.ServerHelpers;

namespace Judge.Server;

// 回解（contest-review）联动：状态 / 手动同步 / 今日计划 / 手动回写 / 反向数据面。
// 从 Program.cs 按业务域拆出（纯搬移）：处理器代码与拆分前逐字相同；启动期的取值经 ServerContext，
// 共享的辅助函数在 ServerHelpers。
public static class BridgeEndpoints
{
    public static void MapBridgeEndpoints(this WebApplication app)
    {
        // —— 回解（contest-review）本地联动桥：状态 / 手动同步 / 今日计划视图 / 手动回写 / 反向数据面 ——
        app.MapGet("/api/review-bridge/status", (Store s, HttpContext ctx) =>
        {
            var (connected, lastCheckAt, lastSyncAt, lastError, planDate, _) = ReviewBridgeWatcher.Snapshot();
            var url = ServerSettings.ReviewBridgeUrl(s.Data);
            // judgeToken 能打开 judge-data（全站提交汇总与带姓名的最近提交）：只下发给管理员。
            // 选手侧拿到 null；回解侧自行从 data/settings.json 或环境变量取同一个令牌。
            bool admin = ctx.Items["acmAdmin"] is true;
            return new
            {
                configured = url.Length > 0,
                url = url.Length > 0 ? url : null,
                connected, lastCheckAt, lastSyncAt, lastError, planDate,
                autoComplete = ServerSettings.ReviewBridgeAutoComplete(s.Data),
                judgeToken = admin ? ServerSettings.ReviewBridgeToken(s.Data) : null,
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
    }
}
