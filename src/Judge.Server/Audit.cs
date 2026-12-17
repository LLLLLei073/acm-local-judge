namespace Judge.Server;

// 审计日志：登录结果与管理端写操作各记一行，走与框架日志相同的文件日志（data/logs/judge-YYYYMMDD.log）。
// 只记录「谁、做了什么、结果」；口令、令牌与请求体永不入日志。
internal static class Audit
{
    private static ILogger? logger;

    public static void Attach(ILogger value) => logger = value;

    public static void Write(HttpContext ctx, string action, string detail)
    {
        var actor = ctx.Items["acmAdmin"] is true ? "admin" : ctx.Items["acmUser"] is User user ? "user:" + user.Id : "anonymous";
        // 管理令牌也可能同时带着选手会话：两种身份都记下来，便于事后对账。
        if (ctx.Items["acmAdmin"] is true && ctx.Items["acmUser"] is User both) actor += "+user:" + both.Id;
        logger?.LogInformation("audit {Action} by {Actor} from {Remote}: {Detail}", action, actor, ctx.Connection.RemoteIpAddress, detail);
    }
}

// 权限不足（已登录但不是管理员）：中间件映射为 403，区别于「未登录 / 缺令牌」的 401 与「输入无效」的 400。
internal sealed class ForbiddenException(string message) : Exception(message);
