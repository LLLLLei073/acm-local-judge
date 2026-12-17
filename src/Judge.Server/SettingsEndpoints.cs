using Judge.Core;
using static Judge.Server.ServerContext;
using static Judge.Server.ServerHelpers;

namespace Judge.Server;

// 运行环境、站点特性（登录页即用）与运行环境设置。
// 从 Program.cs 按业务域拆出（纯搬移）：处理器代码与拆分前逐字相同；启动期的取值经 ServerContext，
// 共享的辅助函数在 ServerHelpers。
public static class SettingsEndpoints
{
    public static void MapSettingsEndpoints(this WebApplication app)
    {
        app.MapGet("/api/environment", (JudgeQueue q, HttpContext ctx) =>
        {
            string compiler = ServerSettings.Compiler(data);
            bool admin = ctx.Items["acmAdmin"] is true;
            return new { app = "acm-local-judge", os = System.Runtime.InteropServices.RuntimeInformation.OSDescription, compiler = admin ? compiler : "", compilerExists = admin && File.Exists(compiler), workerReady = File.Exists(Path.Combine(root, "artifacts/worker/Judge.Worker.dll")), standard = "C++23", memoryMetric = OperatingSystem.IsWindows() ? "Windows 提交内存峰值" : "Linux RSS 峰值", trustedOnly = true, parallelism = ServerSettings.Parallelism(data), rateLimit = admin ? ServerSettings.RateLimit(data) : 0, judging = q.Running, queued = q.Queued, reviewBridgeUrl = admin ? ServerSettings.ReviewBridgeUrl(data) : "", reviewBridgeAutoComplete = admin && ServerSettings.ReviewBridgeAutoComplete(data), cfScraper = admin ? ServerSettings.CfScraper(data) : "" };
        });
        // 站点特性（登录页即用，开放端点）：个人模式开关、站点显示名、注册通道是否还开着、站点时区偏移（前端据此算「今天」）。
        app.MapGet("/api/features", (Store s) =>
        {
            bool personal = ServerSettings.PersonalMode(data);
            return new { personalMode = personal, siteTitle = ServerSettings.SiteTitle(data), canRegister = !personal || s.Users().Count == 0, tzOffsetMinutes = SiteClock.OffsetMinutes(data) };
        });
        app.MapPut("/api/settings", (Dictionary<string,string> values) =>
        {
            if (!values.TryGetValue("compiler", out var path) || !Path.IsPathFullyQualified(path) || !File.Exists(path) || OperatingSystem.IsWindows() && !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("请填写现有编译器的绝对路径");
            if (!values.TryGetValue("parallelism", out var raw) || !int.TryParse(raw, out var parallelism) || parallelism is < 1 or > ServerSettings.MaxParallelism) throw new InvalidDataException("并行评测数必须是 1–8 的整数");
            // 个人训练站扩展键：个人模式开关与站点显示名（可选键，缺省保持原值不动）。
            bool? personalMode = null;
            if (values.TryGetValue("personalMode", out var pm))
            {
                if (pm is not ("true" or "false")) throw new InvalidDataException("personalMode 必须是 true 或 false");
                personalMode = pm == "true";
            }
            string? siteTitle = null;
            if (values.TryGetValue("siteTitle", out var st))
            {
                st = st.Trim();
                if (st.Length > 60) throw new InvalidDataException("站点名称不能超过 60 字符");
                siteTitle = st;
            }
            // 回解联动扩展键：桥地址（空 = 关闭联动）与 AC 自动完成开关（可选键，缺省保持原值不动）。
            string? reviewBridgeUrl = null;
            if (values.TryGetValue("reviewBridgeUrl", out var rb)) reviewBridgeUrl = rb;
            bool? reviewBridgeAutoComplete = null;
            if (values.TryGetValue("reviewBridgeAutoComplete", out var rba))
            {
                if (rba is not ("true" or "false")) throw new InvalidDataException("reviewBridgeAutoComplete 必须是 true 或 false");
                reviewBridgeAutoComplete = rba == "true";
            }
            // CF 抓取回退启动器（可选键，缺省保持原值不动）。
            string? cfScraper = null;
            if (values.TryGetValue("cfScraper", out var cs)) cfScraper = cs;
            ServerSettings.Save(data, path, parallelism, siteTitle, personalMode, reviewBridgeUrl, reviewBridgeAutoComplete, cfScraper); return Results.Ok();
        });
    }
}
