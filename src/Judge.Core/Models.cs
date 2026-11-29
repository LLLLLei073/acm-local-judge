using System.Text.Json;
using System.Text.Json.Serialization;

namespace Judge.Core;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public static readonly JsonSerializerOptions Compact = new(Options) { WriteIndented = false };
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Read<T>(string value) => JsonSerializer.Deserialize<T>(value, Options) ?? throw new InvalidDataException("无效 JSON");
}
public enum JudgeMode { Standard, Special, Interactive, Communication, Multiprocess }
public record Limits
{
    public int CpuMs { get; set; } = 2000;
    public int WallMs { get; set; } = 10000;
    public int MemoryMiB { get; set; } = 256;
    public int OutputKiB { get; set; } = 16384;
    public void Validate()
    {
        if (CpuMs is < 50 or > 300000 || WallMs < CpuMs || WallMs > 600000 || MemoryMiB is < 8 or > 8192 || OutputKiB is < 1 or > 65536)
            throw new InvalidDataException("限制范围：CPU 50–300000ms，墙钟不少于 CPU 且不超过 600000ms，内存 8–8192MiB，输出 1–65536KiB");
    }
}
// SampleOnly：仅供题面展示的样例（如交互/通信/多进程题的交互时序，无法作为批量评测数据），
// 真实评测、验证与对拍全部跳过；缺省 false，旧数据反序列化后自然参与评测（向后兼容）。
public record TestData(string Name, string Input, string Answer, bool SampleOnly = false);
public record Problem
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "未命名题目";
    public string Statement { get; set; } = "";
    public JudgeMode Mode { get; set; }
    // 新建题目默认为草稿；显式发布且已评级后才对选手可见。
    public bool Published { get; set; }
    // CF 风格难度评级：100–3500，0 表示未评级。发布与加入比赛都要求已评级。
    public int Rating { get; set; }
    // 出题人：注册账号的用户编号；加入比赛的题目必须绑定出题人。空字符串表示尚未指定。
    public string AuthorId { get; set; } = "";
    // 题解（markdown）：选手仅在 EditorialPublic 或所属比赛结束后可见；管理员始终可见。
    public string Editorial { get; set; } = "";
    public bool EditorialPublic { get; set; }
    // 训练标签（如 DP / 图论 / 数据结构）：OJ 题库可按标签筛选；最多 8 个、每个 ≤16 字符。
    public List<string> Tags { get; set; } = [];
    public Limits Limits { get; set; } = new();
    public Limits JudgeLimits { get; set; } = new() { CpuMs = 10000, WallMs = 60000, MemoryMiB = 512 };
    public string Checker { get; set; } = "";
    public string Interactor { get; set; } = "";
    public string Manager { get; set; } = "";
    public bool ManagedCommunication { get; set; }
    public string FirstMarker { get; set; } = "first";
    public string SecondMarker { get; set; } = "second";
    public int ProcessCount { get; set; } = 2;
    public string Protocol { get; set; } = "";
    public bool RevealExpected { get; set; }
    public List<TestData> Tests { get; set; } = [];
    // 标准答案源码：用于一键验题，并在服务端为强化测试点计算答案。
    public string ExampleSource { get; set; } = "";
    public CommunicationFlow? Flow { get; set; }
    public void Validate()
    {
        if (Limits is null || JudgeLimits is null || Tests is null || Statement is null || Checker is null || Interactor is null || Manager is null || ExampleSource is null || Protocol is null || FirstMarker is null || SecondMarker is null || AuthorId is null || Editorial is null || Tags is null)
            throw new InvalidDataException("题目字段不能为 null");
        if (!Enum.IsDefined(Mode)) throw new InvalidDataException("未知评测类型");
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > 200) throw new InvalidDataException("标题应为 1–200 字符");
        if (AuthorId.Length > 64) throw new InvalidDataException("出题人编号无效");
        if (Editorial.Length > 200_000) throw new InvalidDataException("题解不能超过 200000 字符");
        // 标签规范化校验：去空白后去重、数量与长度受限；含空白字符的标签无效。
        var cleaned = Tags.Select(t => t?.Trim() ?? "").Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (cleaned.Count > 8) throw new InvalidDataException("标签最多 8 个");
        if (cleaned.Any(t => t.Length > 16 || t.Any(char.IsWhiteSpace))) throw new InvalidDataException("标签应为不含空白、不超过 16 字符的文本");
        Tags = cleaned;
        Limits.Validate(); JudgeLimits.Validate();
        if (ProcessCount is < 2 or > 16) throw new InvalidDataException("进程数应为 2–16");
        if (Tests.Any(t => t is null) || Tests.Count > 1000 || Tests.Select(t => t.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Tests.Count) throw new InvalidDataException("测试点无效、重复或超过 1000 个");
        foreach (var t in Tests)
        {
            if (t is null || t.Name is null || t.Input is null || t.Answer is null) throw new InvalidDataException("测试点字段不能为 null");
            if (!System.Text.RegularExpressions.Regex.IsMatch(t.Name, @"^[\p{L}\p{N}_-][\p{L}\p{N}_.-]{0,79}$") || OperatingSystem.IsWindows() && System.Text.RegularExpressions.Regex.IsMatch(t.Name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) throw new InvalidDataException("测试点名称无效" + (OperatingSystem.IsWindows() ? "或使用 Windows 保留设备名" : ""));
        }
        if (Tests.Sum(t => (long)System.Text.Encoding.UTF8.GetByteCount(t.Input) + System.Text.Encoding.UTF8.GetByteCount(t.Answer)) > 60L * 1024 * 1024) throw new InvalidDataException("测试数据总量不能超过 60 MiB");
        if (FirstMarker.Length > 128 || SecondMarker.Length > 128 || FirstMarker.Any(char.IsWhiteSpace) || SecondMarker.Any(char.IsWhiteSpace) || FirstMarker.Length == 0 || SecondMarker.Length == 0 || FirstMarker == SecondMarker) throw new InvalidDataException("轮次标记必须是不同的非空 token");
        if (Rating != 0 && Rating is < 100 or > 3500) throw new InvalidDataException("rating 应为 100–3500，或 0 表示未评级");
        // 展示型样例不参与评测：已发布题目至少要有一个真实参与评测的测试点，否则选手评测将没有数据。
        if (Published && Tests.Count > 0 && Tests.All(t => t.SampleOnly))
            throw new InvalidDataException("至少保留一个参与评测的测试点：展示型样例（不参与评测）不能是全部测试数据");
        if (Published && Rating == 0) throw new InvalidDataException("发布前必须为题目标注难度 rating（100–3500），可先用 AI 助手建议");
        if (Mode == JudgeMode.Special && string.IsNullOrWhiteSpace(Checker)) throw new InvalidDataException("特判需要 checker");
        if (Mode == JudgeMode.Interactive && string.IsNullOrWhiteSpace(Interactor)) throw new InvalidDataException("交互题需要 interactor");
        Flow?.Validate(this);
        if ((Mode == JudgeMode.Multiprocess && Flow?.Enabled != true || Mode == JudgeMode.Communication && ManagedCommunication) && string.IsNullOrWhiteSpace(Manager)) throw new InvalidDataException("此模式需要 manager");
        if (new[] { Checker, Interactor, Manager, ExampleSource }.Any(x => x.Length > 1024 * 1024)) throw new InvalidDataException("单份源码不能超过 1 MiB");
    }
}
public record JudgeRequest(string Id, Problem Problem, string Source, string Compiler, string ToolkitPath, string WorkPath);
public record Usage(double CpuMs, double WallMs, long MemoryBytes);
public record RunResult(string Verdict, string Message, uint ExitCode, Usage Usage, string Stdout, string Stderr, string StdoutBase64 = "");
public record InstanceResult(int Id, int Round, RunResult Run);
public record TraceEntry(double Ms, string From, string To, string DataBase64);
public record CaseResult(string Name, string Verdict, string Message, double CpuMs, long MemoryBytes, List<InstanceResult> Instances, List<TraceEntry> Trace);
public record JudgeResult
{
    public string Status { get; set; } = "Queued";
    public string Message { get; set; } = "";
    public string CompilerVersion { get; set; } = "";
    public string CompileArgs { get; set; } = "-std=c++23 -O2 -pipe";
    public string CompileLog { get; set; } = "";
    public List<CaseResult> Cases { get; set; } = [];
}
public record Progress(string Status, string Message, int Completed, int Total);
