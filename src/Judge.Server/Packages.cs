using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Judge.Core;

namespace Judge.Server;

public static class Packages
{
    public const long MaxBytes = 64 * 1024 * 1024;
    public static byte[] Export(Problem problem)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            // 出题人是本机账号编号，跨测评机没有意义，导出时一并剥离。
            var metadata = problem with { Tests = [], Checker = "", Interactor = "", Manager = "", Statement = "", AuthorId = "" };
            var manifest = JsonNode.Parse(Json.Write(metadata))!; manifest["formatVersion"] = 1;
            Write(zip, "problem.json", manifest.ToJsonString(Json.Options)); Write(zip, "statement.md", problem.Statement);
            if (problem.Editorial.Length > 0) Write(zip, "editorial.md", problem.Editorial);
            foreach (var (name, content) in new[] { ("checker", problem.Checker), ("interactor", problem.Interactor), ("manager", problem.Manager) }) if (content.Length > 0) Write(zip, name + ".cpp", content);
            foreach (var test in problem.Tests) { Write(zip, "tests/" + test.Name + ".in", test.Input); Write(zip, "tests/" + test.Name + ".ans", test.Answer); }
        }
        return memory.ToArray();
    }
    private static void Write(ZipArchive zip, string path, string content) { using var w = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false)); w.Write(content); }
    public static async Task<Problem> Import(Stream stream, string? fileName = null, CancellationToken token = default)
        => (await ImportDetailed(stream, fileName, null, token)).Problem;
    // 仅取测试点：供「测试数据」面板直接载入数据 zip；modeHint 为当前题目类型，决定是否要求答案文件。
    public static async Task<List<TestData>> ImportTests(Stream stream, string? fileName, JudgeMode? modeHint, CancellationToken token)
        => (await ImportDetailed(stream, fileName, modeHint, token)).Problem.Tests;
    // Format 供管理端预览提示：native=本系统题包；pta-data=只有测试数据的 PTA 数据包；pta-folder=含题面/源码的出题文件夹包。
    public record ImportResult(Problem Problem, string Format);
    public static async Task<ImportResult> ImportDetailed(Stream stream, string? fileName, JudgeMode? modeHint, CancellationToken token)
    {
        var results = await ImportCore(stream, fileName, modeHint, multi: false, token);
        return results[0];
    }
    // 多题赛包：按顶层（或题面/A 二级）单题文件夹分组逐题解析；单题包返回长度 1，预览接口可统一调用。
    public static Task<List<ImportResult>> ImportMulti(Stream stream, string? fileName, JudgeMode? modeHint, CancellationToken token)
        => ImportCore(stream, fileName, modeHint, multi: true, token);
    private static async Task<List<ImportResult>> ImportCore(Stream stream, string? fileName, JudgeMode? modeHint, bool multi, CancellationToken token)
    {
        var raw = await ReadZip(stream, token);
        if (raw.TryGetValue("problem.json", out var manifestBytes) && JsonNode.Parse(Text(manifestBytes))?["formatVersion"]?.GetValue<int>() == 1)
        {
            var files = raw.ToDictionary(kv => kv.Key, kv => Text(kv.Value), StringComparer.OrdinalIgnoreCase);
            var p = Json.Read<Problem>(Text(manifestBytes)); p.Id = ""; p.Published = false; p.AuthorId = "";
            p.Statement = files.GetValueOrDefault("statement.md", ""); p.Editorial = files.GetValueOrDefault("editorial.md", "");
            p.Checker = files.GetValueOrDefault("checker.cpp", ""); p.Interactor = files.GetValueOrDefault("interactor.cpp", ""); p.Manager = files.GetValueOrDefault("manager.cpp", ""); p.Tests = [];
            var inputs = files.Keys.Where(k => k.StartsWith("tests/", StringComparison.OrdinalIgnoreCase) && k.EndsWith(".in", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase);
            foreach (var path in inputs)
            {
                var answerPath = path[..^3] + ".ans";
                if (!files.ContainsKey(answerPath) && p.Mode is JudgeMode.Standard or JudgeMode.Special or JudgeMode.Communication) throw new InvalidDataException("缺少答案：" + answerPath);
                p.Tests.Add(new(Path.GetFileNameWithoutExtension(path), files[path], files.GetValueOrDefault(answerPath, "")));
            }
            if (files.Keys.Any(k => k.StartsWith("tests/") && k.EndsWith(".ans") && !files.ContainsKey(k[..^4] + ".in"))) throw new InvalidDataException("存在没有输入的答案文件");
            p.Validate(); return [new(p, "native")];
        }
        var groups = GroupProblems(raw, fileName);
        if (!multi && groups.Count > 1) throw new InvalidDataException($"包内发现 {groups.Count} 道题，请在管理端使用多题包导入，或按单题拆分打包后再导入");
        return groups.Select(g => ExtractExternal(g.Files, g.Name, modeHint)).ToList();
    }
    private static async Task<Dictionary<string, byte[]>> ReadZip(Stream stream, CancellationToken token)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, true);
        if (zip.Entries.Count > 2100) throw new InvalidDataException("ZIP 文件数过多");
        var raw = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase); long total = 0;
        foreach (var entry in zip.Entries)
        {
            string path = entry.FullName.Replace('\\', '/');
            if (path.StartsWith('/') || path.Contains(':') || path.Split('/').Any(x => x is ".." or ".") || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000) throw new InvalidDataException("ZIP 含越界路径或符号链接");
            if (path.EndsWith('/')) continue;
            total += entry.Length; if (total > MaxBytes) throw new InvalidDataException("解压总量超过 64 MiB");
            raw.TryAdd(path, await ReadEntry(entry, token));
        }
        return raw;
    }
    // 逐 8KiB 解压并双向校验长度：条目声明长度与实际不符（炸弹特征）立即拒绝。
    private static async Task<byte[]> ReadEntry(ZipArchiveEntry entry, CancellationToken token)
    {
        await using var input = entry.Open(); using var output = new MemoryStream(); var buffer = new byte[8192]; int n;
        while ((n = await input.ReadAsync(buffer, token)) > 0) { if (output.Length + n > entry.Length || output.Length + n > MaxBytes) throw new InvalidDataException("无效 ZIP 文件长度"); await output.WriteAsync(buffer.AsMemory(0, n), token); }
        return output.ToArray();
    }
    private static byte[] ReadEntrySync(ZipArchiveEntry entry)
    {
        using var s = entry.Open(); using var ms = new MemoryStream(); var buffer = new byte[8192]; int n;
        while ((n = s.Read(buffer, 0, buffer.Length)) > 0) { if (ms.Length + n > entry.Length || ms.Length + n > MaxBytes) throw new InvalidDataException("无效 ZIP 文件长度"); ms.Write(buffer, 0, n); }
        return ms.ToArray();
    }

    private sealed record ProblemGroup(string Name, Dictionary<string, byte[]> Files);
    private static readonly string[] MarkerNames = ["statement.md", "checker.cpp", "interactor.cpp", "std.cpp", "sol.cpp"];
    // 分组规则：题面/判题程序/标程至多一份 → 单题整包成组；多题包按顶层目录（或唯一顶层目录下的二级目录，
    // 兼容「题面/A」「题面/B」布局）切分。组内按文件名扁平化，数据目录与内嵌数据 zip 去重合并。
    private static List<ProblemGroup> GroupProblems(Dictionary<string, byte[]> raw, string? fileName)
    {
        static string Last(string path) => path.Split('/')[^1];
        // 同类标记文件出现多份才按多题分组；「statement + checker + std 各一份」是正常的单题组合。
        var multiTypes = MarkerNames.Count(n => raw.Keys.Count(k => Last(k).Equals(n, StringComparison.OrdinalIgnoreCase)) > 1);
        // 单题包沿用上传文件名做标题兜底（DeriveTitle 会剥掉 _data 后缀）。
        if (multiTypes == 0) return [new ProblemGroup(fileName ?? "", Flatten(raw))];
        var topDirs = raw.Keys.Where(k => k.Contains('/')).Select(k => k.Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (topDirs.Count == 0) throw new InvalidDataException($"包内发现多道题（{multiTypes} 类题面/判题程序/标程各有多份）且无法按目录分组，请按单题拆分打包后再导入");
        var segments = new List<string>();
        if (topDirs.Count == 1)
        {
            var prefix = topDirs[0] + "/";
            segments.AddRange(raw.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && k.Split('/').Length > 1)
                .Select(k => k.Split('/')[1]).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).Select(sub => prefix + sub));
        }
        if (segments.Count < 2) segments = topDirs;
        var groups = segments.Select(seg => new ProblemGroup(seg.Split('/')[^1],
            Flatten(raw.Where(kv => kv.Key.Split('/')[0].Equals(seg.Split('/')[0], StringComparison.Ordinal) && (seg.Split('/').Length == 1 || kv.Key.StartsWith(seg + "/", StringComparison.Ordinal)))))).ToList();
        var rootFiles = raw.Where(kv => !kv.Key.Contains('/')).ToList();
        if (rootFiles.Count > 0) groups.Add(new ProblemGroup(fileName ?? HintName(raw), Flatten(rootFiles)));
        return groups;
    }
    private static string HintName(Dictionary<string, byte[]> raw)
    {
        var zipName = raw.Keys.FirstOrDefault(k => k.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && k.Contains('/'))?.Split('/')[^1];
        return zipName == null ? "未命名题目" : Path.GetFileNameWithoutExtension(zipName);
    }

    private static Dictionary<string, byte[]> Flatten(IEnumerable<KeyValuePair<string, byte[]>> files)
    {
        // 文件名扁平化：出题目录里数据可能在 X_data/ 子目录或内嵌 X_data.zip 中，二者内容一致，按文件名去重即可。
        var flat = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase); long total = 0;
        foreach (var (path, bytes) in files.Where(kv => !kv.Key.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))) { total += bytes.Length; flat.TryAdd(path.Split('/')[^1], bytes); }
        foreach (var (path, bytes) in files.Where(kv => kv.Key.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
        {
            // 内嵌数据 zip 只展开一层，内层再嵌 zip 不递归。
            using var inner = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            if (flat.Count + inner.Entries.Count > 2100) throw new InvalidDataException("ZIP 文件数过多");
            foreach (var entry in inner.Entries)
            {
                string name = entry.FullName.Replace('\\', '/');
                if (name.StartsWith('/') || name.Contains(':') || name.Split('/').Any(x => x is ".." or ".") || name.EndsWith('/') || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000) continue;
                total += entry.Length; if (total > MaxBytes) throw new InvalidDataException("解压总量超过 64 MiB");
                var content = ReadEntrySync(entry);
                if (content.Length != entry.Length || content.Length > MaxBytes) throw new InvalidDataException("无效 ZIP 文件长度");
                flat.TryAdd(name.Split('/')[^1], content);
            }
        }
        if (total > MaxBytes) throw new InvalidDataException("解压总量超过 64 MiB");
        return flat;
    }

    // 单题提取：flat 为该题按文件名扁平化后的全部文件。题包自带判题程序时类型由文件决定；
    // 纯数据包沿用调用方给出的当前题目类型判断是否需要答案文件。交互题答案置空避免选手端样例泄漏。
    private static ImportResult ExtractExternal(Dictionary<string, byte[]> flat, string? fileName, JudgeMode? modeHint)
    {
        string? Read(string name) => flat.TryGetValue(name, out var bytes) ? Text(bytes) : null;
        var statement = Read("statement.md") ?? "";
        var editorial = Read("editorial.md") ?? "";
        var checker = Read("checker.cpp"); var interactor = Read("interactor.cpp"); var manager = Read("manager.cpp");
        if (manager != null) throw new InvalidDataException("多进程题（manager.cpp）暂不支持一键导入，请创建后手动配置判题程序");
        var std = Read("std.cpp") ?? Read("sol.cpp");
        var inputs = flat.Keys.Where(k => k.EndsWith(".in", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (inputs.Count == 0) throw new InvalidDataException("未识别出题目内容：既没有本系统格式的 problem.json，也没有找到 .in 测试数据");
        var mode = interactor != null ? JudgeMode.Interactive : checker != null ? JudgeMode.Special : JudgeMode.Standard;
        var effective = mode == JudgeMode.Standard && modeHint != null ? modeHint.Value : mode;
        bool needsAnswer = effective is JudgeMode.Standard or JudgeMode.Special or JudgeMode.Communication;
        var tests = new List<TestData>();
        foreach (var path in inputs)
        {
            var stem = path[..^3];
            var answerName = new[] { stem + ".out", stem + ".ans" }.FirstOrDefault(n => flat.ContainsKey(n));
            if (answerName == null && needsAnswer) throw new InvalidDataException("测试点 " + stem + " 缺少 .out 答案文件");
            tests.Add(new(stem, Text(flat[path]), effective == JudgeMode.Interactive ? "" : answerName != null ? Text(flat[answerName]) : ""));
        }
        // PTA 数据点习惯从 0 连续编号：按数值排序并改写为 01… 固定宽度编号，保证测试点顺序且选手端样例=第 1 点。
        if (tests.All(t => int.TryParse(t.Name, out _)))
        {
            var width = Math.Max(2, tests.Count.ToString().Length);
            tests = tests.OrderBy(t => int.Parse(t.Name)).Select((t, i) => t with { Name = (i + 1).ToString().PadLeft(width, '0') }).ToList();
        }
        var (cpuMs, memoryMiB) = ParseLimits(statement);
        var p = new Problem
        {
            Title = DeriveTitle(statement, fileName),
            Statement = statement,
            Editorial = editorial,
            Mode = mode,
            Checker = checker != null ? AdaptChecker(checker) : "",
            Interactor = interactor ?? "",
            ExampleSource = std ?? "",
            Limits = new() { CpuMs = cpuMs, WallMs = Math.Max(10000, cpuMs), MemoryMiB = memoryMiB },
            Tests = tests,
        };
        p.Validate();
        bool folder = statement.Length > 0 || std != null || checker != null || interactor != null;
        return new(p, folder ? "pta-folder" : "pta-data");
    }
    private static string Text(byte[] bytes) => new UTF8Encoding(false, true).GetString(bytes);
    // 节标题不能当题名用（题面常以「题目描述」等开头）。
    private static readonly HashSet<string> SectionHeadings = new(StringComparer.OrdinalIgnoreCase)
        { "题目描述", "描述", "题目", "背景", "输入格式", "输出格式", "输入样例", "输出样例", "样例解释", "名词解释", "说明", "提示", "限制", "注意事项" };
    private static string DeriveTitle(string statement, string? fileName)
    {
        var heading = Regex.Match(statement, @"(?m)^\s*#{1,3}\s+(.+?)\s*$");
        if (heading.Success)
        {
            var raw = heading.Groups[1].Value.Trim();
            // 去掉 PTA 章节题号前缀：数字区间（7-13）、字母区间（M-1）、单字母章节（「M Alin 的数学王国」→ M）。
            var title = Regex.Replace(raw, @"^\d+\s*[-–－]\s*\d+\s+", "");
            title = Regex.Replace(title, @"^[A-Za-z]\s*[-–－]\s*\d+\s+", "");
            // 单字母章节前缀（如「M Alin 的数学王国」）：仅当剩余部分含 CJK 时剥离，避免误伤英文标题（A Better Place）。
            var lettered = Regex.Match(title, @"^([A-Za-z])\s+(.+)$");
            if (lettered.Success && Regex.IsMatch(lettered.Groups[2].Value, @"\p{IsCJKUnifiedIdeographs}"))
                title = lettered.Groups[2].Value.Trim();

            if (title.Length > 0 && !SectionHeadings.Contains(title)) return title.Length > 200 ? title[..200] : title;
        }
        var stem = Path.GetFileNameWithoutExtension(fileName ?? "").Trim();
        stem = Regex.Replace(stem, @"[_\-\s]+data$", "", RegexOptions.IgnoreCase);
        return stem.Length == 0 ? "未命名题目" : stem.Length > 200 ? stem[..200] : stem;
    }
    // 题面尾部的 PTA 限制表：| 16 KB | 400 ms | 64 MB | 8192 KB |（内存列兼容 MB 与 KB 写法）。
    private static (int CpuMs, int MemoryMiB) ParseLimits(string statement)
    {
        var m = Regex.Match(statement, @"\|\s*\d+(?:\.\d+)?\s*[KM]?B\s*\|\s*(\d+)\s*ms\s*\|\s*(\d+)\s*(MB|KB)\s*\|", RegexOptions.IgnoreCase);
        if (!m.Success) return (2000, 256);
        var cpuMs = Math.Clamp(int.Parse(m.Groups[1].Value), 50, 300000);
        var memory = long.Parse(m.Groups[2].Value);
        if (m.Groups[3].Value.Equals("KB", StringComparison.OrdinalIgnoreCase)) memory = Math.Max(1, memory / 1024);
        return (cpuMs, (int)Math.Clamp(memory, 8, 8192));
    }
    // PTA checker 约定：工作目录放 input（题面输入）与 output（标准答案），argv[1] 指向选手输出。
    // 本系统约定：checker input.txt output.txt answer.txt（argv[2] 为选手输出）。这里给原 checker 包一层
    // 适配壳：把两份文件复制成 PTA 名字，再以 PTA 风格 argv 调用原 main（整体改名为 pta_main_impl）。
    private static string AdaptChecker(string source)
    {
        if (source.Contains("registerTestlibCmd"))
            throw new InvalidDataException("该 checker 基于 testlib（registerTestlibCmd），读入协议与 PTA/本系统均不兼容，请导入后按本系统协议手动改写判题程序");
        // 只认真正的入口定义，避免注释/字符串里先出现 main( 造成误配。
        var signature = Regex.Match(source, @"\bint\s+main\s*\(([^)]*)\)");
        if (!signature.Success) throw new InvalidDataException("checker.cpp 中找不到 int main(...) 入口，无法自动适配参数协议，请导入后手动改写判题程序");
        var parameterList = signature.Groups[1].Value;
        var call = parameterList.Contains("argc") || parameterList.Contains(',')
            ? "    char* pta_argv[2] = { argv[0], argv[2] };\n    return pta_main_impl(2, pta_argv);\n"
            : "    return pta_main_impl();\n";
        return "// —— 外部题包导入时自动生成的 PTA 判题程序适配层 ——\n"
            + "// 本系统：argv[1]=题面输入 argv[2]=选手输出 argv[3]=标准答案；PTA：cwd 下 input/output 文件 + argv[1]=选手输出\n"
            + "#include <fstream>\n#define main pta_main_impl\n"
            + source
            + "\n#undef main\n"
            + "static void pta_copy_file(const char* src, const char* dst) { std::ifstream in(src, std::ios::binary); std::ofstream out(dst, std::ios::binary); out << in.rdbuf(); }\n"
            + "int main(int argc, char** argv) {\n"
            + "    if (argc < 4) return 2;\n"
            + "    pta_copy_file(argv[1], \"input\");\n    pta_copy_file(argv[3], \"output\");\n"
            + call
            + "}\n";
    }
}
