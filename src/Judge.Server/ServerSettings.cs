using System.Security.Cryptography;
using Judge.Core;

namespace Judge.Server;

public static class ServerSettings
{
    public const int DefaultParallelism = 2;
    public const int MaxParallelism = 8;
    public const string CookieName = "acm_access";

    public static Dictionary<string, string> Read(string data)
    {
        var path = Path.Combine(data, "settings.json");
        return File.Exists(path) ? Json.Read<Dictionary<string, string>>(File.ReadAllText(path)) : [];
    }

    private static void Merge(string data, params KeyValuePair<string, string>[] values)
    {
        var settings = Read(data);
        foreach (var (key, value) in values) settings[key] = value;
        File.WriteAllText(Path.Combine(data, "settings.json"), Json.Write(settings));
    }

    public static string Compiler(string data)
    {
        var settings = Read(data);
        if (settings.TryGetValue("compiler", out var path) && path.Length > 0) return path;
        return Environment.GetEnvironmentVariable("ACM_COMPILER") ?? DefaultCompiler();
    }
    public static string DefaultCompiler() => OperatingSystem.IsWindows() ? @"D:\mingw64\bin\g++.exe" : "/usr/bin/g++";

    public static int Parallelism(string data)
    {
        var settings = Read(data);
        if (!settings.TryGetValue("parallelism", out var raw) && (raw = Environment.GetEnvironmentVariable("ACM_PARALLELISM")) == null) return DefaultParallelism;
        return int.TryParse(raw, out var value) && value is >= 1 and <= MaxParallelism ? value : DefaultParallelism;
    }

    // The access token gates management APIs. ACM_TOKEN explicitly overrides; otherwise the
    // token is minted once, persisted and printed at startup.
    public static string Token(string data)
    {
        if (Environment.GetEnvironmentVariable("ACM_TOKEN") is { Length: > 0 } fromEnv) return fromEnv;
        var settings = Read(data);
        if (settings.TryGetValue("token", out var token) && token.Length > 0) return token;
        token = RandomNumberGenerator.GetHexString(32, lowercase: true);
        Merge(data, new KeyValuePair<string, string>("token", token));
        return token;
    }

    // HMAC key for contestant session cookies (acm_user). Minted once like the token; rotating it
    // signs every user out.
    public static string SessionSecret(string data)
    {
        var settings = Read(data);
        if (settings.TryGetValue("sessionSecret", out var secret) && secret.Length > 0) return secret;
        secret = RandomNumberGenerator.GetHexString(32, lowercase: true);
        Merge(data, new KeyValuePair<string, string>("sessionSecret", secret));
        return secret;
    }

    public static List<string> AllowedHosts(string data)
    {
        var settings = Read(data);
        var raw = settings.TryGetValue("allowedHosts", out var value) && value.Length > 0 ? value : Environment.GetEnvironmentVariable("ACM_ALLOWED_HOSTS") ?? "";
        return [.. raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(NormalizeHost), "127.0.0.1", "localhost", "::1"];
    }
    public static string NormalizeHost(string host) => host.Trim().TrimStart('[').TrimEnd(']').ToLowerInvariant();

    // Per-IP submissions per minute; 0 disables the limiter.
    public static int RateLimit(string data)
    {
        var settings = Read(data);
        var raw = settings.TryGetValue("rateLimit", out var value) ? value : Environment.GetEnvironmentVariable("ACM_RATE_LIMIT");
        return int.TryParse(raw, out var limit) && limit >= 0 ? limit : 30;
    }

    // Disk retention; 0 keeps everything (the historical behaviour). Problem version directories and
    // submission directories are only pruned when explicitly configured.
    public static int RetainProblemVersions(string data) => IntSetting(data, "retainProblemVersions", "ACM_RETAIN_PROBLEM_VERSIONS");
    public static int RetainSubmissions(string data) => IntSetting(data, "retainSubmissions", "ACM_RETAIN_SUBMISSIONS");

    // —— 个人训练站模式：前端隐藏比赛/排行榜入口、注册通道只对第一个账号开放（切回 false 即恢复比赛形态） ——
    public static bool PersonalMode(string data)
    {
        var settings = Read(data);
        var raw = settings.TryGetValue("personalMode", out var value) ? value : Environment.GetEnvironmentVariable("ACM_PERSONAL_MODE");
        return string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);
    }
    // 站点显示名：登录页副标题与浏览器标题；空串由前端回退内置文案。
    public static string SiteTitle(string data)
    {
        var settings = Read(data);
        return settings.TryGetValue("siteTitle", out var value) ? value.Trim() : Environment.GetEnvironmentVariable("ACM_SITE_TITLE") ?? "";
    }

    // —— 回解（contest-review）本地联动桥：操作员显式配置才启用。URL 永不来自用户输入（先例 CodeforcesScrape.PageBase）； ——
    // 回环地址仅因显式配置出现——桥的本质就是连接同机运行的回解（127.0.0.1:3210）。
    public static string ReviewBridgeUrl(string data)
    {
        var settings = Read(data);
        var raw = settings.TryGetValue("reviewBridgeUrl", out var value) ? value.Trim() : Environment.GetEnvironmentVariable("ACM_REVIEW_BRIDGE") ?? "";
        if (raw.Length == 0) return "";
        if (!raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("reviewBridgeUrl 配置无效：必须是 http(s) 地址");
        return raw.TrimEnd('/');
    }
    // AC 后是否自动把回解复习标记为完成（false = 只记一次做题尝试，掌握与否由回解侧确认）。
    public static bool ReviewBridgeAutoComplete(string data)
    {
        var settings = Read(data);
        var raw = settings.TryGetValue("reviewBridgeAutoComplete", out var value) ? value : Environment.GetEnvironmentVariable("ACM_REVIEW_BRIDGE_AUTO");
        return raw == null || string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);
    }
    // judge-data 只读数据面的令牌：一次性生成并持久化（同 sessionSecret 模式），供回解侧反向拉取测评机数据。
    public static string ReviewBridgeToken(string data)
    {
        if (Environment.GetEnvironmentVariable("ACM_REVIEW_BRIDGE_TOKEN") is { Length: > 0 } fromEnv) return fromEnv;
        var settings = Read(data);
        if (settings.TryGetValue("reviewBridgeToken", out var token) && token.Length > 0) return token;
        token = RandomNumberGenerator.GetHexString(32, lowercase: true);
        Merge(data, new KeyValuePair<string, string>("reviewBridgeToken", token));
        return token;
    }

    // Contestants sign in with their own accounts; the former ACM_OJ_OPEN/ACM_AUTH anonymous modes
    // were removed when the user system landed.
    private static int IntSetting(string data, string key, string env)
    {
        var settings = Read(data);
        var raw = settings.TryGetValue(key, out var value) ? value : Environment.GetEnvironmentVariable(env);
        return int.TryParse(raw, out var parsed) && parsed >= 0 ? parsed : 0;
    }

    public static void Save(string data, string compiler, int parallelism, string? siteTitle = null, bool? personalMode = null, string? reviewBridgeUrl = null, bool? reviewBridgeAutoComplete = null, string? cfScraper = null)
    {
        // Merge: settings.json also holds token/allowedHosts/rateLimit, which must survive a save.
        var values = new List<KeyValuePair<string, string>> { new("compiler", compiler), new("parallelism", parallelism.ToString()) };
        if (siteTitle != null) values.Add(new("siteTitle", siteTitle));
        if (personalMode.HasValue) values.Add(new("personalMode", personalMode.Value ? "true" : "false"));
        if (reviewBridgeUrl != null)
        {
            var url = reviewBridgeUrl.Trim();
            if (url.Length > 0 && !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("回解桥地址必须是 http(s) 地址（留空关闭联动）");
            values.Add(new("reviewBridgeUrl", url));
        }
        if (reviewBridgeAutoComplete.HasValue) values.Add(new("reviewBridgeAutoComplete", reviewBridgeAutoComplete.Value ? "true" : "false"));
        // CF 抓取回退启动器（如 py）：空 = 关闭 web-scraper 第二梯队。
        if (cfScraper != null)
        {
            var launcher = cfScraper.Trim();
            if (launcher.Any(char.IsWhiteSpace) || launcher.Any(c => "\"';|&<>".Contains(c)))
                throw new InvalidDataException("回退启动器必须是单个可执行名或绝对路径（不含空白与 shell 元字符）");
            values.Add(new("cfScraper", launcher));
        }
        Merge(data, values.ToArray());
    }

    // CF 抓取回退启动器：settings 键 cfScraper，env ACM_SCRAPER 优先；空 = 回退关闭。
    public static string CfScraper(string data)
    {
        var settings = Read(data);
        var raw = settings.TryGetValue("cfScraper", out var value) ? value.Trim() : Environment.GetEnvironmentVariable("ACM_SCRAPER") ?? "";
        return raw;
    }
}
