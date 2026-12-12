using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Judge.Core;

namespace Judge.Server;

// Codeforces integration. Handle ownership is proven with a challenge code the user must place in
// their CF profile "Last name"; rating/rank are then fetched from the public user.info API.
// ACM_CF_API overrides the API base so tests can point it at a local stub.
public static class Codeforces
{
    public const int ChallengeMinutes = 15;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    // contest.standings 不允许 from/count 裁剪，全量榜单有数 MB（慢代理 20s+），给独立的宽裕超时。
    private static readonly HttpClient StandingsHttp = new() { Timeout = TimeSpan.FromSeconds(120) };
    private static readonly ConcurrentDictionary<string, (string Handle, string Code, DateTimeOffset Expires)> Challenges = [];

    public static string ApiBase => Environment.GetEnvironmentVariable("ACM_CF_API") is { Length: > 0 } custom ? custom.TrimEnd('/') : "https://codeforces.com/api";

    public record CfInfo(string Handle, int? Rating, string Rank, string? LastName);

    public static async Task<List<CfInfo>> FetchAsync(IEnumerable<string> handles, CancellationToken ct = default)
    {
        var url = $"{ApiBase}/user.info?handles={Uri.EscapeDataString(string.Join(";", handles))}";
        try
        {
            using var response = await Http.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadFromJsonAsync<CfResponse>(cancellationToken: ct);
            if (payload?.Status != "OK" || payload.Result == null) throw new InvalidDataException("Codeforces API 返回异常，请稍后重试");
            return payload.Result.Select(u => new CfInfo(u.Handle, u.Rating, u.Rank ?? "", u.LastName)).ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new InvalidDataException("Codeforces API 暂不可用，请稍后重试");
        }
    }
    private record CfResponse(string Status, List<CfUser> Result);
    private record CfUser(string Handle, int? Rating, string Rank, string? FirstName, string? LastName);

    // —— AC 历史同步（user.status 公开 API）：拉取提交记录并聚合出「已解决题目」清单 ——
    public sealed record CfAcItem(string Key, string Name, int ContestId, string Index, int? Rating, int AcCount, DateTimeOffset LastAcAt);

    public static async Task<List<CfAcItem>> FetchAcHistoryAsync(string handle, CancellationToken ct = default)
    {
        var url = $"{ApiBase}/user.status?handle={Uri.EscapeDataString(handle)}&from=1&count=10000";
        try
        {
            using var response = await Http.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadFromJsonAsync<CfStatusResponse>(cancellationToken: ct);
            if (payload?.Status != "OK" || payload.Result == null) throw new InvalidDataException("Codeforces API 返回异常，请稍后重试");
            // 按 contestId:index 聚合 AC；无 contestId 的题（problemset 之外的特判题等）跳过。
            var acs = payload.Result
                .Where(x => x.Verdict == "OK" && x.Problem != null && x.Problem.ContestId is { } cid && cid > 0)
                .GroupBy(x => $"{x.Problem!.ContestId}:{x.Problem.Index}")
                .Select(g => new CfAcItem(
                    g.Key,
                    g.First().Problem!.Name ?? "",
                    g.First().Problem!.ContestId!.Value,
                    g.First().Problem!.Index ?? "",
                    g.Select(x => x.Problem!.Rating).FirstOrDefault(r => r is > 0),
                    g.Count(),
                    DateTimeOffset.FromUnixTimeSeconds(g.Max(x => x.CreationTimeSeconds))))
                .OrderByDescending(x => x.LastAcAt)
                .ToList();
            return acs;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new InvalidDataException("Codeforces API 暂不可用，请稍后重试");
        }
    }
    private record CfStatusResponse(string Status, List<CfStatusSubmission> Result);
    private record CfStatusSubmission(long Id, int? ContestId, long CreationTimeSeconds, string? Verdict, CfStatusProblem? Problem);
    private record CfStatusProblem(int? ContestId, string Index, string Name, int? Rating, List<string>? Tags);

    // —— 真赛 VP：contest.standings 拉官方题集（纯 API 不抓页面），供模拟赛一键组赛 ——
    public sealed record CfContestProblem(string Key, string Index, string Name, int? Rating);
    public sealed record CfContestInfo(string Name, int DurationMinutes, List<CfContestProblem> Problems);

    public static async Task<CfContestInfo> FetchContestAsync(int contestId, CancellationToken ct = default)
    {
        // 真 CF 对非 admin 只允许「匿名 GET 且无额外参数」的 contest.standings（from/count 会直接 FAILED），
        // 与 FetchRatingAsync 同款；响应会带全部榜单行，只取 contest 元数据与题集即可。
        var url = $"{ApiBase}/contest.standings?contestId={contestId}";
        try
        {
            using var response = await StandingsHttp.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadFromJsonAsync<CfStandingsResponse>(cancellationToken: ct);
            if (payload?.Status != "OK" || payload.Result == null)
                throw new InvalidDataException("Codeforces API 返回异常：" + (string.IsNullOrWhiteSpace(payload?.Comment) ? "请稍后重试" : payload!.Comment));
            var name = payload.Result.Contest?.Name;
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("未找到该场比赛，请确认比赛 ID（Gym 与未公开比赛不可用）");
            // 无 contestId/index 的条目（gym 附加题等）不可抓，直接过滤。
            var problems = payload.Result.Problems?
                .Where(p => p.Index is { Length: > 0 })
                .Select(p => new CfContestProblem($"{contestId}:{p.Index}", p.Index, p.Name ?? "", p.Rating))
                .ToList() ?? [];
            if (problems.Count == 0) throw new InvalidDataException("该场比赛没有可用的题目列表");
            int minutes = Math.Max(1, (int)((payload.Result.Contest?.DurationSeconds ?? 7200) / 60));
            return new CfContestInfo(name.Trim(), minutes, problems);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new InvalidDataException("Codeforces API 暂不可用，请稍后重试");
        }
    }
    private record CfStandingsResponse(string Status, string? Comment, CfStandingsResult Result);
    private record CfStandingsResult(CfStandingsContest Contest, List<CfStandingsProblem> Problems);
    private record CfStandingsContest(int Id, string Name, long? DurationSeconds);
    private record CfStandingsProblem(int? ContestId, string Index, string Name, int? Rating);

    // One outstanding challenge per user; codes expire and are compared case-insensitively.
    public static string IssueChallenge(string userId, string handle)
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // 无易混淆字符
        var code = new string(RandomNumberGenerator.GetItems<char>(alphabet, 6));
        Challenges[userId] = (handle, code, DateTimeOffset.UtcNow.AddMinutes(ChallengeMinutes));
        return code;
    }
    public static (string Handle, string Code) TakeChallenge(string userId)
    {
        if (!Challenges.TryGetValue(userId, out var challenge) || challenge.Expires < DateTimeOffset.UtcNow)
        {
            Challenges.TryRemove(userId, out _);
            throw new InvalidDataException("验证码不存在或已过期，请重新获取");
        }
        return (challenge.Handle, challenge.Code);
    }
    public static void ClearChallenge(string userId) => Challenges.TryRemove(userId, out _);
}
