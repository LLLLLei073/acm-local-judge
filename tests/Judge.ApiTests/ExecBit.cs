// 给 .sh 桩脚本加可执行位。
// 单独成文件的原因：File.SetUnixFileMode 标注了「windows 不支持」，.NET 的平台兼容性分析器
// （CA1416）要在调用点所在的方法里做一遍控制流分析；ApiTests 的 Program.cs 是两千多行顶层语句，
// 整体编译成一个巨大的 Main，把这个调用直接写在那里会让编译陷入病态耗时（实测十分钟也编不完）。
// 挪进这个小方法后分析只在这里做一次。方法本身不带平台标注，调用点就不会再触发那次分析。
// 与顶层语句同处全局命名空间（Program.cs 没有 namespace）。
internal static class ExecBit
{
    public static void Set(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }
}
