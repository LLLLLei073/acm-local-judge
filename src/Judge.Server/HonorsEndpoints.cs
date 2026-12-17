using Judge.Core;
using static Judge.Server.ServerContext;
using static Judge.Server.ServerHelpers;

namespace Judge.Server;

// 荣誉目录、授予与撤销；处罚（警告 / rating 扣分 / 小丑头衔）与用户荣誉墙。
// 从 Program.cs 按业务域拆出（纯搬移）：处理器代码与拆分前逐字相同；启动期的取值经 ServerContext，
// 共享的辅助函数在 ServerHelpers。
public static class HonorsEndpoints
{
    public static void MapHonorsEndpoints(this WebApplication app)
    {
        // —— 荣誉目录（HonorDef）CRUD：管理员定制勋章/头衔 ——
        app.MapGet("/api/honors", (Store s) => s.HonorDefs());
        app.MapPost("/api/honors", (HonorDef def, Store s) => s.SaveHonorDef(def with { Id = "" }, true));
        app.MapPut("/api/honors/{id}", (string id, HonorDef def, Store s) => { def.Id = id; return s.SaveHonorDef(def, false); });
        app.MapDelete("/api/honors/{id}", (string id, Store s) => s.DeleteHonorDef(id) ? Results.NoContent() : Results.NotFound());
        // —— 授予 / 撤销 ——
        app.MapPost("/api/honors/grant", (GrantBody body, Store s) =>
        {
            var def = s.HonorDefById(body.HonorId) ?? throw new KeyNotFoundException("荣誉不存在");
            var user = s.User(body.UserId) ?? throw new KeyNotFoundException("用户不存在");
            if (def.Type == "title" && user.DisplayedTitle.Length == 0) user.DisplayedTitle = def.Name;
            var uh = s.SaveUserHonor(new UserHonor { UserId = user.Id, HonorId = def.Id, ContestId = body.ContestId }, true);
            s.SaveUser(user, false);
            // 消息通知：手动授予勋章/头衔也提醒本人。
            Notify(s, user.Id, "honor", $"{(def.Type == "medal" ? "获得勋章" : "获得头衔")}：{def.Icon} {def.Name}", def.Description);
            return Results.Json(uh);
        });
        app.MapDelete("/api/userHonors/{id}", (string id, Store s) => s.DeleteUserHonor(id) ? Results.NoContent() : Results.NotFound());
        // —— 警告与处罚（管理员）：warn 警告 / rating 处罚 / clown 小丑头衔 ——
        app.MapGet("/api/users/{id}/sanctions", (string id, Store s) => s.Sanctions(id));
        // 撤销处罚记录（管理员误操作 / 申诉通过）。rating 与小丑头衔的数值副作用不自动回滚，需另行调整。
        app.MapDelete("/api/sanctions/{id}", (string id, Store s) => s.DeleteSanction(id) ? Results.NoContent() : Results.NotFound());
        // 用户荣誉墙：管理员可查任意用户（管理端用户行），字段含目录图标/颜色。
        app.MapGet("/api/users/{id}/honors", (string id, Store s) =>
        {
            var defs = s.HonorDefs().ToDictionary(h => h.Id);
            return s.UserHonors(id).Select(uh => HonorRow(uh, defs));
        });
        app.MapPost("/api/sanctions", (SanctionBody body, Store s, JudgeQueue queue) =>
        {
            var user = s.User(body.UserId) ?? throw new KeyNotFoundException("用户不存在");
            var kind = body.Kind ?? throw new InvalidDataException("缺少处罚类型");
            var contest = body.ContestId != null ? s.Contest(body.ContestId) : null;
            var sanction = new Sanction { UserId = body.UserId, Kind = kind, Reason = body.Reason ?? "", ContestId = body.ContestId };
            switch (kind)
            {
                case "warn": break;
                case "clown":
                    if (contest == null || contest.Kind != "fun") throw new InvalidDataException("小丑头衔仅适用于娱乐赛作弊");
                    var clownDef = s.HonorDefs().FirstOrDefault(h => h.Name == "小丑") ?? s.SaveHonorDef(new HonorDef { Type = "title", Name = "小丑", Icon = "🤡", Color = "#d97a1a", Description = "娱乐赛作弊" }, true);
                    s.SaveUserHonor(new UserHonor { UserId = body.UserId, HonorId = clownDef.Id, ContestId = body.ContestId, Source = "auto" }, true);
                    break;
                case "rating":
                    if (contest == null || !contest.Rated) throw new InvalidDataException("rating 处罚仅适用于 rated 比赛");
                    if (contest.Phase(DateTimeOffset.UtcNow) != "finished") throw new InvalidDataException("比赛须已结束才能执行 rating 处罚");
                    var deltaEntry = s.Ratings(body.UserId).LastOrDefault(e => e.ContestId == contest.Id);
                    var gained = deltaEntry?.Delta ?? 0;
                    var deduction = (gained > 0 ? gained : 0) + 200;
                    var penaltyUser = s.User(body.UserId) ?? throw new KeyNotFoundException("用户不存在");
                    var newRating = Math.Max(100, (penaltyUser.SiteRating ?? 1500) - deduction);
                    penaltyUser.SiteRating = newRating;
                    s.SaveUser(penaltyUser, false);
                    s.AddRating(body.UserId, new RatingEntry(contest.Id, contest.Title, newRating, -deduction, DateTimeOffset.UtcNow));
                    sanction.RatingDelta = -deduction;
                    break;
                default: throw new InvalidDataException("未知处罚类型");
            }
            s.AddSanction(sanction with { Reason = body.Reason ?? "" });
            // 消息通知：被处罚人收到处罚提醒。
            var sanctionText = kind switch
            {
                "warn" => "警告：" + (body.Reason ?? ""),
                "clown" => "娱乐赛作弊处罚：已授予 🤡小丑头衔",
                _ => sanction.RatingDelta is { } d ? $"rating 处罚：本场共扣 {-d} 分" : "rating 处罚",
            };
            Notify(s, body.UserId, "sanction", sanctionText, body.Reason ?? "", body.ContestId);
            return Results.Json(sanction);
        });
    }
}
