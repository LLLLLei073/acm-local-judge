using Judge.Core;

namespace Judge.Server;

public record SubmissionContext(string Title, JudgeMode Mode, Limits Limits, int TestCount);

public static class SubmissionViews
{
    // Only public metadata leaves the immutable request; never return judge sources or hidden tests.
    public static SubmissionContext? Context(Store store, string id)
    {
        var dir=store.SubmissionDir(id);
        // meta.json is written with the submission. Submissions that predate it fall back to the
        // full request.json, which holds every test and can be tens of MB.
        var meta=Path.Combine(dir,"meta.json");
        if(File.Exists(meta))
            try { return Json.Read<SubmissionContext>(File.ReadAllText(meta)); }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or NotSupportedException) { }
        var path=Path.Combine(dir,"request.json");
        if(!File.Exists(path)) return null;
        var request=Json.Read<JudgeRequest>(File.ReadAllText(path));
        var p=request.Problem;
        return new(p.Title,p.Mode,p.Limits,p.Tests.Count);
    }
}
