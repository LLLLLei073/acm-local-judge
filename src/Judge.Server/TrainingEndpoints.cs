using Judge.Core;
using static Judge.Server.ServerContext;
using static Judge.Server.ServerHelpers;

namespace Judge.Server;

// 错题本与间隔复习；笔记；题单；个人模拟赛；CF 真赛预览与 AC 历史导入。
// 从 Program.cs 按业务域拆出（纯搬移）：处理器代码与拆分前逐字相同；启动期的取值经 ServerContext，
// 共享的辅助函数在 ServerHelpers。
public static class TrainingEndpoints
{
    public static void MapTrainingEndpoints(this WebApplication app)
    {
        // —— 错题本与间隔复习：GET 读路径幂等同步（先例 HonorsAuto / ReviewAuto）；已掌握条目保留为存档 ——
        app.MapGet("/api/review", (Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            ReviewAuto.Sync(s, me.Id);
            var now = DateTimeOffset.UtcNow;
            var items = s.ReviewItems(me.Id);
            var problems = s.ProblemSummaries().ToDictionary(p => p.Id);
            object Row(ReviewItem item) => new
            {
                id = item.Id, problemId = item.ProblemId, status = item.Status == "mastered" ? "mastered" : "active",
                title = problems.TryGetValue(item.ProblemId, out var p) ? p.Title : "（题目已删除）",
                rating = problems.TryGetValue(item.ProblemId, out var p2) ? p2.Rating : 0,
                nextDueAt = item.NextDueAt, stageIndex = item.StageIndex, reviewCount = item.ReviewCount,
                lastReviewedAt = item.LastReviewedAt, lastResult = item.LastResult, due = item.NextDueAt <= now,
                reasons = item.Reasons,
                masteredAt = item.Status == "mastered" ? (DateTimeOffset?)item.MasteredAt : null,
                log = item.Log.Take(10).Select(l => new { at = l.At, result = l.Result, stage = l.Stage }),
            };
            var active = items.Where(ReviewAuto.IsActive).ToList();
            var mastered = items.Where(i => !ReviewAuto.IsActive(i)).OrderByDescending(i => i.MasteredAt).Take(20).ToList();
            // 建议加入：有提交、从未 AC、不在本本的已发布题；按尝试次数加权（错得越多越该进本），同级按难度升序。
            var inBook = items.Select(i => i.ProblemId).ToHashSet();
            var rows = s.QuerySubmissions(userId: me.Id, limit: null);
            var solvedIds = rows.Where(x => x.Status == "AC").Select(x => x.ProblemId).ToHashSet();
            var attemptsByProblem = rows.GroupBy(x => x.ProblemId).ToDictionary(g => g.Key, g => g.Count());
            var lastByProblem = new Dictionary<string, Submission>();
            foreach (var row in rows) if (!lastByProblem.ContainsKey(row.ProblemId)) lastByProblem[row.ProblemId] = row;
            var suggestions = lastByProblem.Values
                .Where(x => !solvedIds.Contains(x.ProblemId) && !inBook.Contains(x.ProblemId))
                .Where(x => problems.TryGetValue(x.ProblemId, out var p) && p.Published)
                .OrderByDescending(x => attemptsByProblem.GetValueOrDefault(x.ProblemId)).ThenBy(x => problems[x.ProblemId].Rating).Take(50)
                .Select(x => new { problemId = x.ProblemId, title = problems[x.ProblemId].Title, rating = problems[x.ProblemId].Rating, attempts = attemptsByProblem.GetValueOrDefault(x.ProblemId), lastStatus = x.Status });
            // 复习成效：阶段漏斗（在学条目分布）与各阶段 AC 率（全部复习历史聚合）。
            var stageCounts = new int[ReviewSchedule.IntervalDays.Length];
            foreach (var item in active) if (item.StageIndex < stageCounts.Length) stageCounts[item.StageIndex]++;
            var logAll = items.SelectMany(i => i.Log).ToList();
            var passRateByStage = Enumerable.Range(0, ReviewSchedule.IntervalDays.Length).Select(stage =>
            {
                var at = logAll.Count(l => l.Stage == stage);
                var ac = logAll.Count(l => l.Stage == stage && l.Result == "AC");
                return new { stage, reviews = at, accepted = ac, rate = at == 0 ? 0 : Math.Round(ac * 100.0 / at) };
            });
            return new
            {
                due = active.Where(i => i.NextDueAt <= now).Select(Row),
                upcoming = active.Where(i => i.NextDueAt > now).Select(Row),
                mastered = mastered.Select(Row),
                suggestions,
                errorReasons = ReviewAuto.ErrorReasons,
                stats = new { activeCount = active.Count, masteredCount = items.Count - active.Count, totalReviews = items.Sum(i => i.ReviewCount), stageCounts, passRateByStage, reasonCounts = items.SelectMany(i => i.Reasons).GroupBy(r => r).ToDictionary(g => g.Key, g => g.Count()) },
            };
        });
        // 加入错题本：已在本内视为「立即到期」；已掌握的重新加入则回到第 0 阶段重走间隔（历史保留）。
        // nextDueAt 仅管理端可传（测试/自定义首期）。
        app.MapPost("/api/review", (ReviewBody body, Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            var pid = (body.ProblemId ?? "").Trim();
            var p = s.Problem(pid) ?? throw new KeyNotFoundException("题目不存在");
            if (!p.Published && ctx.Items["acmAdmin"] is not true) throw new KeyNotFoundException("题目不存在");
            var now = DateTimeOffset.UtcNow;
            var existing = s.ReviewItemFor(me.Id, pid);
            if (existing != null)
            {
                if (!ReviewAuto.IsActive(existing)) { existing.Status = "active"; existing.StageIndex = 0; existing.MasteredAt = default; existing.NextDueAt = now; }
                else existing.NextDueAt = now;
                if (body.Reasons != null) existing.Reasons = ReviewAuto.CleanReasons(body.Reasons);
                s.SaveReviewItem(existing);
                return Results.Json(existing);
            }
            var item = new ReviewItem { UserId = me.Id, ProblemId = pid, AddedAt = now, NextDueAt = now.AddDays(ReviewSchedule.IntervalDays[0]), Reasons = ReviewAuto.CleanReasons(body.Reasons) };
            if (ctx.Items["acmAdmin"] is true && body.NextDueAt is { } due) item.NextDueAt = due;
            s.SaveReviewItem(item);
            return Results.Json(item);
        });
        // 手动登记一次复习（AC 推进间隔阶段 / WA 只记结果；无需重新提交评测）。已掌握存档不可登记。
        app.MapPost("/api/review/{id}/review", (string id, ReviewResultBody body, Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            var item = s.ReviewItem(id) ?? throw new KeyNotFoundException("复习条目不存在");
            if (item.UserId != me.Id && ctx.Items["acmAdmin"] is not true) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!ReviewAuto.IsActive(item)) throw new InvalidDataException("该题已掌握（存档中）；如需重新练习，请从题目页再次加入错题本");
            if (body.Reasons != null) item.Reasons = ReviewAuto.CleanReasons(body.Reasons);
            var result = (body.Result ?? "").Trim().ToUpperInvariant();
            if (result is not ("AC" or "WA")) throw new InvalidDataException("result 必须是 AC 或 WA");
            bool mastered = ReviewAuto.Advance(s, item, result, DateTimeOffset.UtcNow);
            var updated = s.ReviewItem(id);
            return Results.Json(new { mastered, item = updated });
        });
        // 移出错题本（本人或管理端）。
        app.MapDelete("/api/review/{id}", (string id, Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            var item = s.ReviewItem(id) ?? throw new KeyNotFoundException("复习条目不存在");
            if (item.UserId != me.Id && ctx.Items["acmAdmin"] is not true) return Results.StatusCode(StatusCodes.Status403Forbidden);
            return s.DeleteReviewItem(id) ? Results.NoContent() : Results.NotFound();
        });

        // —— 题目笔记：一人一题一条；清空正文即删除 ——
        app.MapGet("/api/problems/{id}/note", (string id, Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            if (s.Problem(id) == null) throw new KeyNotFoundException("题目不存在");
            return Results.Json(s.Note(me.Id, id));
        });
        app.MapPut("/api/problems/{id}/note", (string id, NoteBody body, Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            if (s.Problem(id) == null) throw new KeyNotFoundException("题目不存在");
            var text = (body.Body ?? "").Trim();
            var existing = s.Note(me.Id, id);
            if (text.Length == 0)
            {
                if (existing != null) s.DeleteNote(existing.Id);
                return Results.NoContent();
            }
            if (text.Length > 50000) throw new InvalidDataException("笔记不能超过 50000 字符");
            var note = existing ?? new Note { UserId = me.Id, ProblemId = id };
            note.Body = text;
            note.UpdatedAt = DateTimeOffset.UtcNow;
            s.SaveNote(note);
            return Results.Json(note);
        });
        // 全部笔记（最新更新在前），错题本页的「笔记」页签用；AI 周报以 weekly-、模拟赛复盘以 mock- 伪题目 id 存进同一张表。
        app.MapGet("/api/notes", (Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            var names = s.ProblemSummaries().ToDictionary(p => p.Id, p => p.Title);
            string TitleOf(string problemId) => problemId.StartsWith("weekly-", StringComparison.Ordinal) ? "训练周报 " + problemId["weekly-".Length..]
                : problemId.StartsWith("mock-", StringComparison.Ordinal) ? "模拟赛复盘" : names.GetValueOrDefault(problemId, "（题目已删除）");
            return s.Notes(me.Id).Select(n => new { n.Id, n.ProblemId, title = TitleOf(n.ProblemId), weekly = n.ProblemId.StartsWith("weekly-", StringComparison.Ordinal), mockReview = n.ProblemId.StartsWith("mock-", StringComparison.Ordinal), n.Body, n.CreatedAt, n.UpdatedAt });
        });
        // 直接写笔记（AI 周报等非题目笔记的唯一入口；题目笔记仍走 PUT /api/problems/{id}/note）。
        app.MapPost("/api/notes", (NewNoteBody body, Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            var pid = (body.ProblemId ?? "").Trim();
            var text = (body.Body ?? "").Trim();
            if (text.Length == 0) throw new InvalidDataException("笔记内容不能为空");
            if (text.Length > 50000) throw new InvalidDataException("笔记不能超过 50000 字符");
            bool weekly = pid.StartsWith("weekly-", StringComparison.Ordinal);
            // mock- 前缀是模拟赛 AI 复盘的伪题目 id（后缀为比赛 id），与题目笔记互不冲突。
            bool pseudo = weekly || pid.StartsWith("mock-", StringComparison.Ordinal);
            if (!pseudo && s.Problem(pid) == null) throw new KeyNotFoundException("题目不存在");
            var existing = s.Note(me.Id, pid);
            var note = existing ?? new Note { UserId = me.Id, ProblemId = pid };
            note.Body = text;
            note.UpdatedAt = DateTimeOffset.UtcNow;
            s.SaveNote(note);
            return Results.Json(note);
        });

        // —— 题单/收藏夹：个人自建练习清单（归属校验在端点层；题目必须存在） ——
        app.MapGet("/api/lists", (Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            return s.Lists(me.Id).Select(ToListRow);
        });
        app.MapPost("/api/lists", (ListBody body, Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            var list = new ProblemList { UserId = me.Id, Title = (body.Title ?? "").Trim(), Description = (body.Description ?? "").Trim(), ProblemIds = body.ProblemIds ?? [] };
            ValidateListProblems(s, list.ProblemIds);
            s.SaveList(list);
            return Results.Json(ToListRow(list));
        });
        app.MapPut("/api/lists/{id}", (string id, ListBody body, Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            var list = s.List(id) ?? throw new KeyNotFoundException("题单不存在");
            if (list.UserId != me.Id && ctx.Items["acmAdmin"] is not true) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (body.Title != null) list.Title = body.Title.Trim();
            if (body.Description != null) list.Description = body.Description.Trim();
            if (body.ProblemIds != null) list.ProblemIds = body.ProblemIds;
            list.UpdatedAt = DateTimeOffset.UtcNow;
            ValidateListProblems(s, list.ProblemIds);
            s.SaveList(list);
            return Results.Json(ToListRow(list));
        });
        app.MapDelete("/api/lists/{id}", (string id, Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            var list = s.List(id) ?? throw new KeyNotFoundException("题单不存在");
            if (list.UserId != me.Id && ctx.Items["acmAdmin"] is not true) return Results.StatusCode(StatusCodes.Status403Forbidden);
            return s.DeleteList(id) ? Results.NoContent() : Results.NotFound();
        });

        // —— 个人模拟赛（VP，mock 类型比赛）：登录即可创建 / 管理自己的赛后总结制练习赛；列表行投影见 ServerHelpers.MockRow ——
        app.MapPost("/api/mock-contests", (MockBody body, Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            if (body.ProblemIds is not { Count: > 0 } ids) throw new InvalidDataException("请为模拟赛选择至少一道题");
            int minutes = Math.Clamp(body.DurationMinutes ?? 120, 10, 300);
            var now = DateTimeOffset.UtcNow;
            var c = new Contest
            {
                Title = string.IsNullOrWhiteSpace(body.Title) ? $"模拟赛 {now.ToLocalTime():MM-dd HH:mm}" : body.Title!.Trim(),
                ProblemIds = ids.Distinct().ToList(),
                Kind = "mock",
                SetterIds = [me.Id],
                StartsAt = now,
                EndsAt = now.AddMinutes(minutes),
            };
            // enforceMembership:false——个人自选题组绕过「已评级+出题人」门禁；Validate 的题目存在性/时间窗校验仍生效。
            s.SaveContest(c, true);
            var problems = s.ProblemSummaries(); var users = s.Users(); var subs = s.AllSubmissions();
            return Results.Json(MockRow(c, problems, users, subs, now));
        });
        app.MapGet("/api/mock-contests", (Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            bool admin = ctx.Items["acmAdmin"] is true;
            var now = DateTimeOffset.UtcNow;
            var mine = s.Contests().Where(c => c.Kind == "mock" && (admin || c.SetterIds.Contains(me.Id))).OrderByDescending(c => c.StartsAt).ToList();
            if (mine.Count == 0) return Results.Json(Array.Empty<object>());
            var problems = s.ProblemSummaries(); var users = s.Users(); var subs = s.AllSubmissions();
            return Results.Json(mine.Select(c => MockRow(c, problems, users, subs, now)).ToList());
        });
        app.MapDelete("/api/mock-contests/{id}", (string id, Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            bool admin = ctx.Items["acmAdmin"] is true;
            var c = s.Contest(id) ?? throw new KeyNotFoundException("模拟赛不存在");
            if (c.Kind != "mock" || (!admin && !c.SetterIds.Contains(me.Id))) return Results.StatusCode(StatusCodes.Status403Forbidden);
            return s.DeleteContest(id) ? Results.NoContent() : Results.NotFound();
        });
        // 赛后总结：Standings.Build 出成绩面（通过/罚时/每题格子），再按时间窗拼逐提交判定序列。
        app.MapGet("/api/mock-contests/{id}/summary", (string id, Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            bool admin = ctx.Items["acmAdmin"] is true;
            var c = s.Contest(id) ?? throw new KeyNotFoundException("模拟赛不存在");
            if (c.Kind != "mock" || (!admin && !c.SetterIds.Contains(me.Id))) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var now = DateTimeOffset.UtcNow;
            if (c.Phase(now) == "running") throw new InvalidDataException("模拟赛进行中，结束后开放总结");
            var (from, to) = c.Window();
            var problems = s.ProblemSummaries();
            var users = s.Users();
            var subs = s.AllSubmissions()
                .Where(x => x.UserId != null && c.ProblemIds.Contains(x.ProblemId) && x.CreatedAt >= from && x.CreatedAt <= to)
                .OrderBy(x => x.CreatedAt).ToList();
            var board = Standings.Build(c, problems, users, s.AllSubmissions());
            var row = board.Rows.FirstOrDefault(r => c.SetterIds.Contains(r.UserId)) ?? board.Rows.FirstOrDefault();
            var byId = problems.ToDictionary(p => p.Id);
            var perProblem = c.ProblemIds.Select((pid, i) =>
            {
                var attempts = subs.Where(x => x.ProblemId == pid).ToList();
                var ac = attempts.FirstOrDefault(x => x.Status == "AC");
                byId.TryGetValue(pid, out var ps);
                return new
                {
                    problemId = pid, label = c.Label(i, pid), title = ps?.Title ?? "", rating = ps?.Rating ?? 0,
                    attempts = attempts.Count, accepted = ac != null,
                    acMinute = ac == null ? (int?)null : (int)Math.Floor((ac.CreatedAt - from).TotalMinutes),
                    lastStatus = attempts.LastOrDefault()?.Status ?? "",
                    verdicts = attempts.Select(x => x.Status).ToList(),
                };
            }).ToList();
            return Results.Json(new
            {
                c.Id, c.Title, startsAt = c.StartsAt, endsAt = c.EndsAt,
                durationMinutes = c.StartsAt is { } st && c.EndsAt is { } en ? (int)Math.Round((en - st).TotalMinutes) : 0,
                solved = row?.Solved ?? 0, problemCount = board.Problems.Count, penalty = row?.Penalty ?? 0, perProblem,
            });
        });

        // —— CF 真赛一键 VP：拉官方题集（不抓页面），标记已入库/已刷，前端逐题走 cf-history/import 后组装模拟赛 ——
        app.MapGet("/api/cf-contests/{contestId}/preview", async (int contestId, Store s, HttpContext ctx, CancellationToken ct) =>
        {
            var me = CurrentUser(ctx);
            RequireAdminOrPersonal(s, ctx, "CF 真赛预览");
            var cf = await Codeforces.FetchContestAsync(contestId, ct);
            var summaries = s.ProblemSummaries();
            var solvedKeys = s.CfAcItems(me.Id).Select(x => x.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var problems = cf.Problems.Select(p => new
            {
                p.Key,
                p.Index,
                p.Name,
                rating = p.Rating ?? 0,
                inLibrary = summaries.Any(x => x.Tags.Contains("CF" + p.Key, StringComparer.OrdinalIgnoreCase)),
                solved = solvedKeys.Contains(p.Key),
            }).ToList();
            var minutes = Math.Clamp(cf.DurationMinutes, 10, 300);
            return Results.Json(new { contestId, name = cf.Name, durationMinutes = minutes, problems });
        });

        // —— CF AC 历史导入（先清单后导入）：同步已刷清单防重复刷，按需批量抓题入库 ——
        app.MapPost("/api/cf-history/sync", async (CfSyncBody body, Store s, HttpContext ctx, CancellationToken ct) =>
        {
            var me = CurrentUser(ctx);
            RequireAdminOrPersonal(s, ctx, "CF AC 历史同步");
            var handle = (body.Handle ?? me.CodeforcesHandle).Trim();
            if (handle.Length == 0) throw new InvalidDataException("请填写 CF handle，或先在个人设置绑定 Codeforces 账号");
            if (!User.IsValidCodeforcesHandle(handle)) throw new InvalidDataException("CF handle 格式不正确");
            var acs = await Codeforces.FetchAcHistoryAsync(handle, ct);
            s.ClearCfAc(me.Id);
            foreach (var a in acs) s.SaveCfAc(new CfAcRecord(me.Id, a.Key, a.Name, a.ContestId, a.Index, a.Rating, a.AcCount, a.LastAcAt));
            return Results.Json(new { handle, count = acs.Count });
        });
        // 清单 + 题库覆盖：libraryKeys 是题库中已存在（CF{key} 标签）的键集合，前端据此显示「已在题库」。
        app.MapGet("/api/cf-history", (Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            var libraryKeys = s.ProblemSummaries()
                .SelectMany(p => p.Tags)
                .Where(t => t.StartsWith("CF", StringComparison.Ordinal))
                .Select(t => t["CF".Length..])
                .Where(k => k.Length > 0 && k.Contains(':'))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return Results.Json(new { items = s.CfAcItems(me.Id), libraryKeys });
        });
        // 单题导入（客户端循环驱动 + 进度展示；ScrapeAsync 自带 3s 节流与挑战重试）。
        app.MapPost("/api/cf-history/import", async (CfImportBody body, Store s, HttpContext ctx, CancellationToken ct) =>
        {
            CurrentUser(ctx);
            RequireAdminOrPersonal(s, ctx, "CF 题目导入");
            var key = (body.Key ?? "").Trim();
            if (!ReviewBridge.IsBridgeKey(key)) throw new InvalidDataException("题号格式应为 contestId:index（如 1234:A）");
            var known = s.ProblemSummaries().FirstOrDefault(p => p.Tags.Contains("CF" + key, StringComparer.OrdinalIgnoreCase));
            if (known != null) return Results.Json(new { status = "exists", problemId = known.Id, title = known.Title });
            var p = await CodeforcesScrape.ScrapeAsync(key.Replace(":", ""), ct, s.Data);
            p.Tags = ["CF" + key];
            // 交互题（无批量测试点）与 unrated 题（无法过发布校验）不入库，如实返回原因。
            if (p.Tests.Count == 0) return Results.Json(new { status = "interactive", title = p.Title });
            if (p.Rating is < 100 or > 3500) return Results.Json(new { status = "unrated", title = p.Title });
            p.Published = true;
            s.Save(p, true);
            return Results.Json(new { status = "imported", problemId = p.Id, title = p.Title });
        });
    }
}
