using Judge.Core;
using static Judge.Server.ServerContext;
using static Judge.Server.ServerHelpers;

namespace Judge.Server;

// 管理端登录；选手账号（注册 / 登录 / 资料 / 密码 / Codeforces 绑定 / 个人数据备份）；用户管理、排行榜、头衔与贡献值。
// 从 Program.cs 按业务域拆出（纯搬移）：处理器代码与拆分前逐字相同；启动期的取值经 ServerContext，
// 共享的辅助函数在 ServerHelpers。
public static class UserEndpoints
{
    public static void MapUserEndpoints(this WebApplication app)
    {
        app.MapPost("/api/auth", (AuthBody body, HttpContext ctx) =>
        {
            bool ok = body.Token != null && FixedTimeEquals(body.Token, token);
            // 审计只记结果，不记提交上来的令牌本身。
            Audit.Write(ctx, "admin-login", ok ? "ok" : "wrong token");
            if (!ok) { ctx.Response.StatusCode = 401; return Results.Json(new { error = "令牌不正确" }, statusCode: 401); }
            ctx.Response.Cookies.Append(ServerSettings.CookieName, token, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, MaxAge = TimeSpan.FromDays(30), Secure = ctx.Request.IsHttps });
            return Results.Ok();
        });
        app.MapPost("/api/users/register", (RegisterBody body, Store s, HttpContext ctx) =>
        {
            // 个人训练站：首个注册者即站长账号，此后注册通道关闭（切回比赛模式不受影响）。
            if (ServerSettings.PersonalMode(data) && s.Users().Count > 0) throw new InvalidDataException("个人训练站已初始化，请直接登录");
            var user = new User { StudentId = (body.StudentId ?? "").Trim(), Name = (body.Name ?? "").Trim(), Email = (body.Email ?? "").Trim().ToLowerInvariant() };
            User.ValidatePassword(body.Password ?? "");
            user.PasswordHash = PasswordHasher.Hash(body.Password ?? "");
            s.SaveUser(user, true);
            IssueSession(ctx, sessionSecret, user);
            return Results.Ok(new { user = PublicViews.User(user) });
        });
        app.MapPost("/api/users/login", (LoginBody body, Store s, HttpContext ctx) =>
        {
            var user = s.UserByStudentId((body.StudentId ?? "").Trim());
            if (user == null) PasswordHasher.Verify(body.Password ?? "", dummyHash); // 抹平“学号是否存在”的时序差
            if (user == null || !PasswordHasher.Verify(body.Password ?? "", user.PasswordHash))
            {
                // 审计不记学号与口令：失败原因按「账号不存在 / 口令错误」两类记录。
                Audit.Write(ctx, "login", user == null ? "unknown account" : "wrong password");
                return Results.Json(new { error = "学号或密码不正确" }, statusCode: 401);
            }
            Audit.Write(ctx, "login", "ok");
            IssueSession(ctx, sessionSecret, user);
            return Results.Ok(new { user = PublicViews.User(user) });
        });
        app.MapPost("/api/users/logout", (HttpContext ctx) => { ctx.Response.Cookies.Delete(UserSessions.CookieName); return Results.Ok(); });
        app.MapGet("/api/users/me", (HttpContext ctx, Store s) =>
        {
            var u = ctx.Items["acmUser"] as User;
            if (u != null) { HonorsAuto.GrantStreakMedals(s, u.Id); HonorsAuto.GrantMilestones(s, u.Id); ReviewAuto.Sync(s, u.Id); }
            var defs = s.HonorDefs().ToDictionary(h => h.Id);
            return new
            {
                user = PublicViews.User(u),
                // 本人勋章墙与警告数（资料弹窗展示）；匿名探测时为空。
                honors = u == null ? Array.Empty<object>() : s.UserHonors(u.Id).Select(uh => HonorRow(uh, defs)),
                warnings = u == null ? 0 : s.Sanctions(u.Id).Count(x => x.Kind == "warn"),
            };
        });
        app.MapPut("/api/users/me", (ProfileBody body, Store s, HttpContext ctx) =>
        {
            var user = CurrentUser(ctx);
            if (body.Name != null) user.Name = body.Name.Trim();
            if (body.Email != null) user.Email = body.Email.Trim().ToLowerInvariant();
            if (body.Anonymous.HasValue) user.Anonymous = body.Anonymous.Value;
            // 周目标（可单独提交）：0 = 关闭目标；上限 100 防「目标 99999」式噪声。
            if (body.WeeklyGoalAc is { } goal) user.WeeklyGoalAc = Math.Clamp(goal, 0, 100);
            s.SaveUser(user, false);
            return new { user = PublicViews.User(user) };
        });
        app.MapPost("/api/users/me/password", (PasswordBody body, Store s, HttpContext ctx) =>
        {
            var user = CurrentUser(ctx);
            if (!PasswordHasher.Verify(body.CurrentPassword ?? "", user.PasswordHash)) throw new InvalidDataException("当前密码不正确");
            User.ValidatePassword(body.NewPassword ?? "");
            user.PasswordHash = PasswordHasher.Hash(body.NewPassword ?? "");
            s.SaveUser(user, false);
            return Results.Ok();
        });
        app.MapPost("/api/users/me/codeforces", (CfBody body, Store s, HttpContext ctx) =>
        {
            var user = CurrentUser(ctx);
            var handle = (body.Handle ?? "").Trim();
            if (!User.IsValidCodeforcesHandle(handle)) throw new InvalidDataException("Codeforces handle 应为 1–24 位字母、数字或下划线");
            if (user.CodeforcesHandle.Equals(handle, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("你已绑定该 Codeforces 账号");
            if (s.Users().Any(u => u.Id != user.Id && u.CodeforcesHandle.Equals(handle, StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("该 Codeforces 账号已被其他用户绑定");
            return new { code = Codeforces.IssueChallenge(user.Id, handle), minutes = Codeforces.ChallengeMinutes };
        });
        app.MapPost("/api/users/me/codeforces/verify", async (CfVerifyBody body, Store s, HttpContext ctx, CancellationToken ct) =>
        {
            var user = CurrentUser(ctx);
            var (handle, expected) = Codeforces.TakeChallenge(user.Id);
            if (!string.Equals((body.Code ?? "").Trim(), expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("验证码不正确");
            var info = (await Codeforces.FetchAsync([handle], ct)).FirstOrDefault(i => i.Handle.Equals(handle, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidDataException("Codeforces 上未找到该 handle");
            if (!string.Equals((info.LastName ?? "").Trim(), expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("验证失败：请确认已把 Codeforces 资料的 Last name 修改为验证码并保存后重试");
            user.CodeforcesHandle = info.Handle; user.CodeforcesRating = info.Rating; user.CodeforcesRank = info.Rank; user.RatingUpdatedAt = DateTimeOffset.UtcNow;
            s.SaveUser(user, false);
            Codeforces.ClearChallenge(user.Id);
            return new { user = PublicViews.User(user) };
        });
        app.MapDelete("/api/users/me/codeforces", (Store s, HttpContext ctx) =>
        {
            var user = CurrentUser(ctx);
            user.CodeforcesHandle = ""; user.CodeforcesRating = null; user.CodeforcesRank = ""; user.RatingUpdatedAt = null;
            s.SaveUser(user, false);
            return new { user = PublicViews.User(user) };
        });
        app.MapGet("/api/leaderboard", async (Store s, CancellationToken ct) =>
        {
            var users = s.Users();
            // Refresh bindings older than an hour in one batched CF call; an unreachable CF API keeps the
            // cached values (with their timestamps) instead of failing the whole board.
            var stale = users.Where(u => u.CodeforcesHandle != "" && (u.RatingUpdatedAt == null || DateTimeOffset.UtcNow - u.RatingUpdatedAt > TimeSpan.FromHours(1))).ToList();
            if (stale.Count > 0)
            {
                try
                {
                    var infos = await Codeforces.FetchAsync(stale.Select(u => u.CodeforcesHandle), ct);
                    foreach (var user in stale)
                    {
                        var info = infos.FirstOrDefault(i => i.Handle.Equals(user.CodeforcesHandle, StringComparison.OrdinalIgnoreCase));
                        if (info == null) continue;
                        user.CodeforcesRating = info.Rating; user.CodeforcesRank = info.Rank; user.RatingUpdatedAt = DateTimeOffset.UtcNow;
                        s.SaveUser(user, false);
                    }
                }
                catch (InvalidDataException) { /* CF 不可达时沿用缓存 */ }
            }
            var stats = new Dictionary<string, (HashSet<string> Problems, int Submissions, DateTimeOffset? LastAc)>();
            foreach (var sub in s.AllSubmissions())
            {
                if (sub.UserId == null) continue;
                if (!stats.TryGetValue(sub.UserId, out var stat)) { stat.Problems = []; stat.Submissions = 0; stat.LastAc = null; }
                stat.Submissions++;
                if (sub.Status == "AC") { stat.Problems.Add(sub.ProblemId); if (stat.LastAc == null || sub.CreatedAt > stat.LastAc) stat.LastAc = sub.CreatedAt; }
                stats[sub.UserId] = stat;
            }
            // Anonymous entries keep their rank but lose name / student id / CF handle everywhere.
            (string? Name, string? StudentId, string Handle, int Solved, int Submissions, DateTimeOffset? LastAc) Fields(User u)
            {
                (HashSet<string> Problems, int Submissions, DateTimeOffset? LastAc) stat = stats.TryGetValue(u.Id, out var value) ? value : (new HashSet<string>(), 0, null);
                return (u.Anonymous ? null : u.Name, u.Anonymous ? null : u.StudentId, u.Anonymous ? "" : u.CodeforcesHandle, stat.Problems.Count, stat.Submissions, stat.LastAc);
            }
            var cf = users.Where(u => u.CodeforcesHandle != "")
                .OrderByDescending(u => u.CodeforcesRating ?? -1).ThenBy(u => u.Name)
                .Select((u, i) => new { rank = i + 1, userId = u.Id, f = Fields(u), cfRating = u.CodeforcesRating, cfRank = u.CodeforcesRank, ratingUpdatedAt = u.RatingUpdatedAt })
                .Select(x => new { x.rank, x.userId, x.cfRating, x.cfRank, x.ratingUpdatedAt, solvedCount = x.f.Solved, submissionCount = x.f.Submissions, lastAcAt = x.f.LastAc, name = x.f.Name ?? "", studentId = x.f.StudentId ?? "", anonymous = x.f.Name == null, cfHandle = x.f.Handle }).ToList();
            var solved = users.Select(u =>
                {
                    (HashSet<string> Problems, int Submissions, DateTimeOffset? LastAc) stat = stats.TryGetValue(u.Id, out var value) ? value : (new HashSet<string>(), 0, null);
                    return (User: u, Stat: stat);
                })
                .OrderByDescending(x => x.Stat.Problems.Count).ThenBy(x => x.Stat.Submissions).ThenBy(x => x.Stat.LastAc ?? DateTimeOffset.MaxValue)
                .Select((x, i) => new { rank = i + 1, x.User.Id, f = Fields(x.User), cfRating = x.User.CodeforcesRating, cfRank = x.User.CodeforcesRank, ratingUpdatedAt = x.User.RatingUpdatedAt })
                .Select(x => new { x.rank, userId = x.Id, x.cfRating, x.cfRank, x.ratingUpdatedAt, solvedCount = x.f.Solved, submissionCount = x.f.Submissions, lastAcAt = x.f.LastAc, name = x.f.Name ?? "", studentId = x.f.StudentId ?? "", anonymous = x.f.Name == null, cfHandle = x.f.Handle }).ToList();
            // 校内 rating 榜：只在 rated 比赛结算后上榜；匿名选手保留名次但隐藏身份。
            var site = users.Where(u => u.SiteRating != null)
                .OrderByDescending(u => u.SiteRating).ThenBy(u => u.Name)
                .Select((u, i) => new { rank = i + 1, userId = u.Id, f = Fields(u), siteRating = u.SiteRating, contestsPlayed = s.Ratings(u.Id).Count })
                .Select(x => new { x.rank, x.userId, x.siteRating, x.contestsPlayed, name = x.f.Name ?? "", studentId = x.f.StudentId ?? "", anonymous = x.f.Name == null }).ToList();
            return new { cf, solved, site };
        });
        app.MapGet("/api/users", (Store s) => s.Users().Select(u => new { u.Id, u.StudentId, u.Name, u.Email, cfHandle = u.CodeforcesHandle, cfRating = u.CodeforcesRating, cfRank = u.CodeforcesRank, siteRating = u.SiteRating, u.Contribution, u.DisplayedTitle, u.Anonymous, u.CreatedAt }));
        app.MapDelete("/api/users/{id}", (string id, Store s) => s.DeleteUser(id) ? Results.NoContent() : Results.NotFound());
        // —— 展示头衔与贡献值（管理员） ——
        app.MapPut("/api/users/{id}/title", (string id, TitleBody body, Store s) =>
        {
            var user = s.User(id) ?? throw new KeyNotFoundException("用户不存在");
            user.DisplayedTitle = (body.Title ?? "").Trim();
            if (user.DisplayedTitle.Length > 40) throw new InvalidDataException("头衔不能超过 40 字符");
            s.SaveUser(user, false);
            return Results.Json(new { title = user.DisplayedTitle });
        });
        app.MapPost("/api/users/{id}/contribution", (string id, ContributionBody body, Store s) =>
        {
            var user = s.User(id) ?? throw new KeyNotFoundException("用户不存在");
            var total = s.AddContribution(id, body.Delta);
            return Results.Json(new { contribution = total });
        });
        // —— 个人数据备份：导出/恢复（错题本、笔记、题单、CF 清单；daily 仅个人模式恢复） ——
        app.MapGet("/api/users/me/backup", (Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            return Results.Json(new
            {
                generatedAt = DateTimeOffset.UtcNow,
                // 剥离 PasswordHash 等敏感字段：备份文件只含展示与训练数据。
                user = PublicViews.User(me),
                reviewItems = s.ReviewItems(me.Id),
                notes = s.Notes(me.Id),
                lists = s.Lists(me.Id),
                cfAc = s.CfAcItems(me.Id),
                dailies = s.AllDailies(),
            });
        });
        app.MapPost("/api/users/me/backup/restore", (BackupBody body, Store s, HttpContext ctx) =>
        {
            var me = CurrentUser(ctx);
            int notes = 0, reviews = 0, lists = 0, dailies = 0;
            foreach (var n in (body.Notes ?? []).Take(2000))
            {
                if (string.IsNullOrWhiteSpace(n.Id) || string.IsNullOrWhiteSpace(n.ProblemId) || n.Body.Length > 50000) continue;
                s.SaveNote(new Note { Id = n.Id, UserId = me.Id, ProblemId = n.ProblemId, Body = n.Body, CreatedAt = n.CreatedAt, UpdatedAt = n.UpdatedAt });
                notes++;
            }
            foreach (var r in (body.ReviewItems ?? []).Take(2000))
            {
                if (string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.ProblemId)) continue;
                r.UserId = me.Id;
                s.SaveReviewItem(r);
                reviews++;
            }
            foreach (var l in (body.Lists ?? []).Take(500))
            {
                if (string.IsNullOrWhiteSpace(l.Id)) continue;
                l.UserId = me.Id;
                try { s.SaveList(l); lists++; } catch (InvalidDataException) { /* 题目已不存在的旧题单跳过 */ }
            }
            foreach (var c in (body.CfAc ?? []).Take(20000)) s.SaveCfAc(c with { UserId = me.Id });
            // daily 是全局表（非按用户）：仅个人训练站（单账号）恢复，多用户部署忽略。
            if (ServerSettings.PersonalMode(s.Data))
                foreach (var d in (body.Dailies ?? []).Take(400)) { s.DailySave(d); dailies++; }
            return Results.Json(new { restored = new { notes, reviewItems = reviews, lists, dailies } });
        });
    }
}
