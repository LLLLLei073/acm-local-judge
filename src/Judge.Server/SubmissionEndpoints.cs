using System.Text.Json;
using Judge.Core;
using static Judge.Server.ServerContext;
using static Judge.Server.ServerHelpers;

namespace Judge.Server;

// 提交记录、提交、详情、取消、重评与 SSE 实时结果。
// 从 Program.cs 按业务域拆出（纯搬移）：处理器代码与拆分前逐字相同；启动期的取值经 ServerContext，
// 共享的辅助函数在 ServerHelpers。
public static class SubmissionEndpoints
{
    public static void MapSubmissionEndpoints(this WebApplication app)
    {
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
            RequireVisible(s, ctx, p);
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
            return new { submission, result = VisibleResult(s.Result(id), canViewSource), context = SubmissionViews.Context(s,id), source = canViewSource ? File.ReadAllText(Path.Combine(s.SubmissionDir(id), "source.cpp")) : "", userName = name, canViewSource };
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
            // 实时流与详情接口同一口径：作者本人与管理员看完整结果，其他人只看结果行。
            bool canView=ctx.Items["acmAdmin"] is true || (s.Submission(id)!.UserId is { } owner && owner == (ctx.Items["acmUser"] as User)?.Id);
            ctx.Response.ContentType = "text/event-stream"; ctx.Response.Headers.CacheControl = "no-cache";
            string previous = "";
            while (!ctx.RequestAborted.IsCancellationRequested)
            {
                var submission = s.Submission(id)!; var result = VisibleResult(s.Result(id), canView);
                string value = JsonSerializer.Serialize(new { submission, result, context }, Json.Compact);
                if (value != previous) { await ctx.Response.WriteAsync("data: " + value + "\n\n", ctx.RequestAborted); await ctx.Response.Body.FlushAsync(ctx.RequestAborted); previous = value; }
                if (!JudgeQueue.IsActive(submission.Status)) { if (submission.Status == "AC") ReviewBridgeWatcher.TryWriteback(s, submission); break; }
                await Task.Delay(300, ctx.RequestAborted);
            }
        });
    }
}
