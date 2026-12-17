namespace Judge.Server;

// 进程级服务上下文：内容根、数据目录、管理令牌、会话密钥与进程内沙箱的并发闸，启动时绑定一次，
// 各端点文件用 using static Judge.Server.ServerContext 读取。字段名沿用拆分前 Program.cs 里
// 启动期局部变量的名字（root / data / token …），这样处理器代码一行都不用改。
// 同一数据目录只允许一个服务实例（Program.cs 里的 server.lock），所以进程内只有这一份。
internal static class ServerContext
{
    public static string root = "";
    public static string data = "";
    public static string token = "";
    public static string sessionSecret = "";
    // Hashing a decoy password once at startup keeps login timing flat whether or not a student id exists.
    public static string dummyHash = "";
    public static Store store = null!;
    // 进程内直接跑「编译 + 沙箱运行」的接口（对拍 / 强化数据 / 补全答案）共用一道并发闸：
    // 每次编译限额 1 GiB，放任并发会把小内存服务器拖垮。
    public static readonly SemaphoreSlim sandboxGate = new(2);

    public static void Bind(string root, string data, string token, string sessionSecret, string dummyHash, Store store)
    {
        ServerContext.root = root; ServerContext.data = data; ServerContext.token = token; ServerContext.sessionSecret = sessionSecret; ServerContext.dummyHash = dummyHash; ServerContext.store = store;
    }
}
