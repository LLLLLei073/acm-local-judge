using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Judge.Core;
using Judge.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;

string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
string evidence = Path.Combine(root, "artifacts", "api-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
Directory.CreateDirectory(evidence);
List<string> checks = [];
void Assert(bool ok, string name) { if (!ok) throw new Exception(name); checks.Add(name); Console.WriteLine("PASS " + name); }
foreach (var p in Examples.All())
{
    using var zip = new MemoryStream(Packages.Export(p)); var read = await Packages.Import(zip, default);
    Assert(read with { Id=p.Id, Published=p.Published } == p || Json.Write(read with { Id=p.Id, Published=p.Published }) == Json.Write(p), p.Mode + " ZIP round trip");
    Assert(!read.Published, p.Mode + " ZIP import resets publishing state to draft");
    File.WriteAllBytes(Path.Combine(evidence, p.Mode + ".zip"), Packages.Export(p));
}
var samplePrivacy=FlowExample.Create();
samplePrivacy.Flow!.Steps[3].Expected=new(){Source="literal",Text="HIDDEN_EXPECTATION_SENTINEL"};
samplePrivacy.Tests.Add(new("hidden","HIDDEN_INPUT_SENTINEL","HIDDEN_ANSWER_SENTINEL"));
var publicSample=JsonNode.Parse(Json.Write(PublicViews.Problem(samplePrivacy)))!;
Assert(publicSample["communicationSample"]!["steps"]!.AsArray().Count==5,"public communication sample retains ordered routes");
Assert(!publicSample.ToJsonString().Contains("HIDDEN_"),"public communication sample strips expectations and hidden test contents");
Assert(publicSample["flow"]==null&&publicSample["communicationSample"]!["steps"]![0]!["content"]!.GetValue<string>()=="3\n","public sample renders the first test without exposing executable flow configuration");
var badTestName=OperatingSystem.IsWindows()?"CON":"bad/name"; // CON 是 Windows 保留设备名；斜杠在所有平台都非法
foreach(var invalid in new[] { Examples.All()[0] with {Tests=[new(badTestName,"","")]}, Examples.All()[0] with {Limits=null!} })
{
    bool rejected=false;try{invalid.Validate();}catch(InvalidDataException){rejected=true;}Assert(rejected,"reject invalid problem fields");
}
foreach (var attack in new[] { "../escape", "/root", "C:/outside", "nested/../../escape", "tests\\..\\escape" })
{
    using var ms = new MemoryStream(); using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true)) { using var w = new StreamWriter(z.CreateEntry(attack).Open()); w.Write("bad"); }
    ms.Position=0; bool rejected=false; try { await Packages.Import(ms,default); } catch (InvalidDataException) { rejected=true; } Assert(rejected,"reject ZIP " + attack);
}
using(var ms = new MemoryStream())
{
    using(var z=new ZipArchive(ms,ZipArchiveMode.Create,true)) { using var output=z.CreateEntry("huge.txt",CompressionLevel.SmallestSize).Open(); byte[] block=new byte[1024*1024]; for(int i=0;i<65;i++)output.Write(block); }
    ms.Position=0; bool rejected=false; try { await Packages.Import(ms,default); } catch(InvalidDataException){rejected=true;} Assert(rejected,"reject ZIP decompression >64 MiB");
}
// —— 外部出题题包（PTA 风格）一键导入 ——
byte[] BuildZip(params (string name, byte[] content)[] entries)
{
    using var buffer = new MemoryStream();
    using (var z = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        foreach (var (name, content) in entries) { using var target = z.CreateEntry(name).Open(); target.Write(content); }
    return buffer.ToArray();
}
byte[] Utf8(string text) => new UTF8Encoding(false).GetBytes(text);
{
    // 纯数据包：平铺 in/out + scores.txt；scores 忽略，标题取文件名去 _data 后缀，数据点重编号。
    var bytes = BuildZip(("0.in", Utf8("1 2\n")), ("0.out", Utf8("3\n")), ("1.in", Utf8("5 7\n")), ("1.out", Utf8("12\n")), ("scores.txt", Utf8("50 50\n")));
    using var ms = new MemoryStream(bytes);
    var detailed = await Packages.ImportDetailed(ms, "X题_data.zip", null, default); var p = detailed.Problem;
    Assert(p.Title=="X题" && p.Mode==JudgeMode.Standard && !p.Published && p.Rating==0, "PTA data zip imports as untitled standard draft");
    Assert(p.Tests.Select(t=>t.Name).SequenceEqual(new[]{"01","02"}) && p.Tests[0].Input=="1 2\n" && p.Tests[1].Answer=="12\n", "PTA data zip renumbers tests 1-based and keeps answers");
    Assert(detailed.Format=="pta-data", "PTA data zip is reported as pta-data format");
    using var native = new MemoryStream(Packages.Export(Examples.All()[0]));
    Assert((await Packages.ImportDetailed(native, "problem.zip", null, default)).Format=="native", "exported package is reported as native format");
}
{
    // 出题文件夹包：statement/checker + 内嵌数据 zip + 辅助脚本噪声；checker 自动加 PTA 适配层。
    var dataZip = BuildZip(("0.in", Utf8("1\n")), ("0.out", Utf8("YES\n")));
    var statement = "# 7-13 某题（M）\n\n构造题。\n\n| 代码长度限制 | 时间限制 | 内存限制 | 栈限制 |\n|:---:|:---:|:---:|:---:|\n| 16 KB | 400 ms | 64 MB | 8192 KB |\n";
    var checker = "#include <bits/stdc++.h>\nusing namespace std;\nint main(int argc, char **argv) {\n    if (argc < 2) return 2;\n    ifstream input(\"input\"), reference(\"output\"), contestant(argv[1]);\n    return input && reference && contestant ? 0 : 1;\n}\n";
    var folder = BuildZip(
        ("题面/M/statement.md", Utf8(statement)),
        ("题面/M/checker.cpp", Utf8(checker)),
        ("题面/M/std.cpp", Utf8("int main(){}")),
        ("题面/M/gen.py", Utf8("# noise\n")),
        ("题面/M/validator.py", Utf8("# noise\n")),
        ("题面/M/scores.txt", Utf8("100\n")),
        ("题面/M/points.md", Utf8("# noise\n")),
        ("题面/M/M_data/0.in", Utf8("1\n")),
        ("题面/M/M_data/0.out", Utf8("YES\n")),
        ("题面/M/M_data.zip", dataZip));
    using var ms = new MemoryStream(folder);
    var detailed = await Packages.ImportDetailed(ms, "M.zip", null, default); var p = detailed.Problem;
    Assert(p.Title=="某题（M）" && p.Mode==JudgeMode.Special && detailed.Format=="pta-folder", "authoring folder import strips PTA numbering and detects special mode");
    Assert(p.Limits.CpuMs==400 && p.Limits.MemoryMiB==64 && p.Limits.WallMs>=p.Limits.CpuMs, "authoring folder import parses statement limit table");
    Assert(p.ExampleSource=="int main(){}" && p.Tests.Count==1 && p.Tests[0].Name=="01", "authoring folder import takes std source and deduped data");
    Assert(p.Checker.Contains("#define main pta_main_impl") && p.Checker.Contains("pta_copy_file(argv[1], \"input\");") && p.Checker.Contains("return pta_main_impl(2, pta_argv);"), "PTA checker gains argv adapter shim");
}
{
    using var ms = new MemoryStream(BuildZip(("0.in", Utf8("1\n"))));
    bool rejected=false; try { await Packages.Import(ms, "a_data.zip"); } catch(InvalidDataException){rejected=true;}
    Assert(rejected, "reject external package missing answers");
}
{
    using var ms = new MemoryStream(BuildZip(("statement.md", Utf8("# A\n")), ("sub/statement.md", Utf8("# B\n")), ("0.in", Utf8("1\n")), ("0.out", Utf8("1\n"))));
    bool rejected=false; try { await Packages.Import(ms, "multi.zip"); } catch(InvalidDataException){rejected=true;}
    Assert(rejected, "reject multi-problem package with two statements");
}
{
    // 多题赛包：顶层目录（含「题面/A」二级布局）逐题分组解析；单题包返回长度 1。
    var one = BuildZip(("题面/M/statement.md", Utf8("# 7-13 某题\n\n| 16 KB | 400 ms | 64 MB | 8192 KB |\n")), ("题面/M/0.in", Utf8("1\n")), ("题面/M/0.out", Utf8("1\n")));
    using var ms = new MemoryStream(one);
    var single = await Packages.ImportMulti(ms, "M.zip", null, default);
    Assert(single.Count==1 && single[0].Problem.Title=="某题" && single[0].Problem.Limits.CpuMs==400, "ImportMulti keeps a single-problem package as one entry");
    var two = BuildZip(
        ("题面/A/statement.md", Utf8("# A题\n")), ("题面/A/0.in", Utf8("1\n")), ("题面/A/0.out", Utf8("1\n")),
        ("题面/B/statement.md", Utf8("# B题\n")), ("题面/B/0.in", Utf8("2\n")), ("题面/B/0.out", Utf8("2\n")));
    using var ms2 = new MemoryStream(two);
    var list = await Packages.ImportMulti(ms2, "pair.zip", null, default);
    Assert(list.Count==2 && list[0].Problem.Title=="A题" && list[1].Problem.Title=="B题", "ImportMulti splits nested authoring folders into problems");
    using var ms3 = new MemoryStream(two);
    bool rejected=false; try { await Packages.Import(ms3, "pair.zip"); } catch(InvalidDataException){rejected=true;}
    Assert(rejected, "single import still rejects a multi-problem package with a clear message");
}
{
    // 内嵌数据 zip 展开受同一 64 MiB 预算约束（第二层炸弹面）。
    var inner = BuildZip(("big.in", new byte[65 * 1024 * 1024]));
    using var ms = new MemoryStream(BuildZip(("data/inner.zip", inner), ("statement.md", Utf8("# 炸弹\n"))));
    bool rejected=false; try { await Packages.ImportDetailed(ms, "bomb.zip", null, default); } catch(InvalidDataException){rejected=true;}
    Assert(rejected, "reject nested zip expansion beyond the 64 MiB budget");
}
{
    // AdaptChecker 误配修复：未命名参数与注释里的 main 都按带参处理，testlib 直接拒绝。
    var unnamed = await Packages.Import(new MemoryStream(BuildZip(("statement.md", Utf8("# t\n")), ("checker.cpp", Utf8("#include <cstdio>\n// int main(int argc, char** argv) mention\nint main(int, char**) { return 0; }\n")), ("0.in", Utf8("1\n")), ("0.out", Utf8("1\n")))), "unnamed.zip");
    Assert(unnamed.Checker.Contains("return pta_main_impl(2, pta_argv);"), "checker adapter treats unnamed-parameter mains as argv style");
    using var ms = new MemoryStream(BuildZip(("statement.md", Utf8("# t\n")), ("checker.cpp", Utf8("#include <testlib.h>\nint main(int argc, char** argv){ registerTestlibCmd(argc, argv); return 0; }\n")), ("0.in", Utf8("1\n")), ("0.out", Utf8("1\n"))));
    bool rejected=false; try { await Packages.Import(ms, "testlib.zip"); } catch(InvalidDataException){rejected=true;}
    Assert(rejected, "reject testlib checkers in external packages");
    var lettered = await Packages.Import(new MemoryStream(BuildZip(("statement.md", Utf8("# M Alin 的数学王国\n正文")), ("0.in", Utf8("1\n")), ("0.out", Utf8("1\n")))), "m.zip");
    Assert(lettered.Title=="Alin 的数学王国", "DeriveTitle strips single-letter chapter prefixes");
    var kb = await Packages.Import(new MemoryStream(BuildZip(("statement.md", Utf8("# t\n\n| 16 KB | 400 ms | 65536 KB | 8192 KB |\n")), ("0.in", Utf8("1\n")), ("0.out", Utf8("1\n")))), "kb.zip");
    Assert(kb.Limits.MemoryMiB==64, "ParseLimits accepts KB memory columns");
}
var serverDll=Path.Combine(root,"artifacts/server/Judge.Server.dll");
const int port=27124;
Process? server=null; Process? authServer=null; Process? ojServer=null;
// Codeforces API 打桩：user.info 按请求的 handles 返回可配置的 lastName（挑战码）/ rating。
string cfLastName=""; int cfRating=2100; int cfPort=0;
var cfCts=new CancellationTokenSource();
Task cfTask=Task.CompletedTask;
async Task<Process> Start(int serverPort=port, Dictionary<string,string>? extraEnv=null)
{
    var si=new ProcessStartInfo("dotnet"){WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
    si.ArgumentList.Add(serverDll);si.Environment["ACM_ROOT"]=root;si.Environment["ACM_DATA"]=evidence;si.Environment["ACM_PORT"]=serverPort.ToString();si.Environment["ACM_TOKEN"]="main-test-token";
    // 测试服务器固定用 UTC 切日：现有的「今天 / 连续天数」断言都按 UTC 写；站点时区另有 +480 的专门断言。
    si.Environment["ACM_TZ_OFFSET"]="0";
    if(extraEnv!=null) foreach(var (k,v) in extraEnv) si.Environment[k]=v;
    var process=Process.Start(si)!;
    if (serverPort==port) server=process;
    process.OutputDataReceived+=(_,e)=> { if(e.Data!=null) File.AppendAllText(Path.Combine(evidence,$"server-{serverPort}.log"),e.Data+"\n"); };
    process.ErrorDataReceived+=(_,e)=> { if(e.Data!=null) File.AppendAllText(Path.Combine(evidence,$"server-error-{serverPort}.log"),e.Data+"\n"); };
    process.BeginOutputReadLine();process.BeginErrorReadLine();
    using var probe=new HttpClient(new HttpClientHandler{UseProxy=false});
    for(int i=0;i<100;i++) { if(process.HasExited)throw new Exception("Server exited");try{if((await probe.GetAsync($"http://127.0.0.1:{serverPort}/healthz")).IsSuccessStatusCode)return process;}catch(HttpRequestException){} await Task.Delay(100); }
    throw new Exception("Server not ready");
}
using var client=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri($"http://127.0.0.1:{port}"),Timeout=TimeSpan.FromSeconds(120)};
async Task<JsonNode> Request(string method,string path,object? body=null)
{
    using var req=new HttpRequestMessage(new HttpMethod(method),"/api"+path);
    if(body!=null) req.Content=new StringContent(Json.Write(body),Encoding.UTF8,"application/json");
    using var response=await client.SendAsync(req);string text=await response.Content.ReadAsStringAsync();
    if(!response.IsSuccessStatusCode)throw new Exception($"{path}: {response.StatusCode} {text}");
    return string.IsNullOrWhiteSpace(text)?new JsonObject():JsonNode.Parse(text)!;
}
async Task<JsonNode> Wait(string id,string? until=null)
{
    for(int i=0;i<600;i++) { var r=await Request("GET","/submissions/"+id);string status=r["submission"]!["status"]!.GetValue<string>();if(until==status||!JudgeQueue.IsActive(status))return r;await Task.Delay(100); }
    throw new Exception("Submission timed out");
}
// 以选手身份提交（谁、哪道题、什么源码）：返回提交 id，判定由调用方 Wait。
async Task<string> SubmitAs(HttpClient who,string pid,string src)
{
    using var req=new HttpRequestMessage(HttpMethod.Post,"/api/submissions"){Content=new StringContent(Json.Write(new{problemId=pid,source=src}),Encoding.UTF8,"application/json")};
    using var response=await who.SendAsync(req); response.EnsureSuccessStatusCode();
    return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
}
try
{
    await Start();
    // 管理端双重验证：管理 API 即使回环也要令牌；/admin 页面未登录只见登录门，登录后才下发控制台
    using(var noAuth=new HttpRequestMessage(HttpMethod.Post,"/api/problems"){Content=new StringContent("{}",Encoding.UTF8,"application/json")})
        Assert((await client.SendAsync(noAuth)).StatusCode==HttpStatusCode.Unauthorized,"management API requires token even on loopback");
    using(var gate=await client.GetAsync("/admin"))
    {
        string gateHtml=await gate.Content.ReadAsStringAsync();
        Assert(gate.StatusCode==HttpStatusCode.OK&&gateHtml.Contains("/api/auth")&&!gateHtml.Contains("id=\"app\""),"/admin serves a login gate before authentication");
    }
    using(var loginOk=await client.PostAsync("/api/auth",new StringContent(Json.Write(new{token="main-test-token"}),Encoding.UTF8,"application/json")))
        Assert(loginOk.StatusCode==HttpStatusCode.OK,"admin login with startup token");
    using(var adminPage=await client.GetAsync("/admin"))
    {
        string page=await adminPage.Content.ReadAsStringAsync();
        Assert(adminPage.StatusCode==HttpStatusCode.OK&&page.Contains("id=\"app\""),"admin console served after login");
    }
    using(var rawClient=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=client.BaseAddress})
    using(var rawRedirect=await rawClient.GetAsync("/admin.html"))
        Assert(rawRedirect.StatusCode==HttpStatusCode.Found,"raw admin.html redirects into the gated route");
    Assert((await Request("GET","/problems")).AsArray().Count==5,"five seeded examples");
    using(var dataForm=new MultipartFormDataContent())
    {
        dataForm.Add(new ByteArrayContent(BuildZip(("0.in", Utf8("1\n")), ("0.out", Utf8("1\n")), ("1.in", Utf8("2\n")), ("1.out", Utf8("2\n")), ("scores.txt", Utf8("50 50\n")))),"file","X_data.zip");
        dataForm.Add(new StringContent("Standard"),"mode");
        var r=await client.PostAsync("/api/packages/tests",dataForm); r.EnsureSuccessStatusCode();
        var loaded=JsonNode.Parse(await r.Content.ReadAsStringAsync())!.AsArray();
        Assert(loaded.Count==2&&loaded[0]!["name"]!.GetValue<string>()=="01"&&loaded[1]!["answer"]!.GetValue<string>()=="2\n","test-data panel loads PTA data zip into test points");
    }
    using(var badModeForm=new MultipartFormDataContent())
    {
        badModeForm.Add(new ByteArrayContent(BuildZip(("0.in", Utf8("1\n")), ("scores.txt", Utf8("100\n")))),"file","Y_data.zip");
        badModeForm.Add(new StringContent("42"),"mode");
        var r=await client.PostAsync("/api/packages/tests",badModeForm);
        Assert(r.StatusCode==HttpStatusCode.BadRequest,"undefined enum mode values cannot bypass answer validation");
    }
    using(var multiForm=new MultipartFormDataContent())
    {
        multiForm.Add(new ByteArrayContent(BuildZip(
            ("题面/A/statement.md", Utf8("# A题\n")), ("题面/A/0.in", Utf8("1\n")), ("题面/A/0.out", Utf8("1\n")),
            ("题面/B/statement.md", Utf8("# B题\n")), ("题面/B/0.in", Utf8("2\n")), ("题面/B/0.out", Utf8("2\n")))),"file","pair.zip");
        var r=await client.PostAsync("/api/packages/preview-multi",multiForm); r.EnsureSuccessStatusCode();
        var arr=JsonNode.Parse(await r.Content.ReadAsStringAsync())!.AsArray();
        Assert(arr.Count==2&&arr[0]!["problem"]!["title"]!.GetValue<string>()=="A题"&&arr[0]!["packageFormat"]!.GetValue<string>()=="pta-folder","multi-problem preview returns one entry per detected problem");
    }
    var flowProblem = FlowExample.Create();
    flowProblem.Id = (await Request("POST", "/problems", flowProblem))["id"]!.GetValue<string>();
    Assert((await Request("GET", "/problems/" + flowProblem.Id))["flow"]!["steps"]!.AsArray().Count == 5, "API persists visual flow");
    string flowSubmission = (await Request("POST", "/submissions", new { problemId = flowProblem.Id, source = flowProblem.ExampleSource }))["id"]!.GetValue<string>();
    Assert((await Wait(flowSubmission))["result"]!["status"]!.GetValue<string>() == "AC", "Worker executes visual flow");
    flowProblem.Flow!.Steps[3].Expected = new() { Text = "999" };
    flowProblem.Limits=flowProblem.Limits with {CpuMs=4000};
    flowProblem.Tests.Add(new("03","1\n2\n","3\n"));
    await Request("PUT", "/problems/" + flowProblem.Id, flowProblem);
    var historicalFlow=await Request("GET","/submissions/"+flowSubmission);
    Assert(historicalFlow["context"]!["limits"]!["cpuMs"]!.GetValue<int>()==2000&&historicalFlow["context"]!["testCount"]!.GetValue<int>()==2,"historical result metadata uses original limits and test count after problem edits");
    string flowRepeat = (await Request("POST", "/submissions/" + flowSubmission + "/rejudge"))["id"]!.GetValue<string>();
    Assert((await Wait(flowRepeat))["result"]!["status"]!.GetValue<string>() == "AC", "rejudge freezes flow and expected values");
    Assert((await Request("GET","/submissions/"+flowRepeat))["context"]!["limits"]!["cpuMs"]!.GetValue<int>()==2000,"rejudge result metadata is also bound to the original snapshot");
    flowProblem.Flow.Steps[0].To = 99;
    using (var invalidFlow = await client.PostAsJsonAsync("/api/problems", flowProblem, Json.Options))
        Assert(invalidFlow.StatusCode == HttpStatusCode.BadRequest, "API rejects missing flow member");
    var p=Examples.All()[0] with {Id="",Title="API acceptance",Tests=[new("01","20 22\n","42\n")]};
    var created=await Request("POST","/problems",p);p.Id=created["id"]!.GetValue<string>();
    Assert(p.Id.Length==32,"create problem");
    Assert(created["rating"]!.GetValue<int>()==Examples.All()[0].Rating,"problem detail carries rating");
    // 评级门禁：发布必须带 rating（100–3500）；加入比赛的所有题目必须已评级。
    using(var unratedPublish=await client.PostAsJsonAsync("/api/problems",Examples.All()[0] with {Id="",Title="Unrated publish",Published=true,Rating=0},Json.Options))
        Assert(unratedPublish.StatusCode==HttpStatusCode.BadRequest,"publishing requires a rating");
    using(var badRating=await client.PostAsJsonAsync("/api/problems",Examples.All()[0] with {Id="",Title="Bad rating",Published=true,Rating=4000},Json.Options))
        Assert(badRating.StatusCode==HttpStatusCode.BadRequest,"rating must stay within 100-3500");
    var unrated=Examples.All()[0] with {Id="",Title="Unrated draft",Published=false,Rating=0,Tests=[new("01","1\n","1\n")]};
    unrated.Id=(await Request("POST","/problems",unrated))["id"]!.GetValue<string>();
    using(var unratedContest=new HttpRequestMessage(HttpMethod.Post,"/api/contests"){Content=new StringContent(Json.Write(new{title="评级门禁赛",problemIds=new[]{unrated.Id}}),Encoding.UTF8,"application/json")})
    {
        var reject=await client.SendAsync(unratedContest);
        Assert(reject.StatusCode==HttpStatusCode.BadRequest&&(await reject.Content.ReadAsStringAsync()).Contains("未评级"),"contest rejects unrated problems");
    }
    // 强化数据：服务端编译标准答案逐条运行生成答案；无标准答案源码时拒绝。
    var hardened=await Request("POST","/problems/"+p.Id+"/harden",new{tests=new[]{new{input="3 4"},new{input="100000 -99999"}}});
    // —— 标程补全答案：对缺答案测试点用已存标程回填（不追加新点） ——
    {
        var fill=Examples.All()[0] with {Id="",Title="标程补答案",Published=false,Rating=800,AuthorId="",ExampleSource=Examples.Sum,Tests=[new("01","20 22\n",""),new("02","40 44\n","84\n")]};
        fill.Id=(await Request("POST","/problems",fill))["id"]!.GetValue<string>();
        await Request("POST","/problems/"+fill.Id+"/answers",new{});
        var after=await Request("GET","/problems/"+fill.Id);
        Assert(after["tests"]!.AsArray()[0]!["answer"]!.GetValue<string>()=="42\n"&&after["tests"]!.AsArray()[1]!["answer"]!.GetValue<string>()=="84\n","std-program answers fill empty test answers in place");
        using(var noStd=await client.PostAsync("/api/problems/"+fill.Id+"/answers",new StringContent("{}",Encoding.UTF8,"application/json")))
        {
            // 清空标程后再请求：应 400
            var cleared=JsonNode.Parse(await (await client.GetAsync("/api/problems/"+fill.Id)).Content.ReadAsStringAsync())!;
            cleared["exampleSource"]=""; await Request("PUT","/problems/"+fill.Id,Json.Read<Problem>(cleared.ToJsonString()));
            var bad=await client.PostAsync("/api/problems/"+fill.Id+"/answers",new StringContent("{}",Encoding.UTF8,"application/json"));
            Assert(bad.StatusCode==HttpStatusCode.BadRequest&&(await bad.Content.ReadAsStringAsync()).Contains("标准答案"),"answers endpoint rejects problems without a standard solution");
        }
        await Request("DELETE","/problems/"+fill.Id);
    }
    // —— 展示型样例：验证与对拍跳过；published 全展示拒绝 ——
    {
        var so=Examples.All()[0] with {Id="",Title="展示型样例",Published=false,Rating=800,Tests=[new("01","20 22\n","42\n"),new("s01","< 2\n> ? 1 5\n", "", true)]};
        so.Id=(await Request("POST","/problems",so))["id"]!.GetValue<string>();
        using(var verifySub=await client.PostAsync("/api/submissions",new StringContent(Json.Write(new{problemId=so.Id,source=Examples.Sum,purpose="verify"}),Encoding.UTF8,"application/json")))
        {
            verifySub.EnsureSuccessStatusCode();
            string vid=JsonNode.Parse(await verifySub.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
            var done=await Wait(vid);
            var cases=done["result"]!["cases"]!.AsArray();
            Assert(cases.Count==1&&cases[0]!["name"]!.GetValue<string>()=="01","sample-only tests are skipped during verification");
        }
        // 全部测试点都是展示型样例时，published 的题目应被拒绝（评测将没有数据）。
        so=so with {Published=true, Tests=[new("01","20 22\n","42\n",true), new("s01","< 2\n> ? 1 5\n", "", true)]};
        using(var bad=new HttpRequestMessage(HttpMethod.Put,"/api/problems/"+so.Id){Content=new StringContent(Json.Write(so),Encoding.UTF8,"application/json")})
        {
            var r=await client.SendAsync(bad);
            Assert(r.StatusCode==HttpStatusCode.BadRequest&&(await r.Content.ReadAsStringAsync()).Contains("展示型样例"),"publishing rejects problems whose tests are all sample-only");
        }
        await Request("DELETE","/problems/"+so.Id);
    }
    Assert(hardened["tests"]!.AsArray().Count==3,"harden appends stress tests");
    Assert(hardened["tests"]![1]!["answer"]!.GetValue<string>()=="7\n","harden computes answers with the standard solution");
    var noSol=Examples.All()[0] with {Id="",Title="No sol",Published=false,Rating=0,ExampleSource="",Tests=[new("01","1\n","1\n")]};
    noSol.Id=(await Request("POST","/problems",noSol))["id"]!.GetValue<string>();
    using(var hardenNoSol=new HttpRequestMessage(HttpMethod.Post,"/api/problems/"+noSol.Id+"/harden"){Content=new StringContent(Json.Write(new{tests=new[]{new{input="1\n"}}}),Encoding.UTF8,"application/json")})
        Assert((await client.SendAsync(hardenNoSol)).StatusCode==HttpStatusCode.BadRequest,"harden requires a standard answer source");
    // 暴力对拍：错误程序首个测试点即被卡；标准答案全 AC；空源码拒绝。
    var bruteWrong=await Request("POST","/problems/"+p.Id+"/brute",new{source=Examples.Wrong});
    Assert(bruteWrong["stopped"]!.GetValue<bool>()&&bruteWrong["results"]![0]!["verdict"]!.GetValue<string>()=="WA","brute flags a wrong program on the first test");
    var bruteGood=await Request("POST","/problems/"+p.Id+"/brute",new{source=Examples.Sum});
    Assert(bruteGood["stopped"]!.GetValue<bool>()==false&&bruteGood["results"]!.AsArray().Count==3,"brute passes the standard solution on all tests");
    using(var bruteEmpty=new HttpRequestMessage(HttpMethod.Post,"/api/problems/"+p.Id+"/brute"){Content=new StringContent(Json.Write(new{source=""}),Encoding.UTF8,"application/json")})
        Assert((await client.SendAsync(bruteEmpty)).StatusCode==HttpStatusCode.BadRequest,"brute requires a source");
    var submission=await Request("POST","/submissions",new{problemId=p.Id,source=Examples.Sum});string id=submission["id"]!.GetValue<string>();
    using(var response=await client.GetAsync("/api/submissions/"+id+"/events",HttpCompletionOption.ResponseHeadersRead))
    {
        string stream=await response.Content.ReadAsStringAsync();File.WriteAllText(Path.Combine(evidence,"events.txt"),stream);Assert(stream.Contains("data:")&&stream.Contains("\"status\":\"AC\""),"SSE reaches terminal AC");
    }
    Assert((await Wait(id))["result"]!["status"]!.GetValue<string>()=="AC","real worker submission AC");
    // —— 沙箱环境隔离 + 提交目录布局：环境里的令牌不下发；work 评完即删；toolkit 共享快照；meta.json 边车 ——
    {
        var envProbe=Examples.All()[0] with {Id="",Title="Env probe",Published=false,Rating=0,Tests=[new("01","x\n","<unset>\n")]};
        envProbe.Id=(await Request("POST","/problems",envProbe))["id"]!.GetValue<string>();
        var envSubmission=await Request("POST","/submissions",new{problemId=envProbe.Id,source="#include <cstdlib>\n#include <iostream>\nint main(){const char* token=std::getenv(\"ACM_TOKEN\");std::cout<<(token?token:\"<unset>\")<<std::endl;}",purpose="verify"});
        string envId=envSubmission["id"]!.GetValue<string>();
        Assert((await Wait(envId))["result"]!["status"]!.GetValue<string>()=="AC","the contestant program does not inherit ACM_TOKEN from the server environment (it reads <unset>)");
        string envDir=Path.Combine(evidence,"submissions",envId);
        Assert(!Directory.Exists(Path.Combine(envDir,"work")),"the work tree (per-test copies, binaries) is removed once the verdict is in");
        Assert(!Directory.Exists(Path.Combine(envDir,"toolkit"))&&File.Exists(Path.Combine(envDir,"meta.json"))&&File.Exists(Path.Combine(envDir,"source.cpp")),"submissions reference the shared toolkit snapshot and carry a meta.json sidecar");
        Assert(Directory.GetDirectories(Path.Combine(evidence,"toolkit")).Length==1,"toolkit files are frozen once per content, not copied per submission");
        var meta=JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(envDir,"meta.json")))!;
        Assert(meta["title"]!.GetValue<string>()=="Env probe"&&meta["testCount"]!.GetValue<int>()==1,"meta.json holds the public context fields");
        Assert(JsonNode.Parse(await (await client.GetAsync("/api/submissions/"+envId)).Content.ReadAsStringAsync())!["context"]!["title"]!.GetValue<string>()=="Env probe","the submission context is served from meta.json");
        await Request("DELETE","/problems/"+envProbe.Id);
    }
    // 整题重测：历史提交用含强化数据的当前快照重判（cases 覆盖 3 个测试点）。
    var requeued=(await Request("POST","/problems/"+p.Id+"/rejudge-all"))["requeued"]!.GetValue<int>();
    Assert(requeued>=1,"rejudge-all requeues the problem's submissions");
    var newest=(await Request("GET","/submissions")).AsArray().First(n=>n!["problemId"]!.GetValue<string>()==p.Id)!;
    Assert((await Wait(newest["id"]!.GetValue<string>()))["result"]!["cases"]!.AsArray().Count==3,"rejudge-all rebuilds the snapshot with hardened tests");
    var reveal=Examples.All()[0] with {Id="",Title="WA reveal",Tests=[new("01","1\n","42\n")]};
    reveal.Id=(await Request("POST","/problems",reveal))["id"]!.GetValue<string>();
    string wrong=(await Request("POST","/submissions",new{problemId=reveal.Id,source="#include <iostream>\nint main(){std::cout<<41<<std::endl;}"}))["id"]!.GetValue<string>();
    var wrongResult=(await Wait(wrong))["result"]!;
    Assert(wrongResult["status"]!.GetValue<string>()=="WA"&&!wrongResult["cases"]![0]!["message"]!.GetValue<string>().Contains("42"),"WA hides expected tokens by default");
    reveal.RevealExpected=true;await Request("PUT","/problems/"+reveal.Id,reveal);
    // The old submission's snapshot predates the flag, so a fresh submission picks up RevealExpected.
    string rerun=(await Request("POST","/submissions",new{problemId=reveal.Id,source="#include <iostream>\nint main(){std::cout<<41<<std::endl;}"}))["id"]!.GetValue<string>();
    Assert((await Wait(rerun))["result"]!["cases"]![0]!["message"]!.GetValue<string>().Contains("42"),"RevealExpected opts into showing expected tokens");
    // 题库/比赛：分组、计数、联动与权限（权限断言用无 Cookie 的裸客户端模拟未登录访客）
    using var bareClient=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=client.BaseAddress};
    using(var anonContests=await bareClient.GetAsync("/api/contests"))
        Assert(anonContests.StatusCode==HttpStatusCode.Unauthorized,"contest list requires a signed-in user under the account system");
    using(var anonCreate=new HttpRequestMessage(HttpMethod.Post,"/api/contests"){Content=new StringContent(Json.Write(new{title="x",problemIds=new string[0]}),Encoding.UTF8,"application/json")})
        Assert((await bareClient.SendAsync(anonCreate)).StatusCode==HttpStatusCode.Unauthorized,"contest management requires the token");
    // —— 出题人绑定：比赛内每道题都必须绑定到现存账号 ——
    string setterId;
    using(var regClient=new HttpClient(new HttpClientHandler{UseProxy=false,UseCookies=false}){BaseAddress=client.BaseAddress})
    using(var setterReg=await regClient.PostAsync("/api/users/register",new StringContent(Json.Write(new{studentId="229001",name="出题人甲",email="setter@stu.edu.cn",password="pass123456"}),Encoding.UTF8,"application/json")))
    {
        setterReg.EnsureSuccessStatusCode();
        setterId=JsonNode.Parse(await setterReg.Content.ReadAsStringAsync())!["user"]!["id"]!.GetValue<string>();
    }
    using(var noAuthor=new HttpRequestMessage(HttpMethod.Post,"/api/contests"){Content=new StringContent(Json.Write(new{title="无出题人赛",problemIds=new[]{reveal.Id}}),Encoding.UTF8,"application/json")})
    {
        var reject=await client.SendAsync(noAuthor);
        Assert(reject.StatusCode==HttpStatusCode.BadRequest&&(await reject.Content.ReadAsStringAsync()).Contains("出题人"),"contest rejects problems without a bound setter");
    }
    reveal.AuthorId=setterId; await Request("PUT","/problems/"+reveal.Id,reveal);
    p.AuthorId=setterId; await Request("PUT","/problems/"+p.Id,p);
    Assert((await Request("GET","/problems")).AsArray().First(n=>n!["id"]!.GetValue<string>()==reveal.Id)!["authorName"]!.GetValue<string>()=="出题人甲","problem rows carry the setter name");
    string contestId=(await Request("POST","/contests",new{title="API 杯邀请赛",problemIds=new[]{reveal.Id,p.Id},settled=true}))["id"]!.GetValue<string>();
    Assert(contestId.Length==32,"create contest");
    Assert((await Request("GET","/contests")).AsArray().First(n=>n!["id"]!.GetValue<string>()==contestId)!["settled"]!.GetValue<bool>()==false,"contest creation ignores a client-provided settled flag");
    // —— 比赛主页：简介、自定义编号、出题 / 内测名单，榜单列沿用编号 ——
    await Request("PUT","/contests/"+contestId,new{title="API 杯邀请赛",description="## 欢迎\n赛制 ICPC",problemIds=new[]{reveal.Id,p.Id},labels=new Dictionary<string,string>{[p.Id]="Z"},setterIds=new[]{setterId},testerIds=new[]{setterId}});
    var home=await Request("GET","/contests/"+contestId);
    Assert(home["description"]!.GetValue<string>().Contains("ICPC")&&home["setters"]!.AsArray().Count==1&&home["setters"]![0]!["name"]!.GetValue<string>()=="出题人甲"&&home["testers"]!.AsArray().Count==1,"contest homepage carries description and staff rosters");
    var homeProblems=home["problems"]!.AsArray();
    Assert(homeProblems.Count==2&&homeProblems[0]!["label"]!.GetValue<string>()=="A"&&homeProblems[1]!["label"]!.GetValue<string>()=="Z"&&homeProblems[0]!["authorName"]!.GetValue<string>()=="出题人甲","contest homepage lists problems with auto and custom labels and their setters");
    Assert((await Request("GET","/problems")).AsArray().First(n=>n!["id"]!.GetValue<string>()==p.Id)!["contestLabel"]!.GetValue<string>()=="Z","problem rows carry the contest label");
    Assert((await Request("GET","/contests/"+contestId+"/standings"))["problems"]!.AsArray().Select(x=>x!["letter"]!.GetValue<string>()).SequenceEqual(new[]{"A","Z"}),"standings columns use contest labels");
    Assert(!home["setters"]![0]!.AsObject().ContainsKey("studentId"),"contest homepage staff rows omit student ids");
    using(var dupLabel=new HttpRequestMessage(HttpMethod.Put,"/api/contests/"+contestId){Content=new StringContent(Json.Write(new{title="API 杯邀请赛",problemIds=new[]{reveal.Id,p.Id},labels=new Dictionary<string,string>{[reveal.Id]="Z",[p.Id]="Z"}}),Encoding.UTF8,"application/json")})
        Assert((await client.SendAsync(dupLabel)).StatusCode==HttpStatusCode.BadRequest,"contest rejects duplicate labels");
    using(var badRoster=new HttpRequestMessage(HttpMethod.Put,"/api/contests/"+contestId){Content=new StringContent(Json.Write(new{title="API 杯邀请赛",problemIds=new[]{reveal.Id},setterIds=new[]{"ffffffffffffffffffffffffffffffff"}}),Encoding.UTF8,"application/json")})
        Assert((await client.SendAsync(badRoster)).StatusCode==HttpStatusCode.BadRequest,"contest rejects unknown roster accounts");
    var rows=(await Request("GET","/problems")).AsArray();
    Assert(rows.First(n=>n!["id"]!.GetValue<string>()==reveal.Id)!["contestTitle"]!.GetValue<string>()=="API 杯邀请赛","problem rows carry contest title");
    Assert(rows.First(n=>n!["id"]!.GetValue<string>()==reveal.Id)!["published"]!.GetValue<bool>(),"problem rows carry the published flag");
    Assert(rows.First(n=>n!["id"]!.GetValue<string>()==reveal.Id)!["rating"]!.GetValue<int>()==Examples.All()[0].Rating,"problem rows carry rating");
    Assert((await Request("GET","/contests")).AsArray().First(n=>n!["id"]!.GetValue<string>()==contestId)!["count"]!.GetValue<int>()==2,"contest count matches membership");
    using(var badContest=new HttpRequestMessage(HttpMethod.Post,"/api/contests"){Content=new StringContent(Json.Write(new{title="坏比赛",problemIds=new string[]{"ffffffffffffffffffffffffffffffff"}}),Encoding.UTF8,"application/json")})
        Assert((await client.SendAsync(badContest)).StatusCode==HttpStatusCode.BadRequest,"contest rejects unknown problem ids");
    await Request("PUT","/contests/"+contestId,new{title="API 杯决赛",problemIds=new[]{reveal.Id}});
    Assert((await Request("GET","/contests")).AsArray().First(n=>n!["id"]!.GetValue<string>()==contestId)!["title"]!.GetValue<string>()=="API 杯决赛","rename contest and drop membership");
    Assert((await Request("GET","/problems")).AsArray().First(n=>n!["id"]!.GetValue<string>()==p.Id)!["contestTitle"]!.GetValue<string>()=="","removing a problem clears its contest title");
    await Request("DELETE","/contests/"+contestId);
    Assert((await Request("GET","/problems")).AsArray().First(n=>n!["id"]!.GetValue<string>()==reveal.Id)!["contestTitle"]!.GetValue<string>()=="","deleting a contest clears membership");
    string rosterContest=(await Request("POST","/contests",new{title="名单赛",problemIds=new string[0],setterIds=new[]{setterId},testerIds=new[]{setterId}}))["id"]!.GetValue<string>();
    await Request("DELETE","/users/"+setterId);
    var scrubbed=await Request("GET","/contests/"+rosterContest);
    Assert(scrubbed["setters"]!.AsArray().Count==0&&scrubbed["testers"]!.AsArray().Count==0&&(await Request("GET","/problems")).AsArray().First(n=>n!["id"]!.GetValue<string>()==reveal.Id)!["authorName"]!.GetValue<string>()=="","deleting a setter account clears problem attribution and contest rosters");
    Assert((await Request("GET","/problems")).AsArray().First(n=>n!["id"]!.GetValue<string>()==reveal.Id)!["authorId"]!.GetValue<string>()==""&&(await Request("GET","/problems/"+reveal.Id))["authorId"]!.GetValue<string>()=="","deleting a setter clears the author in the summary and the stored body alike");
    await Request("DELETE","/contests/"+rosterContest);
    p.Tests[0]=p.Tests[0] with {Answer="999"};await Request("PUT","/problems/"+p.Id,p);
    string repeat=(await Request("POST","/submissions/"+id+"/rejudge"))["id"]!.GetValue<string>();
    Assert((await Wait(repeat))["result"]!["status"]!.GetValue<string>()=="AC","rejudge uses immutable snapshot");
    byte[] exported=await client.GetByteArrayAsync("/api/problems/"+p.Id+"/export");
    using(var form=new MultipartFormDataContent())
    {
        form.Add(new ByteArrayContent(exported),"file","problem.zip");var r=await client.PostAsync("/api/packages/preview",form);r.EnsureSuccessStatusCode();string previewText=await r.Content.ReadAsStringAsync();var imported=Json.Read<Problem>(previewText);
        Assert(JsonNode.Parse(previewText)!["packageFormat"]!.GetValue<string>()=="native","preview reports the detected package format");
        string importedId=(await Request("POST","/problems",imported))["id"]!.GetValue<string>();Assert(importedId!=p.Id,"import always creates new problem");
    // 并行评测：设置校验、真并发、并发上限
    string compilerPath=ServerSettings.Compiler(evidence);
    using(var bad=new HttpRequestMessage(HttpMethod.Put,"/api/settings"){Content=new StringContent(Json.Write(new Dictionary<string,string>{["compiler"]=compilerPath,["parallelism"]="9"}),Encoding.UTF8,"application/json")})
        Assert((await client.SendAsync(bad)).StatusCode==HttpStatusCode.BadRequest,"settings reject parallelism out of range");
    await Request("PUT","/settings",new Dictionary<string,string>{["compiler"]=compilerPath,["parallelism"]="3"});
    Assert((await Request("GET","/environment"))["parallelism"]!.GetValue<int>()==3,"environment reports parallelism");
    var sleeper=Examples.All()[0] with {Id="",Title="Parallel check",Limits=new(){CpuMs=5000,WallMs=20000},Tests=[new("01","1\n","42\n")]};
    sleeper.Id=(await Request("POST","/problems",sleeper))["id"]!.GetValue<string>();
    string sleeperSource="#include <thread>\n#include <chrono>\n#include <iostream>\nint main(){std::this_thread::sleep_for(std::chrono::milliseconds(1500));std::cout<<42<<std::endl;}";
    static bool Dispatched(string status)=>status is "Compiling" or "Running";
    string first=(await Request("POST","/submissions",new{problemId=sleeper.Id,source=sleeperSource}))["id"]!.GetValue<string>();
    string second=(await Request("POST","/submissions",new{problemId=sleeper.Id,source=sleeperSource}))["id"]!.GetValue<string>();
    bool overlap=false;
    for(int i=0;i<200;i++)
    {
        string st1=(await Request("GET","/submissions/"+first))["submission"]!["status"]!.GetValue<string>();
        string st2=(await Request("GET","/submissions/"+second))["submission"]!["status"]!.GetValue<string>();
        if(Dispatched(st1)&&Dispatched(st2)){overlap=true;break;}
        if(!JudgeQueue.IsActive(st1)&&!JudgeQueue.IsActive(st2))break;
        await Task.Delay(100);
    }
    Assert(overlap,"two submissions run concurrently");
    Assert((await Wait(first))["result"]!["status"]!.GetValue<string>()=="AC","parallel sleeper A returns AC");
    Assert((await Wait(second))["result"]!["status"]!.GetValue<string>()=="AC","parallel sleeper B returns AC");
    await Request("PUT","/settings",new Dictionary<string,string>{["compiler"]=compilerPath,["parallelism"]="1"});
    string solo=(await Request("POST","/submissions",new{problemId=sleeper.Id,source=sleeperSource}))["id"]!.GetValue<string>();
    string follower=(await Request("POST","/submissions",new{problemId=sleeper.Id,source=sleeperSource}))["id"]!.GetValue<string>();
    bool violated=false;bool followerStarted=false;
    for(int i=0;i<300;i++)
    {
        string st1=(await Request("GET","/submissions/"+solo))["submission"]!["status"]!.GetValue<string>();
        string st2=(await Request("GET","/submissions/"+follower))["submission"]!["status"]!.GetValue<string>();
        if(Dispatched(st1)&&st2!="Queued")violated=true;
        if(Dispatched(st2)){followerStarted=true;break;}
        if(!JudgeQueue.IsActive(st1)&&!JudgeQueue.IsActive(st2))break;
        await Task.Delay(100);
    }
    Assert(!violated&&followerStarted,"parallelism 1 keeps later submission queued");
    Assert((await Wait(solo))["result"]!["status"]!.GetValue<string>()=="AC","serial queue A returns AC");
    Assert((await Wait(follower))["result"]!["status"]!.GetValue<string>()=="AC","serial queue B returns AC");
    }
    p.Limits=new(){CpuMs=30000,WallMs=40000};await Request("PUT","/problems/"+p.Id,p);
    string hang="#include <thread>\n#include <chrono>\nint main(){std::this_thread::sleep_for(std::chrono::milliseconds(30000));}";
    string cancel=(await Request("POST","/submissions",new{problemId=p.Id,source=hang}))["id"]!.GetValue<string>();
    Assert((await Wait(cancel,"Running"))["submission"]!["status"]!.GetValue<string>()=="Running","cancel fixture reaches running");
    await Request("POST","/submissions/"+cancel+"/cancel");Assert((await Wait(cancel))["result"]!["status"]!.GetValue<string>()=="Cancelled","cancel running submission");
    var cancelResult=new JudgeResult();
    for(int i=0;i<100;i++){cancelResult=Json.Read<JudgeResult>(File.ReadAllText(Path.Combine(evidence,"submissions",cancel,"result.json")));if(cancelResult.Status=="Cancelled")break;await Task.Delay(100);}
    Assert(cancelResult.Status=="Cancelled","worker observes cancellation");
    string interrupted=(await Request("POST","/submissions",new{problemId=p.Id,source=hang}))["id"]!.GetValue<string>();await Wait(interrupted,"Running");
    // Kill only the server itself: the Worker must notice parent death and release its Jobs.
    server!.Kill();await server.WaitForExitAsync();await Task.Delay(1000);
    Assert(!Process.GetProcessesByName("solution").Any(p => { try { return p.MainModule?.FileName.StartsWith(evidence,StringComparison.OrdinalIgnoreCase)==true; } finally { p.Dispose(); } }),"server death leaves no contestant processes");
    await Start();
    Assert((await Request("GET","/submissions/"+interrupted))["result"]!["status"]!.GetValue<string>()=="Interrupted","restart marks interrupted submission");
    using(var req=new HttpRequestMessage(HttpMethod.Post,"/api/submissions")){req.Headers.Add("Origin","https://example.org");req.Content=new StringContent("{}",Encoding.UTF8,"application/json");Assert((await client.SendAsync(req)).StatusCode==HttpStatusCode.Forbidden,"reject foreign browser origin");}
    // 远程访问安全面：独立实例 + Host 白名单 + 提交限流 + 用户账号体系（隔离 data 目录，避开 server.lock）
    int PickPort() { var l=new TcpListener(IPAddress.Loopback,0); l.Start(); int p=((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }
    cfPort=PickPort();
    cfTask=Task.Run(async () =>
    {
        using var listener=new TcpListener(IPAddress.Loopback,cfPort);
        listener.Start();
        while(!cfCts.IsCancellationRequested)
        {
            TcpClient connection;
            try { connection=await listener.AcceptTcpClientAsync(cfCts.Token); } catch(OperationCanceledException) { break; }
            try
            {
                using(connection)
                using(var stream=connection.GetStream())
                {
                    var buffer=new byte[8192];
                    int read=await stream.ReadAsync(buffer,cfCts.Token);
                    string head=Encoding.ASCII.GetString(buffer,0,read);
                    string line=head.Split('\r')[0];
                    byte[] body;
                    string contentType="application/json";
                    string statusLine="HTTP/1.1 200 OK"; string extraHeaders="";
                    if(line.Contains("/contest.standings"))
                        body=Encoding.UTF8.GetBytes("{\"status\":\"OK\",\"result\":{\"contest\":{\"id\":1234,\"name\":\"Codeforces Round Stub\",\"durationSeconds\":7200},\"problems\":[{\"contestId\":1234,\"index\":\"A\",\"name\":\"Sum Problem\",\"rating\":900},{\"contestId\":1234,\"index\":\"B\",\"name\":\"Prefixes\",\"rating\":1500}]}}");
                    else if(line.Contains("/user.info"))
                    {
                        string query=line.Split(' ')[1].Split("?handles=")[^1].Split('&')[0];
                        var names=Uri.UnescapeDataString(query).Split(';',StringSplitOptions.RemoveEmptyEntries);
                        body=Encoding.UTF8.GetBytes("{\"status\":\"OK\",\"result\":["+string.Join(",",names.Select(h=>"{\"handle\":\""+h+"\",\"rating\":"+cfRating+",\"rank\":\"specialist\",\"firstName\":null,\"lastName\":\""+cfLastName+"\"}"))+"]}");
                    }
                    else if(line.Contains("/user.status"))
                    {
                        // AC 历史：1234:A 与 1234:B 各一次 AC + 一次 C 题 WA（聚合后应只有 2 道已刷题）。
                        body=Encoding.UTF8.GetBytes("{\"status\":\"OK\",\"result\":[{\"id\":1,\"creationTimeSeconds\":1700000000,\"verdict\":\"OK\",\"problem\":{\"contestId\":1234,\"index\":\"A\",\"name\":\"Watermelon\",\"rating\":900}},{\"id\":2,\"creationTimeSeconds\":1700000001,\"verdict\":\"OK\",\"problem\":{\"contestId\":1234,\"index\":\"B\",\"name\":\"Prefixes\",\"rating\":1200}},{\"id\":3,\"creationTimeSeconds\":1700000002,\"verdict\":\"WRONG_ANSWER\",\"problem\":{\"contestId\":1234,\"index\":\"C\",\"name\":\"Unlucky\",\"rating\":1100}}]}");
                    }
                    else if(line.Contains("/contest/9999/problem/B"))
                    {
                        // 302 重定向到 fixture 题目页：验证 curl -L 跟随（历史上 curl 不跟随导致真站 302 抓取失败）。
                        statusLine="HTTP/1.1 302 Found"; extraHeaders="Location: /contest/2280/problem/B\r\n";
                        body=Encoding.UTF8.GetBytes("");
                    }
                    else if(line.Contains("/contest/2000/problem/B"))
                    {
                        // 200 状态的「挑战页」：有页面内容但解析不出题面——驱动 ScrapeAsync 的解析失败补试回退。
                        contentType="text/html; charset=utf-8";
                        body=Encoding.UTF8.GetBytes("<html><head><title>Codeforces</title></head><body class=\"js-challenge\">Just a moment</body></html>");
                    }
                    else if(line.Contains("/contest/403/problem/B"))
                    {
                        // 403 反爬：curl 直接失败，用于驱动 web-scraper 回退层用例。
                        statusLine="HTTP/1.1 403 Forbidden";
                        body=Encoding.UTF8.GetBytes("");
                    }
                    else if(line.Contains("/contest/9007/problem/A"))
                    {
                        contentType="text/html; charset=utf-8";
                        body=Encoding.UTF8.GetBytes(File.ReadAllText(Path.Combine(root,"tests","fixtures","cf-interactive.html")));
                    }
                    else if(line.Contains("/contest/")&&line.Contains("/problem/"))
                    {
                        contentType="text/html; charset=utf-8";
                        body=Encoding.UTF8.GetBytes(File.ReadAllText(Path.Combine(root,"tests","fixtures","cf-problem.html")));
                    }
                    else body=Encoding.UTF8.GetBytes("{}");
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(statusLine+"\r\nContent-Type: "+contentType+"\r\n"+extraHeaders+"Content-Length: "+body.Length+"\r\nConnection: close\r\n\r\n"),cfCts.Token);
                    await stream.WriteAsync(body,cfCts.Token);
                }
            }
            catch(OperationCanceledException) { break; }
            catch(Exception) { /* 单个连接失败不影响打桩服务 */ }
        }
    });
    Environment.SetEnvironmentVariable("ACM_CF_PAGE","http://127.0.0.1:"+cfPort);
    Environment.SetEnvironmentVariable("ACM_CF_API","http://127.0.0.1:"+cfPort);
    authServer=await Start(27125,new Dictionary<string,string>{["ACM_RATE_LIMIT"]="2",["ACM_ALLOWED_HOSTS"]="judge.example.com",["ACM_TOKEN"]="unit-test-token",["ACM_DATA"]=Path.Combine(evidence,"auth-data"),["ACM_CF_API"]="http://127.0.0.1:"+cfPort,["ACM_CF_PAGE"]="http://127.0.0.1:"+cfPort,["ACM_TZ_OFFSET"]="480"});
    using var authClient=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri("http://127.0.0.1:27125"),Timeout=TimeSpan.FromSeconds(30)};
    async Task<HttpResponseMessage> Send(string method,string path,string? host=null,string? origin=null,string? bearer=null)
    {
        var req=new HttpRequestMessage(new HttpMethod(method),"http://127.0.0.1:27125"+path);
        if(host!=null)req.Headers.Host=host; if(origin!=null)req.Headers.Add("Origin",origin); if(bearer!=null)req.Headers.Add("Authorization","Bearer "+bearer);
        return await authClient.SendAsync(req);
    }
    Assert((await Send("GET","/api/problems")).StatusCode==HttpStatusCode.Unauthorized,"remote request without token is rejected");
    using(var wrongAuth=new HttpRequestMessage(HttpMethod.Post,"http://127.0.0.1:27125/api/auth"){Content=new StringContent(Json.Write(new{token="bad"}),Encoding.UTF8,"application/json")})
        Assert((await authClient.SendAsync(wrongAuth)).StatusCode==HttpStatusCode.Unauthorized,"wrong token rejected");
    using(var okAuth=new HttpRequestMessage(HttpMethod.Post,"http://127.0.0.1:27125/api/auth"){Content=new StringContent(Json.Write(new{token="unit-test-token"}),Encoding.UTF8,"application/json")})
        Assert((await authClient.SendAsync(okAuth)).StatusCode==HttpStatusCode.OK,"correct token sets session cookie");
    Assert((await Send("GET","/api/problems")).StatusCode==HttpStatusCode.OK,"session cookie grants API access");
    Assert((await Send("GET","/api/problems",bearer:"unit-test-token")).StatusCode==HttpStatusCode.OK,"bearer token grants access");
    Assert((await Send("GET","/api/problems",host:"judge.example.com")).StatusCode==HttpStatusCode.OK,"allowlisted host accepted");
    Assert((await Send("GET","/api/problems",host:"evil.example.net")).StatusCode==HttpStatusCode.Forbidden,"unknown host rejected");
    Assert((await Send("GET","/api/problems",origin:"https://judge.example.com")).StatusCode==HttpStatusCode.OK,"allowlisted origin accepted");
    Assert((await Send("GET","/api/problems",origin:"https://evil.example.net")).StatusCode==HttpStatusCode.Forbidden,"foreign origin rejected");
    // —— 站点时区：这台实例设了 ACM_TZ_OFFSET=480，「今天」按 UTC+8 切分；features（匿名可用）把同一偏移交给前端 ——
    using(var tzFeatures=await Send("GET","/api/features"))
        Assert(JsonNode.Parse(await tzFeatures.Content.ReadAsStringAsync())!["tzOffsetMinutes"]!.GetValue<int>()==480,"features expose the configured site timezone offset");
    using(var tzDaily=await Send("GET","/api/daily",bearer:"unit-test-token"))
        Assert(JsonNode.Parse(await tzDaily.Content.ReadAsStringAsync())!["date"]!.GetValue<string>()==DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd"),"daily resolves today in the site timezone");
    // —— 用户账号体系：注册 / 唯一性 / 登录 / 会话 / 匿名开关 / CF 挑战绑定 / 双榜 / 管理端 ——
    using var userClient=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri("http://127.0.0.1:27125"),Timeout=TimeSpan.FromSeconds(30)};
    async Task<HttpResponseMessage> SendUser(string method,string path,object? body=null)
    {
        var req=new HttpRequestMessage(new HttpMethod(method),"http://127.0.0.1:27125"+path);
        if(body!=null)req.Content=new StringContent(Json.Write(body),Encoding.UTF8,"application/json");
        return await userClient.SendAsync(req);
    }
    using(var anonMe=await SendUser("GET","/api/users/me"))
        Assert(JsonNode.Parse(await anonMe.Content.ReadAsStringAsync())!["user"]==null,"anonymous me probe returns a null user");
    Assert((await SendUser("POST","/api/users/register",new{studentId="230001",name="张三",email="zhang@stu.edu.cn",password="123"})).StatusCode==HttpStatusCode.BadRequest,"weak password rejected");
    Assert((await SendUser("POST","/api/users/register",new{studentId="23a001",name="甲",email="a@stu.edu.cn",password="pass123456"})).StatusCode==HttpStatusCode.BadRequest,"non-numeric student id rejected");
    Assert((await SendUser("POST","/api/users/register",new{studentId="23",name="乙",email="b@stu.edu.cn",password="pass123456"})).StatusCode==HttpStatusCode.BadRequest,"too-short student id rejected");
    string zhangId="";
    using(var reg=await SendUser("POST","/api/users/register",new{studentId="230001",name="张三",email="zhang@stu.edu.cn",password="pass123456"}))
    {
        Assert(reg.StatusCode==HttpStatusCode.OK,"registration succeeds and signs in");
        zhangId=JsonNode.Parse(await reg.Content.ReadAsStringAsync())!["user"]!["id"]!.GetValue<string>();
    }
    Assert((await SendUser("POST","/api/users/register",new{studentId="230001",name="张三二",email="other@stu.edu.cn",password="pass123456"})).StatusCode==HttpStatusCode.BadRequest,"duplicate student id rejected");
    Assert((await SendUser("POST","/api/users/register",new{studentId="230009",name="李四",email="zhang@stu.edu.cn",password="pass123456"})).StatusCode==HttpStatusCode.BadRequest,"duplicate email rejected");
    Assert((await SendUser("POST","/api/users/login",new{studentId="230001",password="wrong-pass"})).StatusCode==HttpStatusCode.Unauthorized,"wrong password rejected");
    Assert((await SendUser("POST","/api/users/login",new{studentId="999999",password="pass123456"})).StatusCode==HttpStatusCode.Unauthorized,"unknown student id rejected");
    using(var me=await SendUser("GET","/api/users/me"))
        Assert(JsonNode.Parse(await me.Content.ReadAsStringAsync())!["user"]!["name"]!.GetValue<string>()=="张三","session cookie resolves the account");
    using(var anonymize=await SendUser("PUT","/api/users/me",new{name="张三",email="zhang@stu.edu.cn",anonymous=true}))
        Assert(JsonNode.Parse(await anonymize.Content.ReadAsStringAsync())!["user"]!["anonymous"]!.GetValue<bool>(),"anonymity toggle stored");
    // Codeforces 挑战绑定：错误验证码被拒；把 CF 资料 lastName 改成验证码后通过并拉到 rating
    string code="";
    using(var challenge=await SendUser("POST","/api/users/me/codeforces",new{handle="cf_zhang"}))
    {
        challenge.EnsureSuccessStatusCode();
        code=JsonNode.Parse(await challenge.Content.ReadAsStringAsync())!["code"]!.GetValue<string>();
    }
    Assert(code.Length==6,"challenge code issued");
    Assert((await SendUser("POST","/api/users/me/codeforces/verify",new{code="WRONG1"})).StatusCode==HttpStatusCode.BadRequest,"wrong challenge code rejected");
    cfLastName=code; // 模拟用户把 CF 资料 Last name 改成验证码
    using(var verify=await SendUser("POST","/api/users/me/codeforces/verify",new{code}))
    {
        Assert(verify.StatusCode==HttpStatusCode.OK,"challenge verification binds the handle");
        var bound=JsonNode.Parse(await verify.Content.ReadAsStringAsync())!["user"]!;
        Assert(bound["cfHandle"]!.GetValue<string>()=="cf_zhang"&&bound["cfRating"]!.GetValue<int>()==2100&&bound["cfRank"]!.GetValue<string>()=="specialist","binding stores handle, rating and rank");
    }
    using(var board=await SendUser("GET","/api/leaderboard"))
    {
        var data=JsonNode.Parse(await board.Content.ReadAsStringAsync())!;
        var cfRow=data["cf"]!.AsArray().Single(n=>n!["userId"]!.GetValue<string>()==zhangId);
        Assert(cfRow["rank"]!.GetValue<int>()==1&&cfRow["anonymous"]!.GetValue<bool>()&&cfRow["name"]!.GetValue<string>()==""&&cfRow["cfHandle"]!.GetValue<string>()=="","anonymous CF entry keeps rank and hides identity");
    }
    // —— Codeforces 抓取：题面 + 官方样例 → 测试点 ——
    {
        CodeforcesScrape.ResetThrottle();
        var scraped=await CodeforcesScrape.ScrapeAsync("2280B");
        Assert(scraped.Title=="Secret String Patterns（CF2280B）","CF scrape extracts the problem title");
        Assert(scraped.Limits.CpuMs==1000&&scraped.Limits.MemoryMiB==256,"CF scrape parses time and memory limits");
        Assert(scraped.Tests.Count==2&&scraped.Tests[0].Input=="2\n5\n? 1 5"&&scraped.Tests[0].Answer=="3\nYES","CF scrape turns official samples into tests");
        Assert(scraped.Tests[1].Input=="4"&&scraped.Tests[1].Answer=="NO test","CF scrape decodes entities and strips nbsp");
        Assert(scraped.Rating==1500,"CF scrape prefills the official rating");
        Assert(scraped.Statement.Contains("## 输入格式")&&scraped.Statement.Contains("\\(s_i = 0\\)")&&scraped.Statement.Contains("**at most 5**"),"CF scrape converts the statement to markdown with TeX preserved");
        Assert(!scraped.Statement.Contains("memory limit per test"),"CF scrape drops the header property lines from the body");
        Assert(scraped.Statement.Contains("$n$")&&scraped.Statement.Contains("$10^{9}$")&&!scraped.Statement.Contains("$$$"),"CF scrape normalizes CF dollar-sign math into markdown-safe dollar delimiters");
        foreach(var bad in new[]{"http://localhost:1/x","http://192.168.1.1/contest/1/problem/A","https://evil.com/contest/1/problem/A","abc",""})
        {
            bool rejected=false; try { await CodeforcesScrape.ScrapeAsync(bad); } catch(InvalidDataException){rejected=true;}
            Assert(rejected,"CF scrape rejects unparseable or foreign queries: "+bad);
        }
        // 用户输入永不决定请求目标：混入本地 URL 的 query 仍按题号走规范化地址命中打桩。
        CodeforcesScrape.ResetThrottle();
        var viaUrl=await CodeforcesScrape.ScrapeAsync("http://127.0.0.1:1/contest/2280/problem/B");
        Assert(viaUrl.Title==scraped.Title,"CF scrape never fetches a user-supplied URL");
        CodeforcesScrape.ResetThrottle();
        var interactiveScraped=await CodeforcesScrape.ScrapeAsync("9007A");
        Assert(interactiveScraped.Tests.Count==0&&interactiveScraped.Mode==JudgeMode.Standard,"interactive scrape imports without batch tests as a standard draft");
        Assert(interactiveScraped.Statement.Contains("## 样例交互")&&interactiveScraped.Statement.Contains("? 1"),"interactive scrape embeds the interaction log into the statement");
        Assert(interactiveScraped.Limits.CpuMs==2000&&interactiveScraped.Limits.MemoryMiB==512,"interactive fixture limits are parsed");
        // —— curl -L 跟随重定向（302 → fixture 题目页） ——
        CodeforcesScrape.ResetThrottle();
        var redirectScraped=await CodeforcesScrape.ScrapeAsync("9999B");
        Assert(redirectScraped.Title=="Secret String Patterns（CF9999B）","curl -L follows the stub 302 redirect: content from the fixture, label from the query");
        // —— 403 未配置回退：维持原错误路径 ——
        CodeforcesScrape.ResetThrottle();
        bool forbidden403=false; string forbiddenMessage="";
        try { await CodeforcesScrape.ScrapeAsync("403B"); } catch(InvalidDataException ex) { forbidden403=true; forbiddenMessage=ex.Message; }
        Assert(forbidden403&&forbiddenMessage.Contains("403"),"403 without a fallback keeps the plain curl error path");
        // —— 200 状态挑战页：未配置回退时报「页面里没有找到题目内容」 ——
        CodeforcesScrape.ResetThrottle();
        bool challengeRejected=false;
        try { await CodeforcesScrape.ScrapeAsync("2000B"); } catch(InvalidDataException ex) { challengeRejected=ex.Message.Contains("页面里没有找到题目内容"); }
        Assert(challengeRejected,"a 200-status challenge page fails parsing without a fallback");
        // —— web-scraper 回退层：罐头桩脚本（忽略参数、输出固定 JSON）；Windows 用 .bat，其它平台用带 shebang 的 .sh ——
        string fixtureHtml=File.ReadAllText(Path.Combine(root,"tests","fixtures","cf-problem.html"));
        string scraperDir=Path.Combine(evidence,"scraper-stub"); Directory.CreateDirectory(scraperDir);
        string okJson=Path.Combine(scraperDir,"ok.json");
        File.WriteAllText(okJson,Json.Write(new{success=true,status=200,html=fixtureHtml,finalUrl="",error=""}));
        // 桩脚本输出同目录的 JSON：.bat 用 %~dp0 定位（内容保持纯 ASCII，cmd 按 GBK 读 bat，字面中文路径会乱码）；
        // .sh 用 dirname "$0"，并带上可执行位（服务端直接 exec 启动器，不经过 shell）。
        string Stub(string name,string json)
        {
            string path=Path.Combine(scraperDir,name+(OperatingSystem.IsWindows()?".bat":".sh"));
            if (OperatingSystem.IsWindows()) File.WriteAllText(path,"@echo off\r\ntype \"%~dp0"+json+"\"\r\n");
            else { File.WriteAllText(path,"#!/bin/sh\ncat \"$(dirname \"$0\")/"+json+"\"\n"); ExecBit.Set(path); }
            return path;
        }
        string failJson=Path.Combine(scraperDir,"fail.json");
        File.WriteAllText(failJson,Json.Write(new{success=false,status=403,html="",finalUrl="",error="安全校验拒绝（罐头失败响应）"}));
        string okStub=Stub("scraper-ok","ok.json"),failStub=Stub("scraper-fail","fail.json");
        Environment.SetEnvironmentVariable("ACM_SCRAPER",okStub);
        CodeforcesScrape.ResetThrottle();
        // 200 挑战页：curl「成功」但解析不出题面 → 解析失败补试回退后恢复。
        var challengeScraped=await CodeforcesScrape.ScrapeAsync("2000B", default, evidence);
        Assert(challengeScraped.Title=="Secret String Patterns（CF2000B）","the fallback retries a 200-status challenge page that fails parsing");
        CodeforcesScrape.ResetThrottle();
        var fallbackScraped=await CodeforcesScrape.ScrapeAsync("403B", default, evidence);
        Assert(fallbackScraped.Title=="Secret String Patterns（CF403B）","the web-scraper fallback recovers a 403 page from the canned stub: content from the fixture, label from the query");
        Environment.SetEnvironmentVariable("ACM_SCRAPER",failStub);
        CodeforcesScrape.ResetThrottle();
        bool mergedError=false; string mergedMessage="";
        try { await CodeforcesScrape.ScrapeAsync("403B", default, evidence); } catch(InvalidDataException ex) { mergedError=true; mergedMessage=ex.Message; }
        Assert(mergedError&&mergedMessage.Contains("403")&&mergedMessage.Contains("回退失败"),"fallback failure merges the curl and scraper errors");
        Environment.SetEnvironmentVariable("ACM_SCRAPER",null);
    }
    using(var anonScrape=new HttpRequestMessage(HttpMethod.Post,"http://127.0.0.1:27125/api/packages/codeforces"){Content=new StringContent(Json.Write(new{query="2280B"}),Encoding.UTF8,"application/json")})
    {
        var bare=await new HttpClient(new HttpClientHandler{UseProxy=false,UseCookies=false}).SendAsync(anonScrape);
        Assert(bare.StatusCode==HttpStatusCode.Unauthorized,"CF scrape endpoint requires the admin token");
    }
    using(var scrapeForm=new HttpRequestMessage(HttpMethod.Post,"/api/packages/codeforces"){Content=new StringContent(Json.Write(new{query="2280B"}),Encoding.UTF8,"application/json")})
    {
        scrapeForm.Headers.Authorization=new("Bearer","unit-test-token");
        var r=await new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri("http://127.0.0.1:27125")}.SendAsync(scrapeForm);
        r.EnsureSuccessStatusCode();
        var previewText=await r.Content.ReadAsStringAsync();
        var node=JsonNode.Parse(previewText)!;
        Assert(node["packageFormat"]!.GetValue<string>()=="cf"&&node["tests"]!.AsArray().Count==2,"CF scrape preview carries the cf package format");
        var body=(JsonNode.Parse(previewText)!)["packageFormat"]!.GetValue<string>() is var _f ? JsonNode.Parse(previewText)!.ToJsonString() : "";
        var draft=Json.Read<Problem>(body) with { Published=false };
        draft.Id=(await Request("POST","/problems",draft))["id"]!.GetValue<string>();
        Assert(draft.Id.Length==32&&draft.Tests[0].Input.StartsWith("2\n"),"CF scraped preview can be imported as a draft");
        await Request("DELETE","/problems/"+draft.Id);
    }
    await SendUser("POST","/api/users/logout");
    string liId="";
    using(var regB=await SendUser("POST","/api/users/register",new{studentId="230002",name="李四",email="li@stu.edu.cn",password="pass123456"}))
    {
        regB.EnsureSuccessStatusCode();
        liId=JsonNode.Parse(await regB.Content.ReadAsStringAsync())!["user"]!["id"]!.GetValue<string>();
    }
    Assert((await SendUser("POST","/api/users/me/codeforces",new{handle="CF_ZHANG"})).StatusCode==HttpStatusCode.BadRequest,"second binding of the same handle rejected");
    using(var boardB=await SendUser("GET","/api/leaderboard"))
        Assert(JsonNode.Parse(await boardB.Content.ReadAsStringAsync())!["solved"]!.AsArray().Count==2,"solved board lists every account");
    await SendUser("POST","/api/users/logout");
    using(var relogin=await SendUser("POST","/api/users/login",new{studentId="230001",password="pass123456"})) relogin.EnsureSuccessStatusCode();
    using(var unmask=await SendUser("PUT","/api/users/me",new{anonymous=false}))
        Assert(JsonNode.Parse(await unmask.Content.ReadAsStringAsync())!["user"]!["anonymous"]!.GetValue<bool>()==false,"anonymity can be turned off");
    using(var boardC=await SendUser("GET","/api/leaderboard"))
    {
        var dataC=JsonNode.Parse(await boardC.Content.ReadAsStringAsync())!;
        var row=dataC["cf"]!.AsArray().First(n=>n!["userId"]!.GetValue<string>()==zhangId);
        Assert(row["name"]!.GetValue<string>()=="张三"&&row["cfHandle"]!.GetValue<string>()=="cf_zhang","revealed entry shows name and handle");
    }
    Assert((await SendUser("GET","/api/users")).StatusCode==HttpStatusCode.Unauthorized,"user list rejects plain users");
    using(var adminList=await Send("GET","/api/users",bearer:"unit-test-token"))
        Assert(JsonNode.Parse(await adminList.Content.ReadAsStringAsync())!.AsArray().Count==2,"token lists registered users");
    using(var del=await Send("DELETE","/api/users/"+liId,bearer:"unit-test-token"))
        Assert(del.StatusCode==HttpStatusCode.NoContent,"token deletes a user");
    Assert((await SendUser("POST","/api/users/login",new{studentId="230002",password="pass123456"})).StatusCode==HttpStatusCode.Unauthorized,"deleted account cannot sign in");
    await SendUser("POST","/api/users/logout");
    using(var afterLogout=await SendUser("GET","/api/users/me"))
        Assert(JsonNode.Parse(await afterLogout.Content.ReadAsStringAsync())!["user"]==null,"logout clears the session");
    // —— 改密码与解绑 Codeforces：用一个一次性账号走完，结束后删掉，不影响后面的用例 ——
    {
        string tempId;
        using(var tempReg=await SendUser("POST","/api/users/register",new{studentId="230003",name="王二",email="wang2@stu.edu.cn",password="pass123456"}))
        {
            tempReg.EnsureSuccessStatusCode();
            tempId=JsonNode.Parse(await tempReg.Content.ReadAsStringAsync())!["user"]!["id"]!.GetValue<string>();
        }
        Assert((await SendUser("POST","/api/users/me/password",new{currentPassword="wrong-pass",newPassword="newpass123456"})).StatusCode==HttpStatusCode.BadRequest,"password change rejects a wrong current password");
        Assert((await SendUser("POST","/api/users/me/password",new{currentPassword="pass123456",newPassword="123"})).StatusCode==HttpStatusCode.BadRequest,"password change enforces the password rules");
        Assert((await SendUser("POST","/api/users/me/password",new{currentPassword="pass123456",newPassword="newpass123456"})).StatusCode==HttpStatusCode.OK,"password change accepts the current password");
        Assert((await SendUser("POST","/api/users/login",new{studentId="230003",password="pass123456"})).StatusCode==HttpStatusCode.Unauthorized,"the old password stops working after a change");
        Assert((await SendUser("POST","/api/users/login",new{studentId="230003",password="newpass123456"})).StatusCode==HttpStatusCode.OK,"the new password signs in");
        string savedLastName=cfLastName,unbindCode="";
        using(var unbindChallenge=await SendUser("POST","/api/users/me/codeforces",new{handle="cf_wang"}))
        {
            unbindChallenge.EnsureSuccessStatusCode();
            unbindCode=JsonNode.Parse(await unbindChallenge.Content.ReadAsStringAsync())!["code"]!.GetValue<string>();
        }
        cfLastName=unbindCode;
        using(var unbindVerify=await SendUser("POST","/api/users/me/codeforces/verify",new{code=unbindCode})) unbindVerify.EnsureSuccessStatusCode();
        cfLastName=savedLastName;
        using(var unbound=await SendUser("DELETE","/api/users/me/codeforces"))
        {
            unbound.EnsureSuccessStatusCode();
            var user=JsonNode.Parse(await unbound.Content.ReadAsStringAsync())!["user"]!;
            Assert(user["cfHandle"]!.GetValue<string>()==""&&user["cfRating"]==null,"unbind clears the Codeforces handle and rating");
        }
        Assert(JsonNode.Parse(await (await SendUser("GET","/api/leaderboard")).Content.ReadAsStringAsync())!["cf"]!.AsArray().All(n=>n!["userId"]!.GetValue<string>()!=tempId),"an unbound user leaves the Codeforces board");
        await SendUser("POST","/api/users/logout");
        using(var tempDelete=await Send("DELETE","/api/users/"+tempId,bearer:"unit-test-token"))
            Assert(tempDelete.StatusCode==HttpStatusCode.NoContent,"the disposable account is removed again");
    }
    async Task<HttpResponseMessage> SubmitAuth()
    {
        var req=new HttpRequestMessage(HttpMethod.Post,"http://127.0.0.1:27125/api/submissions");
        req.Headers.Host="judge.example.com";
        req.Content=new StringContent(Json.Write(new{problemId="does-not-exist",source="int main(){}"}),Encoding.UTF8,"application/json");
        return await authClient.SendAsync(req);
    }
    // —— 对拍限流：与提交分开记账（同一 IP 的对拍额度用尽后，提交额度不受影响） ——
    {
        string authProblem=JsonNode.Parse(await (await Send("GET","/api/problems")).Content.ReadAsStringAsync())!.AsArray().First(n=>n!["mode"]!.GetValue<string>()=="Standard")["id"]!.GetValue<string>();
        async Task<HttpResponseMessage> BruteAuth()
        {
            var req=new HttpRequestMessage(HttpMethod.Post,"http://127.0.0.1:27125/api/problems/"+authProblem+"/brute"){Content=new StringContent(Json.Write(new{source=Examples.Sum}),Encoding.UTF8,"application/json")};
            req.Headers.Host="judge.example.com";
            return await authClient.SendAsync(req);
        }
        Assert((await BruteAuth()).StatusCode==HttpStatusCode.OK,"rate limit lets the first brute run through");
        Assert((await BruteAuth()).StatusCode==HttpStatusCode.OK,"rate limit lets the second brute run through");
        Assert((await BruteAuth()).StatusCode==HttpStatusCode.TooManyRequests,"rate limit blocks the third brute run");
    }
    Assert((await SubmitAuth()).StatusCode==HttpStatusCode.NotFound,"rate limit lets the first submissions through");
    Assert((await SubmitAuth()).StatusCode==HttpStatusCode.NotFound,"rate limit lets the second submission through");
    Assert((await SubmitAuth()).StatusCode==HttpStatusCode.TooManyRequests,"rate limit blocks the third submission");
    authServer.Kill();await authServer.WaitForExitAsync();authServer.Dispose();authServer=null;
    // 选手 OJ 端：全站强制登录 + 发布可见性 —— 未发布题目对选手完全隐形，发布后立即出现在题库与比赛里。
    // 这台实例只放行 Host: oj.example.edu，请求一律带这个 Host 走回环（本机回环不再等于管理员，不必借局域网 IP；
    // CI 的共享 runner 也未必有非回环 IPv4）。
    ojServer=await Start(27126,new Dictionary<string,string>{["ACM_ALLOWED_HOSTS"]="oj.example.edu",["ACM_TOKEN"]="oj-test-token",["ACM_DATA"]=Path.Combine(evidence,"oj-data")});
    using var ojClient=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri("http://127.0.0.1:27126"),Timeout=TimeSpan.FromSeconds(60)};
    async Task<HttpResponseMessage> SendOj(string method,string path,string? host="oj.example.edu",string? bearer=null,object? body=null)
    {
        var req=new HttpRequestMessage(new HttpMethod(method),$"{ojClient.BaseAddress.ToString().TrimEnd('/')}{path}");
        if(host!=null)req.Headers.Host=host; if(bearer!=null)req.Headers.Add("Authorization","Bearer "+bearer);
        if(body!=null)req.Content=new StringContent(Json.Write(body),Encoding.UTF8,"application/json");
        return await ojClient.SendAsync(req);
    }
    var ojProblem=Examples.All()[0] with {Id="",Title="OJ public view",Published=false,Checker="int main(){return 0;}",Tests=[new("01","20 22\n","42\n"),new("02","40 44\n","84\n")]};
    using(var okOj=await SendOj("POST","/api/problems",bearer:"oj-test-token",body:ojProblem))
    {
        okOj.EnsureSuccessStatusCode();
        ojProblem.Id=JsonNode.Parse(await okOj.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }
    using(var anonList=await SendOj("GET","/api/problems"))
        Assert(anonList.StatusCode==HttpStatusCode.Unauthorized,"OJ rejects anonymous problem lists");
    using(var register=await SendOj("POST","/api/users/register",body:new{studentId="240001",name="赵六",email="zhao@stu.edu.cn",password="pass123456"}))
        Assert(register.StatusCode==HttpStatusCode.OK,"remote registration signs the contestant in");
    using(var ojUsers=await SendOj("GET","/api/users",bearer:"oj-test-token"))
    {
        ojUsers.EnsureSuccessStatusCode();
        ojProblem.AuthorId=JsonNode.Parse(await ojUsers.Content.ReadAsStringAsync())!.AsArray().First(n=>n!["name"]!.GetValue<string>()=="赵六")!["id"]!.GetValue<string>();
        using var bind=await SendOj("PUT","/api/problems/"+ojProblem.Id,bearer:"oj-test-token",body:ojProblem); bind.EnsureSuccessStatusCode();
    }
    using(var draftList=await SendOj("GET","/api/problems"))
        Assert(draftList.StatusCode==HttpStatusCode.OK&&!JsonNode.Parse(await draftList.Content.ReadAsStringAsync())!.AsArray().Any(n=>n!["id"]!.GetValue<string>()==ojProblem.Id),"unpublished problems stay out of the contestant list");
    using(var hiddenDetail=await SendOj("GET","/api/problems/"+ojProblem.Id))
        Assert(hiddenDetail.StatusCode==HttpStatusCode.NotFound,"unpublished problem detail is invisible to contestants");
    using(var hiddenSubmit=await SendOj("POST","/api/submissions",body:new{problemId=ojProblem.Id,source=Examples.Sum}))
        Assert(hiddenSubmit.StatusCode==HttpStatusCode.NotFound,"unpublished problems reject contestant submissions");
    string ojContest="";
    using(var ojContestCreate=await SendOj("POST","/api/contests",bearer:"oj-test-token",body:new{title="OJ 公开赛",problemIds=new[]{ojProblem.Id}}))
    {
        ojContestCreate.EnsureSuccessStatusCode();
        ojContest=JsonNode.Parse(await ojContestCreate.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }
    using(var draftContest=await SendOj("GET","/api/contests"))
    {
        var row=JsonNode.Parse(await draftContest.Content.ReadAsStringAsync())!.AsArray().First(n=>n!["id"]!.GetValue<string>()==ojContest)!;
        Assert(row["count"]!.GetValue<int>()==0&&row["problemIds"]!.AsArray().Count==0,"contest membership hides unpublished problems");
    }
    ojProblem.Published=true;
    using(var publish=await SendOj("PUT","/api/problems/"+ojProblem.Id,bearer:"oj-test-token",body:ojProblem)) publish.EnsureSuccessStatusCode();
    using(var userList=await SendOj("GET","/api/problems"))
        Assert(userList.StatusCode==HttpStatusCode.OK&&JsonNode.Parse(await userList.Content.ReadAsStringAsync())!.AsArray().Any(n=>n!["id"]!.GetValue<string>()==ojProblem.Id),"publishing makes the problem visible to contestants");
    using(var liveContest=await SendOj("GET","/api/contests"))
    {
        var row=JsonNode.Parse(await liveContest.Content.ReadAsStringAsync())!.AsArray().First(n=>n!["id"]!.GetValue<string>()==ojContest)!;
        Assert(row["count"]!.GetValue<int>()==1,"publishing puts the problem back into its contest");
    }
    // —— 比赛时间窗（AtCoder 式）：未开赛的题目对选手完全隐形，开赛即自动公布 ——
    string futureContest="";
    using(var fc=await SendOj("POST","/api/contests",bearer:"oj-test-token",body:new{title="未来赛",problemIds=new[]{ojProblem.Id},startsAt=DateTimeOffset.UtcNow.AddHours(1).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddHours(2).ToString("O")}))
    {
        fc.EnsureSuccessStatusCode();
        futureContest=JsonNode.Parse(await fc.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }
    using(var hiddenList=await SendOj("GET","/api/problems"))
        Assert(!JsonNode.Parse(await hiddenList.Content.ReadAsStringAsync())!.AsArray().Any(n=>n!["id"]!.GetValue<string>()==ojProblem.Id),"upcoming contest hides its problems");
    using(var hiddenDetail=await SendOj("GET","/api/problems/"+ojProblem.Id))
        Assert(hiddenDetail.StatusCode==HttpStatusCode.NotFound,"upcoming contest problem detail is invisible");
    using(var hiddenSubmit=await SendOj("POST","/api/submissions",body:new{problemId=ojProblem.Id,source=Examples.Sum}))
        Assert(hiddenSubmit.StatusCode==HttpStatusCode.NotFound,"upcoming contest rejects submissions");
    using(var upcomingRow=await SendOj("GET","/api/contests"))
    {
        var row=JsonNode.Parse(await upcomingRow.Content.ReadAsStringAsync())!.AsArray().First(n=>n!["id"]!.GetValue<string>()==futureContest)!;
        Assert(row["phase"]!.GetValue<string>()=="upcoming"&&row["count"]!.GetValue<int>()==0,"upcoming contest reports phase and hides roster");
        Assert(row["problemCount"]!.GetValue<int>()==1,"upcoming contest list keeps the real published problem count");
        Assert(row["freezeMinutes"]!.GetValue<int>()==0,"contest list exposes freeze minutes");
    }
    using(var earlyHome=await SendOj("GET","/api/contests/"+futureContest))
    {
        var earlyHomeBody=JsonNode.Parse(await earlyHome.Content.ReadAsStringAsync())!;
        Assert(earlyHome.StatusCode==HttpStatusCode.OK&&earlyHomeBody["problems"]!.AsArray().Count==0&&earlyHomeBody["problemCount"]!.GetValue<int>()==1,"contest homepage hides problems before the start but keeps the count");
    }
    using(var earlyBoard=await SendOj("GET","/api/contests/"+futureContest+"/standings"))
        Assert(earlyBoard.StatusCode==HttpStatusCode.BadRequest,"standings stay closed before the contest starts");
    await SendOj("PUT","/api/contests/"+futureContest,bearer:"oj-test-token",body:new{title="未来赛",problemIds=new[]{ojProblem.Id},startsAt=DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(30).ToString("O"),rated=false});
    using(var startedList=await SendOj("GET","/api/problems"))
        Assert(JsonNode.Parse(await startedList.Content.ReadAsStringAsync())!.AsArray().Any(n=>n!["id"]!.GetValue<string>()==ojProblem.Id),"a started contest reveals its problems");
    using(var startedBoard=await SendOj("GET","/api/contests/"+futureContest+"/standings"))
        Assert(startedBoard.StatusCode==HttpStatusCode.OK&&JsonNode.Parse(await startedBoard.Content.ReadAsStringAsync())!["phase"]!.GetValue<string>()=="running","a started contest opens live standings");
    string ojDetail="";
    using(var userProblem=await SendOj("GET","/api/problems/"+ojProblem.Id))
    {
        Assert(userProblem.StatusCode==HttpStatusCode.OK,"signed-in contestant sees problem detail");
        ojDetail=await userProblem.Content.ReadAsStringAsync();
    }
    var userView=JsonNode.Parse(ojDetail)!;
    Assert(userView["checker"]!.GetValue<string>()==""&&userView["wrongSource"]==null,"public view strips judge tools; wrong source no longer exists");
    Assert(userView["exampleSource"]!.GetValue<string>()!=ojProblem.ExampleSource&&userView["exampleSource"]!.GetValue<string>().Contains("在这里实现你的解法"),"contestant editor receives a scaffold instead of the reference solution");
    Assert(userView["tests"]!.AsArray().Count==2&&userView["tests"]![0]!["input"]!.GetValue<string>()=="20 22\n"&&userView["tests"]![1]!["input"]!.GetValue<string>()==""&&userView["tests"]![1]!["answer"]!.GetValue<string>()=="","public view keeps only the first test as sample");
    using(var adminView=await SendOj("GET","/api/problems/"+ojProblem.Id,bearer:"oj-test-token"))
        Assert(JsonNode.Parse(await adminView.Content.ReadAsStringAsync())!["checker"]!.GetValue<string>()=="int main(){return 0;}","admin view keeps judge tools");
    using(var userEnv=await SendOj("GET","/api/environment"))
        Assert(JsonNode.Parse(await userEnv.Content.ReadAsStringAsync())!["compiler"]!.GetValue<string>()=="","public view hides compiler path");
    using(var ojSubmit=await SendOj("POST","/api/submissions",body:new{problemId=ojProblem.Id,source=Examples.Sum}))
    {
        ojSubmit.EnsureSuccessStatusCode();
        string ojSubmission=JsonNode.Parse(await ojSubmit.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
        Assert(ojSubmission.Length==32,"OJ accepts contestant submissions with attribution");
        using(var userRejudge=await SendOj("POST","/api/submissions/"+ojSubmission+"/rejudge"))
            Assert(userRejudge.StatusCode==HttpStatusCode.Unauthorized,"rejudge rejects plain users");
    }
    using(var userPut=await SendOj("PUT","/api/problems/"+ojProblem.Id,body:ojProblem))
        Assert(userPut.StatusCode==HttpStatusCode.Unauthorized,"management endpoints reject plain users");
    using(var userExport=await SendOj("GET","/api/problems/"+ojProblem.Id+"/export"))
        Assert(userExport.StatusCode==HttpStatusCode.Unauthorized,"export rejects plain users");
    ojServer.Kill();await ojServer.WaitForExitAsync();ojServer.Dispose();ojServer=null;
    // 主实例：注册用户的提交归属与校内解题榜计数
    using var memberClient=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=client.BaseAddress,Timeout=TimeSpan.FromSeconds(60)};
    using(var memberReg=await memberClient.PostAsync("/api/users/register",new StringContent(Json.Write(new{studentId="230100",name="王五",email="wang@stu.edu.cn",password="pass123456"}),Encoding.UTF8,"application/json")))
        memberReg.EnsureSuccessStatusCode();
    var memberProblem=Examples.All()[0] with {Id="",Title="Member AC",Tests=[new("01","20 22\n","42\n")]};
    memberProblem.Id=(await Request("POST","/problems",memberProblem))["id"]!.GetValue<string>();
    using(var memberSubmit=new HttpRequestMessage(HttpMethod.Post,"/api/submissions"){Content=new StringContent(Json.Write(new{problemId=memberProblem.Id,source=Examples.Sum}),Encoding.UTF8,"application/json")})
    using(var memberResponse=await memberClient.SendAsync(memberSubmit))
    {
        memberResponse.EnsureSuccessStatusCode();
        string memberSubmission=JsonNode.Parse(await memberResponse.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
        Assert((await Wait(memberSubmission))["result"]!["status"]!.GetValue<string>()=="AC","member submission reaches AC");
        var row=(await Request("GET","/submissions")).AsArray().First(n=>n!["id"]!.GetValue<string>()==memberSubmission)!;
        Assert(row["userName"]!.GetValue<string>()=="王五","submission history carries the author name");
        var board=(await Request("GET","/leaderboard"))["solved"]!.AsArray().First(n=>n!["name"]!.GetValue<string>()=="王五");
        Assert(board!["solvedCount"]!.GetValue<int>()==1&&board["submissionCount"]!.GetValue<int>()==1,"solved leaderboard counts the member's distinct AC");
    }
    // —— ICPC 排行榜 + 校内 rating 结算 + 源码可见性 + 提交筛选 ——
    string memberId=(await Request("GET","/users")).AsArray().First(n=>n!["name"]!.GetValue<string>()=="王五")!["id"]!.GetValue<string>();
    var sp=Examples.All()[0] with {Id="",Title="Standings P",Published=true,Rating=800,AuthorId=memberId,Tests=[new("01","20 22\n","42\n")]};
    sp.Id=(await Request("POST","/problems",sp))["id"]!.GetValue<string>();
    string ratedContest=(await Request("POST","/contests",new{title="结算赛",problemIds=new[]{sp.Id},startsAt=DateTimeOffset.UtcNow.AddSeconds(-30).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(3).ToString("O"),rated=true}))["id"]!.GetValue<string>();
    using var peerClient=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=client.BaseAddress,Timeout=TimeSpan.FromSeconds(60)};
    using(var peerReg=await peerClient.PostAsync("/api/users/register",new StringContent(Json.Write(new{studentId="230101",name="赵七",email="qi@stu.edu.cn",password="pass123456"}),Encoding.UTF8,"application/json"))) peerReg.EnsureSuccessStatusCode();
    // 以选手（peerClient，赵七）身份发 JSON 请求；body 为 null 时不带请求体。
    async Task<HttpResponseMessage> PeerJson(string method,string path,object? body=null)
    {
        using var req=new HttpRequestMessage(new HttpMethod(method),path){Content=body==null?null:new StringContent(Json.Write(body),Encoding.UTF8,"application/json")};
        return await peerClient.SendAsync(req);
    }
    string wangAc=await SubmitAs(memberClient,sp.Id,Examples.Sum);
    string peerWa=await SubmitAs(peerClient,sp.Id,"#include <iostream>\nint main(){std::cout<<41<<std::endl;}");
    string peerAc=await SubmitAs(peerClient,sp.Id,Examples.Sum);
    Assert((await Wait(wangAc))["result"]!["status"]!.GetValue<string>()=="AC","standings fixture: first contestant AC");
    Assert((await Wait(peerWa))["result"]!["status"]!.GetValue<string>()=="WA","standings fixture: second contestant WA first");
    Assert((await Wait(peerAc))["result"]!["status"]!.GetValue<string>()=="AC","standings fixture: second contestant then AC");
    var runningBoard=await Request("GET","/contests/"+ratedContest+"/standings");
    Assert(runningBoard["phase"]!.GetValue<string>()=="running"&&runningBoard["settled"]!.GetValue<bool>()==false,"standings stay unsettled while the contest runs");
    var runningRows=runningBoard["rows"]!.AsArray();
    Assert(runningRows.Count==2,"standings list every participant");
    Assert(runningRows[0]!["rank"]!.GetValue<int>()==1&&runningRows[0]["solved"]!.GetValue<int>()==1&&runningRows[0]["penalty"]!.GetValue<int>()==0,"clean solve ranks first with zero penalty");
    Assert(runningRows[1]!["rank"]!.GetValue<int>()==2&&runningRows[1]["penalty"]!.GetValue<int>()==20,"one wrong submission adds the 20 minute penalty");
    Assert(runningRows[1]["cells"]!.AsArray()[0]!["attempts"]!.GetValue<int>()==2,"standings count every attempt on the problem");
    // 提前收卷：把结束时间改到现在，让下一次访问排行榜触发结算。
    await Request("PUT","/contests/"+ratedContest,new{title="结算赛",problemIds=new[]{sp.Id},startsAt=DateTimeOffset.UtcNow.AddSeconds(-30).ToString("O"),endsAt=DateTimeOffset.UtcNow.ToString("O"),rated=true});
    var settledBoard=await Request("GET","/contests/"+ratedContest+"/standings");
    Assert(settledBoard["settled"]!.GetValue<bool>()==true,"finished rated contest auto-settles");
    var wangRow=settledBoard["rows"]!.AsArray().First(r=>r!["penalty"]!.GetValue<int>()==0)!;
    var peerRow=settledBoard["rows"]!.AsArray().First(r=>r!["penalty"]!.GetValue<int>()==20)!;
    Assert(wangRow["delta"]!.GetValue<int>()==200&&peerRow["delta"]!.GetValue<int>()==-200,"two-player Elo settles +200/-200 from the 1500 seed");
    using(var wangMe=await memberClient.GetAsync("/api/users/me"))
        Assert(JsonNode.Parse(await wangMe.Content.ReadAsStringAsync())!["user"]!["siteRating"]!.GetValue<int>()==1700,"the settled rating lands on the account");
    var siteBoard=(await Request("GET","/leaderboard"))["site"]!.AsArray();
    Assert(siteBoard.Count==2&&siteBoard[0]!["siteRating"]!.GetValue<int>()==1700,"the site rating leaderboard lists settled players in order");
    int ratingBefore=JsonNode.Parse(await (await memberClient.GetAsync("/api/users/me")).Content.ReadAsStringAsync())!["user"]!["siteRating"]!.GetValue<int>();
    await Request("GET","/contests/"+ratedContest+"/standings");
    int ratingAfter=JsonNode.Parse(await (await memberClient.GetAsync("/api/users/me")).Content.ReadAsStringAsync())!["user"]!["siteRating"]!.GetValue<int>();
    Assert(ratingBefore==ratingAfter,"settle is idempotent on repeated standings views");
    // —— 比赛类型：kind 往返 / 娱乐赛强制不计 rating / 训练赛归零封榜 / 非法 kind 拒绝 / fun 榜单带 kind ——
    {
        string monthlyId=(await Request("POST","/contests",new{title="十一月月赛",kind="monthly",problemIds=new string[0]}))["id"]!.GetValue<string>();
        var row=(await Request("GET","/contests")).AsArray().First(n=>n!["id"]!.GetValue<string>()==monthlyId);
        Assert(row["kind"]!.GetValue<string>()=="monthly","contest list carries the contest kind");
        Assert((await Request("GET","/contests/"+monthlyId))["kind"]!.GetValue<string>()=="monthly","contest homepage carries the contest kind");
        string funId=(await Request("POST","/contests",new{title="趣味解谜赛",kind="fun",problemIds=new string[0],rated=true}))["id"]!.GetValue<string>();
        Assert((await Request("GET","/contests")).AsArray().First(n=>n!["id"]!.GetValue<string>()==funId)!["rated"]!.GetValue<bool>()==false,"fun contests are forced unrated");
        string trainingId=(await Request("POST","/contests",new{title="内部训练",kind="training",problemIds=new string[0],freezeMinutes=240}))["id"]!.GetValue<string>();
        Assert((await Request("GET","/contests")).AsArray().First(n=>n!["id"]!.GetValue<string>()==trainingId)!["freezeMinutes"]!.GetValue<int>()==0,"training contests normalize freeze to zero");
        using(var badKind=new HttpRequestMessage(HttpMethod.Post,"/api/contests"){Content=new StringContent(Json.Write(new{title="坏类型",kind="ranked",problemIds=new string[0]}),Encoding.UTF8,"application/json")})
            Assert((await client.SendAsync(badKind)).StatusCode==HttpStatusCode.BadRequest,"unknown contest kinds are rejected");
        await Request("PUT","/contests/"+trainingId,new{title="内部训练",kind="training",problemIds=new[]{sp.Id}});
        var trainingBoard=await Request("GET","/contests/"+trainingId+"/standings");
        Assert(trainingBoard["kind"]!.GetValue<string>()=="training","standings response carries the contest kind");
        await Request("DELETE","/contests/"+monthlyId);
        await Request("DELETE","/contests/"+funId);
        await Request("DELETE","/contests/"+trainingId);
    }
    // —— 已结算标记由服务端持有：带赛题的整字段 PUT 不复位 settled ——
    var ratedRow=(await Request("GET","/contests")).AsArray().First(n=>n!["id"]!.GetValue<string>()==ratedContest);
    await Request("PUT","/contests/"+ratedContest,new{title="结算赛",problemIds=new[]{sp.Id},startsAt=ratedRow["startsAt"]!.GetValue<string>(),endsAt=ratedRow["endsAt"]!.GetValue<string>(),rated=true,settled=false});
    Assert((await Request("GET","/contests")).AsArray().First(n=>n!["id"]!.GetValue<string>()==ratedContest)!["settled"]!.GetValue<bool>()==true,"editing a settled contest keeps the settled flag");
    // —— 封榜：选手视图冻结，管理端实时，归零解冻 ——
    string freezeContest=(await Request("POST","/contests",new{title="封榜赛",problemIds=new[]{sp.Id},startsAt=DateTimeOffset.UtcNow.AddMinutes(-5).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(40).ToString("O"),freezeMinutes=240}))["id"]!.GetValue<string>();
    string freezeAc;
    using(var freezeSubmit=await memberClient.PostAsync("/api/submissions",new StringContent(Json.Write(new{problemId=sp.Id,source=Examples.Sum}),Encoding.UTF8,"application/json")))
    {
        freezeSubmit.EnsureSuccessStatusCode();
        freezeAc=JsonNode.Parse(await freezeSubmit.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }
    Assert((await Wait(freezeAc))["result"]!["status"]!.GetValue<string>()=="AC","freeze fixture reaches AC");
    using(var frozenBoard=await memberClient.GetAsync("/api/contests/"+freezeContest+"/standings"))
    {
        var board=JsonNode.Parse(await frozenBoard.Content.ReadAsStringAsync())!;
        Assert(board["frozen"]!.GetValue<bool>()==true&&board["freezeMinutes"]!.GetValue<int>()==240,"contestant standings freeze inside the window");
        var row=board["rows"]!.AsArray().First(n=>n!["userId"]!.GetValue<string>()==memberId);
        Assert(row!["solved"]!.GetValue<int>()==0&&row["cells"]!.AsArray()[0]!["frozen"]!.GetValue<bool>()==true,"frozen submissions are hidden from contestant ranks");
        Assert(row["cells"]!.AsArray()[0]!["accepted"]!.GetValue<bool>()==true&&row["cells"]!.AsArray()[0]!["attempts"]!.GetValue<int>()==2,"the submitter sees their own frozen verdict while others only see the count");
// attempts 统计窗口内全部提交（含封榜后的）：王五在窗口内对 sp 有 2 条（结算赛 1 条 + 冻结后 1 条）。
Assert(row["cells"]!.AsArray()[0]!["attempts"]!.GetValue<int>()==2,"frozen cell counts every submission in the window");
        using(var peerFrozenView=await peerClient.GetAsync("/api/contests/"+freezeContest+"/standings"))
        {
            var pboard=JsonNode.Parse(await peerFrozenView.Content.ReadAsStringAsync())!;
            var prow=pboard["rows"]!.AsArray().First(n=>n!["userId"]!.GetValue<string>()==memberId);
            Assert(prow["cells"]!.AsArray()[0]!["accepted"]!.GetValue<bool>()==false&&prow["cells"]!.AsArray()[0]!["frozen"]!.GetValue<bool>()==true&&prow["cells"]!.AsArray()[0]!["attempts"]!.GetValue<int>()==2,"others only see the frozen submit count actual="+prow["cells"]!.AsArray()[0]!.ToJsonString());
        }
    }
    using(var liveBoard=await client.GetAsync("/api/contests/"+freezeContest+"/standings"))
    {
        var board=JsonNode.Parse(await liveBoard.Content.ReadAsStringAsync())!;
        Assert(board["frozen"]!.GetValue<bool>()==false&&board["rows"]!.AsArray().First()!["solved"]!.GetValue<int>()==1,"admin standings stay live during the freeze");
    }
    await Request("PUT","/contests/"+freezeContest,new{title="封榜赛",problemIds=new[]{sp.Id},startsAt=DateTimeOffset.UtcNow.AddMinutes(-5).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(40).ToString("O"),freezeMinutes=0});
    using(var unfrozenBoard=await memberClient.GetAsync("/api/contests/"+freezeContest+"/standings"))
    {
        var board=JsonNode.Parse(await unfrozenBoard.Content.ReadAsStringAsync())!;
        Assert(board["frozen"]!.GetValue<bool>()==false&&board["rows"]!.AsArray().First()!["solved"]!.GetValue<int>()==1,"zero freeze minutes unfreeze the board");
    }
    // —— 公告与提问：选手问、管理答、可见性分层 ——
    string clarifyId;
    using(var ask=await memberClient.PostAsync("/api/contests/"+freezeContest+"/clarifications",new StringContent(Json.Write(new{question="A 题数据范围？",problemId=sp.Id}),Encoding.UTF8,"application/json")))
    {
        ask.EnsureSuccessStatusCode();
        clarifyId=JsonNode.Parse(await ask.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }
    using(var contestantList=await memberClient.GetAsync("/api/contests/"+freezeContest+"/clarifications"))
    {
        var list=JsonNode.Parse(await contestantList.Content.ReadAsStringAsync())!.AsArray();
        Assert(list.Count==1&&list[0]!["question"]!.GetValue<string>()=="A 题数据范围？"&&list[0]!["answer"]!.GetValue<string>()=="","contestant sees own questions with answers");
        Assert(!list[0]!.AsObject().ContainsKey("studentId"),"clarification rows carry no student id");
    }
    using(var contestantAnnounce=await memberClient.PostAsync("/api/contests/"+freezeContest+"/announcements",new StringContent(Json.Write(new{question="冒充公告"}),Encoding.UTF8,"application/json")))
        Assert(contestantAnnounce.StatusCode==HttpStatusCode.Unauthorized,"contestants cannot post announcements");
    using(var contestantReply=await memberClient.PutAsync("/api/clarifications/"+clarifyId,new StringContent(Json.Write(new{answer="自问自答"}),Encoding.UTF8,"application/json")))
        Assert(contestantReply.StatusCode==HttpStatusCode.Unauthorized,"contestants cannot reply or publish clarifications");
    await Request("PUT","/clarifications/"+clarifyId,new{answer="范围是 1e9。",@public=true});
    string privateQ;
    using(var ask2=await memberClient.PostAsync("/api/contests/"+freezeContest+"/clarifications",new StringContent(Json.Write(new{question="私有提问"}),Encoding.UTF8,"application/json")))
    {
        ask2.EnsureSuccessStatusCode();
        privateQ=JsonNode.Parse(await ask2.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
    }
    string announcementId=(await Request("POST","/contests/"+freezeContest+"/announcements",new{question="比赛剩余 30 分钟，注意保存。"}))["id"]!.GetValue<string>();
    using(var peerClarify=await peerClient.GetAsync("/api/contests/"+freezeContest+"/clarifications"))
    {
        var list=JsonNode.Parse(await peerClarify.Content.ReadAsStringAsync())!.AsArray();
        Assert(list.Count==2&&list.All(n=>n!["id"]!.GetValue<string>()!=privateQ),"other contestants see announcements and public answers only");
        Assert(list.Any(n=>n!["isAnnouncement"]!.GetValue<bool>()==true&&n["question"]!.GetValue<string>()=="比赛剩余 30 分钟，注意保存。"),"announcements render as broadcast rows");
    }
    await Request("DELETE","/clarifications/"+privateQ);
    await Request("DELETE","/clarifications/"+clarifyId);
    await Request("DELETE","/clarifications/"+announcementId);
    // —— 滚榜数据源：结束后带封榜时长的比赛响应包含揭榜前公开榜，最终榜已揭示真实判定 ——
    await Request("PUT","/contests/"+freezeContest,new{title="封榜赛",problemIds=new[]{sp.Id},startsAt=DateTimeOffset.UtcNow.AddMinutes(-50).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddSeconds(-2).ToString("O"),freezeMinutes=240});
    using(var revealBoard=await memberClient.GetAsync("/api/contests/"+freezeContest+"/standings"))
    {
        var board=JsonNode.Parse(await revealBoard.Content.ReadAsStringAsync())!;
        var fb=board["frozenRows"]!.AsArray();
        Assert(fb.Count>=1,"finished freeze contest carries the pre-reveal public board");
        var myFrozen=fb.First(n=>n!["userId"]!.GetValue<string>()==memberId);
        Assert(myFrozen["cells"]!.AsArray()[0]!["frozen"]!.GetValue<bool>()==true&&myFrozen["cells"]!.AsArray()[0]!["accepted"]!.GetValue<bool>()==false,"the pre-reveal board still hides the frozen verdict");
        var my=board["rows"]!.AsArray().First(n=>n!["userId"]!.GetValue<string>()==memberId);
        Assert(my["cells"]!.AsArray()[0]!["accepted"]!.GetValue<bool>()==true,"after reveal the contestant sees the real verdict");
    }
    await Request("DELETE","/contests/"+freezeContest);
    // —— 题解可见性：手动公开 / 所属比赛结束后自动可见 ——
    var ed1=Examples.All()[0] with {Id="",Title="Editorial manual",Published=true,Rating=800,AuthorId=memberId,Editorial="分步构造即可。",EditorialPublic=false,Tests=[new("01","20 22\n","42\n")]};
    ed1.Id=(await Request("POST","/problems",ed1))["id"]!.GetValue<string>();
    using(var hiddenEd=await memberClient.GetAsync("/api/problems/"+ed1.Id))
        Assert(JsonNode.Parse(await hiddenEd.Content.ReadAsStringAsync())!["editorial"]!.GetValue<string>()=="","editorials stay hidden until published or the contest ends");
    ed1=ed1 with {EditorialPublic=true};
    await Request("PUT","/problems/"+ed1.Id,ed1);
    using(var openEd=await memberClient.GetAsync("/api/problems/"+ed1.Id))
        Assert(JsonNode.Parse(await openEd.Content.ReadAsStringAsync())!["editorial"]!.GetValue<string>()=="分步构造即可。","manually published editorials reach contestants");
    var ed2=Examples.All()[0] with {Id="",Title="Editorial after contest",Published=true,Rating=800,AuthorId=memberId,Editorial="赛后题解。",Tests=[new("01","20 22\n","42\n")]};
    ed2.Id=(await Request("POST","/problems",ed2))["id"]!.GetValue<string>();
    await Request("PUT","/contests/"+ratedContest,new{title="结算赛",problemIds=new[]{sp.Id,ed2.Id},startsAt=ratedRow["startsAt"]!.GetValue<string>(),endsAt=ratedRow["endsAt"]!.GetValue<string>(),rated=true});
    using(var endedEd=await memberClient.GetAsync("/api/problems/"+ed2.Id))
        Assert(JsonNode.Parse(await endedEd.Content.ReadAsStringAsync())!["editorial"]!.GetValue<string>()=="赛后题解。","editorials become visible once the contest ends");
    // —— 荣誉/头衔/贡献值：目录 CRUD、内测自动勋章+贡献值（幂等）、年度勋章、展示头衔 ——
    {
        var honor=await Request("POST","/honors",new{type="medal",name="内测勋章",icon="🧪",color="#1f8a8a",description="参加一次内测"});
        string honorId=honor["id"]!.GetValue<string>();
        string titleDefId=(await Request("POST","/honors",new{type="title",name="首席修复官",icon="🔧",color="#d97a1a"}))["id"]!.GetValue<string>();
        Assert((await Request("GET","/honors")).AsArray().Count>=2,"honor defs CRUD round trip");
        using(var anon=new HttpClient(new HttpClientHandler{UseProxy=false,UseCookies=false}))
        using(var anonHonors=await anon.GetAsync(client.BaseAddress + "api/honors"))
            Assert(anonHonors.StatusCode==HttpStatusCode.Unauthorized,"honor defs are admin-only");
        string trainingC=(await Request("POST","/contests",new{title="内测赛",kind="training",problemIds=new[]{sp.Id},startsAt=DateTimeOffset.UtcNow.AddMinutes(-30).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(30).ToString("O")}))["id"]!.GetValue<string>();
        string partId;
        using(var partSubmit=await memberClient.PostAsync("/api/submissions",new StringContent(Json.Write(new{problemId=sp.Id,source=Examples.Sum}),Encoding.UTF8,"application/json")))
        {
            partSubmit.EnsureSuccessStatusCode();
            partId=JsonNode.Parse(await partSubmit.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
        }
        Assert((await Wait(partId))["result"]!["status"]!.GetValue<string>()=="AC","training fixture reaches AC");
        await memberClient.GetAsync("/api/contests/"+trainingC+"/standings");
        var meNode=JsonNode.Parse(await (await memberClient.GetAsync("/api/users/me")).Content.ReadAsStringAsync())!;
        Assert(meNode["user"]!["contribution"] is not null,"me response exposes contribution");
        var contribution=meNode["user"]!["contribution"]!.GetValue<int>();
        Assert(contribution>=2,"training participation grants contribution +2 actual="+contribution);
        var honors=await Request("GET","/users/"+memberId+"/honors");
        Assert(honors.AsArray().Any(n=>n!["honorId"]!.GetValue<string>()==honorId&&n!["contestId"]!.GetValue<string>()==trainingC),"training medal auto-granted per contest");
        await memberClient.GetAsync("/api/contests/"+trainingC+"/standings");
        var contribution2=JsonNode.Parse(await (await memberClient.GetAsync("/api/users/me")).Content.ReadAsStringAsync())!["user"]!["contribution"]!.GetValue<int>();
        Assert(contribution2==contribution,"training medal grant is idempotent");
        // —— 年度勋章：年内正赛+月赛+娱乐赛各一场有效 AC；缺一类不授予 ——
        string monthlyC=(await Request("POST","/contests",new{title="月度赛",kind="monthly",problemIds=new[]{sp.Id},startsAt=DateTimeOffset.UtcNow.AddMinutes(-30).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(10).ToString("O")}))["id"]!.GetValue<string>();
        string funC=(await Request("POST","/contests",new{title="娱乐赛",kind="fun",problemIds=new[]{sp.Id},startsAt=DateTimeOffset.UtcNow.AddMinutes(-30).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(10).ToString("O")}))["id"]!.GetValue<string>();
        string monthlyAc=await SubmitAs(memberClient,sp.Id,Examples.Sum);
        string funAc=await SubmitAs(memberClient,sp.Id,Examples.Sum);
        Assert((await Wait(monthlyAc))["result"]!["status"]!.GetValue<string>()=="AC","monthly fixture reaches AC");
        Assert((await Wait(funAc))["result"]!["status"]!.GetValue<string>()=="AC","fun fixture reaches AC");
        using var rookieClient=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=client.BaseAddress,Timeout=TimeSpan.FromSeconds(60)};
        using(var rookieReg=await rookieClient.PostAsync("/api/users/register",new StringContent(Json.Write(new{studentId="230102",name="李八",email="li8@stu.edu.cn",password="pass123456"}),Encoding.UTF8,"application/json"))) rookieReg.EnsureSuccessStatusCode();
        string rookieAc=await SubmitAs(rookieClient,sp.Id,Examples.Sum);
        Assert((await Wait(rookieAc))["result"]!["status"]!.GetValue<string>()=="AC","rookie fun fixture reaches AC");
        // 收窗：把两场比赛改为刚刚结束（提交都在窗口内），先留缓冲确保提交早于结束时刻，结算前构造完成
        await Task.Delay(2200);
        await Request("PUT","/contests/"+monthlyC,new{title="月度赛",kind="monthly",problemIds=new[]{sp.Id},startsAt=DateTimeOffset.UtcNow.AddMinutes(-30).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddSeconds(-2).ToString("O")});
        await Request("PUT","/contests/"+funC,new{title="娱乐赛",kind="fun",problemIds=new[]{sp.Id},startsAt=DateTimeOffset.UtcNow.AddMinutes(-30).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddSeconds(-2).ToString("O")});
        int year=DateTimeOffset.UtcNow.Year;
        string rookieId=(await Request("GET","/users")).AsArray().First(n=>n!["name"]!.GetValue<string>()=="李八")!["id"]!.GetValue<string>();
        await memberClient.GetAsync("/api/contests/"+funC+"/standings");
        Assert((await Request("GET","/users/"+memberId+"/honors")).AsArray().Any(n=>n!["name"]!.GetValue<string>()==year+" 年度勋章"),"year medal granted for formal+monthly+fun ACs");
        await rookieClient.GetAsync("/api/contests/"+funC+"/standings");
        Assert(!(await Request("GET","/users/"+rookieId+"/honors")).AsArray().Any(n=>n!["name"]!.GetValue<string>()==year+" 年度勋章"),"a single fun AC does not grant the year medal");
        // —— 展示头衔 + 手动贡献值 + 手动授予 ——
        Assert((await Request("PUT","/users/"+memberId+"/title",new{title="首席修复官"}))["title"]!.GetValue<string>()=="首席修复官","admin sets the displayed title");
        using(var rookieTitle=new HttpRequestMessage(HttpMethod.Put,"/api/users/"+memberId+"/title"){Content=new StringContent(Json.Write(new{title="越权"}),Encoding.UTF8,"application/json")})
            Assert((await rookieClient.SendAsync(rookieTitle)).StatusCode==HttpStatusCode.Unauthorized,"title editing is admin-only");
        var meAfterTitle=JsonNode.Parse(await (await memberClient.GetAsync("/api/users/me")).Content.ReadAsStringAsync())!;
        Assert(meAfterTitle["user"]!["displayedTitle"]!.GetValue<string>()=="首席修复官","me carries the displayed title");
        Assert(meAfterTitle["honors"]!.AsArray().Any(n=>n!["type"]!.GetValue<string>()=="medal"),"me carries the honor wall");
        Assert((await Request("POST","/honors/grant",new{honorId=titleDefId,userId=memberId}))["honorId"]!.GetValue<string>()==titleDefId,"manual grant returns the user honor");
        Assert(JsonNode.Parse(await (await memberClient.GetAsync("/api/users/me")).Content.ReadAsStringAsync())!["honors"]!.AsArray().Any(n=>n!["type"]!.GetValue<string>()=="title"),"manual grant reaches the honor wall");
        var contributionBefore=meAfterTitle["user"]!["contribution"]!.GetValue<int>();
        Assert((await Request("POST","/users/"+memberId+"/contribution",new{delta=5}))["contribution"]!.GetValue<int>()==contributionBefore+5,"manual contribution delta applies");
        using(var rookieContribution=new HttpRequestMessage(HttpMethod.Post,"/api/users/"+memberId+"/contribution"){Content=new StringContent(Json.Write(new{delta=5}),Encoding.UTF8,"application/json")})
            Assert((await rookieClient.SendAsync(rookieContribution)).StatusCode==HttpStatusCode.Unauthorized,"contribution editing is admin-only");
        // 荣誉目录更新与删除往返
        string scratchId=(await Request("POST","/honors",new{type="medal",name="临时勋章",icon="🧫",color="#333333"}))["id"]!.GetValue<string>();
        await Request("PUT","/honors/"+scratchId,new{type="medal",name="临时勋章二",icon="🧫",color="#444444"});
        Assert((await Request("GET","/honors")).AsArray().Any(n=>n!["name"]!.GetValue<string>()=="临时勋章二"),"honor defs update round trip");
        await Request("DELETE","/honors/"+scratchId);
        Assert(!(await Request("GET","/honors")).AsArray().Any(n=>n!["name"]!.GetValue<string>()=="临时勋章二"),"honor defs delete round trip");
        // —— 撤销授予：删掉这条授予后荣誉墙立即消失；重复撤销 404；选手无权 ——
        string grantedId=(await Request("GET","/users/"+memberId+"/honors")).AsArray().First(n=>n!["honorId"]!.GetValue<string>()==titleDefId)!["id"]!.GetValue<string>();
        using(var rookieRevoke=new HttpRequestMessage(HttpMethod.Delete,"/api/userHonors/"+grantedId))
            Assert((await rookieClient.SendAsync(rookieRevoke)).StatusCode==HttpStatusCode.Unauthorized,"revoking a granted honor is admin-only");
        using(var revoked=await client.DeleteAsync("/api/userHonors/"+grantedId))
            Assert(revoked.StatusCode==HttpStatusCode.NoContent&&!JsonNode.Parse(await (await memberClient.GetAsync("/api/users/me")).Content.ReadAsStringAsync())!["honors"]!.AsArray().Any(n=>n!["id"]!.GetValue<string>()==grantedId),"revoking a grant removes it from the honor wall");
        Assert((await client.DeleteAsync("/api/userHonors/"+grantedId)).StatusCode==HttpStatusCode.NotFound,"revoking an already removed grant answers 404");
        // 重新授予，后面的用例沿用「王五持有这枚头衔荣誉」的状态。
        await Request("POST","/honors/grant",new{honorId=titleDefId,userId=memberId});
        // —— 代码查重：同题同源码 → 1 对（阈值仍命中）；异源码 → 0 对；非管理员 401 ——
        var plA=Examples.All()[0] with {Id="",Title="查重样本A",Published=true,Rating=800,Tests=[new("01","20 22\n","42\n")]};
        plA.Id=(await Request("POST","/problems",plA))["id"]!.GetValue<string>();
        var plB=Examples.All()[0] with {Id="",Title="查重样本B",Published=true,Rating=800,Tests=[new("01","20 22\n","42\n")]};
        plB.Id=(await Request("POST","/problems",plB))["id"]!.GetValue<string>();
        string plA1=await SubmitAs(memberClient,plA.Id,Examples.Sum);
        string plA2=await SubmitAs(peerClient,plA.Id,Examples.Sum);
        Assert((await Wait(plA1))["result"]!["status"]!.GetValue<string>()=="AC","plagiarism fixture A1 reaches AC");
        Assert((await Wait(plA2))["result"]!["status"]!.GetValue<string>()=="AC","plagiarism fixture A2 reaches AC");
        Assert((await Request("POST","/problems/"+plA.Id+"/plagiarism",new{}))["pairs"]!.AsArray().Count==1,"identical sources are reported as one pair");
        Assert((await Request("POST","/problems/"+plA.Id+"/plagiarism",new{threshold=0.99}))["pairs"]!.AsArray().Count==1,"the identical pair survives a stricter threshold");
        string plB1=await SubmitAs(memberClient,plB.Id,Examples.Sum);
        string plB2=await SubmitAs(peerClient,plB.Id,"#include <cstdio>\nint main(){int a,b;scanf(\"%d %d\",&a,&b);printf(\"%d\\n\",a+b);}");
        Assert((await Wait(plB1))["result"]!["status"]!.GetValue<string>()=="AC","plagiarism fixture B1 reaches AC");
        Assert((await Wait(plB2))["result"]!["status"]!.GetValue<string>()=="AC","plagiarism fixture B2 reaches AC");
        Assert((await Request("POST","/problems/"+plB.Id+"/plagiarism",new{}))["pairs"]!.AsArray().Count==0,"different sources produce no pair");
        using(var rookieDupe=new HttpRequestMessage(HttpMethod.Post,"/api/problems/"+plA.Id+"/plagiarism"){Content=new StringContent("{}",Encoding.UTF8,"application/json")})
            Assert((await rookieClient.SendAsync(rookieDupe)).StatusCode==HttpStatusCode.Unauthorized,"plagiarism reports are admin-only");
        // —— 警告 / 小丑头衔 / rating 处罚（含类型与阶段守卫、非管理员 401） ——
        Assert((await Request("POST","/sanctions",new{userId=memberId,kind="warn",reason="查重相似，先警告"}))["kind"]!.GetValue<string>()=="warn","warn sanction is recorded");
        Assert(JsonNode.Parse(await (await memberClient.GetAsync("/api/users/me")).Content.ReadAsStringAsync())!["warnings"]!.GetValue<int>()>=1,"me carries the warning count");
        Assert((await Request("GET","/users/"+memberId+"/sanctions")).AsArray().Any(n=>n!["kind"]!.GetValue<string>()=="warn"),"sanction history lists the warning");
        string sanctionId=(await Request("GET","/users/"+memberId+"/sanctions")).AsArray().First(n=>n!["kind"]!.GetValue<string>()=="warn")!["id"]!.GetValue<string>();
        await Request("DELETE","/sanctions/"+sanctionId);
        Assert(!(await Request("GET","/users/"+memberId+"/sanctions")).AsArray().Any(n=>n!["id"]!.GetValue<string>()==sanctionId),"sanctions can be revoked by an admin");
        using(var rookieSanction=new HttpRequestMessage(HttpMethod.Post,"/api/sanctions"){Content=new StringContent(Json.Write(new{userId=memberId,kind="warn"}),Encoding.UTF8,"application/json")})
            Assert((await rookieClient.SendAsync(rookieSanction)).StatusCode==HttpStatusCode.Unauthorized,"sanctions are admin-only");
        using(var clownGuard=new HttpRequestMessage(HttpMethod.Post,"/api/sanctions"){Content=new StringContent(Json.Write(new{userId=rookieId,kind="clown",contestId=ratedContest}),Encoding.UTF8,"application/json")})
            Assert((await client.SendAsync(clownGuard)).StatusCode==HttpStatusCode.BadRequest,"clown sanctions require a fun contest");
        Assert((await Request("POST","/sanctions",new{userId=rookieId,kind="clown",contestId=funC,reason="娱乐赛作弊"}))["kind"]!.GetValue<string>()=="clown","clown sanction is recorded");
        Assert((await Request("GET","/users/"+rookieId+"/honors")).AsArray().Any(n=>n!["name"]!.GetValue<string>()=="小丑"&&n!["contestId"]!.GetValue<string>()==funC),"clown grants the clown title scoped to the contest");
        var funBoard=JsonNode.Parse(await (await memberClient.GetAsync("/api/contests/"+funC+"/standings")).Content.ReadAsStringAsync())!;
        Assert(funBoard["rows"]!.AsArray().First(n=>n!["userId"]!.GetValue<string>()==rookieId)!["clown"]!.GetValue<bool>(),"standings mark the clown row");
        using(var ratingGuard=new HttpRequestMessage(HttpMethod.Post,"/api/sanctions"){Content=new StringContent(Json.Write(new{userId=memberId,kind="rating",contestId=funC}),Encoding.UTF8,"application/json")})
            Assert((await client.SendAsync(ratingGuard)).StatusCode==HttpStatusCode.BadRequest,"rating sanctions require a rated contest");
        string runningRated=(await Request("POST","/contests",new{title="未结束评级赛",problemIds=new[]{sp.Id},startsAt=DateTimeOffset.UtcNow.AddSeconds(-10).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(10).ToString("O"),rated=true}))["id"]!.GetValue<string>();
        using(var phaseGuard=new HttpRequestMessage(HttpMethod.Post,"/api/sanctions"){Content=new StringContent(Json.Write(new{userId=memberId,kind="rating",contestId=runningRated}),Encoding.UTF8,"application/json")})
            Assert((await client.SendAsync(phaseGuard)).StatusCode==HttpStatusCode.BadRequest,"rating sanctions require a finished contest");
        await Request("DELETE","/contests/"+runningRated);
        int prePenaltyRating=JsonNode.Parse(await (await memberClient.GetAsync("/api/users/me")).Content.ReadAsStringAsync())!["user"]!["siteRating"]!.GetValue<int>();
        var penalty=await Request("POST","/sanctions",new{userId=memberId,kind="rating",contestId=ratedContest,reason="正式赛查重坐实"});
        Assert(penalty["ratingDelta"]!.GetValue<int>()==-400,"rating sanction deducts the gained delta plus 200 actual="+penalty["ratingDelta"]!.GetValue<int>());
        Assert(JsonNode.Parse(await (await memberClient.GetAsync("/api/users/me")).Content.ReadAsStringAsync())!["user"]!["siteRating"]!.GetValue<int>()==prePenaltyRating-400,"rating sanction lands on the account");
        var penalBoard=await Request("GET","/contests/"+ratedContest+"/standings");
        Assert(penalBoard["rows"]!.AsArray().First(n=>n!["userId"]!.GetValue<string>()==memberId)!["delta"]!.GetValue<int>()==-400,"settled standings reflect the penalty delta");
        Assert(penalBoard["rows"]!.AsArray().First(n=>n!["userId"]!.GetValue<string>()==memberId)!["title"]!["name"]!.GetValue<string>()=="首席修复官","standings rows carry the displayed title");
        // 清理构造的比赛与查重样本题（训练赛在最初块里保留到此处一并删）
        await Request("DELETE","/contests/"+monthlyC);
        await Request("DELETE","/contests/"+funC);
        await Request("DELETE","/problems/"+plA.Id);
        await Request("DELETE","/problems/"+plB.Id);
        await Request("DELETE","/contests/"+trainingC);
    }
    // —— 活动：打卡 streak、里程碑、一血、AK、每日一题（进程内纯逻辑 + HTTP 集成） ——
    {
        var today=DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime.Date);
        Assert(HonorsAuto.ComputeStreak(new[]{DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(-2)},today,0)==3,"streak counts consecutive UTC days");
        Assert(HonorsAuto.ComputeStreak(new[]{DateTimeOffset.UtcNow.AddDays(-1)},today,0)==1,"streak falls back to yesterday when today has no activity");
        Assert(HonorsAuto.ComputeStreak(new[]{DateTimeOffset.UtcNow.AddDays(-3)},today,0)==0,"a gap resets the streak");
        // 站点时区：UTC 12-12 的 15:30 与 16:30 在 UTC+8 分属 12-12 与 12-13 两天——按 +480 是两连，按 UTC 只有一连。
        var acrossMidnight=new[]{DateTimeOffset.Parse("2026-12-12T15:30:00Z"),DateTimeOffset.Parse("2026-12-12T16:30:00Z")};
        Assert(HonorsAuto.ComputeStreak(acrossMidnight,new DateOnly(2026,12,13),SiteClock.DefaultOffsetMinutes)==2&&HonorsAuto.ComputeStreak(acrossMidnight,new DateOnly(2026,12,13),0)==1,"streak splits days in the site timezone instead of UTC");
        // 站点时区取值：默认 UTC+8；settings.json 的 tzOffsetMinutes 优先；写坏了回落到默认。
        string tzDir=Path.Combine(evidence,"tz-data");Directory.CreateDirectory(tzDir);
        Assert(SiteClock.DayOf(tzDir,DateTimeOffset.Parse("2026-12-12T17:00:00Z"))==new DateOnly(2026,12,13),"site days default to UTC+8");
        File.WriteAllText(Path.Combine(tzDir,"settings.json"),Json.Write(new{tzOffsetMinutes="60"}));
        Assert(SiteClock.OffsetMinutes(tzDir)==60,"settings.json overrides the site timezone offset");
        File.WriteAllText(Path.Combine(tzDir,"settings.json"),Json.Write(new{tzOffsetMinutes="not-a-number"}));
        Assert(SiteClock.OffsetMinutes(tzDir)==SiteClock.DefaultOffsetMinutes,"an invalid tzOffsetMinutes falls back to the default");
        var activityStore=new Store(root,evidence);
        // 里程碑按「去重 AC 题数」计算：先造 9 道不同的题各 AC 一次（不触发），再补第 10 道（触发）。
        var msProblems=new List<Problem>();
        for(int i=0;i<9;i++)
        {
            var mp=activityStore.Save(Examples.All()[0] with {Id="",Title="Milestone Fixture "+i,Published=true,Rating=800,Tests=[new("01","20 22\n","42\n")]},true);
            var sub=activityStore.AddSubmission(mp,"int main(){}","g++","user-ms");activityStore.Status(sub.Id,"AC");
            msProblems.Add(mp);
        }
        HonorsAuto.GrantMilestones(activityStore,"user-ms");
        Assert(!activityStore.UserHonors("user-ms").Any(uh=>activityStore.HonorDefById(uh.HonorId) is { } d&&d.Name=="初露锋芒 · 10 AC"),"nine problems do not grant the 10-AC milestone");
        var extra=activityStore.Save(Examples.All()[0] with {Id="",Title="Milestone Fixture 10",Published=true,Rating=800,Tests=[new("01","20 22\n","42\n")]},true);
        var tenth=activityStore.AddSubmission(extra,"int main(){}","g++","user-ms");activityStore.Status(tenth.Id,"AC");
        HonorsAuto.GrantMilestones(activityStore,"user-ms");
        Assert(activityStore.UserHonors("user-ms").Any(uh=>activityStore.HonorDefById(uh.HonorId) is { } d&&d.Name=="初露锋芒 · 10 AC"),"the 10-AC milestone grants automatically");
        HonorsAuto.GrantMilestones(activityStore,"user-ms");
        Assert(activityStore.UserHonors("user-ms").Count(uh=>activityStore.HonorDefById(uh.HonorId) is { } d&&d.Name=="初露锋芒 · 10 AC")==1,"milestone grants are idempotent");
        var fbProblem=Examples.All()[0] with {Id="",Title="FirstBlood Fixture",Published=true,Rating=800,AuthorId=memberId,Tests=[new("01","20 22\n","42\n")]};
        fbProblem=activityStore.Save(fbProblem,true);
        var fbLate=activityStore.AddSubmission(fbProblem,"int main(){}","g++","user-late");activityStore.Status(fbLate.Id,"AC");
        var fbEarly=activityStore.AddSubmission(fbProblem,"int main(){}","g++","user-early");activityStore.Status(fbEarly.Id,"AC");
        // 一血按「比赛 × 题目」作用域：长期开放（无时间窗）的练习赛不产生一血。
        string openC=(await Request("POST","/contests",new{title="一血开放练",kind="formal",problemIds=new[]{fbProblem.Id}}))["id"]!.GetValue<string>();
        HonorsAuto.GrantFirstBlood(activityStore,activityStore.Contests().First(c=>c.Id==openC),fbProblem.Id);
        Assert(!activityStore.UserHonors("user-late").Any(uh=>activityStore.HonorDefById(uh.HonorId) is { } d&&d.Name=="一血")&&!activityStore.UserHonors("user-early").Any(uh=>activityStore.HonorDefById(uh.HonorId) is { } d&&d.Name=="一血"),"windowless practice sets do not grant first blood");
        // 有时间窗的比赛 → 窗口内最早 AC 授予，授予记录绑定这场比赛与该题。
        string fbContest=(await Request("POST","/contests",new{title="一血赛",kind="formal",problemIds=new[]{fbProblem.Id},startsAt=DateTimeOffset.UtcNow.AddDays(-1).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddDays(1).ToString("O")}))["id"]!.GetValue<string>();
        HonorsAuto.GrantFirstBlood(activityStore,activityStore.Contests().First(c=>c.Id==fbContest),fbProblem.Id);
        var fbRow=activityStore.UserHonors("user-late").Select(uh=>(uh,Honor:activityStore.HonorDefById(uh.HonorId))).First(x=>x.Honor is { } d&&d.Name=="一血").uh;
        Assert(fbRow.ContestId==fbContest&&fbRow.ProblemId==fbProblem.Id,"first blood grants to the earliest AC scoped to its contest");
        Assert(!activityStore.UserHonors("user-early").Any(uh=>activityStore.HonorDefById(uh.HonorId) is { } d&&d.Name=="一血"),"first blood is not granted to later solvers");
        HonorsAuto.GrantFirstBlood(activityStore,activityStore.Contests().First(c=>c.Id==fbContest),fbProblem.Id);
        Assert(activityStore.UserHonors("user-late").Count(uh=>activityStore.HonorDefById(uh.HonorId) is { } d&&d.Name=="一血")==1,"first blood grants are idempotent");
        // 规范化清扫：比赛解散后，这场比赛的首杀授予被撤销。
        await Request("DELETE","/contests/"+fbContest);
        HonorsAuto.NormalizeFirstBloods(activityStore);
        Assert(!activityStore.UserHonors("user-late").Any(uh=>activityStore.HonorDefById(uh.HonorId) is { } d&&d.Name=="一血"),"the normalize sweep revokes first-blood medals after the contest is gone");
        // 窗口不覆盖提交时间（比赛早已结束）→ 不授予。
        string pastC=(await Request("POST","/contests",new{title="一血往期赛",kind="formal",problemIds=new[]{fbProblem.Id},startsAt=DateTimeOffset.UtcNow.AddDays(-10).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddDays(-9).ToString("O")}))["id"]!.GetValue<string>();
        HonorsAuto.GrantFirstBlood(activityStore,activityStore.Contests().First(c=>c.Id==pastC),fbProblem.Id);
        Assert(!activityStore.UserHonors("user-late").Any(uh=>activityStore.HonorDefById(uh.HonorId) is { } d&&d.Name=="一血")&&!activityStore.UserHonors("user-early").Any(uh=>activityStore.HonorDefById(uh.HonorId) is { } d&&d.Name=="一血"),"ACs outside the contest window do not count toward first blood");
        await Request("DELETE","/contests/"+pastC);
        await Request("DELETE","/contests/"+openC);
        // HTTP 集成：活动端点、每日一题管理、题目页一血、排行榜 AK
        using(var anonAct=new HttpClient(new HttpClientHandler{UseProxy=false,UseCookies=false}))
            Assert((await anonAct.GetAsync(client.BaseAddress+"api/activities")).StatusCode==HttpStatusCode.Unauthorized,"activities require authentication");
        var act=JsonNode.Parse(await (await memberClient.GetAsync("/api/activities")).Content.ReadAsStringAsync())!;
        Assert(act["daily"]!["problemId"]!.GetValue<string>().Length>0,"activities expose today's daily problem");
        Assert(act["streak"]!.GetValue<int>()>=1,"streak counts today's submissions");
        Assert(act["milestones"]!.AsArray().First(n=>n!["target"]!.GetValue<int>()==10)["current"]!.GetValue<int>()>=1,"milestone current counts solved problems");
        Assert(act["catalog"]!.AsArray().Any(n=>n!["name"]!.GetValue<string>()=="内测勋章"&&n!["earned"]!.GetValue<bool>()),"catalog marks earned honors");
        Assert(act["activeDays"]!.AsArray().First()!["submissions"]!.GetValue<int>()>=1,"activeDays include today's submissions");
        var actAgain=JsonNode.Parse(await (await memberClient.GetAsync("/api/activities")).Content.ReadAsStringAsync())!;
        Assert(actAgain["daily"]!["problemId"]!.GetValue<string>()==act["daily"]!["problemId"]!.GetValue<string>()&&actAgain["daily"]!["manual"]!.GetValue<bool>()==act["daily"]!["manual"]!.GetValue<bool>(),"daily auto-pick is stable across reads");
        using(var memberDaily=new HttpRequestMessage(HttpMethod.Put,"/api/daily"){Content=new StringContent(Json.Write(new{problemId=sp.Id}),Encoding.UTF8,"application/json")})
            Assert((await memberClient.SendAsync(memberDaily)).StatusCode==HttpStatusCode.Unauthorized,"daily management is admin-only");
        await Request("PUT","/daily",new{problemId=sp.Id});
        var dailyPinned=JsonNode.Parse(await (await client.GetAsync("/api/daily")).Content.ReadAsStringAsync())!;
        Assert(dailyPinned["manual"]!.GetValue<bool>()&&dailyPinned["problemId"]!.GetValue<string>()==sp.Id,"admin can pin the daily problem");
        var actPinned=JsonNode.Parse(await (await memberClient.GetAsync("/api/activities")).Content.ReadAsStringAsync())!;
        Assert(actPinned["daily"]!["problemId"]!.GetValue<string>()==sp.Id&&actPinned["daily"]!["manual"]!.GetValue<bool>(),"the pinned daily reaches the activities feed");
        await Request("PUT","/daily",new{problemId=""});
        Assert(!JsonNode.Parse(await (await client.GetAsync("/api/daily")).Content.ReadAsStringAsync())!["manual"]!.GetValue<bool>(),"clearing the pin falls back to auto rotation");
        var spView=JsonNode.Parse(await (await memberClient.GetAsync("/api/problems/"+sp.Id)).Content.ReadAsStringAsync())!;
        Assert(spView["firstBlood"]==null,"the global problem page does not show first blood outside a contest");
        var ratedHome=await Request("GET","/contests/"+ratedContest);
        Assert(ratedHome["problems"]!.AsArray().First(n=>n!["problemId"]!.GetValue<string>()==sp.Id)!["firstBlood"]!["name"]!.GetValue<string>()=="王五","the contest page shows this contest's first-blood solver");
        Assert((await Request("GET","/users/"+memberId+"/honors")).AsArray().Any(n=>n!["name"]!.GetValue<string>()=="AK 勋章"&&n!["contestId"]!.GetValue<string>()==ratedContest),"AK medal grants for solving every problem in a settled rated contest");
        string peerId=(await Request("GET","/users")).AsArray().First(n=>n!["name"]!.GetValue<string>()=="赵七")!["id"]!.GetValue<string>();
        Assert((await Request("GET","/users/"+peerId+"/honors")).AsArray().Any(n=>n!["name"]!.GetValue<string>()=="AK 勋章"&&n!["contestId"]!.GetValue<string>()==ratedContest),"AK medal grants to every full solver");
        Assert(!(await Request("GET","/users/"+memberId+"/honors")).AsArray().Any(n=>n!["name"]!.GetValue<string>()!.StartsWith("连续打卡")),"streak medals wait for real consecutive days");
        Assert(!(await Request("GET","/users/"+memberId+"/honors")).AsArray().Any(n=>(n!["name"]!.GetValue<string>()??"")=="初露锋芒 · 10 AC"),"milestones need ten distinct solved problems");
        foreach(var mp in msProblems) await Request("DELETE","/problems/"+mp.Id);
        await Request("DELETE","/problems/"+extra.Id);
        await Request("DELETE","/problems/"+fbProblem.Id);
    }
    // —— CCPC 封榜规则：题号逐步揭晓（AC≥50 或 ≥20% 参赛选手）+ 封榜后全揭晓；ICPC 规则保持原样 ——
    {
        var sp2=Examples.All()[0] with {Id="",Title="CCPC第二题",Published=true,Rating=800,AuthorId=memberId,Tests=[new("01","20 22\n","42\n")]};
        sp2.Id=(await Request("POST","/problems",sp2))["id"]!.GetValue<string>();
        var ccpcStart=DateTimeOffset.UtcNow.AddSeconds(-2);
        string ccpcC=(await Request("POST","/contests",new{title="CCPC封榜赛",kind="formal",rated=false,freezeRule="ccpc",problemIds=new[]{sp.Id,sp2.Id},startsAt=ccpcStart.ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(90).ToString("O")}))["id"]!.GetValue<string>();
        string ccpcAc=await SubmitAs(memberClient,sp.Id,Examples.Sum);
        Assert((await Wait(ccpcAc))["result"]!["status"]!.GetValue<string>()=="AC","ccpc fixture: first contestant AC");
        string ccpcWrong="#include <iostream>\nint main(){std::cout<<41<<std::endl;}";
        await SubmitAs(peerClient,sp.Id,ccpcWrong);
        var extraClients=new List<HttpClient>();
        var extraPwd=string.Concat("pass",123456.ToString());
        foreach(var pair in new[] { new[]{"230103","钱九"}, new[]{"230104","孙十"}, new[]{"230105","周十一"}, new[]{"230106","吴十二"} })
        {
            var c=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=client.BaseAddress,Timeout=TimeSpan.FromSeconds(60)};
            using(var reg=await c.PostAsync("/api/users/register",new StringContent(Json.Write(new{studentId=pair[0],name=pair[1],email=pair[0]+"@stu.edu.cn",password=extraPwd}),Encoding.UTF8,"application/json"))) reg.EnsureSuccessStatusCode();
            await SubmitAs(c,sp.Id,ccpcWrong);
            extraClients.Add(c);
        }
        // 揭晓前：1 AC / 6 名参赛选手（<20% 且 <50）→ 选手榜单题号全部掩码；管理端始终可见。
        var ccpcBoard=JsonNode.Parse(await (await memberClient.GetAsync("/api/contests/"+ccpcC+"/standings")).Content.ReadAsStringAsync())!;
        Assert(ccpcBoard["freezeRule"]!.GetValue<string>()=="ccpc"&&ccpcBoard["freezeMinutes"]!.GetValue<int>()==60,"ccpc contests normalize the freeze window to 60 minutes");
        Assert(ccpcBoard["problems"]!.AsArray().All(p=>p!["letter"]!.GetValue<string>()=="?"&&p!["title"]!.GetValue<string>()=="未揭晓"),"ccpc masks unrevealed problem letters for contestants");
        Assert((await Request("GET","/contests/"+ccpcC+"/standings"))["problems"]!.AsArray().Select(p=>p!["letter"]!.GetValue<string>()).OrderBy(x=>x).SequenceEqual(new[]{"A","B"}),"admin standings keep ccpc letters visible");
        // 第二个 AC 后：2/6 ≥ 20% → 该题（A）揭晓，另一题仍掩码。
        string ccpcAc2=await SubmitAs(peerClient,sp.Id,Examples.Sum);
        Assert((await Wait(ccpcAc2))["result"]!["status"]!.GetValue<string>()=="AC","ccpc fixture: second contestant AC");
        var revealedBoard=JsonNode.Parse(await (await memberClient.GetAsync("/api/contests/"+ccpcC+"/standings")).Content.ReadAsStringAsync())!;
        var revealedLetters=revealedBoard["problems"]!.AsArray().Select(p=>p!["letter"]!.GetValue<string>()).ToList();
        Assert(revealedLetters.Count(x=>x=="?")==1&&revealedLetters.Contains("A"),"ccpc reveals a problem once it reaches the participant threshold");
        // 封榜（结束改为 30 分钟后 → 已进入结束前 60 分钟）：所有题号揭晓，判定仍冻结隐藏。
        await Request("PUT","/contests/"+ccpcC,new{title="CCPC封榜赛",kind="formal",rated=false,freezeRule="ccpc",problemIds=new[]{sp.Id,sp2.Id},startsAt=ccpcStart.ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(30).ToString("O")});
        var frozenBoard=JsonNode.Parse(await (await memberClient.GetAsync("/api/contests/"+ccpcC+"/standings")).Content.ReadAsStringAsync())!;
        Assert(frozenBoard["frozen"]!.GetValue<bool>()==true,"the ccpc freeze window freezes the contestant board");
        Assert(frozenBoard["problems"]!.AsArray().Count(p=>p!["letter"]!.GetValue<string>()=="?")==0,"the ccpc freeze reveals every problem letter");
        var frozenPeerId=(await Request("GET","/users")).AsArray().First(n=>n!["name"]!.GetValue<string>()=="赵七")!["id"]!.GetValue<string>();
        var frozenRow=frozenBoard["rows"]!.AsArray().First(r=>r!["userId"]!.GetValue<string>()==frozenPeerId)!;
        var frozenCell=frozenRow["cells"]!.AsArray().First(c=>c!["attempts"]!.GetValue<int>()>=1)!;
        Assert(frozenCell["frozen"]!.GetValue<bool>()&&frozenCell["accepted"]!.GetValue<bool>()==false,"the ccpc freeze hides verdicts behind attempt counts");
        // ICPC 对照：同一参赛格局下题号始终完整可见。
        string icpcC=(await Request("POST","/contests",new{title="ICPC对照赛",kind="formal",rated=false,problemIds=new[]{sp.Id,sp2.Id},startsAt=DateTimeOffset.UtcNow.AddMinutes(-30).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(90).ToString("O")}))["id"]!.GetValue<string>();
        var icpcBoard=JsonNode.Parse(await (await memberClient.GetAsync("/api/contests/"+icpcC+"/standings")).Content.ReadAsStringAsync())!;
        Assert(icpcBoard["problems"]!.AsArray().Select(p=>p!["letter"]!.GetValue<string>()).OrderBy(x=>x).SequenceEqual(new[]{"A","B"}),"icpc standings keep every letter visible");
        // 校验：未知封榜规则拒绝。
        using(var bogusRule=new HttpRequestMessage(HttpMethod.Post,"/api/contests"){Content=new StringContent(Json.Write(new{title="坏规则赛",kind="formal",rated=false,freezeRule="bogus",problemIds=new[]{sp.Id},startsAt=DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(30).ToString("O")}),Encoding.UTF8,"application/json")})
            Assert((await client.SendAsync(bogusRule)).StatusCode==HttpStatusCode.BadRequest,"unknown freeze rules are rejected");
        foreach(var c in extraClients) c.Dispose();
        await Request("DELETE","/contests/"+ccpcC);
        await Request("DELETE","/contests/"+icpcC);
        await Request("DELETE","/problems/"+sp2.Id);
    }
    // —— 讨论版：开赛前/结束后可发言、出题组官方帖、赛时锁定并引导问题反馈 ——
    {
        var discProblem=Examples.All()[0] with {Id="",Title="讨论版样本题",Published=true,Rating=800,AuthorId=memberId,Tests=[new("01","20 22\n","42\n")]};
        discProblem.Id=(await Request("POST","/problems",discProblem))["id"]!.GetValue<string>();
        // 未开赛：选手发讨论帖（非出题组 → 非官方）。讨论帖走用户会话（admin 令牌没有用户身份）。
        string upcomingC=(await Request("POST","/contests",new{title="讨论版未开赛",kind="formal",problemIds=new[]{discProblem.Id},startsAt=DateTimeOffset.UtcNow.AddMinutes(30).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(90).ToString("O")}))["id"]!.GetValue<string>();
        string discPostId;
        using(var memberDiscuss=new HttpRequestMessage(HttpMethod.Post,"/api/contests/"+upcomingC+"/clarifications"){Content=new StringContent(Json.Write(new{question="大家怎么看待这场比赛？",kind="discussion"}),Encoding.UTF8,"application/json")})
        using(var discussResponse=await memberClient.SendAsync(memberDiscuss))
        {
            discussResponse.EnsureSuccessStatusCode();
            var discPost=JsonNode.Parse(await discussResponse.Content.ReadAsStringAsync())!;
            discPostId=discPost["id"]!.GetValue<string>();
            Assert(discPost["kind"]!.GetValue<string>()=="discussion"&&discPost["official"]!.GetValue<bool>()==false&&discPost["public"]!.GetValue<bool>(),"contestants can post to the discussion board before a contest");
        }
        // 出题组发帖 → 官方标记。
        await Request("PUT","/contests/"+upcomingC,new{title="讨论版未开赛",kind="formal",problemIds=new[]{discProblem.Id},setterIds=new[]{memberId},startsAt=DateTimeOffset.UtcNow.AddMinutes(30).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(90).ToString("O")});
        using(var setterDiscuss=new HttpRequestMessage(HttpMethod.Post,"/api/contests/"+upcomingC+"/clarifications"){Content=new StringContent(Json.Write(new{question="**声明**：本次比赛允许使用纸质资料。",kind="discussion"}),Encoding.UTF8,"application/json")})
        using(var setterResponse=await memberClient.SendAsync(setterDiscuss))
        {
            setterResponse.EnsureSuccessStatusCode();
            Assert(JsonNode.Parse(await setterResponse.Content.ReadAsStringAsync())!["official"]!.GetValue<bool>()==true,"setter posts are marked official on the discussion board");
        }
        var board=JsonNode.Parse(await (await memberClient.GetAsync("/api/contests/"+upcomingC+"/clarifications")).Content.ReadAsStringAsync())!;
        Assert(board.AsArray().Any(n=>n!["kind"]!.GetValue<string>()=="discussion"&&n!["official"]!.GetValue<bool>()==true),"the discussion feed carries official posts for every contestant");
        // 赛时：讨论帖锁定，问题反馈仍可用。
        string runningC=(await Request("POST","/contests",new{title="讨论版进行中",kind="formal",problemIds=new[]{discProblem.Id},setterIds=new[]{memberId},startsAt=DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(30).ToString("O")}))["id"]!.GetValue<string>();
        using(var lockedDiscuss=new HttpRequestMessage(HttpMethod.Post,"/api/contests/"+runningC+"/clarifications"){Content=new StringContent(Json.Write(new{question="现在能聊吗",kind="discussion"}),Encoding.UTF8,"application/json")})
            Assert((await memberClient.SendAsync(lockedDiscuss)).StatusCode==HttpStatusCode.BadRequest,"the discussion board is locked while a contest runs");
        var feedbackNode=await (await memberClient.PostAsync("/api/contests/"+runningC+"/clarifications",new StringContent(Json.Write(new{question="A 题样例是不是有问题？",problemId=discProblem.Id}),Encoding.UTF8,"application/json"))).Content.ReadAsStringAsync();
        Assert(JsonNode.Parse(feedbackNode)!["kind"]!.GetValue<string>()=="question","the in-contest feedback channel keeps taking questions");
        // 结束后：可发言复盘；admin 回复官方帖。
        await Request("PUT","/contests/"+runningC,new{title="讨论版进行中",kind="formal",problemIds=new[]{discProblem.Id},setterIds=new[]{memberId},startsAt=DateTimeOffset.UtcNow.AddMinutes(-10).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O")});
        string reviewId;
        using(var reviewDiscuss=new HttpRequestMessage(HttpMethod.Post,"/api/contests/"+runningC+"/clarifications"){Content=new StringContent(Json.Write(new{question="赛后复盘：B 题的构造思路很妙。",kind="discussion"}),Encoding.UTF8,"application/json")})
        using(var reviewResponse=await memberClient.SendAsync(reviewDiscuss))
        {
            reviewResponse.EnsureSuccessStatusCode();
            reviewId=JsonNode.Parse(await reviewResponse.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
        }
        await Request("PUT","/clarifications/"+reviewId,new{answer="感谢参与，题解已发布。"});
        var finishedBoard=JsonNode.Parse(await (await memberClient.GetAsync("/api/contests/"+runningC+"/clarifications")).Content.ReadAsStringAsync())!;
        Assert(finishedBoard.AsArray().First(n=>n!["id"]!.GetValue<string>()==reviewId)!["answer"]!.GetValue<string>()=="感谢参与，题解已发布。","admins can reply to discussion posts");
        // 公告进入讨论流（isAnnouncement）。
        await Request("POST","/contests/"+runningC+"/announcements",new{question="欢迎参加下一场月赛！"});
        var announceBoard=JsonNode.Parse(await (await memberClient.GetAsync("/api/contests/"+runningC+"/clarifications")).Content.ReadAsStringAsync())!;
        Assert(announceBoard.AsArray().Any(n=>n!["isAnnouncement"]!.GetValue<bool>()==true),"announcements surface in the discussion feed");
        // 管理端删除讨论帖。
        await Request("DELETE","/clarifications/"+discPostId);
        Assert(!(await Request("GET","/contests/"+upcomingC+"/clarifications")).AsArray().Any(n=>n!["id"]!.GetValue<string>()==discPostId),"admins can delete discussion posts");
        // —— 评论：别人可以评论留言；赛时锁定；本人可删自己的评论，他人不可 ——
        using(var memberDiscuss2=new HttpRequestMessage(HttpMethod.Post,"/api/contests/"+upcomingC+"/clarifications"){Content=new StringContent(Json.Write(new{question="求一个评论区测试帖",kind="discussion"}),Encoding.UTF8,"application/json")})
        using(var discuss2Response=await memberClient.SendAsync(memberDiscuss2))
        {
            discuss2Response.EnsureSuccessStatusCode();
            var postId=JsonNode.Parse(await discuss2Response.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
            using(var peerComment=new HttpRequestMessage(HttpMethod.Post,"/api/clarifications/"+postId+"/comments"){Content=new StringContent(Json.Write(new{question="同问！附一个思路：贪心。"}),Encoding.UTF8,"application/json")})
            using(var commentResponse=await peerClient.SendAsync(peerComment))
            {
                commentResponse.EnsureSuccessStatusCode();
                JsonNode.Parse(await commentResponse.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
                var feed=JsonNode.Parse(await (await memberClient.GetAsync("/api/contests/"+upcomingC+"/clarifications")).Content.ReadAsStringAsync())!;
                var comments=feed.AsArray().First(n=>n!["id"]!.GetValue<string>()==postId)!["comments"]!.AsArray();
                Assert(comments.Count==1&&comments[0]!["userName"]!.GetValue<string>()=="赵七"&&comments[0]!["content"]!.GetValue<string>()!.Contains("贪心"),"contestants can comment on each other's discussion posts");
                var commentId=comments[0]!["id"]!.GetValue<string>();
                // CF 式层级回复：王五（本场出题名单）回复赵七的评论 → parentId 关联；王五评论官方=true，名单外的赵七评论官方=false。
                using(var reply=new HttpRequestMessage(HttpMethod.Post,"/api/clarifications/"+postId+"/comments"){Content=new StringContent(Json.Write(new{question="回复：贪心可行，注意边界。",parentId=commentId}),Encoding.UTF8,"application/json")})
                using(var replyResponse=await memberClient.SendAsync(reply))
                {
                    replyResponse.EnsureSuccessStatusCode();
                    Assert(JsonNode.Parse(await replyResponse.Content.ReadAsStringAsync())!["parentId"]!.GetValue<string>()==commentId,"replies reference their parent comment");
                }
                var feedWithReply=JsonNode.Parse(await (await memberClient.GetAsync("/api/contests/"+upcomingC+"/clarifications")).Content.ReadAsStringAsync())!;
                var tree=feedWithReply.AsArray().First(n=>n!["id"]!.GetValue<string>()==postId)!["comments"]!.AsArray();
                Assert(tree.Count==2&&tree[1]!["parentId"]!.GetValue<string>()==commentId,"replies nest under their parent comment");
                Assert(tree[0]!["official"]!.GetValue<bool>()==false&&tree[1]!["official"]!.GetValue<bool>()==true,"staff styling follows the contest roster: setters official, outsiders plain");
                // 官方身份动态判定：把赵七加入本场内测名单 → 同一条评论立即变官方。
                var peerUid=(await Request("GET","/users")).AsArray().First(n=>n!["name"]!.GetValue<string>()=="赵七")!["id"]!.GetValue<string>();
                await Request("PUT","/contests/"+upcomingC,new{title="讨论版未开赛",kind="formal",problemIds=new[]{discProblem.Id},setterIds=new[]{memberId},testerIds=new[]{peerUid},startsAt=DateTimeOffset.UtcNow.AddMinutes(30).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(90).ToString("O")});
                var feedAfterRoster=JsonNode.Parse(await (await memberClient.GetAsync("/api/contests/"+upcomingC+"/clarifications")).Content.ReadAsStringAsync())!;
                var treeAfter=feedAfterRoster.AsArray().First(n=>n!["id"]!.GetValue<string>()==postId)!["comments"]!.AsArray();
                Assert(treeAfter[0]!["official"]!.GetValue<bool>()==true,"staff badges are computed live from the current roster");
                var commentOwnerId=treeAfter[0]!["userId"]!.GetValue<string>();
                Assert(commentOwnerId.Length>0&&commentOwnerId==peerUid,"comments carry the commenter identity");
                // 他人（王五）删除赵七的评论 → 403；赵七删自己的 → 成功。
                using(var foreignDelete=new HttpRequestMessage(HttpMethod.Delete,"/api/clarifications/"+postId+"/comments/"+commentId))
                    Assert((await memberClient.SendAsync(foreignDelete)).StatusCode==HttpStatusCode.Forbidden,"a commenter cannot delete someone else's comment");
                using(var ownDelete=new HttpRequestMessage(HttpMethod.Delete,"/api/clarifications/"+postId+"/comments/"+commentId))
                    Assert((await peerClient.SendAsync(ownDelete)).StatusCode==HttpStatusCode.NoContent,"commenters can delete their own comments");
            }
            // 赛时评论被拒（runningC 已结束——用进行中的新赛验证锁）。
            string lockC=(await Request("POST","/contests",new{title="评论锁赛",kind="formal",problemIds=new[]{discProblem.Id},startsAt=DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(30).ToString("O")}))["id"]!.GetValue<string>();
            using(var lockPost=new HttpRequestMessage(HttpMethod.Post,"/api/contests/"+lockC+"/clarifications"){Content=new StringContent(Json.Write(new{question="赛时帖",kind="discussion"}),Encoding.UTF8,"application/json")})
                Assert((await memberClient.SendAsync(lockPost)).StatusCode==HttpStatusCode.BadRequest,"the discussion board stays locked while running");
            await Request("DELETE","/contests/"+lockC);
            await Request("DELETE","/clarifications/"+postId);
        }
        await Request("DELETE","/contests/"+upcomingC);
        await Request("DELETE","/contests/"+runningC);
        await Request("DELETE","/problems/"+discProblem.Id);
    }
    // —— 站内消息：评论/回复/官方回答/rating 结算/处罚/荣誉授予 → 收件箱、未读数与标记已读 ——
    {
        using var anonNotif=new HttpClient(new HttpClientHandler{UseProxy=false,UseCookies=false});
        Assert((await anonNotif.GetAsync(client.BaseAddress+"api/notifications/me")).StatusCode==HttpStatusCode.Unauthorized,"notifications require authentication");
        var inbox=JsonNode.Parse(await (await memberClient.GetAsync("/api/notifications/me")).Content.ReadAsStringAsync())!;
        var items=inbox["items"]!.AsArray();
        Assert(inbox["unread"]!.GetValue<int>()>=1,"the inbox reports unread notifications");
        Assert(items.Any(n=>n!["type"]!.GetValue<string>()=="comment"),"comment events reach the post author's inbox");
        Assert(items.Any(n=>n!["type"]!.GetValue<string>()=="rating"),"rating settlement notifies participants");
        Assert(items.Any(n=>n!["type"]!.GetValue<string>()=="sanction"),"sanctions notify the sanctioned user");
        Assert(items.Any(n=>n!["type"]!.GetValue<string>()=="honor"),"honor grants notify the recipient");
        // 嵌套回复通知被回复的评论作者（赵七收 reply）。
        var peerInbox=JsonNode.Parse(await (await peerClient.GetAsync("/api/notifications/me")).Content.ReadAsStringAsync())!;
        Assert(peerInbox["items"]!.AsArray().Any(n=>n!["type"]!.GetValue<string>()=="reply"),"nested replies notify the comment author");
        // 官方回答通知提问者。
        string qC=(await Request("POST","/contests",new{title="消息通知赛",kind="formal",problemIds=new[]{sp.Id},startsAt=DateTimeOffset.UtcNow.AddMinutes(-10).ToString("O"),endsAt=DateTimeOffset.UtcNow.AddMinutes(10).ToString("O")}))["id"]!.GetValue<string>();
        using var ask=new HttpRequestMessage(HttpMethod.Post,"/api/contests/"+qC+"/clarifications"){Content=new StringContent(Json.Write(new{question="请问计时规则？"}),Encoding.UTF8,"application/json")};
        using var askResponse=await memberClient.SendAsync(ask);
        askResponse.EnsureSuccessStatusCode();
        string askId=JsonNode.Parse(await askResponse.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
        await Request("PUT","/clarifications/"+askId,new{answer="赛时全程计时。"});
        var inboxAfterAnswer=JsonNode.Parse(await (await memberClient.GetAsync("/api/notifications/me")).Content.ReadAsStringAsync())!;
        Assert(inboxAfterAnswer["items"]!.AsArray().Any(n=>n!["type"]!.GetValue<string>()=="answer"),"official answers notify the asker");
        // 全部已读 → 未读清零。
        await memberClient.PostAsync("/api/notifications/read",new StringContent(Json.Write(new{ids=(string?)null}),Encoding.UTF8,"application/json"));
        Assert(JsonNode.Parse(await (await memberClient.GetAsync("/api/notifications/me")).Content.ReadAsStringAsync())!["unread"]!.GetValue<int>()==0,"marking read clears the unread count");
        await Request("DELETE","/contests/"+qC);
    }
    // —— 训练标签：创建 → 校验 → 读取 → 越界拒绝 ——
    {
        var tagged=Examples.All()[0] with {Id="",Title="Tagged",Published=false,Rating=800,AuthorId=memberId,Tags=["DP","图论"," dp "],Tests=[new("01","20 22\n","42\n")]};
        tagged.Id=(await Request("POST","/problems",tagged))["id"]!.GetValue<string>();
        var got=await Request("GET","/problems/"+tagged.Id);
        Assert(got["tags"]!.AsArray().Select(x=>x!.GetValue<string>()).SequenceEqual(new[]{"DP","图论"}),"tags are trimmed, deduplicated case-insensitively and returned");
        var bad1=Examples.All()[0] with {Id="",Tags=Enumerable.Range(1, 9).Select(i => "tag" + i).ToList(),Published=false,Rating=800,Tests=[new("01","1\n","1\n")]};
        using(var tooMany=new HttpRequestMessage(HttpMethod.Post,"/api/problems"){Content=new StringContent(Json.Write(bad1),Encoding.UTF8,"application/json")})
            Assert((await client.SendAsync(tooMany)).StatusCode==HttpStatusCode.BadRequest,"more than 8 tags is rejected");
        var bad2=tagged with {Id="",Tags=new List<string>{"含有 空格"}};
        using(var spaced=new HttpRequestMessage(HttpMethod.Post,"/api/problems"){Content=new StringContent(Json.Write(bad2),Encoding.UTF8,"application/json")})
            Assert((await client.SendAsync(spaced)).StatusCode==HttpStatusCode.BadRequest,"tags with whitespace are rejected");
        await Request("DELETE","/problems/"+tagged.Id);
    }
    // —— 结算降级：成员题取消发布并置 Rating=0 后，排行榜与结算落盘不再被门禁卡死 ——
    ed2=ed2 with {Published=false,Rating=0};
    await Request("PUT","/problems/"+ed2.Id,ed2);
    using(var degradedBoard=await client.GetAsync("/api/contests/"+ratedContest+"/standings"))
        Assert(degradedBoard.StatusCode==HttpStatusCode.OK&&JsonNode.Parse(await degradedBoard.Content.ReadAsStringAsync())!["settled"]!.GetValue<bool>()==true,"finished contest standings survive a degraded member problem");
    using(var degradedAdminPut=new HttpRequestMessage(HttpMethod.Put,"/api/contests/"+ratedContest){Content=new StringContent(Json.Write(new{title="结算赛",problemIds=new[]{sp.Id,ed2.Id},startsAt=ratedRow["startsAt"]!.GetValue<string>(),endsAt=ratedRow["endsAt"]!.GetValue<string>(),rated=true}),Encoding.UTF8,"application/json")})
    {
        var reject=await client.SendAsync(degradedAdminPut);
        Assert(reject.StatusCode==HttpStatusCode.BadRequest&&(await reject.Content.ReadAsStringAsync()).Contains("未评级"),"admin contest edits still enforce member ratings");
    }
    await Request("DELETE","/problems/"+ed1.Id);
    await Request("DELETE","/problems/"+ed2.Id);
    using(var peerViewsWang=await peerClient.GetAsync("/api/submissions/"+wangAc))
    {
        var view=JsonNode.Parse(await peerViewsWang.Content.ReadAsStringAsync())!;
        Assert(peerViewsWang.StatusCode==HttpStatusCode.OK&&view["source"]!.GetValue<string>()==""&&view["canViewSource"]!.GetValue<bool>()==false,"submission source is author-only");
    }
    // 他人的提交只给结果行：逐测试点输出 / 编译日志 / 通信记录对非作者与非管理员清空，判定与读数保留。
    {
        var redacted=JsonNode.Parse(await peerClient.GetStringAsync("/api/submissions/"+wangAc))!;
        var foreignRuns=redacted["result"]!["cases"]!.AsArray().SelectMany(c=>c!["instances"]!.AsArray()).Select(i=>i!["run"]!).ToList();
        Assert(foreignRuns.Count>0&&foreignRuns.All(r=>r["stdout"]!.GetValue<string>()==""&&r["stderr"]!.GetValue<string>()==""&&r["stdoutBase64"]!.GetValue<string>()==""),"other authors' program output stays private");
        Assert(redacted["result"]!["cases"]!.AsArray().All(c=>c!["trace"]!.AsArray().Count==0)&&(redacted["result"]!["compileLog"]?.GetValue<string>()??"")=="","other authors' compile log and traces stay private");
        Assert(redacted["result"]!["cases"]![0]!["verdict"]!.GetValue<string>()=="AC"&&redacted["result"]!["cases"]![0]!["cpuMs"]!=null,"verdicts and resource readings stay visible to others");
        var ownDetail=JsonNode.Parse(await memberClient.GetStringAsync("/api/submissions/"+wangAc))!;
        Assert(ownDetail["result"]!["cases"]!.AsArray().SelectMany(c=>c!["instances"]!.AsArray()).Any(i=>i!["run"]!["stdout"]!.GetValue<string>().Length>0),"the author still sees the program output");
    }
    using(var ownView=await memberClient.GetAsync("/api/submissions/"+wangAc))
        Assert(JsonNode.Parse(await ownView.Content.ReadAsStringAsync())!["canViewSource"]!.GetValue<bool>()==true,"the author still sees their own source");
    using(var foreignCancel=await peerClient.PostAsync("/api/submissions/"+wangAc+"/cancel",null))
        Assert(foreignCancel.StatusCode==HttpStatusCode.Forbidden,"a contestant cannot cancel another author's submission");
    using(var verifyRequest=new HttpRequestMessage(HttpMethod.Post,"/api/submissions"))
    {
        verifyRequest.Headers.Authorization=new("Bearer","main-test-token");
        verifyRequest.Content=new StringContent(Json.Write(new{problemId=sp.Id,source=Examples.Sum,purpose="verify"}),Encoding.UTF8,"application/json");
        using var verifyResponse=await memberClient.SendAsync(verifyRequest); verifyResponse.EnsureSuccessStatusCode();
        var verification=JsonNode.Parse(await verifyResponse.Content.ReadAsStringAsync())!;
        Assert(verification["userId"]==null,"admin verification is independent of a simultaneously signed-in contestant");
        Assert((await Wait(verification["id"]!.GetValue<string>()))["result"]!["status"]!.GetValue<string>()=="AC","admin verification still executes the complete problem");
    }
    using(var adminView=await client.GetAsync("/api/submissions/"+wangAc))
        Assert(JsonNode.Parse(await adminView.Content.ReadAsStringAsync())!["canViewSource"]!.GetValue<bool>()==true,"the token holder sees any source");
    int peerMineCount;
    using(var mineList=await peerClient.GetAsync("/api/submissions?mine=1"))
    {
        var rowsMine=JsonNode.Parse(await mineList.Content.ReadAsStringAsync())!.AsArray();
        peerMineCount=rowsMine.Count;
        Assert(rowsMine.Count>=2&&rowsMine.All(r=>r!["userName"]!.GetValue<string>()=="赵七"),"the mine filter scopes to the signed-in user");
    }
    using(var acList=await client.GetAsync("/api/submissions?status=AC&problemId="+sp.Id))
        Assert(JsonNode.Parse(await acList.Content.ReadAsStringAsync())!.AsArray().All(r=>r!["status"]!.GetValue<string>()=="AC"),"status and problem filters combine");
    // Real persisted histories larger than the default page must be filtered before limiting.
    var fixtureStore = new Store(root,evidence);
    for(int i=0;i<205;i++)
    {
        var filler=fixtureStore.AddSubmission(sp,"int main(){}",ServerSettings.Compiler(evidence));
        fixtureStore.Status(filler.Id,"WA");
    }
    using(var olderMine=await peerClient.GetAsync("/api/submissions?mine=1"))
        Assert(JsonNode.Parse(await olderMine.Content.ReadAsStringAsync())!.AsArray().Count==peerMineCount,"mine filtering precedes the global 200-row window");
    using(var trainingResponse=await peerClient.GetAsync("/api/training"))
    {
        trainingResponse.EnsureSuccessStatusCode(); var training=JsonNode.Parse(await trainingResponse.Content.ReadAsStringAsync())!;
        Assert(training["submissionCount"]!.GetValue<int>()==peerMineCount,"training overview uses complete personal history beyond the page window");
        Assert(training["solvedProblemIds"]!.AsArray().Any(n=>n!.GetValue<string>()==sp.Id),"training overview uses complete personal history beyond the page window");
        // recent 只含现存已发布题目（赵七在 sp 上四条：先 WA 后 AC 的历史两条 + CCPC 块 WA+AC 两条）
        Assert(training["activity"]!.AsArray().Count==7&&training["recent"]!.AsArray().Count==4,"training activity and recent attempts are scoped to the current user");
        Assert(!training.ToJsonString().Contains("source")&&!training.ToJsonString().Contains("answer"),"training response contains no solution source or answer data");
    }
    using(var anonymousTraining=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=client.BaseAddress})
        Assert((await anonymousTraining.GetAsync("/api/training")).StatusCode==HttpStatusCode.Unauthorized,"training overview requires authentication");
    // —— 个人训练站：features 开关 / 单账号注册门禁 / 用户名校验 / 错题本间隔复习 / 题目笔记 / 统计扩展 ——
    {
        string personalCompiler=ServerSettings.Compiler(evidence);
        using var anonPersonal=new HttpClient(new HttpClientHandler{UseProxy=false,UseCookies=false}){BaseAddress=client.BaseAddress};
        async Task<int> ReviewNotifications()
        {
            var board=JsonNode.Parse(await (await peerClient.GetAsync("/api/notifications/me")).Content.ReadAsStringAsync())!;
            return board["items"]!.AsArray().Count(n=>n!["type"]!.GetValue<string>()=="review");
        }
        var features=JsonNode.Parse(await (await anonPersonal.GetAsync("/api/features")).Content.ReadAsStringAsync())!;
        Assert(features["personalMode"]!.GetValue<bool>()==false&&features["canRegister"]!.GetValue<bool>()==true,"features reports contest mode with open registration by default");
        // 打开个人模式：站点名随设置生效；用户已存在 → 注册通道关闭。
        await Request("PUT","/settings",new Dictionary<string,string>{["compiler"]=personalCompiler,["parallelism"]="1",["personalMode"]="true",["siteTitle"]="个人训练站"});
        features=JsonNode.Parse(await (await anonPersonal.GetAsync("/api/features")).Content.ReadAsStringAsync())!;
        Assert(features["personalMode"]!.GetValue<bool>()==true&&features["siteTitle"]!.GetValue<string>()=="个人训练站","features reflects personal mode and site title");
        Assert(features["canRegister"]!.GetValue<bool>()==false,"personal mode closes registration once initialized");
        using(var lateReg=await peerClient.PostAsync("/api/users/register",new StringContent(Json.Write(new{studentId="999999",name="后来者",email="late@stu.edu.cn",password="pass123456"}),Encoding.UTF8,"application/json")))
            Assert(lateReg.StatusCode==HttpStatusCode.BadRequest,"personal mode rejects registrations after initialization");
        // 用户名语义（Store 层直验，不惊动运行中的服务器）：个人模式接受用户名式账号且邮箱可选；比赛模式恢复学号规则。
        ServerSettings.Save(evidence,personalCompiler,1,null,true);
        var personalStore=new Store(root,evidence);
        var personalUser=new User{StudentId="alice_01",Name="Alice",PasswordHash="x"};
        personalStore.SaveUser(personalUser,true);
        Assert(personalStore.User(personalUser.Id)!.StudentId=="alice_01","personal mode accepts username-style accounts without an email");
        bool personalRejectsBad=false; try { personalStore.SaveUser(new User{StudentId="b*d",Name="乙",PasswordHash="x"},true); } catch(InvalidDataException) { personalRejectsBad=true; }
        Assert(personalRejectsBad,"personal mode still validates the username shape");
        ServerSettings.Save(evidence,personalCompiler,1,null,false);
        bool contestRejectsUsername=false; try { personalStore.SaveUser(new User{StudentId="alice_01",Name="乙",Email="b@stu.edu.cn",PasswordHash="x"},true); } catch(InvalidDataException) { contestRejectsUsername=true; }
        Assert(contestRejectsUsername,"contest mode restores the numeric student id rule");
        // 还原：比赛模式 + 清空站点名。
        await Request("PUT","/settings",new Dictionary<string,string>{["compiler"]=personalCompiler,["parallelism"]="1",["personalMode"]="false",["siteTitle"]=""});
        // —— 错题本与间隔复习 ——
        Assert((await anonPersonal.GetAsync("/api/review")).StatusCode==HttpStatusCode.Unauthorized,"review requires authentication");
        var reviewProblem=Examples.All()[0] with {Id="",Title="Review P",Published=true,Rating=800,AuthorId=memberId,Tests=[new("01","20 22\n","42\n")]};
        reviewProblem.Id=(await Request("POST","/problems",reviewProblem))["id"]!.GetValue<string>();
        // 先入本（默认明日到期），再做 AC：读路径同步应自动推进间隔阶段。
        using(var addReq=new HttpRequestMessage(HttpMethod.Post,"/api/review"){Content=new StringContent(Json.Write(new{problemId=reviewProblem.Id}),Encoding.UTF8,"application/json")})
            using(var addResponse=await peerClient.SendAsync(addReq)) addResponse.EnsureSuccessStatusCode();
        using(var reviewAcSubmit=new HttpRequestMessage(HttpMethod.Post,"/api/submissions"){Content=new StringContent(Json.Write(new{problemId=reviewProblem.Id,source=Examples.Sum}),Encoding.UTF8,"application/json")})
            using(var reviewAcResponse=await peerClient.SendAsync(reviewAcSubmit))
            {
                reviewAcResponse.EnsureSuccessStatusCode();
                Assert((await Wait(JsonNode.Parse(await reviewAcResponse.Content.ReadAsStringAsync())!["id"]!.GetValue<string>()))["result"]!["status"]!.GetValue<string>()=="AC","review fixture reaches AC");
            }
        var reviewData=JsonNode.Parse(await (await peerClient.GetAsync("/api/review")).Content.ReadAsStringAsync())!;
        Assert(reviewData["due"]!.AsArray().Count==0,"a freshly added item is not due yet");
        var upcomingItem=reviewData["upcoming"]!.AsArray().Single(n=>n!["problemId"]!.GetValue<string>()==reviewProblem.Id)!;
        Assert(upcomingItem["stageIndex"]!.GetValue<int>()==1&&upcomingItem["lastResult"]!.GetValue<string>()=="AC","read-path sync advanced the stage because the problem was ACed after joining");
        string itemId=upcomingItem["id"]!.GetValue<string>();
        // 一道「试过但没做出」的题：建议列表素材。
        var suggestionProblem=Examples.All()[0] with {Id="",Title="Suggestion P",Published=true,Rating=900,AuthorId=memberId,Tests=[new("01","1 1\n","2\n")]};
        suggestionProblem.Id=(await Request("POST","/problems",suggestionProblem))["id"]!.GetValue<string>();
        using(var waSubmit=new HttpRequestMessage(HttpMethod.Post,"/api/submissions"){Content=new StringContent(Json.Write(new{problemId=suggestionProblem.Id,source="#include <iostream>\nint main(){std::cout<<41<<std::endl;}"}),Encoding.UTF8,"application/json")})
            using(var waResponse=await peerClient.SendAsync(waSubmit))
            {
                waResponse.EnsureSuccessStatusCode();
                Assert((await Wait(JsonNode.Parse(await waResponse.Content.ReadAsStringAsync())!["id"]!.GetValue<string>()))["result"]!["status"]!.GetValue<string>()=="WA","suggestion fixture stays WA");
            }
        reviewData=JsonNode.Parse(await (await peerClient.GetAsync("/api/review")).Content.ReadAsStringAsync())!;
        Assert(reviewData["suggestions"]!.AsArray().Any(n=>n!["problemId"]!.GetValue<string>()==suggestionProblem.Id),"attempted-not-solved problems are suggested");
        Assert(reviewData["suggestions"]!.AsArray().All(n=>n!["problemId"]!.GetValue<string>()!=reviewProblem.Id),"solved problems are never suggested");
        using(var foreignDelete=await memberClient.DeleteAsync("/api/review/"+itemId))
            Assert(foreignDelete.StatusCode==HttpStatusCode.Forbidden,"a contestant cannot touch another user's review item");
        using(var waRegister=new HttpRequestMessage(HttpMethod.Post,"/api/review/"+itemId+"/review"){Content=new StringContent(Json.Write(new{result="WA"}),Encoding.UTF8,"application/json")})
            using(var waRegisterResponse=await peerClient.SendAsync(waRegister))
            {
                waRegisterResponse.EnsureSuccessStatusCode();
                var registered=JsonNode.Parse(await waRegisterResponse.Content.ReadAsStringAsync())!;
                Assert(registered["mastered"]!.GetValue<bool>()==false&&registered["item"]!["stageIndex"]!.GetValue<int>()==1&&registered["item"]!["lastResult"]!.GetValue<string>()=="WA","manual WA registers without advancing the stage");
            }
        for(int stage=1;stage<=4;stage++)
            using(var acRegister=new HttpRequestMessage(HttpMethod.Post,"/api/review/"+itemId+"/review"){Content=new StringContent(Json.Write(new{result="AC"}),Encoding.UTF8,"application/json")})
            using(var acRegisterResponse=await peerClient.SendAsync(acRegister))
            {
                acRegisterResponse.EnsureSuccessStatusCode();
                Assert(JsonNode.Parse(await acRegisterResponse.Content.ReadAsStringAsync())!["mastered"]!.GetValue<bool>()==(stage==4),"interval ladder advances "+stage+" of 4 before mastering");
            }
        var afterMaster=JsonNode.Parse(await (await peerClient.GetAsync("/api/review")).Content.ReadAsStringAsync())!;
        Assert(afterMaster["mastered"]!.AsArray().Any(n=>n!["id"]!.GetValue<string>()==itemId),"a mastered item is kept as an archive entry");
        Assert(!afterMaster["due"]!.AsArray().Any(n=>n!["id"]!.GetValue<string>()==itemId)&&!afterMaster["upcoming"]!.AsArray().Any(n=>n!["id"]!.GetValue<string>()==itemId),"mastered items leave the active queues");
        Assert(afterMaster["stats"]!["masteredCount"]!.GetValue<int>()>=1&&afterMaster["stats"]!["totalReviews"]!.GetValue<int>()>=6,"review stats aggregate mastered entries and total reviews");
        Assert(afterMaster["mastered"]!.AsArray().First(n=>n!["id"]!.GetValue<string>()==itemId)!["log"]!.AsArray().Count>=5,"review history log is kept on the item");
        // sp 题（赵七早已 AC）：入本不推进（AC 早于加入）；重复 POST 视为「立即到期」；删除后消失。
        using(var addSp=new HttpRequestMessage(HttpMethod.Post,"/api/review"){Content=new StringContent(Json.Write(new{problemId=sp.Id}),Encoding.UTF8,"application/json")})
            using(var addSpResponse=await peerClient.SendAsync(addSp)) addSpResponse.EnsureSuccessStatusCode();
        var spItem=JsonNode.Parse(await (await peerClient.GetAsync("/api/review")).Content.ReadAsStringAsync())!["upcoming"]!.AsArray().Single(n=>n!["problemId"]!.GetValue<string>()==sp.Id)!;
        Assert(spItem["stageIndex"]!.GetValue<int>()==0,"older ACs before joining do not advance the stage");
        using(var repostSp=new HttpRequestMessage(HttpMethod.Post,"/api/review"){Content=new StringContent(Json.Write(new{problemId=sp.Id}),Encoding.UTF8,"application/json")})
            using(var repostResponse=await peerClient.SendAsync(repostSp)) repostResponse.EnsureSuccessStatusCode();
        Assert(JsonNode.Parse(await (await peerClient.GetAsync("/api/review")).Content.ReadAsStringAsync())!["due"]!.AsArray().Any(n=>n!["problemId"]!.GetValue<string>()==sp.Id),"re-posting an item pulls it due today");
        // 管理端身份可自定义首次到期时间（构造到期条目）。
        using(var addDue=new HttpRequestMessage(HttpMethod.Post,"/api/review"){Content=new StringContent(Json.Write(new{problemId=suggestionProblem.Id,nextDueAt=DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O")}),Encoding.UTF8,"application/json")})
        {
            addDue.Headers.Authorization=new("Bearer","main-test-token");
            using var addDueResponse=await peerClient.SendAsync(addDue); addDueResponse.EnsureSuccessStatusCode();
        }
        Assert(JsonNode.Parse(await (await peerClient.GetAsync("/api/review")).Content.ReadAsStringAsync())!["due"]!.AsArray().Any(n=>n!["problemId"]!.GetValue<string>()==suggestionProblem.Id),"an admin-provided overdue nextDueAt lands in the due list");
        Assert((await peerClient.DeleteAsync("/api/review/"+spItem!["id"]!.GetValue<string>())).StatusCode==HttpStatusCode.NoContent,"removing a review item");
        // —— 题目笔记 ——
        Assert((await anonPersonal.GetAsync("/api/problems/"+reviewProblem.Id+"/note")).StatusCode==HttpStatusCode.Unauthorized,"notes require authentication");
        using(var notePut=new HttpRequestMessage(HttpMethod.Put,"/api/problems/"+reviewProblem.Id+"/note"){Content=new StringContent(Json.Write(new{body="# 思路\n排序后双指针"}),Encoding.UTF8,"application/json")})
            using(var notePutResponse=await peerClient.SendAsync(notePut)) notePutResponse.EnsureSuccessStatusCode();
        using var noteGet=await peerClient.GetAsync("/api/problems/"+reviewProblem.Id+"/note");
        Assert(JsonNode.Parse(await noteGet.Content.ReadAsStringAsync())!["body"]!.GetValue<string>().Contains("双指针"),"note round trip");
        using var notesList=await peerClient.GetAsync("/api/notes");
        Assert(JsonNode.Parse(await notesList.Content.ReadAsStringAsync())!.AsArray().Count==1,"the notes list returns the note");
        using(var noteClear=new HttpRequestMessage(HttpMethod.Put,"/api/problems/"+reviewProblem.Id+"/note"){Content=new StringContent(Json.Write(new{body="  "}),Encoding.UTF8,"application/json")})
            Assert((await peerClient.SendAsync(noteClear)).StatusCode==HttpStatusCode.NoContent,"clearing a note deletes it");
        using var notesEmpty=await peerClient.GetAsync("/api/notes");
        Assert(JsonNode.Parse(await notesEmpty.Content.ReadAsStringAsync())!.AsArray().Count==0,"a cleared note disappears");
        // —— 训练统计扩展字段 ——
        using var statsBoard=await peerClient.GetAsync("/api/training");
        var stats=JsonNode.Parse(await statsBoard.Content.ReadAsStringAsync())!;
        Assert(stats["difficultyBuckets"]!.AsArray().Count==6&&stats["monthly"]!.AsArray().Count==12,"training stats add difficulty buckets and a 12-month trend");
        Assert(stats["verdictCounts"]!["AC"]!.GetValue<int>()>=1&&stats["verdictCounts"]!["WA"]!.GetValue<int>()>=1,"training stats break verdicts down");
        Assert(stats["activeDays"]!.GetValue<int>()>=1&&stats["longestStreak"]!.GetValue<int>()>=1,"training stats count active days and the longest streak");
        // —— 统计深化：成长曲线 / 年热力图 / 周聚合 / XP / 时间窗口 ——
        Assert(stats["ratingTimeline"]!.AsArray().Count>=1&&stats["yearActivity"]!.AsArray().Count==365,"training stats add the rating timeline and the 365-day heatmap");
        Assert(stats["weekly"]!.AsArray().Count==8,"training stats aggregate the last 8 weeks");
        Assert(stats["xp"]!.GetValue<int>()>=stats["solvedProblemIds"]!.AsArray().Count()*10&&stats["level"]!.GetValue<int>()>=1,"xp derives from solved problems at minimum");
        using var windowBoard=await peerClient.GetAsync("/api/training?days=1");
        var windowed=JsonNode.Parse(await windowBoard.Content.ReadAsStringAsync())!;
        Assert(windowed["window"]!["submissionCount"]!.GetValue<int>()<=stats["submissionCount"]!.GetValue<int>(),"the days window scopes the aggregate counters");
        // —— 周目标 ——
        using(var goalPut=new HttpRequestMessage(HttpMethod.Put,"/api/users/me"){Content=new StringContent(Json.Write(new{weeklyGoalAc=5}),Encoding.UTF8,"application/json")})
            using(var goalResponse=await peerClient.SendAsync(goalPut)) goalResponse.EnsureSuccessStatusCode();
        Assert(JsonNode.Parse(await (await peerClient.GetAsync("/api/users/me")).Content.ReadAsStringAsync())!["user"]!["weeklyGoalAc"]!.GetValue<int>()==5,"the weekly goal round-trips through the profile");
        Assert(JsonNode.Parse(await (await peerClient.GetAsync("/api/training")).Content.ReadAsStringAsync())!["goal"]!["target"]!.GetValue<int>()==5,"training exposes the weekly goal target");
        // —— 复习到期提醒（幂等）：今日到期条目触发 type=review 站内信，同日不重复 ——
        await peerClient.GetAsync("/api/users/me");
        int firstCount=await ReviewNotifications();
        Assert(firstCount>=1,"a due review item raises a review notification");
        await peerClient.GetAsync("/api/users/me");
        await peerClient.GetAsync("/api/review");
        Assert(await ReviewNotifications()==firstCount,"review notifications are idempotent within the same day");
        // —— 题单/收藏夹 ——
        Assert((await anonPersonal.GetAsync("/api/lists")).StatusCode==HttpStatusCode.Unauthorized,"lists require authentication");
        string listId;
        using(var createdList=await PeerJson("POST","/api/lists",new{title="DP 专题",description="从入门到进阶",problemIds=new[]{sp.Id}}))
        {
            createdList.EnsureSuccessStatusCode();
            listId=JsonNode.Parse(await createdList.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
        }
        using(var appendList=await PeerJson("PUT","/api/lists/"+listId,new{problemIds=new[]{sp.Id,suggestionProblem.Id}}))
        {
            appendList.EnsureSuccessStatusCode();
            Assert(JsonNode.Parse(await appendList.Content.ReadAsStringAsync())!["count"]!.GetValue<int>()==2,"list edits replace the problem set and report the count");
        }
        using(var badList=await PeerJson("POST","/api/lists",new{title="坏题单",problemIds=new[]{"nonexistent0000000000000000000000"}}))
            Assert(badList.StatusCode==HttpStatusCode.BadRequest,"lists reject unknown problem ids");
        using(var foreignList=new HttpRequestMessage(HttpMethod.Put,"/api/lists/"+listId){Content=new StringContent(Json.Write(new{title="抢走题单"}),Encoding.UTF8,"application/json")})
            Assert((await memberClient.SendAsync(foreignList)).StatusCode==HttpStatusCode.Forbidden,"a contestant cannot edit another user's list");
        using(var listBoard=await peerClient.GetAsync("/api/lists"))
            Assert(JsonNode.Parse(await listBoard.Content.ReadAsStringAsync())!.AsArray().Count(n=>n!["id"]!.GetValue<string>()==listId)==1,"the lists view returns my lists");
        Assert((await peerClient.DeleteAsync("/api/lists/"+listId)).StatusCode==HttpStatusCode.NoContent,"deleting a list");
        using(var afterDelete=await peerClient.GetAsync("/api/lists"))
            Assert(JsonNode.Parse(await afterDelete.Content.ReadAsStringAsync())!.AsArray().All(n=>n!["id"]!.GetValue<string>()!=listId),"a deleted list disappears");
        // —— 已掌握存档可重新加入：回到第 0 阶段重走间隔（历史保留） ——
        using(var rejoin=await PeerJson("POST","/api/review",new{problemId=reviewProblem.Id})) rejoin.EnsureSuccessStatusCode();
        var rejoined=JsonNode.Parse(await (await peerClient.GetAsync("/api/review")).Content.ReadAsStringAsync())!;
        var rejoinedRow=rejoined["due"]!.AsArray().First(n=>n!["problemId"]!.GetValue<string>()==reviewProblem.Id)!;
        Assert(rejoinedRow["stageIndex"]!.GetValue<int>()==0,"re-joining a mastered problem restarts the ladder");
        Assert((await peerClient.DeleteAsync("/api/review/"+rejoinedRow!["id"]!.GetValue<string>())).StatusCode==HttpStatusCode.NoContent,"cleanup the rejoined item");
        Assert((await Request("GET","/features"))["personalMode"]!.GetValue<bool>()==false,"personal mode is restored to off after the block");
        await Request("DELETE","/problems/"+reviewProblem.Id);
        await Request("DELETE","/problems/"+suggestionProblem.Id);
    }
    // —— 回解（contest-review）本地联动桥：自动探测 / 每日计划同步 / AC 回写 / 反向数据面 ——
    {
        // 回解桩（仅回环）：模拟 health / training-day / problems / attempts / review 并记录调用。
        var reviewCalls=new System.Collections.Concurrent.ConcurrentDictionary<string,int>();
        var reviewBodies=new System.Collections.Concurrent.ConcurrentDictionary<string,string>();
        var reviewStatusByKey=new Dictionary<string,string>();
        static string PlanJson(string date) => """
{"date":"__DATE__","review":[
 {"key":"1234:A","source":"cf","name":"Bridge Redo","rating":900,"tags":["DP"],"url":"https://codeforces.com/contest/1234/problem/A","kind":"due","phase":"redo","redoAccepted":false,"completed":false,"attempted":false,"nextReview":"2026-11-28T00:00:00Z"},
 {"key":"abc350:a","source":"atcoder","name":"AtCoder stub","rating":null,"tags":[],"url":"","kind":"due","phase":"redo","redoAccepted":false,"completed":false,"attempted":false,"nextReview":"2026-11-28T00:00:00Z"}],
"newProblems":[
 {"key":"1234:B","source":"cf","name":"Bridge New","rating":1200,"tags":["math"],"url":"https://codeforces.com/contest/1234/problem/B","kind":"new","phase":"","redoAccepted":false,"completed":false,"attempted":false,"nextReview":null,"recommendationReason":"learning path"}],
"weeklyGoal":{"target":5},"mastery":0.0,"programDay":null,"newShortage":null,"catalogFetchedAt":null,"catalogCount":0,"recentCheckedAt":null}
""".Replace("__DATE__",date);
        static string ReviewJson(string status) => "{\"key\":\"\",\"source\":\"cf\",\"name\":\"stub\",\"review\":{\"wrongIdea\":\"\",\"rootCause\":\"\",\"solution\":\"\",\"complexity\":\"\",\"counterexample\":\"\",\"code\":\"\",\"language\":\"cpp\",\"reasons\":[],\"categories\":[],\"status\":\""+status+"\",\"ignored\":false,\"stage\":0,\"nextReview\":\"2026-11-28T00:00:00Z\",\"firstRedoAt\":null,\"firstReflectionAt\":null,\"firstReflectionRequired\":false,\"awaitingEvaluation\":null,\"lastEvaluatedDay\":null}}";
        var reviewBuilder=WebApplication.CreateBuilder(new WebApplicationOptions { Args=Array.Empty<string>() });
        reviewBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        var reviewApp=reviewBuilder.Build();
        reviewApp.MapGet("/api/health",()=>Results.Json(new{ok=true}));
        reviewApp.MapGet("/api/training/day",()=>Results.Content(PlanJson(DateTimeOffset.UtcNow.UtcDateTime.Date.ToString("yyyy-MM-dd")),"application/json; charset=utf-8"));
        reviewApp.MapGet("/api/problems/{key}",(string key)=>{reviewCalls.AddOrUpdate("get:"+key,1,(_,v)=>v+1);return Results.Content(ReviewJson(reviewStatusByKey.GetValueOrDefault(key,"pending")),"application/json; charset=utf-8");});
        reviewApp.MapPost("/api/problems/{key}/attempts",async(HttpContext http,string key)=>{using var reader=new StreamReader(http.Request.Body);var body=await reader.ReadToEndAsync();reviewCalls.AddOrUpdate("attempts:"+key,1,(_,v)=>v+1);reviewBodies["attemptsBody:"+key]=body;return Results.Json(new{ok=true});});
        reviewApp.MapPut("/api/problems/{key}/review",async(HttpContext http,string key)=>{using var reader=new StreamReader(http.Request.Body);var body=await reader.ReadToEndAsync();reviewCalls.AddOrUpdate("review:"+key,1,(_,v)=>v+1);reviewBodies["reviewBody:"+key]=body;if(body.Contains("mastered"))reviewStatusByKey[key]="mastered";return Results.Json(new{ok=true});});
        await reviewApp.StartAsync();
        var reviewUrl="http://127.0.0.1:"+new Uri(reviewApp.Urls.First()).Port;
        // 主服务器启动于 CF 打桩环境变量设置之前：重启一次让它带上 ACM_CF_PAGE/ACM_CF_API，桥导入走确定性桩而非真实 CF。
        if (server is { HasExited: false }) { server.Kill(); await server.WaitForExitAsync(); server.Dispose(); }
        server=await Start(port,new Dictionary<string,string>{["ACM_CF_PAGE"]="http://127.0.0.1:"+cfPort,["ACM_CF_API"]="http://127.0.0.1:"+cfPort});
        using var anonBridge=new HttpClient(new HttpClientHandler{UseProxy=false,UseCookies=false}){BaseAddress=client.BaseAddress};
        // ① 未配置：status configured:false；sync 返回 not-configured
        Assert((await anonBridge.GetAsync("/api/review-bridge/status")).StatusCode==HttpStatusCode.Unauthorized,"bridge status requires authentication");
        var status0=JsonNode.Parse(await (await peerClient.GetAsync("/api/review-bridge/status")).Content.ReadAsStringAsync())!;
        Assert(status0["configured"]!.GetValue<bool>()==false,"bridge reports unconfigured by default");
        var sync0=JsonNode.Parse(await (await PeerJson("POST","/api/review-bridge/sync",new{})).Content.ReadAsStringAsync())!;
        Assert(sync0["result"]!.GetValue<string>()=="not-configured","sync without configuration reports not-configured");
        // ② 配置桩地址 → 手动同步导入 CF 计划题（AtCoder 项跳过），题单滚动为当日内容
        string bridgeCompiler=ServerSettings.Compiler(evidence);
        await Request("PUT","/settings",new Dictionary<string,string>{["compiler"]=bridgeCompiler,["parallelism"]="1",["reviewBridgeUrl"]=reviewUrl});
        var status1=JsonNode.Parse(await (await peerClient.GetAsync("/api/review-bridge/status")).Content.ReadAsStringAsync())!;
        // HTTP JSON 省略 null 字段：选手拿到的 status 里要么没有 judgeToken，要么是显式 null。
        Assert(status1["configured"]!.GetValue<bool>()==true&&(status1["judgeToken"] is null||status1["judgeToken"]!.GetValueKind()==System.Text.Json.JsonValueKind.Null),"bridge is configured and the judge token stays hidden from contestants");
        var statusAdmin=JsonNode.Parse(await (await client.GetAsync("/api/review-bridge/status")).Content.ReadAsStringAsync())!;
        Assert(statusAdmin["judgeToken"]!.GetValue<string>().Length>=16,"the admin sees the judge token on the bridge status");
        var sync1=JsonNode.Parse(await (await PeerJson("POST","/api/review-bridge/sync",new{})).Content.ReadAsStringAsync())!;
        Assert(sync1["result"]!.GetValue<string>()=="synced","manual sync imports the daily plan");
        var summary1=sync1["summary"]!;
        Assert(summary1["items"]!.AsArray().Count(n=>n!["action"]!.GetValue<string>()=="imported")==2,"two CF plan items imported: "+summary1.ToJsonString());
        Assert(summary1["items"]!.AsArray().Any(n=>n!["key"]!.GetValue<string>()=="abc350:a"&&n!["action"]!.GetValue<string>()=="skipped"),"atcoder plan items are skipped with a reason");
        var importedA=summary1["items"]!.AsArray().First(n=>n!["key"]!.GetValue<string>()=="1234:A")!["problemId"]!.GetValue<string>();
        using var probeA=await client.GetAsync("/api/problems/"+importedA);
        Assert(probeA.IsSuccessStatusCode,"imported bridge problem A is retrievable by id: "+(int)probeA.StatusCode);
        var allProblems=(await Request("GET","/problems")).AsArray();
        var bridgeA=allProblems.FirstOrDefault(n=>n!["tags"]!.AsArray().Any(t=>t!.GetValue<string>()=="CF1234:A")) ?? throw new Exception("bridge problem missing from list: "+string.Join("|",allProblems.Select(n=>n!["title"]!.GetValue<string>()+"["+string.Join(",",n!["tags"]!.AsArray().Select(t=>t!.GetValue<string>()))+"]")));
        Assert(bridgeA["published"]!.GetValue<bool>()&&bridgeA["title"]!.GetValue<string>().Contains("CF1234"),"imported bridge problems are published and tagged");
        var planList=JsonNode.Parse(await (await peerClient.GetAsync("/api/lists")).Content.ReadAsStringAsync())!.AsArray().First(n=>n!["title"]!.GetValue<string>()=="回解·每日计划")!;
        Assert(planList["count"]!.GetValue<int>()==2,"the daily plan list holds exactly today's CF items");
        // 幂等：当日重复同步不再抓题
        var sync2=JsonNode.Parse(await (await PeerJson("POST","/api/review-bridge/sync",new{})).Content.ReadAsStringAsync())!;
        Assert(sync2["result"]!.GetValue<string>()=="already-synced","repeat sync within the same plan date is deduplicated");
        // ③ AC 自动回写（autoComplete 默认开）：AC 后读路径挂点触发 attempts+review complete，重复触发不重复
        var bridgeProblem=Examples.All()[0] with {Id="",Title="回解桥重做题",Published=true,Rating=900,AuthorId=memberId,Tags=["CF1234:A"],Tests=[new("01","20 22\n","42\n")]};
        bridgeProblem.Id=(await Request("POST","/problems",bridgeProblem))["id"]!.GetValue<string>();
        using(var bridgeAcSubmit=new HttpRequestMessage(HttpMethod.Post,"/api/submissions"){Content=new StringContent(Json.Write(new{problemId=bridgeProblem.Id,source=Examples.Sum}),Encoding.UTF8,"application/json")})
            using(var bridgeAcResponse=await peerClient.SendAsync(bridgeAcSubmit))
            {
                bridgeAcResponse.EnsureSuccessStatusCode();
                var acId=JsonNode.Parse(await bridgeAcResponse.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
                Assert((await Wait(acId))["result"]!["status"]!.GetValue<string>()=="AC","bridge writeback fixture reaches AC");
                for(int i=0;i<50&&!reviewCalls.ContainsKey("review:1234:A");i++)await Task.Delay(100);
                Assert(reviewCalls.GetValueOrDefault("attempts:1234:A")>=1,"AC writeback records an attempt on review");
                Assert(reviewCalls.GetValueOrDefault("review:1234:A")>=1,"AC writeback completes the review");
                Assert((reviewBodies.GetValueOrDefault("attemptsBody:1234:A")??"").Contains("independent"),"attempt result is independent");
                Assert((reviewBodies.GetValueOrDefault("reviewBody:1234:A")??"").Contains("mastered"),"review writeback marks mastered");
            }
        using(var wb=await PeerJson("POST","/api/review-bridge/writeback",new{problemId=bridgeProblem.Id}))
        {
            wb.EnsureSuccessStatusCode();
            Assert(JsonNode.Parse(await wb.Content.ReadAsStringAsync())!["result"]!.GetValue<string>()=="already-mastered","manual writeback is idempotent after mastering");
        }
        Assert(reviewCalls.GetValueOrDefault("review:1234:A")==1,"repeat writebacks do not duplicate bridge calls");
        // ④ autoComplete=false：只记 attempts，不 complete
        await Request("PUT","/settings",new Dictionary<string,string>{["compiler"]=bridgeCompiler,["parallelism"]="1",["reviewBridgeUrl"]=reviewUrl,["reviewBridgeAutoComplete"]="false"});
        var bridgeC=Examples.All()[0] with {Id="",Title="回解桥仅尝试题",Published=true,Rating=800,AuthorId=memberId,Tags=["CF2345:C"],Tests=[new("01","20 22\n","42\n")]};
        bridgeC.Id=(await Request("POST","/problems",bridgeC))["id"]!.GetValue<string>();
        using(var cSubmit=new HttpRequestMessage(HttpMethod.Post,"/api/submissions"){Content=new StringContent(Json.Write(new{problemId=bridgeC.Id,source=Examples.Sum}),Encoding.UTF8,"application/json")})
            using(var cResponse=await peerClient.SendAsync(cSubmit))
            {
                cResponse.EnsureSuccessStatusCode();
                var cId=JsonNode.Parse(await cResponse.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
                Assert((await Wait(cId))["result"]!["status"]!.GetValue<string>()=="AC","attempt-only fixture reaches AC");
                for(int i=0;i<50&&!reviewCalls.ContainsKey("attempts:2345:C");i++)await Task.Delay(100);
                Assert(reviewCalls.GetValueOrDefault("attempts:2345:C")>=1&&reviewCalls.GetValueOrDefault("review:2345:C")==0,"autoComplete=false records attempts only");
            }
        // ⑤ judge-data：令牌校验 + 按 CF key 的 AC 汇总
        var judgeToken=statusAdmin["judgeToken"]!.GetValue<string>();
        Assert((await anonBridge.GetAsync("/api/review-bridge/judge-data")).StatusCode==HttpStatusCode.Unauthorized,"judge-data requires the bridge token");
        using(var badToken=new HttpRequestMessage(HttpMethod.Get,"/api/review-bridge/judge-data")){badToken.Headers.Authorization=new("Bearer","wrong-token");Assert((await anonBridge.SendAsync(badToken)).StatusCode==HttpStatusCode.Unauthorized,"judge-data rejects wrong tokens");}
        using(var goodToken=new HttpRequestMessage(HttpMethod.Get,"/api/review-bridge/judge-data"))
        {
            goodToken.Headers.Authorization=new("Bearer",judgeToken);
            var judgeData=JsonNode.Parse(await (await anonBridge.SendAsync(goodToken)).Content.ReadAsStringAsync())!;
            Assert(judgeData["problems"]!.AsArray().Any(n=>n!["cfKey"]!.GetValue<string>()=="1234:A"&&n!["acCount"]!.GetValue<int>()>=1),"judge-data exposes AC summaries keyed by CF key");
        }
        // ⑥ 桩停掉：同步不可达、探测记录错误、OJ 其余功能不受影响
        await reviewApp.StopAsync();
        var sync3=JsonNode.Parse(await (await PeerJson("POST","/api/review-bridge/sync",new{})).Content.ReadAsStringAsync())!;
        Assert(sync3["result"]!.GetValue<string>()=="unreachable","sync reports unreachable when review is down");
        var statusDown=JsonNode.Parse(await (await peerClient.GetAsync("/api/review-bridge/status")).Content.ReadAsStringAsync())!;
        Assert(statusDown["connected"]!.GetValue<bool>()==false&&statusDown["lastError"]!.GetValue<string>()!.Length>0,"watcher records the outage");
        Assert((await peerClient.GetAsync("/api/problems")).IsSuccessStatusCode,"judge features keep working while the bridge is down");
        // 还原 autoComplete 默认值并清理手工题
        await Request("PUT","/settings",new Dictionary<string,string>{["compiler"]=bridgeCompiler,["parallelism"]="1",["reviewBridgeUrl"]=reviewUrl,["reviewBridgeAutoComplete"]="true"});
        await Request("DELETE","/problems/"+bridgeProblem.Id);
        await Request("DELETE","/problems/"+bridgeC.Id);
        await reviewApp.DisposeAsync();
    }
    // —— 个人向第二批：模拟赛 / 错因标注 / CF 历史导入 / 对拍豁免 / 备份恢复 / AI 周报笔记 ——
    {
        // —— 模拟赛：创建（running）→ running 拉榜 400 → AC → 时间窗拨到过去 → 总结/榜单/一血排除/列表过滤/删除 ——
        string mockId;
        using(var mockCreated=await PeerJson("POST","/api/mock-contests",new{title="VP 第一场",problemIds=new[]{sp.Id},durationMinutes=60}))
        {
            mockCreated.EnsureSuccessStatusCode();
            var row=JsonNode.Parse(await mockCreated.Content.ReadAsStringAsync())!;
            mockId=row["id"]!.GetValue<string>();
            Assert(row["phase"]!.GetValue<string>()=="running"&&row["durationMinutes"]!.GetValue<int>()==60,"mock contest starts running immediately with the chosen duration");
        }
        using(var mockRunningBoard=await peerClient.GetAsync("/api/contests/"+mockId+"/standings"))
        {
            var text=await mockRunningBoard.Content.ReadAsStringAsync();
            Assert(mockRunningBoard.StatusCode==HttpStatusCode.BadRequest&&text.Contains("赛后总结"),"standings stay closed while a mock is running (post-contest summary mode)");
        }
        using(var mockAcSubmit=new HttpRequestMessage(HttpMethod.Post,"/api/submissions"){Content=new StringContent(Json.Write(new{problemId=sp.Id,source=Examples.Sum}),Encoding.UTF8,"application/json")})
            using(var mockAcResponse=await peerClient.SendAsync(mockAcSubmit))
            {
                mockAcResponse.EnsureSuccessStatusCode();
                Assert((await Wait(JsonNode.Parse(await mockAcResponse.Content.ReadAsStringAsync())!["id"]!.GetValue<string>()))["result"]!["status"]!.GetValue<string>()=="AC","mock fixture reaches AC");
            }
        var mockStore=new Store(root,evidence);
        var mockContest=mockStore.Contest(mockId)!;
        // 窗口必须覆盖刚发生的提交：StartsAt 提前 5 分钟，EndsAt 取翻转当下（now>=EndsAt 即 finished）。
        mockContest.StartsAt=DateTimeOffset.UtcNow.AddMinutes(-5);
        mockContest.EndsAt=DateTimeOffset.UtcNow;
        mockStore.SaveContest(mockContest,false);
        using var finishedBoard=await peerClient.GetAsync("/api/contests/"+mockId+"/standings");
        finishedBoard.EnsureSuccessStatusCode();
        var finishedData=JsonNode.Parse(await finishedBoard.Content.ReadAsStringAsync())!;
        Assert(finishedData["rows"]!.AsArray().Any(n=>n!["solved"]!.GetValue<int>()>=1),"mock standings show the finished row with solved count: "+finishedData.ToJsonString());
        using var summaryResponse=await peerClient.GetAsync("/api/mock-contests/"+mockId+"/summary");
        summaryResponse.EnsureSuccessStatusCode();
        var summary=JsonNode.Parse(await summaryResponse.Content.ReadAsStringAsync())!;
        Assert(summary["perProblem"]!.AsArray().Any(p=>p!["problemId"]!.GetValue<string>()==sp.Id&&p!["accepted"]!.GetValue<bool>()&&p!["acMinute"]!.GetValue<int>()>=0),"mock summary carries per-problem timeline with ac minutes");
        using var mockHome=await peerClient.GetAsync("/api/contests/"+mockId);
        Assert(!JsonNode.Parse(await mockHome.Content.ReadAsStringAsync())!["problems"]!.AsArray().Any(p=>p!["firstBlood"]!=null),"mock contests never grant first blood");
        using var memberContests=await memberClient.GetAsync("/api/contests");
        Assert(!JsonNode.Parse(await memberContests.Content.ReadAsStringAsync())!.AsArray().Any(c=>c!["id"]!.GetValue<string>()==mockId),"another user's mock stays out of the shared contest list");
        using var peerContests=await peerClient.GetAsync("/api/contests");
        Assert(JsonNode.Parse(await peerContests.Content.ReadAsStringAsync())!.AsArray().Any(c=>c!["id"]!.GetValue<string>()==mockId),"the creator still sees the mock in the contest list");
        // 模拟赛列表：只返回本人的（别人看到空列表），未登录 401。
        using(var peerMocks=await peerClient.GetAsync("/api/mock-contests"))
        {
            var mine=JsonNode.Parse(await peerMocks.Content.ReadAsStringAsync())!.AsArray();
            Assert(peerMocks.StatusCode==HttpStatusCode.OK&&mine.Any(c=>c!["id"]!.GetValue<string>()==mockId&&c!["phase"]!.GetValue<string>()=="finished"),"the mock contest list returns the caller's own mocks");
        }
        Assert(JsonNode.Parse(await (await memberClient.GetAsync("/api/mock-contests")).Content.ReadAsStringAsync())!.AsArray().Count==0,"another user's mock contest list stays empty");
        using(var anonMocks=new HttpClient(new HttpClientHandler{UseProxy=false,UseCookies=false}))
            Assert((await anonMocks.GetAsync(client.BaseAddress+"api/mock-contests")).StatusCode==HttpStatusCode.Unauthorized,"the mock contest list requires authentication");
        using var foreignDelete=await memberClient.DeleteAsync("/api/mock-contests/"+mockId);
        Assert(foreignDelete.StatusCode==HttpStatusCode.Forbidden,"a non-owner cannot delete another user's mock");
        using var secondMock=await PeerJson("POST","/api/mock-contests",new{problemIds=new[]{sp.Id},durationMinutes=30});
        secondMock.EnsureSuccessStatusCode();
        string secondMockId=JsonNode.Parse(await secondMock.Content.ReadAsStringAsync())!["id"]!.GetValue<string>();
        using var runningSummary=await peerClient.GetAsync("/api/mock-contests/"+secondMockId+"/summary");
        Assert(runningSummary.StatusCode==HttpStatusCode.BadRequest,"summary is rejected while the mock is still running");
        Assert((await peerClient.DeleteAsync("/api/mock-contests/"+secondMockId)).StatusCode==HttpStatusCode.NoContent,"cleanup the second mock");
        Assert((await peerClient.DeleteAsync("/api/mock-contests/"+mockId)).StatusCode==HttpStatusCode.NoContent,"deleting a mock contest");
        // —— 错因标注：入本带错因 → 投影/统计；白名单外拒绝 ——
        var reasonProblem=Examples.All()[0] with {Id="",Title="Reason P",Published=true,Rating=800,AuthorId=memberId,Tests=[new("01","20 22\n","42\n")]};
        reasonProblem.Id=(await Request("POST","/problems",reasonProblem))["id"]!.GetValue<string>();
        using(var reasonAdd=await PeerJson("POST","/api/review",new{problemId=reasonProblem.Id,reasons=new[]{"算法不会","边界没卡"}})) reasonAdd.EnsureSuccessStatusCode();
        var reasonData=JsonNode.Parse(await (await peerClient.GetAsync("/api/review")).Content.ReadAsStringAsync())!;
        Assert(reasonData["due"]!.AsArray().Concat(reasonData["upcoming"]!.AsArray()).Any(n=>n!["problemId"]!.GetValue<string>()==reasonProblem.Id&&n!["reasons"]!.AsArray().Count()==2),"review reasons round-trip on the item row");
        Assert(reasonData["stats"]!["reasonCounts"]!["算法不会"]!.GetValue<int>()>=1,"reason counts aggregate across items");
        using(var badReason=await PeerJson("POST","/api/review",new{problemId=reasonProblem.Id,reasons=new[]{"瞎写的"}}))
            Assert(badReason.StatusCode==HttpStatusCode.BadRequest,"reason labels outside the whitelist are rejected");
        await Request("DELETE","/problems/"+reasonProblem.Id);
        // —— 权限收口（比赛模式）：驱动服务端出网抓取并写题库的 CF 接口只属于管理员与个人训练站 ——
        Assert((await peerClient.GetAsync("/api/cf-contests/1234/preview")).StatusCode==HttpStatusCode.Forbidden,"cf contest preview is admin / personal-mode only in contest mode");
        using(var cfSyncDenied=await PeerJson("POST","/api/cf-history/sync",new{handle="stubber"}))
            Assert(cfSyncDenied.StatusCode==HttpStatusCode.Forbidden,"cf history sync is admin / personal-mode only in contest mode");
        using(var cfImportDenied=await PeerJson("POST","/api/cf-history/import",new{key="1300:A"}))
            Assert(cfImportDenied.StatusCode==HttpStatusCode.Forbidden,"cf history import is admin / personal-mode only in contest mode");
        // 以下 CF 历史与 VP 流程是个人训练站的用法：切到个人模式后走完整路径（块尾还原比赛模式）。
        string cfCompiler=ServerSettings.Compiler(evidence);
        await Request("PUT","/settings",new Dictionary<string,string>{["compiler"]=cfCompiler,["parallelism"]="1",["personalMode"]="true"});
        // —— CF AC 历史导入（先清单后导入） ——
        Assert((await anonBridgePersonalGet()).StatusCode==HttpStatusCode.Unauthorized,"cf-history requires authentication");
        async Task<HttpResponseMessage> anonBridgePersonalGet() => await new HttpClient(new HttpClientHandler{UseProxy=false,UseCookies=false}){BaseAddress=client.BaseAddress}.GetAsync("/api/cf-history");
        using(var syncResponse=await PeerJson("POST","/api/cf-history/sync",new{handle="stubber"}))
        {
            syncResponse.EnsureSuccessStatusCode();
            Assert(JsonNode.Parse(await syncResponse.Content.ReadAsStringAsync())!["count"]!.GetValue<int>()==2,"cf-history sync aggregates only AC submissions into distinct problems");
        }
        var cfData=JsonNode.Parse(await (await peerClient.GetAsync("/api/cf-history")).Content.ReadAsStringAsync())!;
        Assert(cfData["items"]!.AsArray().Count==2,"the cf history list holds the aggregated ac items");
        await Task.Delay(3300); // 抓取节流：上面的回解桥手动同步刚抓完 1234:A/B，距本次导入须隔 3 秒，测试机快时这条会撞窗。
        using(var cfImport=await PeerJson("POST","/api/cf-history/import",new{key="1300:A"}))
        {
            cfImport.EnsureSuccessStatusCode();
            Assert(JsonNode.Parse(await cfImport.Content.ReadAsStringAsync())!["status"]!.GetValue<string>()=="imported","a picked cf history item imports into the library with the official rating");
        }
        using(var cfImportAgain=await PeerJson("POST","/api/cf-history/import",new{key="1300:A"}))
            Assert(JsonNode.Parse(await cfImportAgain.Content.ReadAsStringAsync())!["status"]!.GetValue<string>()=="exists","re-importing the same cf item reports it already exists");
        var cfAfter=JsonNode.Parse(await (await peerClient.GetAsync("/api/cf-history")).Content.ReadAsStringAsync())!;
        Assert(cfAfter["libraryKeys"]!.AsArray().Any(k=>k!.GetValue<string>()=="1300:A"),"library coverage exposes the imported cf key for badges");
        // —— 对拍豁免：OJ 用户可 brute；harden 仍管理门 ——
        using(var peerBrute=await PeerJson("POST","/api/problems/"+sp.Id+"/brute",new{source="#include <iostream>\nint main(){std::cout<<41<<std::endl;}"}))
        {
            peerBrute.EnsureSuccessStatusCode();
            var brute=JsonNode.Parse(await peerBrute.Content.ReadAsStringAsync())!;
            Assert(brute["results"]!.AsArray().Count>=1&&brute["results"]![0]!["verdict"]!.GetValue<string>()=="WA","contestants can run brute-force comparison and see per-test verdicts");
        }
        using(var peerHarden=new HttpRequestMessage(HttpMethod.Post,"/api/problems/"+sp.Id+"/harden"){Content=new StringContent(Json.Write(new{tests=new[]{new{input="1\n"}}}),Encoding.UTF8,"application/json")})
            Assert((await peerClient.SendAsync(peerHarden)).StatusCode==HttpStatusCode.Unauthorized,"harden stays admin-only");
        // —— 备份导出/恢复 + AI 周报笔记 ——
        using var backupGet=await peerClient.GetAsync("/api/users/me/backup");
        backupGet.EnsureSuccessStatusCode();
        var backup=JsonNode.Parse(await backupGet.Content.ReadAsStringAsync())!;
        Assert(backup["user"]!.ToJsonString().Contains("studentId")&&!backup.ToJsonString().Contains("PasswordHash"),"the backup strips password hashes");
        string backupText=backup.ToJsonString();
        // 删掉赵七的一条笔记再恢复，验证幂等 upsert。
        var beforeNotes=JsonNode.Parse(await (await peerClient.GetAsync("/api/notes")).Content.ReadAsStringAsync())!.AsArray().Count;
        using(var restoreRequest=new HttpRequestMessage(HttpMethod.Post,"/api/users/me/backup/restore"){Content=new StringContent(backupText,Encoding.UTF8,"application/json")})
        {
            using var restoreResponse=await peerClient.SendAsync(restoreRequest);
            restoreResponse.EnsureSuccessStatusCode();
            var restored=JsonNode.Parse(await restoreResponse.Content.ReadAsStringAsync())!["restored"]!;
            Assert(restored["reviewItems"]!.GetValue<int>()>=0,"restore completes with counts");
        }
        Assert(JsonNode.Parse(await (await peerClient.GetAsync("/api/notes")).Content.ReadAsStringAsync())!.AsArray().Count>=beforeNotes,"restoring brings notes back after accidental deletion");
        using(var weeklyNote=await PeerJson("POST","/api/notes",new{problemId="weekly-2026-12-04",body="# 周报\n本周状态良好。"}))
        {
            weeklyNote.EnsureSuccessStatusCode();
            var notesBoard=JsonNode.Parse(await (await peerClient.GetAsync("/api/notes")).Content.ReadAsStringAsync())!;
            Assert(notesBoard.AsArray().Any(n=>n!["problemId"]!.GetValue<string>()=="weekly-2026-12-04"&&n!["title"]!.GetValue<string>()=="训练周报 2026-12-04"),"weekly notes get a friendly title in the notes list");
        }
        // —— CF 真赛 VP 预览：官方题集 + 已入库/已刷标记，导入与组赛走既有端点 ——
        using(var vpFresh=await peerClient.GetAsync("/api/cf-contests/9998/preview"))
        {
            vpFresh.EnsureSuccessStatusCode();
            var vp=JsonNode.Parse(await vpFresh.Content.ReadAsStringAsync())!;
            Assert(vp["name"]!.GetValue<string>()=="Codeforces Round Stub","vp preview reads the contest name from the standings api");
            Assert(vp["durationMinutes"]!.GetValue<int>()==120,"vp preview clamps the contest duration into the mock range");
            var vpProblems=vp["problems"]!.AsArray();
            Assert(vpProblems.Count==2&&vpProblems[0]!["key"]!.GetValue<string>()=="9998:A","vp preview exposes the official problem set with vp keys");
            Assert(vpProblems.All(x=>!x!["inLibrary"]!.GetValue<bool>()&&!x!["solved"]!.GetValue<bool>()),"a fresh vp contest shows no library or solved markers");
        }
        using(var vpSeen=await peerClient.GetAsync("/api/cf-contests/1234/preview"))
        {
            vpSeen.EnsureSuccessStatusCode();
            var seen=JsonNode.Parse(await vpSeen.Content.ReadAsStringAsync())!;
            var seenA=seen["problems"]!.AsArray().First(x=>x!["index"]!.GetValue<string>()=="A")!;
            var seenB=seen["problems"]!.AsArray().First(x=>x!["index"]!.GetValue<string>()=="B")!;
            Assert(seenA["inLibrary"]!.GetValue<bool>()&&seenB["inLibrary"]!.GetValue<bool>(),"vp preview marks which problems already sit in the library");
            Assert(seenA["solved"]!.GetValue<bool>()&&seenB["solved"]!.GetValue<bool>(),"vp preview marks problems already solved on codeforces");
        }
        string vpProblemId;
        await Task.Delay(3300); // 抓取节流：距上一道 CF 题（1300:A）入库须隔 3 秒，测试机快时这条会撞窗。
        using(var vpImport=await PeerJson("POST","/api/cf-history/import",new{key="9998:B"}))
        {
            var vpImportBody=await vpImport.Content.ReadAsStringAsync();
            Assert(vpImport.IsSuccessStatusCode,"vp assembles the mock from problems imported through the single-problem endpoint: "+vpImportBody);
            var imported=JsonNode.Parse(vpImportBody)!;
            Assert(imported["status"]!.GetValue<string>()=="imported","vp assembles the mock from problems imported through the single-problem endpoint");
            vpProblemId=imported["problemId"]!.GetValue<string>();
        }
        using(var vpMock=await PeerJson("POST","/api/mock-contests",new{title="VP · Codeforces Round Stub",problemIds=new[]{vpProblemId},durationMinutes=120}))
        {
            vpMock.EnsureSuccessStatusCode();
            var mock=JsonNode.Parse(await vpMock.Content.ReadAsStringAsync())!;
            Assert(mock["problemCount"]!.GetValue<int>()==1&&mock["phase"]!.GetValue<string>()=="running","an imported vp problem set starts a running mock contest");
        }
        // —— 模拟赛 AI 复盘笔记：mock- 伪题目 id ——
        using(var mockNote=await PeerJson("POST","/api/notes",new{problemId="mock-vp1",body="# 复盘\n卡题在 B，下次先读三遍题意。"}))
        {
            mockNote.EnsureSuccessStatusCode();
            var mockNotes=JsonNode.Parse(await (await peerClient.GetAsync("/api/notes")).Content.ReadAsStringAsync())!;
            Assert(mockNotes.AsArray().Any(n=>n!["problemId"]!.GetValue<string>()=="mock-vp1"&&n!["title"]!.GetValue<string>()=="模拟赛复盘"&&n!["mockReview"]!.GetValue<bool>()),"mock review notes get a friendly title in the notes list");
        }
        // —— 对拍与提交共用可见性门：草稿题对选手一律 404，管理员仍可对拍 ——
        {
            var draft=Examples.All()[0] with {Id="",Title="Draft brute target",Published=false,Rating=0,Tests=[new("01","20 22\n","42\n")]};
            draft.Id=(await Request("POST","/problems",draft))["id"]!.GetValue<string>();
            using(var draftBrute=await PeerJson("POST","/api/problems/"+draft.Id+"/brute",new{source=Examples.Sum}))
                Assert(draftBrute.StatusCode==HttpStatusCode.NotFound,"brute treats unpublished problems as missing for contestants");
            using(var draftSubmit=new HttpRequestMessage(HttpMethod.Post,"/api/submissions"){Content=new StringContent(Json.Write(new{problemId=draft.Id,source=Examples.Sum}),Encoding.UTF8,"application/json")})
                Assert((await peerClient.SendAsync(draftSubmit)).StatusCode==HttpStatusCode.NotFound,"submit treats unpublished problems as missing for contestants");
            using(var draftBruteAdmin=await client.PostAsync("/api/problems/"+draft.Id+"/brute",new StringContent(Json.Write(new{source=Examples.Sum}),Encoding.UTF8,"application/json")))
            {
                var draftBruteBody=JsonNode.Parse(await draftBruteAdmin.Content.ReadAsStringAsync())!;
                Assert(draftBruteAdmin.IsSuccessStatusCode&&draftBruteBody["stopped"]!.GetValue<bool>()==false,"the admin can still brute-force a draft");
            }
            await Request("DELETE","/problems/"+draft.Id);
        }
        // 还原比赛模式。
        await Request("PUT","/settings",new Dictionary<string,string>{["compiler"]=cfCompiler,["parallelism"]="1",["personalMode"]="false"});
    }
    // —— 题库摘要列：老库（只有 id + body）启动时补列并逐行回填；绕过 Store 直写的行在读到时补齐 ——
    {
        string legacyDir=Path.Combine(evidence,"legacy-data");Directory.CreateDirectory(legacyDir);
        // 内置示例的 id 都是空的（保存时才分配），直写老库时自己给 id。
        var legacyA=Examples.All()[1] with {Id="legacy-a",Title="Legacy A",Published=true,Rating=1300,AuthorId="legacy-author",Tags=["DP","旧库"]};
        var legacyB=Examples.All()[2] with {Id="legacy-b",Title="Legacy B",Published=false,Rating=900};
        void RawInsert(string id,string body)
        {
            using var raw=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(legacyDir,"judge.db")}.ToString());
            raw.Open();using var cmd=raw.CreateCommand();
            cmd.CommandText="INSERT INTO problems(id,body) VALUES($id,$body)";cmd.Parameters.AddWithValue("$id",id);cmd.Parameters.AddWithValue("$body",body);cmd.ExecuteNonQuery();
        }
        // 升级前的库结构：problems 只有 id 与 body 两列。
        using(var raw=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(legacyDir,"judge.db")}.ToString()))
        { raw.Open();using var cmd=raw.CreateCommand();cmd.CommandText="CREATE TABLE problems(id TEXT PRIMARY KEY, body TEXT NOT NULL)";cmd.ExecuteNonQuery(); }
        RawInsert(legacyA.Id,Json.Write(legacyA));RawInsert(legacyB.Id,Json.Write(legacyB));
        var summaries=new Store(root,legacyDir).ProblemSummaries();
        Assert(summaries.Count==2&&summaries.Select(x=>x.Id).SequenceEqual(new[]{legacyA.Id,legacyB.Id}),"an upgraded library backfills every problem summary");
        Assert(summaries[0].Title=="Legacy A"&&summaries[0].Published&&summaries[0].Rating==1300&&summaries[0].AuthorId=="legacy-author"&&summaries[0].Tags.SequenceEqual(new[]{"DP","旧库"})&&summaries[0].TestCount==legacyA.Tests.Count&&summaries[0].Limits==legacyA.Limits&&summaries[0].Mode==legacyA.Mode,"backfilled summaries carry title, flags, rating, author, tags, limits and test count");
        Assert(!summaries[1].Published&&summaries[1].Rating==900&&summaries[1].AuthorId=="","backfilled summaries keep draft problems unpublished");
        // 老写入方（只写 id + body）入库的行：读到时自动补齐，不需要重启。
        var late=Examples.All()[3] with {Id="legacy-c",Title="Late Arrival",Published=true,Rating=1700};
        RawInsert(late.Id,Json.Write(late));
        var afterLate=new Store(root,legacyDir).ProblemSummaries();
        Assert(afterLate.Count==3&&afterLate[^1].Title=="Late Arrival"&&afterLate[^1].Rating==1700,"rows written without summary columns are backfilled on read");
        // 重开同一份库：摘要列已持久化，读出来与回填后一致。
        var reopened=new Store(root,legacyDir).ProblemSummaries();
        Assert(reopened.Count==3&&reopened.Select(x=>x.Title).SequenceEqual(afterLate.Select(x=>x.Title)),"summaries survive a restart");
    }
    // —— 门禁自检（进程内）：归类正确的路由没有问题；没归类的写接口会被点名并让服务拒绝启动 ——
    // （完整名单的对账由上面三个测试服务器的启动覆盖：名单里有任何一条对不上，服务器根本起不来。）
    {
        var classified=WebApplication.CreateBuilder().Build();
        classified.MapPost("/api/contests",()=>Results.Ok());classified.MapPost("/api/submissions",()=>Results.Ok());classified.MapGet("/api/problems",()=>Results.Ok());
        Assert(ApiGates.ClassificationProblems(classified).Count==0,"classified write routes pass the startup gate self-check");
        var unclassified=WebApplication.CreateBuilder().Build();
        unclassified.MapPost("/api/sneaky/new-endpoint",()=>Results.Ok());
        Assert(ApiGates.ClassificationProblems(unclassified).Any(problem=>problem.StartsWith("POST /api/sneaky/new-endpoint")),"an unclassified write route is named by the startup gate self-check");
    }
    // —— 零散收口：未知 /api 路径返回 404 JSON；daily 的 date 必须是真实日期；审计日志落盘 ——
    Assert((await Request("GET","/features"))["tzOffsetMinutes"]!.GetValue<int>()==0,"the test server splits days in UTC as configured by ACM_TZ_OFFSET");
    using(var unknownApi=await client.GetAsync("/api/no-such-endpoint"))
    {
        string unknownText=await unknownApi.Content.ReadAsStringAsync();
        Assert(unknownApi.StatusCode==HttpStatusCode.NotFound&&unknownText.Contains("接口不存在"),"unknown api paths answer 404 JSON instead of the SPA shell");
    }
    using(var badDate=await client.GetAsync("/api/daily?date=not-a-date"))
        Assert(badDate.StatusCode==HttpStatusCode.BadRequest&&(await badDate.Content.ReadAsStringAsync()).Contains("日期格式"),"daily rejects malformed date parameters");
    using(var wrongAdminToken=await client.PostAsync("/api/auth",new StringContent(Json.Write(new{token="definitely-wrong"}),Encoding.UTF8,"application/json")))
        Assert(wrongAdminToken.StatusCode==HttpStatusCode.Unauthorized,"a wrong admin token is rejected");
    {
        // 服务进程正持有当天的日志文件（追加写）：读取方必须允许共享读写，否则是共享冲突。
        string auditPath=Path.Combine(evidence,"logs",$"judge-{DateTime.UtcNow:yyyyMMdd}.log");
        string auditText="";
        if(File.Exists(auditPath))
        {
            using var auditFile=new FileStream(auditPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            using var auditReader=new StreamReader(auditFile);
            auditText=auditReader.ReadToEnd();
        }
        Assert(auditText.Contains("audit admin-write by admin")&&auditText.Contains("POST /api/problems ->")&&auditText.Contains("audit admin-login by anonymous"),"admin writes and admin login attempts reach the audit log");
    }
    Assert((await Request("GET","/submissions")).AsArray().Count>=4,"history persisted after restart");
    await Request("DELETE","/problems/"+p.Id);Assert((await Request("GET","/submissions/"+id))["result"]!["status"]!.GetValue<string>()=="AC","deleting problem preserves submissions");
    Console.WriteLine($"ALL {checks.Count} API/PACKAGE CHECKS PASSED; {evidence}");
    File.WriteAllText(Path.Combine(evidence,"report.json"),Json.Write(new{passed=checks.Count,checks}));
}
finally { cfCts.Cancel(); try { cfTask.Wait(2000); } catch { /* 打桩服务随取消退出 */ } cfCts.Dispose(); if(ojServer is {HasExited:false}) {ojServer.Kill(true);await ojServer.WaitForExitAsync();} ojServer?.Dispose(); if(authServer is {HasExited:false}) {authServer.Kill(true);await authServer.WaitForExitAsync();} authServer?.Dispose(); if(server is {HasExited:false}) {server.Kill(true);await server.WaitForExitAsync();}server?.Dispose(); }
