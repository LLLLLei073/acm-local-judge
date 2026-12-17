using System.Text;
using Judge.Core;
using static Judge.Server.ServerContext;
using static Judge.Server.ServerHelpers;
using static Judge.Server.SandboxTools;

namespace Judge.Server;

// 题库列表与题目 CRUD；题包导入与 Codeforces 抓题；代码查重；强化数据 / 暴力对拍 / 补全答案；整题重测。
// 从 Program.cs 按业务域拆出（纯搬移）：处理器代码与拆分前逐字相同；启动期的取值经 ServerContext，
// 共享的辅助函数在 ServerHelpers。
public static class ProblemEndpoints
{
    public static void MapProblemEndpoints(this WebApplication app)
    {
        app.MapGet("/api/problems", (Store s, HttpContext ctx) =>
        {
            bool admin = ctx.Items["acmAdmin"] is true;
            var contests = s.Contests();
            var now = DateTimeOffset.UtcNow;
            var names = s.Users().ToDictionary(u => u.Id, u => u.Name);
            Contest? ContestOf(string problemId) => contests.FirstOrDefault(c => c.ProblemIds.Contains(problemId));
            string LabelOf(string problemId) { var c = ContestOf(problemId); return c == null ? "" : c.Label(c.ProblemIds.IndexOf(problemId), problemId); }
            // CF-style gate: a problem whose contest has not started yet is invisible to contestants.
            bool HiddenByUpcomingContest(string problemId) => contests.Any(c => c.ProblemIds.Contains(problemId) && c.Phase(now) == "upcoming");
            var solvedBy = new Dictionary<string, HashSet<string>>();
            foreach (var sub in s.AllSubmissions())
                if (sub.UserId != null && sub.Status == "AC")
                {
                    if (!solvedBy.TryGetValue(sub.ProblemId, out var set)) solvedBy[sub.ProblemId] = set = [];
                    set.Add(sub.UserId);
                }
            return s.ProblemSummaries().Where(p => admin || p.Published).Where(p => admin || !HiddenByUpcomingContest(p.Id))
                .Select(p => new { p.Id, p.Title, p.Mode, p.Limits, testCount = p.TestCount, contestTitle = ContestOf(p.Id)?.Title ?? "", contestLabel = LabelOf(p.Id), published = p.Published, p.Rating, p.Tags, authorId = admin ? p.AuthorId : "", authorName = names.GetValueOrDefault(p.AuthorId, ""), solvedBy = solvedBy.TryGetValue(p.Id, out var set) ? set.Count : 0 });
        });
        app.MapGet("/api/problems/{id}", (string id, Store s, HttpContext ctx) =>
        {
            var p = s.Problem(id) ?? throw new KeyNotFoundException("题目不存在");
            var contests = s.Contests(); var contest = contests.FirstOrDefault(c => c.ProblemIds.Contains(id));
            RequireVisible(s, ctx, p);
            // 题解可见性：手动公开，或所属比赛已结束（含未入赛但手动公开的题）。
            bool editorialVisible = ctx.Items["acmAdmin"] is true || p.EditorialPublic || (contest != null && contest.Phase(DateTimeOffset.UtcNow) == "finished");
            // 一血不属于全局题目页：它只在该场比赛内展示（见 /api/contests/{id}）。
            return ctx.Items["acmAdmin"] is true
                ? p
                : PublicViews.Problem(p, s.Users().FirstOrDefault(u => u.Id == p.AuthorId)?.Name ?? "", contest == null ? "" : contest.Label(contest.ProblemIds.IndexOf(id), id), contest?.Title ?? "", editorialVisible ? p.Editorial : "");
        });
        app.MapPost("/api/problems", (Problem p, Store s) => s.Save(p, true));
        app.MapPut("/api/problems/{id}", (string id, Problem p, Store s) => { p.Id = id; return s.Save(p, false); });
        app.MapDelete("/api/problems/{id}", (string id, Store s) => s.Delete(id) ? Results.NoContent() : Results.NotFound());
        app.MapGet("/api/problems/{id}/export", (string id, Store s) => Results.File(Packages.Export(s.Problem(id) ?? throw new KeyNotFoundException("题目不存在")), "application/zip", "problem-" + id + ".zip"));
        app.MapPost("/api/packages/preview", async (HttpRequest req, CancellationToken ct) =>
        {
            var form = await req.ReadFormAsync(ct); var file = form.Files.GetFile("file") ?? throw new InvalidDataException("请选择 ZIP");
            if (file.Length > Packages.MaxBytes) throw new InvalidDataException("题目包超过 64 MiB");
            await using var stream = file.OpenReadStream(); var imported = await Packages.ImportDetailed(stream, file.FileName, null, ct);
            // 预览即 Problem 本体，附带识别出的题包格式供管理端提示（创建时该字段会被忽略）。
            var preview = System.Text.Json.Nodes.JsonNode.Parse(Json.Write(imported.Problem))!; preview["packageFormat"] = imported.Format;
            return Results.Content(preview.ToJsonString(Json.Options), "application/json; charset=utf-8");
        });
        // 把外部数据 zip 解析成测试点列表，供「测试数据」面板批量载入（mode 为当前题目类型，可省略）。
        app.MapPost("/api/packages/tests", async (HttpRequest req, CancellationToken ct) =>
        {
            var form = await req.ReadFormAsync(ct); var file = form.Files.GetFile("file") ?? throw new InvalidDataException("请选择 ZIP");
            if (file.Length > Packages.MaxBytes) throw new InvalidDataException("题目包超过 64 MiB");
            // TryParse 对 "42" 这类数字串也返回 true，必须再用 IsDefined 卡住，否则未定义枚举会绕过答案校验。
            JudgeMode? mode = Enum.TryParse<JudgeMode>(form["mode"], true, out var hint) && Enum.IsDefined(hint) ? hint : null;
            await using var stream = file.OpenReadStream(); return await Packages.ImportTests(stream, file.FileName, mode, ct);
        });
        // 多题赛包预览：按顶层单题文件夹分组逐题解析，返回 [{problem, packageFormat}]；单题包返回长度 1。
        app.MapPost("/api/packages/preview-multi", async (HttpRequest req, CancellationToken ct) =>
        {
            var form = await req.ReadFormAsync(ct); var file = form.Files.GetFile("file") ?? throw new InvalidDataException("请选择 ZIP");
            if (file.Length > Packages.MaxBytes) throw new InvalidDataException("题目包超过 64 MiB");
            await using var stream = file.OpenReadStream();
            var imported = await Packages.ImportMulti(stream, file.FileName, null, ct);
            return Results.Content(System.Text.Json.Nodes.JsonNode.Parse(Json.Write(imported.Select(r => new { problem = r.Problem, packageFormat = r.Format })))!.ToJsonString(Json.Options), "application/json; charset=utf-8");
        });
        // 抓取 Codeforces 题目：题面 + 官方样例（样例即测试点）。query 支持「2280B」简写或完整题目 URL；
        // 用户输入只用于提取题号，请求地址恒为 codeforces.com 规范化 URL（ACM_CF_PAGE 供测试打桩覆盖）。
        app.MapPost("/api/packages/codeforces", async (CfScrapeBody body, CancellationToken ct) =>
        {
            var p = await CodeforcesScrape.ScrapeAsync(body.Query ?? "", ct, data);
            var preview = System.Text.Json.Nodes.JsonNode.Parse(Json.Write(p))!; preview["packageFormat"] = "cf";
            return Results.Content(preview.ToJsonString(Json.Options), "application/json; charset=utf-8");
        });
        // —— 代码查重（管理员）：按题目对真实用户提交两两比对 ——
        app.MapPost("/api/problems/{id}/plagiarism", async (string id, PlagiarismBody? body, Store s, CancellationToken ct) =>
        {
            var pid = id;
            if (s.Problem(pid) == null) throw new KeyNotFoundException("题目不存在");
            double threshold = body?.Threshold is > 0 and < 1 ? body.Threshold.Value : 0.85;
            var subs = s.AllSubmissions().Where(x => x.ProblemId == pid && x.UserId != null && x.Status is "AC" or "WA").ToList();
            var pairs = new List<(string UserId, string SubId, string Source)>();
            foreach (var sub in subs)
            {
                var srcFile = Path.Combine(s.SubmissionDir(sub.Id), "source.cpp");
                if (!File.Exists(srcFile)) continue;
                pairs.Add((sub.UserId!, sub.Id, await File.ReadAllTextAsync(srcFile, ct)));
            }
            var report = Plagiarism.FindPairs(pairs, threshold);
            var names = s.Users().ToDictionary(u => u.Id, u => u.Name);
            return Results.Ok(new { threshold, pairs = report.Select(r => new {
                userA = new { userId = r.Item1, name = names.GetValueOrDefault(r.Item1, ""), submissionId = r.Item2 },
                userB = new { userId = r.Item3, name = names.GetValueOrDefault(r.Item3, ""), submissionId = r.Item4 },
                similarity = r.Item5,
            }) });
        });
        // 强化测试数据：AI（或管理员）给出极端输入，服务端用沙箱编译标准答案逐条运行生成答案后入库。
        // body.source 可携带编辑中尚未保存的标程，免去「先保存再强化」的往返；缺省用已保存的标程。
        app.MapPost("/api/problems/{id}/harden", async (string id, HardenBody body, Store s, CancellationToken ct) =>
        {
            var p = s.Problem(id) ?? throw new KeyNotFoundException("题目不存在");
            var inputs = (body.Tests ?? []).Select(t => (t.Input ?? "").TrimEnd() + "\n").Where(x => x.Trim().Length > 0).ToList();
            if (inputs.Count == 0) throw new InvalidDataException("请提供要强化测试的输入数据");
            if (inputs.Count > 20) throw new InvalidDataException("单次最多强化 20 个测试点");
            if (inputs.Any(x => x.Length > 1024 * 1024)) throw new InvalidDataException("单个输入不能超过 1 MiB");
            var stdSource = body.Source is { Length: > 0 } ? body.Source : p.ExampleSource;
            if (string.IsNullOrWhiteSpace(stdSource)) throw new InvalidDataException("请先在「编辑题目 → 标准答案」中填写标准答案源码");
            return await InSandbox(async dir =>
            {
                var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "sol.exe" : "sol");
                var compileLog = await CompileSource(ServerSettings.Compiler(data), stdSource, dir, exe, ct);
                if (compileLog != null) throw new InvalidDataException("标准答案源码编译失败：" + Truncate(compileLog, 800));
                var used = p.Tests.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < inputs.Count; i++)
                {
                    var run = await RunSandboxed(exe, dir, inputs[i], p.Limits, ct);
                    if (run.Verdict == "TLE") throw new InvalidDataException($"第 {i + 1} 条输入：标准答案运行超时，数据可能超出题目约束");
                    if (run.Verdict == "OLE") throw new InvalidDataException($"第 {i + 1} 条输入：答案超过题目输出上限");
                    if (run.Verdict != "AC") throw new InvalidDataException($"第 {i + 1} 条输入：标准答案运行异常（{run.Verdict}），数据可能违反输入约束");
                    int n = p.Tests.Count;
                    string name;
                    do { n++; name = "h" + n.ToString("00"); } while (!used.Add(name));
                    // Windows 管道文本模式会把 \n 转成 \r\n；答案统一归一化为 LF，与手写测试数据一致。
                    p.Tests.Add(new TestData(name, inputs[i], run.Stdout.Replace("\r\n", "\n")));
                }
                return s.Save(p, false);
            }, ct);
        });
        // 暴力对拍：编译粘贴的暴力程序，按题目限额逐测试点运行，遇到首个非 AC 即停，用于确认强化数据的强度。
        // 选手面接口（IsAdminRequest 豁免）：与提交走同一道可见性门禁和限流，判定口径直接复用 Engine.Compare。
        app.MapPost("/api/problems/{id}/brute", async (string id, BruteBody body, Store s, HttpContext ctx, CancellationToken ct) =>
        {
            var p = s.Problem(id) ?? throw new KeyNotFoundException("题目不存在");
            RequireVisible(s, ctx, p);
            if (string.IsNullOrWhiteSpace(body.Source)) throw new InvalidDataException("请粘贴暴力程序源码");
            if (p.Tests.Count == 0) throw new InvalidDataException("该题目还没有测试点");
            return await InSandbox(async dir =>
            {
                var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "brute.exe" : "brute");
                var compileLog = await CompileSource(ServerSettings.Compiler(data), body.Source, dir, exe, ct);
                if (compileLog != null) throw new InvalidDataException("暴力程序编译失败：" + Truncate(compileLog, 800));
                var results = new List<object>(p.Tests.Count);
                // 展示型样例（SampleOnly，如交互时序）不是标准输入数据，不参与对拍评判。
                foreach (var test in p.Tests.Where(t => !t.SampleOnly))
                {
                    var r = await RunSandboxed(exe, dir, test.Input, p.Limits, ct);
                    // NativeRunner 只给沙箱级判定（正常退出=AC）；答案比对与真实评测同一个函数，保证对拍结论
                    // 就是评测结论（此前这里的 Split(null) 比 Engine 的 ASCII 空白口径更宽）。
                    var verdict = r.Verdict != "AC" ? r.Verdict : Engine.Compare(r.Stdout, test.Answer).Verdict;
                    results.Add(new { name = test.Name, verdict, cpuMs = Math.Round(r.Usage.CpuMs) });
                    if (verdict != "AC") return Results.Ok(new { results, stopped = true });
                }
                return Results.Ok(new { results, stopped = false });
            }, ct);
        });
        // 用标准答案对已有测试点补全答案（不追加新点、命名不变）：缺省处理所有 answer 为空的
        // Standard/Special 测试点，body.names 可显式指定要重算的点（显式点名时允许展示型样例——
        // 题面样例区需要真实答案）。交互/通信/多进程题的答案由判题程序语义决定，标程输出没有意义，明确拒绝。
        app.MapPost("/api/problems/{id}/answers", async (string id, AnswersBody body, Store s, CancellationToken ct) =>
        {
            var p = s.Problem(id) ?? throw new KeyNotFoundException("题目不存在");
            if (p.Mode is JudgeMode.Interactive or JudgeMode.Communication or JudgeMode.Multiprocess)
                throw new InvalidDataException("交互 / 通信 / 多进程题的判定由判题程序完成，标程输出不能作为答案");
            if (string.IsNullOrWhiteSpace(p.ExampleSource)) throw new InvalidDataException("请先在「编辑题目 → 标准答案」中填写标准答案源码");
            var targets = p.Tests
                .Where(t => !t.SampleOnly || (body.Names != null && body.Names.Contains(t.Name, StringComparer.OrdinalIgnoreCase)))
                .Where(t => body.Names != null ? body.Names.Contains(t.Name, StringComparer.OrdinalIgnoreCase) : t.Answer.Trim().Length == 0)
                .ToList();
            if (targets.Count == 0) throw new InvalidDataException(body.Names != null ? "指定的测试点不存在或不缺答案" : "没有缺答案的测试点（展示型样例不参与）");
            return await InSandbox(async dir =>
            {
                var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "sol.exe" : "sol");
                var compileLog = await CompileSource(ServerSettings.Compiler(data), p.ExampleSource, dir, exe, ct);
                if (compileLog != null) throw new InvalidDataException("标准答案源码编译失败：" + Truncate(compileLog, 800));
                for (int i = 0; i < targets.Count; i++)
                {
                    var run = await RunSandboxed(exe, dir, targets[i].Input, p.Limits, ct);
                    if (run.Verdict == "TLE") throw new InvalidDataException($"测试点 {targets[i].Name}：标准答案运行超时，数据可能超出题目约束");
                    if (run.Verdict == "OLE") throw new InvalidDataException($"测试点 {targets[i].Name}：答案超过题目输出上限");
                    if (run.Verdict != "AC") throw new InvalidDataException($"测试点 {targets[i].Name}：标准答案运行异常（{run.Verdict}）");
                    var index = p.Tests.FindIndex(t => t.Name == targets[i].Name);
                    // Windows 管道文本模式会把 \n 转成 \r\n；答案统一归一化为 LF，与手写测试数据一致。
                    p.Tests[index] = targets[i] with { Answer = run.Stdout.Replace("\r\n", "\n") };
                }
                return s.Save(p, false);
            }, ct);
        });
        // 整题重测：与单提交 rejudge 用旧快照不同，这里用当前题目对象（含刚强化的测试点）重建快照，
        // 该题全部历史提交按新数据重新入队，作者归属保持不变。
        app.MapPost("/api/problems/{id}/rejudge-all", (string id, Store s, JudgeQueue q) =>
        {
            var p = s.Problem(id) ?? throw new KeyNotFoundException("题目不存在");
            int count = 0;
            foreach (var sid in s.SubmissionIdsForProblem(id))
            {
                var old = s.Submission(sid);
                var requestFile = Path.Combine(s.SubmissionDir(sid), "request.json");
                if (old == null || !File.Exists(requestFile)) continue;
                var request = Json.Read<JudgeRequest>(File.ReadAllText(requestFile));
                var submission = s.AddSubmission(p, request.Source, request.Compiler, old.UserId, request.ToolkitPath);
                q.Add(submission.Id); count++;
            }
            return Results.Ok(new { requeued = count });
        });
    }
}
