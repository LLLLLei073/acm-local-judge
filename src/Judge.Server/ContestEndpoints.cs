using Judge.Core;
using static Judge.Server.ServerContext;
using static Judge.Server.ServerHelpers;

namespace Judge.Server;

// 比赛列表 / 主页 / 排行榜 / 增删改；公告、问题反馈与讨论评论。
// 从 Program.cs 按业务域拆出（纯搬移）：处理器代码与拆分前逐字相同；启动期的取值经 ServerContext，
// 共享的辅助函数在 ServerHelpers。
public static class ContestEndpoints
{
    public static void MapContestEndpoints(this WebApplication app)
    {
        app.MapGet("/api/contests", (Store s, HttpContext ctx) =>
        {
            bool admin = ctx.Items["acmAdmin"] is true;
            var me = ctx.Items["acmUser"] as User;
            var now = DateTimeOffset.UtcNow;
            var allProblems = s.ProblemSummaries();
            var published = admin ? null : allProblems.Where(p => p.Published).Select(p => p.Id).ToHashSet();
            // 个人模拟赛（mock）是私人练习：不进公共比赛列表，只有创建者（与 admin）可见。
            return s.Contests().Where(c => c.Kind != "mock" || admin || (me != null && c.SetterIds.Contains(me.Id))).Select(c =>
            {
                var ids = published == null ? c.ProblemIds : c.ProblemIds.Where(published.Contains).ToList();
                // problemCount 是真实的已发布题数（未开赛也返回），count 沿用旧语义：未开赛对选手为 0。
                int problemCount = ids.Count;
                if (!admin && c.Phase(now) == "upcoming") ids = []; // 题目开赛后才公布
                // 简介、编号与人员名单的原始编辑态只给管理端；选手端走比赛主页接口拿渲染后的信息。
                return new { c.Id, c.Title, c.Kind, count = ids.Count, problemCount, problemIds = ids, startsAt = c.StartsAt, endsAt = c.EndsAt, rated = c.Rated, settled = c.Settled, phase = c.Phase(now),
                    c.FreezeMinutes, c.FreezeRule, hasDescription = c.Description.Length > 0, setterCount = c.SetterIds.Count, testerCount = c.TesterIds.Count,
                    description = admin ? c.Description : null, labels = admin ? c.Labels : null, setterIds = admin ? c.SetterIds : null, testerIds = admin ? c.TesterIds : null };
            });
        });
        // 比赛主页：简介、出题 / 内测人员名单与带编号的题目表。开赛前选手只能看到简介与人员，题目列表为空。
        app.MapGet("/api/contests/{id}", (string id, Store s, HttpContext ctx) =>
        {
            var contest = s.Contest(id) ?? throw new KeyNotFoundException("比赛不存在");
            bool admin = ctx.Items["acmAdmin"] is true;
            var now = DateTimeOffset.UtcNow; var phase = contest.Phase(now);
            var users = s.Users().ToDictionary(u => u.Id);
            // 只公开姓名：署名是管理员分配的角色，不受排行榜匿名影响，但学号属于受匿名开关保护的信息。
            object Person(string userId) => users.TryGetValue(userId, out var u) ? new { userId = u.Id, name = u.Name } : new { userId, name = "（账号已删除）" };
            var byId = s.ProblemSummaries().ToDictionary(p => p.Id);
            var solvedBy = new Dictionary<string, HashSet<string>>();
            foreach (var sub in s.AllSubmissions())
                if (sub.UserId != null && sub.Status == "AC")
                {
                    if (!solvedBy.TryGetValue(sub.ProblemId, out var set)) solvedBy[sub.ProblemId] = set = [];
                    set.Add(sub.UserId);
                }
            // 一血（幂等授予）：该场比赛每道题在时间窗内的首个 AC。标识只属于这场比赛——比赛主页问题列表与
            // 比赛内题目页在比赛结束后展示（避免进行中泄露谁已过题）；出了这场比赛不显示。
            foreach (var pid in contest.ProblemIds) HonorsAuto.GrantFirstBlood(s, contest, pid);
            var firstBloods = phase == "finished"
                ? contest.ProblemIds.ToDictionary(pid => pid, pid => HonorsAuto.FirstBlood(s, contest, pid)?.UserId is { } fbUid && users.TryGetValue(fbUid, out var fu) ? fu.Name : "")
                : new Dictionary<string, string>();
            var problems = contest.ProblemIds.Select((pid, index) => (pid, index)).Where(x => byId.ContainsKey(x.pid) && (admin || byId[x.pid].Published))
                .Select(x => { var p = byId[x.pid]; return new { problemId = p.Id, label = contest.Label(x.index, p.Id), p.Title, mode = p.Mode.ToString(), p.Rating, p.Published, authorName = users.TryGetValue(p.AuthorId, out var author) ? author.Name : "", solvedBy = solvedBy.TryGetValue(p.Id, out var set) ? set.Count : 0, firstBlood = firstBloods.TryGetValue(p.Id, out var fbName) && fbName.Length > 0 ? new { name = fbName } : null }; }).ToList();
            int problemCount = problems.Count;
            if (!admin && phase == "upcoming") problems.Clear();
            bool frozen = Standings.FrozenNow(contest, now);
            return new { contest.Id, contest.Title, contest.Kind, contest.Description, startsAt = contest.StartsAt, endsAt = contest.EndsAt, rated = contest.Rated, settled = contest.Settled, phase, problemCount,
                contest.FreezeMinutes, frozen, setters = contest.SetterIds.Select(Person).ToList(), testers = contest.TesterIds.Select(Person).ToList(), problems };
        });
        // 比赛排行榜（ICPC 赛制）：进行中实时更新；已结束的 rated 比赛在首次访问时结算校内 rating。
        app.MapGet("/api/contests/{id}/standings", (string id, Store s, HttpContext ctx) =>
        {
            var contest = s.Contest(id) ?? throw new KeyNotFoundException("比赛不存在");
            bool admin = ctx.Items["acmAdmin"] is true;
            var now = DateTimeOffset.UtcNow;
            if (!admin && contest.Phase(now) == "upcoming") throw new InvalidDataException("比赛尚未开始，排行榜将在开赛后开放");
            // 个人模拟赛（赛后总结制）：进行中不对任何人开放排行榜（admin 例外观战），结束后出总结。
            if (!admin && contest.Kind == "mock" && contest.Phase(now) == "running") throw new InvalidDataException("模拟赛进行中不开放排行榜，结束后出赛后总结");
            Standings.SettleIfDue(contest, s);
            contest = s.Contest(id) ?? throw new KeyNotFoundException("比赛不存在");
            var allProblems = s.ProblemSummaries();
            var byId = allProblems.ToDictionary(p => p.Id);
            // 未发布的题目不出现在选手榜单里：标题与难度在题库/主页都不可见，这里同样不可见。
            if (!admin)
            {
                var visible = contest.ProblemIds.Where(pid => byId.ContainsKey(pid) && byId[pid].Published).ToList();
                if (visible.Count != contest.ProblemIds.Count) contest = contest with { ProblemIds = visible };
            }
            // 封榜：进行中且开启 FreezeMinutes 时，选手视图按冻结时刻切分提交——本人格子显示真实判定，他人冻结「?」；管理端始终实时。
            var me = (ctx.Items["acmUser"] as User)?.Id;
            bool frozen = !admin && Standings.FrozenNow(contest, now);
            DateTimeOffset? cutoff = frozen && contest.EndsAt != null ? contest.EndsAt.Value.AddMinutes(-contest.FreezeMinutes) : null;
            var response = Standings.Build(contest, allProblems, s.Users(), s.AllSubmissions(), cutoff, me);
            // 滚榜数据源：已结束的封榜赛附带揭榜前公开榜（viewer=null 的冻结视图排名）。
            List<StandingsRow>? frozenRows = contest.FreezeMinutes > 0 && contest.EndsAt != null && contest.Phase(now) == "finished"
                ? Standings.Build(contest, allProblems, s.Users(), s.AllSubmissions(), contest.EndsAt.Value.AddMinutes(-contest.FreezeMinutes)).Rows
                : null;
            // 荣誉自动规则（幂等）：内测参与勋章/贡献值、年度勋章（正/月/娱乐各 ≥1 有效 AC 的自然年）。
            if (me != null)
            {
                HonorsAuto.GrantTrainingParticipation(s, contest, me);
                HonorsAuto.GrantYearMedal(s, me, SiteClock.Now(data).Year);
            }
            // AK 勋章（幂等）：已结算的 rated 比赛，全 AC（通过数 = 题目数）的选手自动授予。
            if (contest.Rated && contest.Settled && response.Problems.Count > 0)
                foreach (var row in response.Rows.Where(r => r.Solved == response.Problems.Count))
                    HonorsAuto.GrantAk(s, contest, row.UserId);
            // 一血（幂等）：该场比赛每道题在时间窗内的首个 AC，按「比赛 × 题目」作用域授予。
            foreach (var pid in contest.ProblemIds) HonorsAuto.GrantFirstBlood(s, contest, pid);
            // CCPC 封榜规则（选手进行中视图）：题号逐步揭晓——某题「窗口内 AC ≥ 50 人或 ≥ 20% 参赛选手做出」即揭晓；
            // 封榜（结束前 60 分钟）后显示所有题号（判定仍冻结隐藏）；管理端与已结束比赛始终完整题号。
            // 未揭晓阶段列顺序按比赛稳定打乱，避免选手按位置反推题号；cells 同步重排保持行列对齐。
            List<StandingsProblem> displayProblems = response.Problems;
            int[]? columnOrder = null;
            if (!admin && contest.FreezeRule == "ccpc" && contest.Phase(now) == "running" && response.Problems.Count > 0)
            {
                var (winFrom, winTo) = contest.Window();
                var windowSubs = s.AllSubmissions().Where(x => x.UserId != null && x.CreatedAt >= winFrom && x.CreatedAt <= winTo && contest.ProblemIds.Contains(x.ProblemId)).ToList();
                int participants = windowSubs.Select(x => x.UserId!).Distinct().Count();
                var acByProblem = windowSubs.Where(x => x.Status == "AC").GroupBy(x => x.ProblemId).ToDictionary(g => g.Key, g => g.Select(x => x.UserId!).Distinct().Count());
                bool allRevealed = frozen; // 封榜后显示所有题号
                var revealed = response.Problems.ToDictionary(p => p.ProblemId, p => allRevealed
                    || (acByProblem.TryGetValue(p.ProblemId, out var ac) && (ac >= 50 || ac * 5 >= participants)));
                columnOrder = Enumerable.Range(0, response.Problems.Count).OrderBy(i => StableHash(response.Problems[i].ProblemId + ":" + contest.Id)).ToArray();
                displayProblems = columnOrder.Select(k => revealed[response.Problems[k].ProblemId]
                    ? response.Problems[k]
                    : new StandingsProblem(response.Problems[k].ProblemId, "?", "未揭晓", 0)).ToList();
            }
            // 已结算的比赛附带每个选手本场的 rating 变化（从 rating 历史回查）。
            var deltas = contest.Rated && contest.Settled
                ? response.Rows.ToDictionary(r => r.UserId, r => s.Ratings(r.UserId).LastOrDefault(e => e.ContestId == contest.Id))
                : [];
            // 排行榜行附带荣誉标识：勋章墙（图标/颜色）、展示头衔 chip、本场小丑标记（娱乐赛处罚）。
            var honorDefs = s.HonorDefs();
            var clownDefId = honorDefs.FirstOrDefault(h => h.Name == "小丑")?.Id;
            var defsById = honorDefs.ToDictionary(h => h.Id);
            var usersById = s.Users().ToDictionary(u => u.Id);
            var honorsByUser = s.AllUserHonors().GroupBy(uh => uh.UserId).ToDictionary(g => g.Key, g => g.ToList());
            return new { response.ContestId, response.Title, contest.Kind, response.Phase, response.Rated, response.Settled, response.StartsAt, response.EndsAt, contest.FreezeRule, problems = displayProblems, contest.FreezeMinutes, frozen, frozenRows, rows = response.Rows.Select(r =>
            {
                var rowUser = usersById.GetValueOrDefault(r.UserId);
                var rowHonors = honorsByUser.GetValueOrDefault(r.UserId) ?? [];
                var titleName = rowUser?.DisplayedTitle ?? "";
                var titleDef = titleName.Length > 0 ? defsById.Values.FirstOrDefault(h => h.Type == "title" && h.Name == titleName) : null;
                var cells = columnOrder == null ? r.Cells : columnOrder.Select(k => r.Cells[k]).ToList();
                return new { r.Rank, r.UserId, r.Name, r.StudentId, r.Anonymous, r.Solved, r.Penalty, r.LastAcAt, cells, delta = deltas.TryGetValue(r.UserId, out var e) ? e?.Delta : null,
                    medals = rowHonors.Where(uh => defsById.TryGetValue(uh.HonorId, out var md) && md.Type == "medal").Select(uh => new { name = defsById[uh.HonorId].Name, icon = defsById[uh.HonorId].Icon, color = defsById[uh.HonorId].Color }),
                    title = titleName.Length == 0 ? null : new { name = titleName, icon = titleDef?.Icon ?? "", color = titleDef?.Color ?? "#5b6472" },
                    clown = clownDefId != null && rowHonors.Any(uh => uh.HonorId == clownDefId && uh.ContestId == contest.Id) };
            }) };
        });
        app.MapPost("/api/contests", (Contest c, Store s) => { c.Settled = false; return s.SaveContest(c, true, enforceMembership: true); });
        // 结算标记由服务端持有：编辑比赛不会把已结算的 rated 比赛重新置为未结算（否则会二次结算 rating）。
        app.MapPut("/api/contests/{id}", (string id, Contest c, Store s) => { c.Id = id; c.Settled = (s.Contest(id) ?? throw new KeyNotFoundException("比赛不存在")).Settled; return s.SaveContest(c, false, enforceMembership: true); });
        app.MapDelete("/api/contests/{id}", (string id, Store s) => s.DeleteContest(id) ? Results.NoContent() : Results.NotFound());
        // —— 比赛公告与提问 ——
        app.MapGet("/api/contests/{id}/clarifications", (string id, Store s, HttpContext ctx) =>
        {
            var contest = s.Contest(id) ?? throw new KeyNotFoundException("比赛不存在");
            bool admin = ctx.Items["acmAdmin"] is true;
            var me = (ctx.Items["acmUser"] as User)?.Id;
            var names = s.Users().ToDictionary(u => u.Id, u => u.Name);
            // 官方身份动态判定：仅本场出题/内测名单成员（公告 UserId=null 由管理员发布，天然官方）。
            // 名单变动即时生效；不在本场名单中的发言一律普通样式。
            bool Staff(string? uid) => uid != null && (contest.SetterIds.Contains(uid) || contest.TesterIds.Contains(uid));
            return s.Clarifications(id)
                .Where(c => admin || c.Public || (c.UserId != null && c.UserId == me))
                .Select(c => new
                {
                    c.Id, contestId = c.ContestId, c.ProblemId, userId = admin ? c.UserId : null,
                    asker = c.UserId == null ? "（公告）" : names.GetValueOrDefault(c.UserId, "（账号已删除）"),
                    c.Question, c.Answer, c.Public, c.Kind, c.CreatedAt, c.AnsweredAt, isAnnouncement = c.UserId == null,
                    official = c.UserId == null || Staff(c.UserId),
                    // 评论：公开内容，姓名对所有人可见；userId 下发用于「本人可删自己的评论」；官方身份同样动态判定。
                    comments = c.Comments.Select(m => new { m.Id, m.ParentId, m.UserId, userName = names.GetValueOrDefault(m.UserId, "（账号已删除）"), m.Content, m.CreatedAt, official = Staff(m.UserId) }),
                });
        });
        app.MapPost("/api/contests/{id}/clarifications", (string id, ClarifyBody body, Store s, HttpContext ctx) =>
        {
            var contest = s.Contest(id) ?? throw new KeyNotFoundException("比赛不存在");
            var me = (ctx.Items["acmUser"] as User) ?? throw new InvalidDataException("请先登录");
            var now = DateTimeOffset.UtcNow;
            var admin = ctx.Items["acmAdmin"] is true;
            // 讨论版：开赛前/结束后自由发言；赛时锁定（防讨论泄露题解），引导走问题反馈渠道。
            if (body.Kind == "discussion")
            {
                if (contest.Phase(now) == "running") throw new InvalidDataException("比赛进行中讨论版已锁定，请通过问题反馈提问");
                if (string.IsNullOrWhiteSpace(body.Question) || body.Question.Length > 2000) throw new InvalidDataException("请填写不超过 2000 字符的内容");
                bool official = admin || contest.SetterIds.Contains(me.Id) || contest.TesterIds.Contains(me.Id);
                return Results.Json(s.AddClarification(new Clarification { ContestId = id, UserId = me.Id, Question = body.Question.Trim(), Public = true, Kind = "discussion", Official = official }));
            }
            // 问题反馈（现状）：赛时向管理员提问，回复公开后所有人可见。
            if (!admin && contest.Phase(now) is not ("running" or "open")) throw new InvalidDataException("比赛进行中才能提问");
            if (string.IsNullOrWhiteSpace(body.Question) || body.Question.Length > 2000) throw new InvalidDataException("请填写不超过 2000 字符的问题");
            if (body.ProblemId != null && !contest.ProblemIds.Contains(body.ProblemId)) throw new InvalidDataException("提问关联的题目不在本场比赛中");
            return Results.Json(s.AddClarification(new Clarification { ContestId = id, UserId = me.Id, ProblemId = body.ProblemId, Question = body.Question.Trim(), Public = false }));
        });
        app.MapPost("/api/contests/{id}/announcements", (string id, ClarifyBody body, Store s, HttpContext ctx) =>
        {
            if (ctx.Items["acmAdmin"] is not true) return Results.Unauthorized();
            if (s.Contest(id) == null) throw new KeyNotFoundException("比赛不存在");
            if (string.IsNullOrWhiteSpace(body.Question) || body.Question.Length > 2000) throw new InvalidDataException("公告内容不能超过 2000 字符");
            var c = new Clarification { ContestId = id, UserId = null, ProblemId = null, Question = body.Question.Trim(), Public = true };
            return Results.Json(s.AddClarification(c));
        });
        app.MapPut("/api/clarifications/{id}", (string id, ClarifyBody body, Store s, HttpContext ctx) =>
        {
            var admin = ctx.Items["acmAdmin"] is true;
            var adminUid = (ctx.Items["acmUser"] as User)?.Id ?? "";
            if (!admin) return Results.Unauthorized();
            var c = s.Clarification(id) ?? throw new KeyNotFoundException("公告或提问不存在");
            if (body.Answer != null)
            {
                if (body.Answer.Length > 2000) throw new InvalidDataException("回答不能超过 2000 字符");
                c = c with { Answer = body.Answer.Trim(), AnsweredAt = body.Answer.Trim().Length == 0 ? null : DateTimeOffset.UtcNow, Public = body.Public ?? c.Public };
                // 消息通知：问题反馈的提问者 / 讨论帖作者收到官方回复提醒。
                if (c.Answer.Length > 0 && c.UserId != null)
                    Notify(s, c.UserId, "answer", c.Kind == "discussion" ? "管理员回复了你的讨论帖" : "你的提问有了新回复", c.Answer, c.ContestId, actorId: adminUid);
            }
            else if (body.Public != null) c = c with { Public = body.Public.Value };
            s.SaveClarification(c); return Results.Json(c);
        });
        app.MapDelete("/api/clarifications/{id}", (string id, Store s, HttpContext ctx) =>
            ctx.Items["acmAdmin"] is true && s.DeleteClarification(id) ? Results.NoContent() : Results.NotFound());
        // —— 讨论帖评论：登录选手可评论讨论帖与公告（赛时锁定，与发帖同规）；作者本人或管理员可删除。 ——
        app.MapPost("/api/clarifications/{id}/comments", (string id, ClarifyBody body, Store s, HttpContext ctx) =>
        {
            var me = (ctx.Items["acmUser"] as User) ?? throw new InvalidDataException("请先登录");
            var c = s.Clarification(id) ?? throw new KeyNotFoundException("帖子不存在");
            if (c.Kind != "discussion" && c.UserId != null) throw new InvalidDataException("只有讨论帖可以评论");
            var contest = s.Contest(c.ContestId) ?? throw new KeyNotFoundException("比赛不存在");
            if (contest.Phase(DateTimeOffset.UtcNow) == "running") throw new InvalidDataException("比赛进行中讨论版已锁定，无法评论");
            if (string.IsNullOrWhiteSpace(body.Question) || body.Question.Length > 1000) throw new InvalidDataException("请填写不超过 1000 字符的评论");
            // 层级回复（CF 式）：ParentId 指向本帖已有的评论；缺失或不存在按顶层处理。
            var parentId = (body.ParentId ?? "").Trim();
            if (parentId.Length > 0 && c.Comments.All(m => m.Id != parentId)) parentId = "";
            var comment = new ClarificationComment { Id = Guid.NewGuid().ToString("N"), ParentId = parentId, UserId = me.Id, Content = body.Question.Trim() };
            c.Comments.Add(comment);
            s.SaveClarification(c);
            // 消息通知：帖子作者 + 被回复评论的作者（排除自己，避免自评论自通知）。
            var names = s.Users().ToDictionary(u => u.Id, u => u.Name);
            var actor = names.GetValueOrDefault(me.Id, "有人");
            Notify(s, c.UserId ?? "", "comment", actor + " 评论了你的讨论帖", body.Question.Trim(), c.ContestId, actorId: me.Id);
            if (parentId.Length > 0)
            {
                var parentAuthor = c.Comments.FirstOrDefault(m => m.Id == parentId)?.UserId ?? "";
                Notify(s, parentAuthor, "reply", actor + " 回复了你的评论", body.Question.Trim(), c.ContestId, actorId: me.Id);
            }
            return Results.Json(new { id = comment.Id, parentId = comment.ParentId, comments = c.Comments.Count });
        });
        app.MapDelete("/api/clarifications/{id}/comments/{commentId}", (string id, string commentId, Store s, HttpContext ctx) =>
        {
            var me = (ctx.Items["acmUser"] as User) ?? throw new InvalidDataException("请先登录");
            var c = s.Clarification(id) ?? throw new KeyNotFoundException("帖子不存在");
            var comment = c.Comments.FirstOrDefault(m => m.Id == commentId) ?? throw new KeyNotFoundException("评论不存在");
            if (ctx.Items["acmAdmin"] is not true && comment.UserId != me.Id) return Results.StatusCode(StatusCodes.Status403Forbidden);
            c.Comments.RemoveAll(m => m.Id == commentId);
            s.SaveClarification(c);
            return Results.NoContent();
        });
    }
}
