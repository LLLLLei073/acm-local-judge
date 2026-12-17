using System.Text;
using Judge.Core;
using static Judge.Server.ServerContext;

namespace Judge.Server;

// 进程内沙箱工具（harden / brute / answers）共用的脚手架：限并发 → 建临时目录 → 编译 → 运行 → 清理。
// 拆分前是 Program.cs 里的顶层局部函数，函数体原样搬过来。
public static class SandboxTools
{
    // 临时目录不在数据目录内（systemd 下落在 PrivateTmp），结束后无论如何都回收。
    public static async Task<T> InSandbox<T>(Func<string, Task<T>> body, CancellationToken ct)
    {
        await sandboxGate.WaitAsync(ct);
        var dir = Path.Combine(Path.GetTempPath(), "acm-" + Guid.NewGuid().ToString("N"));
        try { Directory.CreateDirectory(dir); return await body(dir); }
        finally { try { Directory.Delete(dir, true); } catch { /* 临时目录失败时留给系统清理 */ } sandboxGate.Release(); }
    }

    // 用沙箱编译一份 C++ 源码；成功返回 null，失败返回编译日志。
    public static async Task<string?> CompileSource(string compiler, string source, string workDir, string outputExe, CancellationToken ct)
    {
        var src = Path.Combine(workDir, "sol.cpp");
        await File.WriteAllTextAsync(src, source, new UTF8Encoding(false), ct);
        string[] args = ["-std=c++23", "-O2", "-pipe", src, "-o", outputExe];
        await using var runner = new NativeRunner(compiler, args, workDir, new() { CpuMs = 60000, WallMs = 60000, MemoryMiB = 1024, OutputKiB = 1024 }, ct, processLimit: 32);
        await runner.CloseInput();
        var r = await runner.Completion;
        return r.Verdict == "AC" ? null : r.Stdout + r.Stderr;
    }

    // 在题目限额下用沙箱运行已编译程序。
    public static async Task<RunResult> RunSandboxed(string exe, string workDir, string input, Limits limits, CancellationToken ct)
    {
        await using var runner = new NativeRunner(exe, [], workDir, limits, ct);
        var feed = Task.Run(async () => { await runner.Send(input); await runner.CloseInput(); });
        var r = await runner.Completion; await feed;
        return r;
    }
}
