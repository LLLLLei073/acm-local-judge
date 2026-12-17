using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Judge.Core;

namespace Judge.Server;

// Codeforces 题目抓取：题面 + 官方样例（样例即测试点）。query 支持「2280B」简写或完整题目 URL；
// 只从 query 提取 contestId 与题号字母，随后用规范化地址请求，用户输入永远不决定请求目标。
// 页面基址默认 https://codeforces.com，ACM_CF_PAGE 可覆盖（与 ACM_CF_API 同一操作员信任模型，供测试打桩）。
public static class CodeforcesScrape
{
    private const string UserAgent = "ACM-Local-Judge/1.0 (local training judge; problem import)";
    // Cloudflare 对 .NET HttpClient 的 TLS 指纹恒下发 JS 挑战（Cf-Mitigated: challenge，HttpClient 恒 403），
    // 而 curl 的 TLS 栈可通过（两栈同为 Schannel 亦如此，属指纹级差异），故页面抓取走 curl 子进程。
    // CF API（/api/*）不受该挑战影响，rating 查询仍走 HttpClient（Codeforces.ApiBase）。
    private static DateTimeOffset _lastRequestUtc = DateTimeOffset.MinValue;
    private static readonly object ThrottleGate = new();
    private const int MinIntervalMs = 3000;
    // 供测试在多次进程内抓取之间复位节流。
    public static void ResetThrottle() { lock (ThrottleGate) _lastRequestUtc = DateTimeOffset.MinValue; }
    private static readonly System.Net.Http.HttpClient ApiHttp = new() { Timeout = TimeSpan.FromSeconds(15) };

    private static string PageBase
    {
        get
        {
            var base_ = Environment.GetEnvironmentVariable("ACM_CF_PAGE") is { Length: > 0 } custom ? custom.TrimEnd('/') : "https://codeforces.com";
            // 出站安全（Mimosa）：仅 http/https；host 必须为 codeforces.com——回环等地址只有通过 ACM_CF_PAGE
            // 显式配置才可能出现（操作员信任，同 ACM_CF_API 指向本地打桩的先例）。用户输入不参与拼 URL。
            if (!base_.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !base_.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("ACM_CF_PAGE 配置无效：必须是 http(s) 地址");
            return base_;
        }
    }

    public static async Task<Problem> ScrapeAsync(string query, CancellationToken ct = default, string? dataDir = null)
    {
        var (contestId, letter) = ParseQuery(query);
        lock (ThrottleGate)
        {
            var now = DateTimeOffset.UtcNow;
            if (now - _lastRequestUtc < TimeSpan.FromMilliseconds(MinIntervalMs))
                throw new InvalidDataException($"Codeforces 抓取太频繁，请间隔 {MinIntervalMs / 1000.0:0} 秒后再试");
            _lastRequestUtc = now;
        }
        var url = $"{PageBase}/contest/{contestId}/problem/{letter}";
        var (html, fallbackUsed) = await FetchPageAsync(url, dataDir, ct);
        var parsed = ParsePage(html);
        // curl 拿到 200 状态的「非题面页」（如 CF 挑战页/反爬页）时 ParsePage 会失败——这也是回退该管的场景：
        // 未用过回退且已配置时补试一次，仍解析不出才报错。
        if (parsed == null && !fallbackUsed)
        {
            var launcher = dataDir == null ? null : ResolveScraperLauncher(dataDir);
            if (launcher != null)
            {
                var outcome = await RunWebScraperAsync(launcher, url[PageBase.Length..], dataDir!, ct);
                if (outcome.Success && outcome.Html.Trim().Length > 0) parsed = ParsePage(outcome.Html);
            }
        }
        if (parsed == null) throw new InvalidDataException("页面里没有找到题目内容，请确认是 contest/problem 题目页");
        if (!parsed.interactive && parsed.samples.Count == 0) throw new InvalidDataException("页面上没有找到官方样例");
        // 交互题的官方样例是交互记录（问句-应答交错），无法转成批量测试点：不生成测试，交给出题人自配交互器与数据。
        var tests = parsed.interactive
            ? []
            : parsed.samples.Select((pair, i) => new TestData((i + 1).ToString().PadLeft(2, '0'), pair.Input, pair.Answer)).ToList();
        var cpuMs = Math.Clamp((int)Math.Round(parsed.cpuSeconds * 1000), 50, 300000);
        var memoryMiB = Math.Clamp(parsed.memoryMb, 8, 8192);
        var p = new Problem
        {
            Title = $"{parsed.name}（CF{contestId}{letter}）",
            Statement = (parsed.interactive
                ? "> ⚠ **Codeforces 判定这是一道交互题**：官方样例是交互记录，无法自动转为测试点，因此本题目当前以普通类型草稿导入（无测试点）。启用交互评测：在「判题程序」粘贴交互器、把评测类型切为「交互」，再自行准备测试数据。本页题面仅供参考。\n\n"
                : "") + BuildStatement(parsed, contestId, letter, cpuMs, memoryMiB),
            // 交互题抓取后暂以 Standard 草稿落地（无测试点无法通过 Interactive 校验）：警示文案引导出题人
            // 粘贴交互器、切到交互类型并准备数据后再启用。
            Mode = JudgeMode.Standard,
            Rating = await FetchRatingAsync(contestId, letter, ct),
            Limits = new() { CpuMs = cpuMs, WallMs = Math.Max(10000, cpuMs), MemoryMiB = memoryMiB },
            Tests = tests,
        };
        p.Validate();
        return p;
    }

    internal static (string ContestId, string Letter) ParseQuery(string query)
    {
        var text = (query ?? "").Trim();
        if (text.Length == 0) throw new InvalidDataException("请填写 Codeforces 题号（如 2280B）或题目 URL");
        var shorthand = Regex.Match(text, @"^(\d{1,6})\s*([A-Za-z]\d?)$");
        if (shorthand.Success) return (shorthand.Groups[1].Value, shorthand.Groups[2].Value.ToUpperInvariant());
        var inContest = Regex.Match(text, @"/contest/(\d{1,6})/problem/([A-Za-z]\d?)");
        if (inContest.Success) return (inContest.Groups[1].Value, inContest.Groups[2].Value.ToUpperInvariant());
        var inProblemset = Regex.Match(text, @"/problemset/problem/(\d{1,6})/([A-Za-z]\d?)");
        if (inProblemset.Success) return (inProblemset.Groups[1].Value, inProblemset.Groups[2].Value.ToUpperInvariant());
        throw new InvalidDataException("无法识别题号：请使用 2280B 这样的简写，或 codeforces.com 的题目页 URL");
    }

    // interactive：官方样例是交互记录（Interaction log），无法还原为批量测试数据，需出题人自配交互器；
    // InteractionLog 是样例交互记录的纯文本（写进题面「样例交互」供选手理解协议）。
    private sealed record ParsedPage(string name, double cpuSeconds, int memoryMb, string body, string input, string output, string note, List<(string Input, string Answer)> samples, bool interactive, string? InteractionLog);

    private static ParsedPage? ParsePage(string html)
    {
        var start = html.IndexOf("class=\"problem-statement\"", StringComparison.Ordinal);
        if (start < 0) return null;
        var end = html.IndexOf("id=\"footer\"", start, StringComparison.Ordinal);
        var slice = html[start..(end < 0 ? Math.Min(html.Length, start + 400_000) : end)];

        var name = StripTags(First(slice, "class=\"title\""))?.Trim() ?? "";
        // 「B. Secret String Patterns」→ 去掉题号前缀。
        name = Regex.Replace(name, @"^[A-Za-z]\d*\.\s*", "");
        if (name.Length == 0) return null;

        // 限制值在嵌套的 property-title div 之后：按 div 配平取整段再剥标签，First 只能取到第一层会漏值。
        var cpuText = StripTags(SliceDiv(slice, "class=\"time-limit\"")) ?? "";
        var cpuMatch = Regex.Match(cpuText, @"([0-9.]+)\s*(second|milliseconds?)", RegexOptions.IgnoreCase);
        // CF 页面恒为英文小数点：按固定文化解析，服务器区域设置不影响读数。
        var cpuSeconds = cpuMatch.Success
            ? double.Parse(cpuMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * (cpuMatch.Groups[2].Value.StartsWith("milli", StringComparison.OrdinalIgnoreCase) ? 0.001 : 1)
            : 2.0;
        var memText = StripTags(SliceDiv(slice, "class=\"memory-limit\"")) ?? "";
        var memMatch = Regex.Match(memText, @"([0-9.]+)\s*(megabytes?|gigabytes?)", RegexOptions.IgnoreCase);
        var memoryMb = memMatch.Success
            ? (int)Math.Round(double.Parse(memMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * (memMatch.Groups[2].Value.StartsWith("giga", StringComparison.OrdinalIgnoreCase) ? 1024 : 1))
            : 256;

        var samplesHtml = SliceDiv(slice, "class=\"sample-test\"");
        // 交互题：样例区是「Interaction log」，从 data-content 取出完整记录供题面展示；块本身从样例区移除。
        string? interactionLog = null;
        bool interactive = samplesHtml != null && samplesHtml.Contains("interaction-log", StringComparison.OrdinalIgnoreCase);
        if (samplesHtml is not null && interactive)
        {
            var log = Regex.Match(samplesHtml, "data-content=\"([^\"]*)\"");
            if (log.Success) interactionLog = System.Net.WebUtility.HtmlDecode(log.Groups[1].Value).Trim();
            var logDiv = SliceDiv(samplesHtml, "class=\"interaction-log");
            if (logDiv != null) samplesHtml = samplesHtml.Replace(logDiv, "");
        }
        var blocks = new List<string>();
        if (samplesHtml != null)
            foreach (Match pre in Regex.Matches(samplesHtml, "<pre[^>]*>(.*?)</pre>", RegexOptions.Singleline))
                blocks.Add(PreToText(pre.Groups[1].Value));
        // 成对配对：奇数个 pre 块丢弃说明性的最后一个（CF 每组样例 input+output 各一块）。
        if (blocks.Count % 2 == 1) blocks.RemoveAt(blocks.Count - 1);
        var pairs = new List<(string Input, string Answer)>();
        for (int i = 0; i + 1 < blocks.Count; i += 2) pairs.Add((blocks[i], blocks[i + 1]));

        var inputSpec = SliceDiv(slice, "class=\"input-specification\"");
        var specStart = inputSpec != null ? slice.IndexOf(inputSpec, StringComparison.Ordinal) : -1;
        // 题目描述 = 限制头部之后、input-specification 之前的正文。
        var headerEnd = specStart >= 0 ? specStart : -1;
        var memAt = slice.IndexOf("class=\"memory-limit\"", StringComparison.Ordinal);
        var bodyHtml = headerEnd > 0 && memAt >= 0 && memAt < headerEnd ? slice[memAt..headerEnd] : slice;
        var description = HtmlToMarkdown(bodyHtml);
        description = TrimSection(description, "memory limit per test", "time limit per test", "standard");
        var outputSpec = SliceDiv(slice, "class=\"output-specification\"");
        var note = SliceDiv(slice, "class=\"note\"");
        return new ParsedPage(name, cpuSeconds, memoryMb, description, inputSpec != null ? HtmlToMarkdown(StripSectionTitle(inputSpec)) : "", outputSpec != null ? HtmlToMarkdown(StripSectionTitle(outputSpec)) : "", note != null ? HtmlToMarkdown(StripSectionTitle(note)) : "", pairs, interactive, interactionLog);
    }

    // CF 页面的数学生面分隔符是 $$$…$$$（行内）/ $$$$…$$$$（行间），标准化为 KaTeX 可渲染的 \(…\) 与 \[…\]；
    // 代码围栏（```…```）内的内容逐字保留，不做替换。
    private static string NormalizeCfMath(string markdown)
    {
        var parts = markdown.Split("```");
        for (int i = 0; i < parts.Length; i += 2)
        {
            // 输出用单/双美元定界符：marked 会把 \( 当转义吃掉，而 $…$ 在 Markdown 里原样保留，KaTeX 可直接渲染。
            parts[i] = Regex.Replace(parts[i], @"\$\$\$\$(.+?)\$\$\$\$", m => "$$" + m.Groups[1].Value + "$$", RegexOptions.Singleline);
            parts[i] = Regex.Replace(parts[i], @"\$\$\$(.+?)\$\$\$", m => "$" + m.Groups[1].Value + "$", RegexOptions.Singleline);
        }
        return string.Join("```", parts);
    }

    private const string StatusMarker = "__CF_STATUS__";
    // 返回 (页面 HTML, 是否已用过回退)：调用方在「HTML 解析不出题面」时对未用过回退的路径补试一次。
    private static async Task<(string Html, bool FallbackUsed)> FetchPageAsync(string url, string? dataDir, CancellationToken ct)
    {
        using var curl = new System.Diagnostics.Process();
        curl.StartInfo = new System.Diagnostics.ProcessStartInfo("curl") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var arg in new[] { "-sS", "-L", "--max-time", "30", "-A", UserAgent, "-w", "\n" + StatusMarker + "%{http_code}", url })
            curl.StartInfo.ArgumentList.Add(arg);
        curl.Start();
        using var cancel = ct.Register(() => { try { curl.Kill(entireProcessTree: true); } catch { } });
        var bodyTask = curl.StandardOutput.ReadToEndAsync(ct);
        await curl.WaitForExitAsync(ct);
                var body = await bodyTask;
        string curlError;
        if (curl.ExitCode != 0)
        {
            var stderr = await curl.StandardError.ReadToEndAsync(ct);
            curlError = $"curl 抓取失败（退出码 {curl.ExitCode}）：{stderr.Trim()}";
        }
        else
        {
            var statusAt = body.LastIndexOf(StatusMarker, StringComparison.Ordinal);
            if (statusAt < 0) { curlError = "curl 输出格式异常，无法确认 HTTP 状态"; }
            else
            {
                var status = body[(statusAt + StatusMarker.Length)..].Trim();
                if (status == "200") return (body[..statusAt], false);
                curlError = $"Codeforces 返回 HTTP {status}，题目页抓取失败";
                body = body[..statusAt];
            }
        }
        // —— 第二梯队：web-scraper 可选回退（操作员配置 ACM_SCRAPER / settings cfScraper 才启用；
        // 未配置时维持原错误路径，行为与历史完全一致）。本地 127.0.0.1 测试桩必须留在 curl 路径：
        // web-scraper 内置 SSRF 防护拒绝环回地址，无法访问打桩基址。 ——
        var launcher = ResolveScraperLauncher(dataDir);
        // dataDir 为空（无数据目录承载 runner 脚本）时同样跳过回退，维持原错误路径。
        if (dataDir == null || launcher == null) throw new InvalidDataException(curlError);
        try
        {
            // 只把「路径段」传给回退（url[基址长度..]，形如 /contest/1234/problem/A）——完整 URL 由回退方法
            // 在严格正则复验后本地构造，调用方的 url 参数不进入子进程参数。
            var outcome = await RunWebScraperAsync(launcher, url[PageBase.Length..], dataDir!, ct);
            if (outcome.Success && outcome.Html.Trim().Length > 0) return (outcome.Html, true);
            throw new InvalidDataException(curlError + "；web-scraper 回退失败：" + (outcome.Error.Length > 0 ? outcome.Error : "未返回页面内容"));
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex)
        {
            throw new InvalidDataException(curlError + "；web-scraper 回退异常：" + ex.Message);
        }
    }

    // 回退启动器解析：settings.json cfScraper（经 dataDir 读）或 env ACM_SCRAPER；空 = 回退关闭。
    // 与 ACM_CF_PAGE 同一操作员信任模型：admin 配置，非普通用户输入。
    public static string? ResolveScraperLauncher(string? dataDir)
    {
        if (Environment.GetEnvironmentVariable("ACM_SCRAPER") is { Length: > 0 } fromEnv) return fromEnv.Trim();
        if (dataDir == null) return null;
        var path = Path.Combine(dataDir, "settings.json");
        if (!File.Exists(path)) return null;
        try
        {
            var settings = Json.Read<Dictionary<string, string>>(File.ReadAllText(path));
            return settings.TryGetValue("cfScraper", out var value) && value.Trim().Length > 0 ? value.Trim() : null;
        }
        catch { return null; }
    }

    // web-scraper runner 输出（camelCase；Json.Read 的 Web 默认大小写不敏感直接映射）。
    public sealed record ScraperOutcome(bool Success, int Status, string Html, string FinalUrl, string Error);

    // 串行闸：回退可能拉起 Chromium（重资源），并发抓题时排队执行。
    private static readonly System.Threading.SemaphoreSlim ScraperGate = new(1, 1);

    private static async Task<ScraperOutcome> RunWebScraperAsync(string launcher, string pagePath, string dataDir, CancellationToken ct)
    {
        // 污点链在本地切断：pagePath 必须严格匹配「/contest/数字/problem/字母」白名单正则（与 ParseQuery 同口径），
        // 目标 URL 由本方法用操作员配置基址 + 已复验路径在本地拼出——任何自由文本都进不了子进程参数。
        // launcher 拒绝空白与 shell 元字符，杜绝借配置注入额外参数。
        if (!Regex.IsMatch(pagePath, @"^/contest/\d{1,6}/problem/[A-Za-z]\d?$")) throw new InvalidDataException("回退抓取路径无效");
        if (launcher.Any(char.IsWhiteSpace) || launcher.Any(c => "\"';|&<>".Contains(c))) throw new InvalidDataException("回退启动器配置无效：不能包含空白或 shell 元字符");
        var targetUrl = PageBase + pagePath;
        // runner 脚本首次使用时写到数据目录（self-contained；随服务器数据一起部署）。
        var runnerPath = Path.Combine(dataDir, "web-scraper-runner.py");
        if (!File.Exists(runnerPath)) await File.WriteAllTextAsync(runnerPath, RunnerScript, new UTF8Encoding(false), ct);
        await ScraperGate.WaitAsync(ct);
        try
        {
            // UseShellExecute=false + ArgumentList（无 shell 解析，与上方 curl 子进程同一模式）。
            var psi = new System.Diagnostics.ProcessStartInfo(launcher) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
            foreach (var arg in new[] { runnerPath, targetUrl })
                psi.ArgumentList.Add(arg);
            using var process = System.Diagnostics.Process.Start(psi) ?? throw new InvalidDataException($"无法启动回退抓取器「{launcher}」");
            using var cancel = ct.Register(() => { try { process.Kill(entireProcessTree: true); } catch { } });
            var outTask = process.StandardOutput.ReadToEndAsync(ct);
            var errTask = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            var stdout = await outTask;
            var stderr = (await errTask).Trim();
            if (process.ExitCode != 0)
                throw new InvalidDataException($"回退抓取器退出码 {process.ExitCode}" + (stderr.Length > 0 ? "：" + stderr[..Math.Min(stderr.Length, 200)] : "") + (stderr.Contains("ModuleNotFoundError") ? "（请先 pip install web_scraper）" : ""));
            var line = stdout.Trim();
            var start = line.IndexOf('{');
            if (start < 0) throw new InvalidDataException("回退抓取器未输出 JSON" + (stderr.Length > 0 ? "：" + stderr[..Math.Min(stderr.Length, 200)] : ""));
            return Json.Read<ScraperOutcome>(line[start..]);
        }
        finally { ScraperGate.Release(); }
    }

    // web-scraper 单页抓取 runner：结果输出一行 JSON（ensure_ascii=False + GBK 控制台防护）。
    private const string RunnerScript = """
import sys, json
sys.stdout.reconfigure(errors="replace")
try:
    from web_scraper import scrape
except ImportError:
    print(json.dumps({"success": False, "status": 0, "html": "", "finalUrl": "", "error": "web_scraper 未安装：请先 py -m pip install web_scraper"}))
    raise SystemExit(0)

def main():
    if len(sys.argv) < 2:
        print(json.dumps({"success": False, "status": 0, "html": "", "finalUrl": "", "error": "缺少 URL 参数"}))
        return
    try:
        r = scrape(sys.argv[1], timeout=30, render_timeout=45, max_retries=2)
        out = {"success": bool(r.success), "status": int(r.status_code or 0), "html": r.html or "",
               "finalUrl": r.final_url or "", "error": (r.error or "")[:300]}
    except Exception as e:
        out = {"success": False, "status": 0, "html": "", "finalUrl": "", "error": f"{type(e).__name__}: {e}"[:300]}
    print(json.dumps(out, ensure_ascii=False))

if __name__ == "__main__":
    main()
""";

    private static string BuildStatement(ParsedPage page, string contestId, string letter, int cpuMs, int memoryMiB)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(page.name).Append("（CF").Append(contestId).Append(letter).Append("）\n\n");
        sb.Append("> 来源：Codeforces ").Append(contestId).Append(letter)
            .Append(" · 限制 ").Append(cpuMs / 1000.0).Append(" s / ").Append(memoryMiB).Append(" MiB（已写入题目限制）\n\n");
        if (page.body.Trim().Length > 0) sb.Append("## 题目描述\n\n").Append(NormalizeCfMath(page.body.Trim())).Append("\n\n");
        if (page.input.Trim().Length > 0) sb.Append("## 输入格式\n\n").Append(NormalizeCfMath(page.input.Trim())).Append("\n\n");
        if (page.output.Trim().Length > 0) sb.Append("## 输出格式\n\n").Append(NormalizeCfMath(page.output.Trim())).Append("\n\n");
        if (page.note.Trim().Length > 0) sb.Append("## 说明\n\n").Append(NormalizeCfMath(page.note.Trim())).Append("\n");
        // 交互题的样例交互记录：展示完整问答时序，供选手理解协议（不影响批量测试数据）。
        if (!string.IsNullOrWhiteSpace(page.InteractionLog))
            sb.Append("\n## 样例交互\n\n方向约定：`<` 为评测器发给选手，`>` 为选手发给评测器。\n\n```text\n")
              .Append(page.InteractionLog.Trim()).Append("\n```\n");
        return sb.ToString();
    }

    // rating 预填：匿名 contest.standings（无额外参数），失败静默为 0（草稿不强制评级）。
    private static async Task<int> FetchRatingAsync(string contestId, string letter, CancellationToken ct)
    {
        try
        {
            var url = $"{Codeforces.ApiBase}/contest.standings?contestId={contestId}";
            using var response = await ApiHttp.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: ct);
            if (payload?["status"]?.GetValue<string>() != "OK") return 0;
            foreach (var problem in payload["result"]?["problems"]?.AsArray() ?? [])
                if (problem?["index"]?.GetValue<string>()?.Equals(letter, StringComparison.OrdinalIgnoreCase) == true)
                {
                    var rating = problem["rating"]?.GetValue<int?>() ?? 0;
                    return rating is >= 100 and <= 3500 ? rating : 0;
                }
            return 0;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            return 0;
        }
    }

    // —— HTML 工具（零依赖，按 CF 稳定 DOM 结构） ——
    // 单层取值：marker 所在标签（无嵌套）的内容。
    private static string? First(string html, string marker)
    {
        var at = html.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) return null;
        var tagEnd = html.IndexOf('>', at);
        var close = html.IndexOf("</div>", at, StringComparison.Ordinal);
        if (tagEnd < 0 || close < 0 || tagEnd > close) return null;
        return html[(tagEnd + 1)..close];
    }
    // 按div配平取整段：marker 所在 <div>…</div>（含嵌套，如 time-limit 内的 property-title）。
    private static string? SliceDiv(string html, string marker)
    {
        var at = html.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) return null;
        var open = html.LastIndexOf("<div", at, StringComparison.Ordinal);
        if (open < 0) return null;
        int depth = 0, i = open;
        var tag = new Regex("<div[^>]*>|</div>");
        foreach (Match m in tag.Matches(html[open..]))
        {
            depth += m.Value.StartsWith("</") ? -1 : 1;
            i = open + m.Index + m.Length;
            if (depth == 0) return html[open..i];
        }
        return html[open..i];
    }
    private static string StripSectionTitle(string sectionHtml)
        => Regex.Replace(sectionHtml, "<div class=\"section-title\">.*?</div>", "", RegexOptions.Singleline);
    private static string PreToText(string preHtml)
    {
        var text = Regex.Replace(preHtml, "<br\\s*/?>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<[^>]+>", "");
        text = System.Net.WebUtility.HtmlDecode(text).Replace('\u00A0', ' ');
        return text.TrimEnd();
    }
    private static string? StripTags(string? html) => html == null ? null : System.Net.WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", ""));
    private static string TrimSection(string markdown, params string[] keywords)
    {
        // 头部里混进的限制说明等零碎行，单独去掉这些行。
        var lines = markdown.Split('\n');
        var kept = lines.Where(line => !keywords.Any(k => line.Contains(k, StringComparison.OrdinalIgnoreCase))).ToArray();
        return string.Join('\n', kept);
    }
    private static string HtmlToMarkdown(string html)
    {
        var text = html.Replace("\r", "");
        text = Regex.Replace(text, "<img[^>]*>", "（图）", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "</p>", "\n\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<p[^>]*>", "", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<br\\s*/?>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<li[^>]*>", "\n- ", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "</?(?:ul|ol)[^>]*>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "</?(?:b|strong)>", "**", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "</?(?:i|em)>", "*", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<pre[^>]*>", "\n```\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "</pre>", "\n```\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "</?(?:sub|sup|span|div|table|tr|td|th|tbody|thead|center)[^>]*>", "", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<[^>]+>", "");
        text = System.Net.WebUtility.HtmlDecode(text).Replace('\u00A0', ' ');
        text = Regex.Replace(text, "\n{3,}", "\n\n");
        return text.Trim();
    }
}
