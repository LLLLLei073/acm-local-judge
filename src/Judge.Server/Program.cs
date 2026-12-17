using System.Text.Json.Serialization;
using Judge.Server;

// 启动流程放在局部函数里，不直接写在顶层语句中：顶层语句的局部变量会在整个编译单元里参与名称查找，
// 其它文件经 using static ServerContext 引入的同名字段（root / data / token …）会被它们遮蔽。
await Run(args);

static async Task Run(string[] args)
{
        var root = Path.GetFullPath(Environment.GetEnvironmentVariable("ACM_ROOT") ?? Directory.GetCurrentDirectory());
        var data = Path.GetFullPath(Environment.GetEnvironmentVariable("ACM_DATA") ?? Path.Combine(root, "data"));
        Directory.CreateDirectory(data);
        using var instanceLock = new FileStream(Path.Combine(data, "server.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        int port = int.TryParse(Environment.GetEnvironmentVariable("ACM_PORT"), out var configuredPort) ? configuredPort : 27123;
        if (port is < 1024 or > 65535) throw new InvalidDataException("ACM_PORT 必须是 1024–65535");
        var host = ServerSettings.NormalizeHost(Environment.GetEnvironmentVariable("ACM_HOST") ?? "127.0.0.1");
        var bindHost = host.Contains(':') ? $"[{host}]" : host;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, WebRootPath = Path.Combine(root, "web", "dist") });
        builder.WebHost.UseUrls($"http://{bindHost}:{port}");
        builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 90 * 1024 * 1024);
        builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.MultipartBodyLengthLimit = Packages.MaxBytes);
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        builder.Services.AddSingleton(new Store(root, data)); builder.Services.AddSingleton<JudgeQueue>(); builder.Services.AddHostedService(sp => sp.GetRequiredService<JudgeQueue>()); builder.Services.AddHostedService<Retention>(); builder.Services.AddHostedService<ReviewBridgeWatcher>();
        builder.Logging.AddProvider(new FileLoggerProvider(Path.Combine(data, "logs")));
        var app = builder.Build();
        // systemd captures stdout in the journal, which other accounts on the host may be able to read.
        // The token is printed in full only when this boot minted it (the operator needs it once) or when
        // the server runs in a plain terminal; deploy-vps.ps1 reads it from data/settings.json instead.
        var token = ServerSettings.Token(data, out var tokenMinted);
        var sessionSecret = ServerSettings.SessionSecret(data);
        var store = app.Services.GetRequiredService<Store>();
        // 一血只认比赛窗口内的 AC：启动时清理旧口径（练习首杀）遗留的过期授予。
        HonorsAuto.NormalizeFirstBloods(store);
        // Hashing a decoy password once at startup keeps login timing flat whether or not a student id exists.
        var dummyHash = PasswordHasher.Hash("acm-decoy-password");
        Console.WriteLine($"ACM Local Judge: http://{bindHost}:{port}");
        if (tokenMinted || Environment.GetEnvironmentVariable("INVOCATION_ID") is null)
        {
            Console.WriteLine($"API 访问令牌：{token}");
            Console.WriteLine("管理端 /admin 与管理接口使用此令牌；选手在 OJ 页面注册登录后使用。");
        }
        else Console.WriteLine("API 访问令牌未打印（服务由 systemd 托管，日志可能被其他账号读取）：见 data/settings.json 的 token 字段。");
        Audit.Attach(app.Logger);

        // 各端点文件（*Endpoints.cs）与门禁（ApiGates.UseApiGates）经 ServerContext 取这些启动期的值。
        ServerContext.Bind(root, data, token, sessionSecret, dummyHash, store);
        app.UseApiGates();

        app.UseDefaultFiles(); app.UseStaticFiles();
        app.MapGet("/healthz", (JudgeQueue q) => Results.Ok(new { app = "acm-local-judge", status = "ok", judging = q.Running, queued = q.Queued }));
        app.MapUserEndpoints();
        app.MapSettingsEndpoints();
        app.MapProblemEndpoints();
        app.MapContestEndpoints();
        app.MapHonorsEndpoints();
        app.MapActivityEndpoints();
        app.MapTrainingEndpoints();
        app.MapBridgeEndpoints();
        app.MapWorkspaceEndpoints();
        app.MapSubmissionEndpoints();
        // 未知的 /api 路径返回 404 JSON：落到 SPA 的 index.html 会让前端的接口拼写错误伪装成「响应不是 JSON」。
        app.MapFallback("/api/{**rest}", () => Results.Json(new { error = "接口不存在" }, statusCode: 404));
        app.MapFallbackToFile("index.html");
        // 启动自检：每条写接口都必须在 ApiGates 里有明确归类，没归类的直接拒绝启动。
        ApiGates.VerifyRoutesClassified(app);
        await app.RunAsync();
}
