using Judge.Core;
Console.OutputEncoding = new System.Text.UTF8Encoding(false);

if (args.Length != 1) { Console.Error.WriteLine("Usage: Judge.Worker request.json"); return 2; }
var requestPath = Path.GetFullPath(args[0]);
var request = Json.Read<JudgeRequest>(await File.ReadAllTextAsync(requestPath));
var resultPath = Path.Combine(Path.GetDirectoryName(requestPath)!, "result.json");
using var cancellation = new CancellationTokenSource();
System.Diagnostics.Process? parent = null;
if (int.TryParse(Environment.GetEnvironmentVariable("ACM_PARENT_PID"), out int parentId))
{
    try { parent = System.Diagnostics.Process.GetProcessById(parentId); }
    catch (ArgumentException) { cancellation.Cancel(); }
}
var watcher = Task.Run(async () =>
{
    while (!cancellation.IsCancellationRequested)
    {
        if (parent?.HasExited == true || File.Exists(Path.Combine(Path.GetDirectoryName(requestPath)!, "cancel"))) { cancellation.Cancel(); break; }
        await Task.Delay(50);
    }
});
try
{
    var engine = new Engine(request, result =>
    {
        File.WriteAllText(resultPath + ".tmp", Json.Write(result));
        // A concurrent reader (server polling/SSE) or antivirus may hold the destination briefly;
        // retry the atomic swap instead of failing the whole submission.
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(resultPath + ".tmp", resultPath, true); break; }
            catch (Exception ex) when (attempt < 10 && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
        }
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new Progress(result.Status, result.Message, result.Cases.Count, request.Problem.Tests.Count), Json.Compact));
    });
    await engine.Run(cancellation.Token);
    // result.json (already swapped in by the final Publish) carries everything the UI shows; the
    // work tree only holds per-test input/answer copies and compiled binaries, so it is dropped.
    // ACM_KEEP_WORK=1 keeps it for on-machine debugging.
    if (Environment.GetEnvironmentVariable("ACM_KEEP_WORK") != "1") RemoveWorkDir(Path.GetDirectoryName(requestPath)!, request.WorkPath);
    return 0;
}
finally { cancellation.Cancel(); await watcher; parent?.Dispose(); }
// Only <submission>/work is ever removed: the path comes from request.json, so it is re-derived
// and compared instead of being trusted.
static void RemoveWorkDir(string submissionDir, string workPath)
{
    try
    {
        var expected = Path.GetFullPath(Path.Combine(submissionDir, "work"));
        if (!string.Equals(Path.GetFullPath(workPath), expected, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) || !Directory.Exists(expected)) return;
        Directory.Delete(expected, true);
    }
    catch { /* files still held open are left for Retention */ }
}
