using System.Text.Json;
using Judge.Core;
using Microsoft.Data.Sqlite;

namespace Judge.Server;

public record Submission(string Id, string ProblemId, string Title, JudgeMode Mode, string Status, DateTimeOffset CreatedAt, string? UserId = null);
// CF AC 历史清单条目（同步自 user.status 公开 API）：Key = contestId:index，与题库 CF{key} 标签对齐。
public record CfAcRecord(string UserId, string Key, string Name, int ContestId, string Index, int? Rating, int AcCount, DateTimeOffset LastAcAt);
public sealed class Store
{
    public string Root { get; }
    public string Data { get; }
    private string Connection => new SqliteConnectionStringBuilder { DataSource = Path.Combine(Data, "judge.db"), Pooling = true }.ToString();
    public Store(string root, string data)
    {
        Root = root; Data = data; Directory.CreateDirectory(data);
        using var db = Open(); using var command = db.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE IF NOT EXISTS problems(id TEXT PRIMARY KEY, body TEXT NOT NULL); CREATE TABLE IF NOT EXISTS submissions(id TEXT PRIMARY KEY, problemId TEXT NOT NULL, title TEXT NOT NULL, mode TEXT NOT NULL, status TEXT NOT NULL, createdAt TEXT NOT NULL, userId TEXT); CREATE TABLE IF NOT EXISTS contests(id TEXT PRIMARY KEY, body TEXT NOT NULL); CREATE TABLE IF NOT EXISTS users(id TEXT PRIMARY KEY, studentId TEXT NOT NULL UNIQUE COLLATE NOCASE, body TEXT NOT NULL); CREATE TABLE IF NOT EXISTS ratings(id TEXT PRIMARY KEY, userId TEXT NOT NULL, body TEXT NOT NULL); CREATE TABLE IF NOT EXISTS clarifications(id TEXT PRIMARY KEY, contestId TEXT NOT NULL, body TEXT NOT NULL); CREATE TABLE IF NOT EXISTS honors(id TEXT PRIMARY KEY, body TEXT NOT NULL); CREATE TABLE IF NOT EXISTS userHonors(id TEXT PRIMARY KEY, userId TEXT NOT NULL, body TEXT NOT NULL); CREATE TABLE IF NOT EXISTS sanctions(id TEXT PRIMARY KEY, userId TEXT NOT NULL, body TEXT NOT NULL); CREATE TABLE IF NOT EXISTS daily(id TEXT PRIMARY KEY, body TEXT NOT NULL); CREATE TABLE IF NOT EXISTS notifications(id TEXT PRIMARY KEY, userId TEXT NOT NULL, body TEXT NOT NULL); CREATE TABLE IF NOT EXISTS reviewItems(id TEXT PRIMARY KEY, userId TEXT NOT NULL, problemId TEXT NOT NULL, body TEXT NOT NULL); CREATE TABLE IF NOT EXISTS notes(id TEXT PRIMARY KEY, userId TEXT NOT NULL, problemId TEXT NOT NULL, body TEXT NOT NULL); CREATE TABLE IF NOT EXISTS lists(id TEXT PRIMARY KEY, userId TEXT NOT NULL, body TEXT NOT NULL); CREATE TABLE IF NOT EXISTS cfAc(id TEXT PRIMARY KEY, userId TEXT NOT NULL, body TEXT NOT NULL);";
        command.ExecuteNonQuery();
        command.CommandText = "UPDATE submissions SET status='Interrupted' WHERE status IN ('Queued','Compiling','Running')"; command.ExecuteNonQuery();
        // Databases from before the user system lack the author column; add it in place (existing
        // rows keep NULL = anonymous/admin rather than being guessed).
        command.CommandText = "PRAGMA table_info(submissions)";
        var hasUserId = false;
        using (var columns = command.ExecuteReader()) { while (columns.Read()) if (columns.GetString(1) == "userId") hasUserId = true; }
        if (!hasUserId) { command.CommandText = "ALTER TABLE submissions ADD COLUMN userId TEXT"; command.ExecuteNonQuery(); }
        // 题库摘要列（见 ProblemSummaries）：老库缺列时原地补齐；已有行先留 NULL，由首次读取逐行回填。
        command.CommandText = "PRAGMA table_info(problems)"; var summaryColumns = new HashSet<string>(StringComparer.Ordinal);
        using (var columns = command.ExecuteReader()) { while (columns.Read()) summaryColumns.Add(columns.GetString(1)); }
        foreach (var (name, type) in SummaryColumnTypes)
            if (!summaryColumns.Contains(name)) { command.CommandText = "ALTER TABLE problems ADD COLUMN " + name + " " + type; command.ExecuteNonQuery(); }
        // 索引定义变了（比如列有增减）就重建，不吃 IF NOT EXISTS 的旧定义。
        command.CommandText = "SELECT sql FROM sqlite_master WHERE type='index' AND name='problems_summary'";
        if (!string.Equals(Squash(command.ExecuteScalar() as string ?? ""), Squash(SummaryIndexSql), StringComparison.Ordinal))
        { command.CommandText = "DROP INDEX IF EXISTS problems_summary"; command.ExecuteNonQuery(); command.CommandText = SummaryIndexSql; command.ExecuteNonQuery(); }
        if (ProblemSummaries().Count == 0 && !File.Exists(Path.Combine(Data, ".seeded")))
        {
            var seeded = new List<string>();
            foreach (var p in Examples.All()) { Save(p, true); seeded.Add(p.Id); }
            SaveContest(new Contest { Title = "入门示例", ProblemIds = seeded }, true);
            File.WriteAllText(Path.Combine(Data, ".seeded"), "1");
        }
    }
    private SqliteConnection Open() { var db = new SqliteConnection(Connection); db.Open(); return db; }
    private static string Squash(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
    // 题库列表 / 比赛展示 / 排行榜只需要摘要字段；题目题体（含测试数据）动辄几十 MB，
    // 每次请求都全量解析 SQLite 会把 /api/problems 拖到几十秒。
    // 摘要存在 problems 表的独立列里，只经覆盖索引 problems_summary 读取：这些列排在题体之后，
    // 直接从表里读要顺着溢出页链走过整个题体，等于每取一列都把库读一遍。
    // 内存缓存由 Save / Delete 增量维护；完整题体仍走 Problem(id) 单条读取。
    // 新鲜度哨兵（行数 + 最大 rowid）：跨进程直写（测试夹具、运维脚本）绕过本进程的增量维护，
    // 哨兵只做一次极轻的 COUNT/MAX 查询，发现变化就整体重建；进程内写入后同步刷新哨兵。
    public sealed record ProblemSummary(string Id, string Title, JudgeMode Mode, Limits Limits, bool Published, int Rating, string AuthorId, List<string> Tags, int TestCount);
    // 摘要列与类型：limits / tags 存紧凑 JSON，其余是标量。
    private static readonly (string Name, string Type)[] SummaryColumnTypes = [("title", "TEXT"), ("mode", "TEXT"), ("limits", "TEXT"), ("published", "INTEGER"), ("rating", "INTEGER"), ("authorId", "TEXT"), ("tags", "TEXT"), ("testCount", "INTEGER")];
    private const string SummaryIndexSql = "CREATE INDEX problems_summary ON problems(id,title,mode,limits,published,rating,authorId,tags,testCount)";
    private const string ProblemUpsert = "INSERT INTO problems(id,body,title,mode,limits,published,rating,authorId,tags,testCount) VALUES($id,$body,$title,$mode,$limits,$published,$rating,$authorId,$tags,$testCount) ON CONFLICT(id) DO UPDATE SET body=excluded.body,title=excluded.title,mode=excluded.mode,limits=excluded.limits,published=excluded.published,rating=excluded.rating,authorId=excluded.authorId,tags=excluded.tags,testCount=excluded.testCount";
    private readonly object summaryLock = new();
    private List<ProblemSummary>? summaryCache;
    private (int Count, long MaxRowId) summaryStamp;
    public List<ProblemSummary> ProblemSummaries()
    {
        lock (summaryLock)
        {
            var stamp = SummaryStamp();
            if (summaryCache != null && stamp == summaryStamp) return summaryCache.ToList();
            // 还有行没补摘要（老库首次启动，或被旧写入方绕过本类直接写了 id+body）：逐条读题体补齐后再读。
            if (ReadSummaryRows() == null) BackfillSummaries();
            var built = ReadSummaryRows() ?? [];
            summaryCache = built; summaryStamp = SummaryStamp();
            return built.ToList();
        }
    }
    // 只经覆盖索引读摘要列；遇到尚未回填的行（title 为 NULL）返回 null。
    private List<ProblemSummary>? ReadSummaryRows()
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id,title,mode,limits,published,rating,authorId,tags,testCount FROM problems INDEXED BY problems_summary ORDER BY rowid";
        using var r = cmd.ExecuteReader(); var list = new List<ProblemSummary>();
        while (r.Read())
        {
            if (r.IsDBNull(1)) return null;
            list.Add(new ProblemSummary(r.GetString(0), r.GetString(1), Enum.Parse<JudgeMode>(r.GetString(2)), Json.Read<Limits>(r.GetString(3)), r.GetInt64(4) != 0, (int)r.GetInt64(5), r.GetString(6), Json.Read<List<string>>(r.GetString(7)), (int)r.GetInt64(8)));
        }
        return list;
    }
    // 逐行回填摘要列：一次只加载一条题体，大库首次升级要持续一会儿，只发生一次；
    // 每行独立提交，中途被打断的话下次启动从剩下的行接着做。
    private void BackfillSummaries()
    {
        List<string> pending;
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id FROM problems INDEXED BY problems_summary WHERE title IS NULL ORDER BY rowid";
        using (var r = cmd.ExecuteReader()) { pending = []; while (r.Read()) pending.Add(r.GetString(0)); }
        if (pending.Count == 0) return;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Console.WriteLine($"题库摘要回填：{pending.Count} 道题（升级后首次启动只此一次）");
        foreach (var id in pending)
        {
            Problem problem;
            try { problem = Problem(id) ?? throw new InvalidDataException("题体缺失"); }
            catch (JsonException ex) { throw new InvalidDataException("题目 " + id + " 的题体无法解析：" + ex.Message, ex); }
            cmd.CommandText = "UPDATE problems SET title=$title,mode=$mode,limits=$limits,published=$published,rating=$rating,authorId=$authorId,tags=$tags,testCount=$testCount WHERE id=$id";
            cmd.Parameters.Clear(); cmd.Parameters.AddWithValue("$id", id); AddSummaryParameters(cmd, problem); cmd.ExecuteNonQuery();
            // 一条几十 MB 的题体解析完就是几百 MB 的大对象，等 GC 自己回收会在一次性回填里堆到 1 GB 以上；
            // 小内存服务器扛不住，这里逐条主动回收。
            GC.Collect();
        }
        Console.WriteLine($"题库摘要回填完成，用时 {watch.Elapsed.TotalSeconds:F0} 秒");
    }
    // 摘要列参数：与 ProblemSummary 的字段一一对应。未经校验的老题体可能缺字段，按默认值落列。
    private static void AddSummaryParameters(SqliteCommand cmd, Problem p)
    {
        cmd.Parameters.AddWithValue("$title", p.Title ?? ""); cmd.Parameters.AddWithValue("$mode", p.Mode.ToString());
        cmd.Parameters.AddWithValue("$limits", System.Text.Json.JsonSerializer.Serialize(p.Limits ?? new Limits(), Json.Compact));
        cmd.Parameters.AddWithValue("$published", p.Published ? 1 : 0); cmd.Parameters.AddWithValue("$rating", p.Rating);
        cmd.Parameters.AddWithValue("$authorId", p.AuthorId ?? ""); cmd.Parameters.AddWithValue("$tags", System.Text.Json.JsonSerializer.Serialize(p.Tags ?? [], Json.Compact));
        cmd.Parameters.AddWithValue("$testCount", p.Tests?.Count ?? 0);
    }
    private (int Count, long MaxRowId) SummaryStamp()
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*), COALESCE(MAX(rowid), 0) FROM problems";
        using var r = cmd.ExecuteReader(); r.Read();
        return (Convert.ToInt32(r.GetValue(0)), Convert.ToInt64(r.GetValue(1)));
    }
    private void SummaryUpsert(Problem p)
    {
        lock (summaryLock)
        {
            summaryCache ??= [];
            summaryCache.RemoveAll(s => s.Id == p.Id);
            summaryCache.Add(new ProblemSummary(p.Id, p.Title, p.Mode, p.Limits, p.Published, p.Rating, p.AuthorId, p.Tags, p.Tests.Count));
            summaryStamp = SummaryStamp();
        }
    }
    private void SummaryRemove(string id)
    {
        lock (summaryLock) { summaryCache?.RemoveAll(s => s.Id == id); summaryStamp = SummaryStamp(); }
    }
    public List<Problem> Problems()
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM problems ORDER BY rowid";
        using var r = cmd.ExecuteReader(); var list = new List<Problem>(); while (r.Read()) list.Add(Json.Read<Problem>(r.GetString(0))); return list;
    }
    public Problem? Problem(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM problems WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() is string s ? Json.Read<Problem>(s) : null;
    }
    // 只问「在不在」时不取题体：大题体有几十 MB，为确认存在而整条解析一遍不划算。
    private bool ProblemExists(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT 1 FROM problems WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() is not null;
    }
    public Problem Save(Problem problem, bool create)
    {
        problem.Validate(); if (create) problem.Id = Guid.NewGuid().ToString("N");
        if (!Guid.TryParseExact(problem.Id, "N", out _)) throw new InvalidDataException("无效题目编号");
        if (!create && !ProblemExists(problem.Id)) throw new KeyNotFoundException("题目不存在");
        // An immutable version directory avoids exposing partly-written data to concurrent submissions.
        var dir = Path.Combine(Data, "problems", problem.Id, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "problem.json"), Json.Write(problem));
        foreach (var t in problem.Tests) { File.WriteAllText(Path.Combine(dir, t.Name + ".in"), t.Input); File.WriteAllText(Path.Combine(dir, t.Name + ".ans"), t.Answer); }
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = ProblemUpsert;
        cmd.Parameters.AddWithValue("$id", problem.Id); cmd.Parameters.AddWithValue("$body", Json.Write(problem)); AddSummaryParameters(cmd, problem); cmd.ExecuteNonQuery();
        SummaryUpsert(problem);
        // 评测走 request.json 快照，版本目录只是存档：入库后尽力回收被取代的旧版本，防止数据题多次保存撑爆磁盘。
        // 正被占用的目录删不掉就留给定期清理（Retention）。
        foreach (var old in Directory.EnumerateDirectories(Path.Combine(Data, "problems", problem.Id)))
            if (!string.Equals(Path.GetFullPath(old), Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase))
                try { Directory.Delete(old, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return problem;
    }
    public bool Delete(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM problems WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id); var removed = cmd.ExecuteNonQuery() > 0;
        if (removed)
        {
            SummaryRemove(id);
            try { Directory.Delete(Path.Combine(Data, "problems", id), true); } catch (IOException) { }
            // Membership lives on the contest side; drop the deleted problem from every contest body.
            foreach (var contest in Contests().Where(c => c.ProblemIds.Remove(id)))
            {
                contest.Labels.Remove(id);
                using var update = db.CreateCommand(); update.CommandText = "UPDATE contests SET body=$body WHERE id=$id";
                update.Parameters.AddWithValue("$body", Json.Write(contest)); update.Parameters.AddWithValue("$id", contest.Id); update.ExecuteNonQuery();
            }
        }
        return removed;
    }
    public List<Contest> Contests()
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM contests ORDER BY rowid";
        using var r = cmd.ExecuteReader(); var list = new List<Contest>(); while (r.Read()) list.Add(Json.Read<Contest>(r.GetString(0))); return list;
    }
    public Contest? Contest(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM contests WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() is string s ? Json.Read<Contest>(s) : null;
    }
    // enforceMembership：管理端建赛 / 改赛时校验成员题「已评级 + 已绑定现存账号的出题人」；示例播种与
    // rating 结算走默认 false——结算落盘绝不能被这些门禁卡死，否则该比赛的排行榜永久不可用。
    public Contest SaveContest(Contest contest, bool create, bool enforceMembership = false)
    {
        var problems = ProblemSummaries(); var userIds = Users().Select(u => u.Id).ToHashSet();
        contest.Validate(problems.Select(p => p.Id).ToHashSet(), userIds);
        if (enforceMembership)
        {
            // 只有已评级（100–3500）的题目才能进入比赛，逼迫出题流程先完成评级。
            var unrated = problems.Where(p => contest.ProblemIds.Contains(p.Id) && p.Rating is < 100 or > 3500).ToList();
            if (unrated.Count > 0) throw new InvalidDataException("「" + string.Join("」「", unrated.Select(p => p.Title)) + "」未评级：加入比赛前必须标注 100–3500 的难度 rating");
            var unattributed = problems.Where(p => contest.ProblemIds.Contains(p.Id) && !userIds.Contains(p.AuthorId)).ToList();
            if (unattributed.Count > 0) throw new InvalidDataException("「" + string.Join("」「", unattributed.Select(p => p.Title)) + "」未指定出题人：加入比赛前请在题目编辑中绑定出题人账号");
        }
        if (create) contest.Id = Guid.NewGuid().ToString("N");
        if (!Guid.TryParseExact(contest.Id, "N", out _)) throw new InvalidDataException("无效比赛编号");
        if (!create && Contest(contest.Id) == null) throw new KeyNotFoundException("比赛不存在");
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "INSERT INTO contests(id,body) VALUES($id,$body) ON CONFLICT(id) DO UPDATE SET body=excluded.body";
        cmd.Parameters.AddWithValue("$id", contest.Id); cmd.Parameters.AddWithValue("$body", Json.Write(contest)); cmd.ExecuteNonQuery(); return contest;
    }
    public List<string> SubmissionIdsForProblem(string problemId)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id FROM submissions WHERE problemId=$pid ORDER BY createdAt";
        cmd.Parameters.AddWithValue("$pid", problemId);
        using var r = cmd.ExecuteReader(); var list = new List<string>(); while (r.Read()) list.Add(r.GetString(0)); return list;
    }
    public bool DeleteContest(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM contests WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id); var removed = cmd.ExecuteNonQuery() > 0;
        if (removed)
        {
            // rating 历史按比赛 JSON 内嵌 ContestId 记账：比赛删除后清掉对应行，避免推高 contestsPlayed。
            foreach (var userId in Users().Select(u => u.Id)) PruneRatings(db, userId, entry => entry.ContestId != id);
            using var clean = db.CreateCommand(); clean.CommandText = "DELETE FROM clarifications WHERE contestId=$cid"; clean.Parameters.AddWithValue("$cid", id); clean.ExecuteNonQuery();
        }
        return removed;
    }
    public List<User> Users()
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM users ORDER BY rowid";
        using var r = cmd.ExecuteReader(); var list = new List<User>(); while (r.Read()) list.Add(Json.Read<User>(r.GetString(0))); return list;
    }
    public User? User(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM users WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() is string s ? Json.Read<User>(s) : null;
    }
    public User? UserByStudentId(string studentId)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM users WHERE studentId=$sid"; cmd.Parameters.AddWithValue("$sid", studentId);
        return cmd.ExecuteScalar() is string s ? Json.Read<User>(s) : null;
    }
    public User SaveUser(User user, bool create)
    {
        // 个人训练站模式下 StudentId 按「用户名」语义校验（见 User.Validate）；比赛模式保持学号规则。
        user.Validate(ServerSettings.PersonalMode(Data));
        if (create) user.Id = Guid.NewGuid().ToString("N");
        if (!Guid.TryParseExact(user.Id, "N", out _)) throw new InvalidDataException("无效用户编号");
        if (!create && User(user.Id) == null) throw new KeyNotFoundException("用户不存在");
        // Uniqueness is checked case-insensitively in code; the NOCASE UNIQUE index on studentId is
        // only a backstop against concurrent registrations.
        var others = Users().Where(u => u.Id != user.Id).ToList();
        if (others.Any(u => u.StudentId.Equals(user.StudentId, StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("该学号已注册");
        if (others.Any(u => u.Email.Equals(user.Email, StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("该邮箱已注册");
        if (!string.IsNullOrEmpty(user.CodeforcesHandle) && others.Any(u => u.CodeforcesHandle.Equals(user.CodeforcesHandle, StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("该 Codeforces 账号已被其他用户绑定");
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "INSERT INTO users(id,studentId,body) VALUES($id,$sid,$body) ON CONFLICT(id) DO UPDATE SET studentId=excluded.studentId, body=excluded.body";
        cmd.Parameters.AddWithValue("$id", user.Id); cmd.Parameters.AddWithValue("$sid", user.StudentId); cmd.Parameters.AddWithValue("$body", Json.Write(user));
        cmd.ExecuteNonQuery(); return user;
    }
    public bool DeleteUser(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM users WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id); var removed = cmd.ExecuteNonQuery() > 0;
        if (removed)
        {
            // 账号删除后清掉其全部引用：题目的出题人绑定与比赛的出题/内测名单，避免后续保存被“不存在的账号”卡住。
            // 先按摘要定位受影响的题，再逐条读题体改写出题人：账号删除是低频管理操作，但不为此把整个题库读进内存。
            foreach (var summary in ProblemSummaries().Where(p => p.AuthorId == id))
            {
                var problem = Problem(summary.Id);
                if (problem == null || problem.AuthorId != id) continue;
                problem.AuthorId = "";
                using var update = db.CreateCommand(); update.CommandText = ProblemUpsert;
                update.Parameters.AddWithValue("$id", problem.Id); update.Parameters.AddWithValue("$body", Json.Write(problem)); AddSummaryParameters(update, problem); update.ExecuteNonQuery();
                SummaryUpsert(problem);
            }
            foreach (var contest in Contests().Where(c => c.SetterIds.Remove(id) | c.TesterIds.Remove(id)))
            {
                using var update = db.CreateCommand(); update.CommandText = "UPDATE contests SET body=$body WHERE id=$cid";
                update.Parameters.AddWithValue("$body", Json.Write(contest)); update.Parameters.AddWithValue("$cid", contest.Id); update.ExecuteNonQuery();
            }
        }
        return removed;
    }
    // —— 校内 rating 历史：一场已结算的 rated 比赛对应每个参与者一行 ——
    public void AddRating(string userId, RatingEntry entry)
    {
        var id = Guid.NewGuid().ToString("N");
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "INSERT INTO ratings(id,userId,body) VALUES($id,$uid,$body)";
        cmd.Parameters.AddWithValue("$id", id); cmd.Parameters.AddWithValue("$uid", userId); cmd.Parameters.AddWithValue("$body", Json.Write(entry));
        cmd.ExecuteNonQuery();
    }
    public List<RatingEntry> Ratings(string userId)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM ratings WHERE userId=$uid ORDER BY rowid";
        cmd.Parameters.AddWithValue("$uid", userId);
        using var r = cmd.ExecuteReader(); var list = new List<RatingEntry>(); while (r.Read()) list.Add(Json.Read<RatingEntry>(r.GetString(0))); return list;
    }
    // 删除调用方谓词不保留的 rating 行（比赛删除 / 孤儿清洗共用）。
    private static void PruneRatings(SqliteConnection db, string userId, Func<RatingEntry, bool> keep)
    {
        using var select = db.CreateCommand(); select.CommandText = "SELECT id, body FROM ratings WHERE userId=$uid";
        select.Parameters.AddWithValue("$uid", userId);
        var doomed = new List<(string Id, RatingEntry Entry)>();
        using (var r = select.ExecuteReader()) while (r.Read()) doomed.Add((r.GetString(0), Json.Read<RatingEntry>(r.GetString(1))));
        foreach (var (id, entry) in doomed.Where(x => !keep(x.Entry)))
        {
            using var del = db.CreateCommand(); del.CommandText = "DELETE FROM ratings WHERE id=$id"; del.Parameters.AddWithValue("$id", id); del.ExecuteNonQuery();
        }
    }
    // 一次性清洗指向已不存在比赛的 rating 行（历史数据修复用）。
    public int PruneOrphanRatings()
    {
        using var db = Open();
        var known = Contests().Select(c => c.Id).ToHashSet();
        var removed = 0;
        foreach (var userId in Users().Select(u => u.Id))
        {
            using var select = db.CreateCommand(); select.CommandText = "SELECT id, body FROM ratings WHERE userId=$uid";
            select.Parameters.AddWithValue("$uid", userId);
            var doomed = new List<string>();
            using (var r = select.ExecuteReader()) while (r.Read()) if (!known.Contains(Json.Read<RatingEntry>(r.GetString(1)).ContestId)) doomed.Add(r.GetString(0));
            foreach (var id in doomed) { using var del = db.CreateCommand(); del.CommandText = "DELETE FROM ratings WHERE id=$id"; del.Parameters.AddWithValue("$id", id); removed += del.ExecuteNonQuery(); }
        }
        return removed;
    }
    // —— 比赛公告与提问：管理员发公告（userId=null），选手提问，回答可公开 ——
    public Clarification AddClarification(Clarification c)
    {
        if (c.Id.Length == 0) c = c with { Id = Guid.NewGuid().ToString("N") };
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "INSERT INTO clarifications(id,contestId,body) VALUES($id,$cid,$body)";
        cmd.Parameters.AddWithValue("$id", c.Id); cmd.Parameters.AddWithValue("$cid", c.ContestId); cmd.Parameters.AddWithValue("$body", Json.Write(c)); cmd.ExecuteNonQuery(); return c;
    }
    public List<Clarification> Clarifications(string contestId)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM clarifications WHERE contestId=$cid ORDER BY rowid";
        cmd.Parameters.AddWithValue("$cid", contestId);
        using var r = cmd.ExecuteReader(); var list = new List<Clarification>(); while (r.Read()) list.Add(Json.Read<Clarification>(r.GetString(0))); return list;
    }
    public Clarification? Clarification(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM clarifications WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() is string s ? Json.Read<Clarification>(s) : null;
    }
    public void SaveClarification(Clarification c)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "UPDATE clarifications SET body=$body WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", c.Id); cmd.Parameters.AddWithValue("$body", Json.Write(c)); cmd.ExecuteNonQuery();
    }
    public bool DeleteClarification(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM clarifications WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id); return cmd.ExecuteNonQuery() > 0;
    }
    // —— 荣誉 / 处罚 CRUD ——
    public List<HonorDef> HonorDefs()
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM honors ORDER BY rowid";
        using var r = cmd.ExecuteReader(); var list = new List<HonorDef>(); while (r.Read()) list.Add(Json.Read<HonorDef>(r.GetString(0))); return list;
    }
    public HonorDef? HonorDefById(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM honors WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() is string s ? Json.Read<HonorDef>(s) : null;
    }
    public HonorDef SaveHonorDef(HonorDef def, bool create)
    {
        def.Validate();
        if (create) def.Id = Guid.NewGuid().ToString("N");
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO honors(id,body) VALUES($id,$body) ON CONFLICT(id) DO UPDATE SET body=excluded.body";
        cmd.Parameters.AddWithValue("$id", def.Id); cmd.Parameters.AddWithValue("$body", Json.Write(def)); cmd.ExecuteNonQuery(); return def;
    }
    public bool DeleteHonorDef(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM honors WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }
    public List<UserHonor> UserHonors(string userId)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM userHonors WHERE userId=$uid ORDER BY rowid";
        cmd.Parameters.AddWithValue("$uid", userId);
        using var r = cmd.ExecuteReader(); var list = new List<UserHonor>(); while (r.Read()) list.Add(Json.Read<UserHonor>(r.GetString(0))); return list;
    }
    public List<UserHonor> AllUserHonors()
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM userHonors ORDER BY rowid";
        using var r = cmd.ExecuteReader(); var list = new List<UserHonor>(); while (r.Read()) list.Add(Json.Read<UserHonor>(r.GetString(0))); return list;
    }
    public UserHonor SaveUserHonor(UserHonor uh, bool create)
    {
        if (create) uh.Id = Guid.NewGuid().ToString("N");
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO userHonors(id,userId,body) VALUES($id,$uid,$body) ON CONFLICT(id) DO UPDATE SET body=excluded.body";
        cmd.Parameters.AddWithValue("$id", uh.Id); cmd.Parameters.AddWithValue("$uid", uh.UserId); cmd.Parameters.AddWithValue("$body", Json.Write(uh)); cmd.ExecuteNonQuery(); return uh;
    }
    public bool DeleteUserHonor(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM userHonors WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }
    // 每日一题：id 即日期（yyyy-MM-dd），一天至多一条。
    public DailyChallenge? DailyGet(string date)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM daily WHERE id=$id"; cmd.Parameters.AddWithValue("$id", date);
        using var r = cmd.ExecuteReader(); return r.Read() ? Json.Read<DailyChallenge>(r.GetString(0)) : null;
    }
    public List<DailyChallenge> AllDailies()
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM daily ORDER BY id";
        using var r = cmd.ExecuteReader(); var list = new List<DailyChallenge>(); while (r.Read()) list.Add(Json.Read<DailyChallenge>(r.GetString(0))); return list;
    }
    public DailyChallenge DailySave(DailyChallenge d)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO daily(id,body) VALUES($id,$body) ON CONFLICT(id) DO UPDATE SET body=excluded.body";
        cmd.Parameters.AddWithValue("$id", d.Date); cmd.Parameters.AddWithValue("$body", Json.Write(d)); cmd.ExecuteNonQuery(); return d;
    }
    public bool DailyDelete(string date)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM daily WHERE id=$id"; cmd.Parameters.AddWithValue("$id", date);
        return cmd.ExecuteNonQuery() > 0;
    }
    // —— 站内消息：事件写入 + 用户的收件箱（最新在前） + 未读数 + 标记已读 ——
    public Notification AddNotification(Notification n)
    {
        if (n.Id.Length == 0) n.Id = Guid.NewGuid().ToString("N");
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO notifications(id,userId,body) VALUES($id,$uid,$body)";
        cmd.Parameters.AddWithValue("$id", n.Id); cmd.Parameters.AddWithValue("$uid", n.UserId); cmd.Parameters.AddWithValue("$body", Json.Write(n)); cmd.ExecuteNonQuery(); return n;
    }
    public List<Notification> Notifications(string userId, int limit = 50)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM notifications WHERE userId=$uid ORDER BY rowid DESC LIMIT $lim";
        cmd.Parameters.AddWithValue("$uid", userId); cmd.Parameters.AddWithValue("$lim", limit);
        using var r = cmd.ExecuteReader(); var list = new List<Notification>(); while (r.Read()) list.Add(Json.Read<Notification>(r.GetString(0))); return list;
    }
    public int UnreadCount(string userId) => Notifications(userId, 500).Count(n => !n.Read);
    public void MarkNotificationsRead(string userId, List<string>? ids = null)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        var list = Notifications(userId, 500).Where(n => !n.Read && (ids == null || ids.Contains(n.Id))).ToList();
        foreach (var n in list) { n.Read = true; cmd.CommandText = "UPDATE notifications SET body=$body WHERE id=$id"; cmd.Parameters.Clear(); cmd.Parameters.AddWithValue("$id", n.Id); cmd.Parameters.AddWithValue("$body", Json.Write(n)); cmd.ExecuteNonQuery(); }
    }
    public Sanction AddSanction(Sanction sc)
    {
        if (sc.Id.Length == 0) sc.Id = Guid.NewGuid().ToString("N");
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO sanctions(id,userId,body) VALUES($id,$uid,$body)";
        cmd.Parameters.AddWithValue("$id", sc.Id); cmd.Parameters.AddWithValue("$uid", sc.UserId); cmd.Parameters.AddWithValue("$body", Json.Write(sc)); cmd.ExecuteNonQuery(); return sc;
    }
    public List<Sanction> Sanctions(string userId)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM sanctions WHERE userId=$uid ORDER BY rowid";
        cmd.Parameters.AddWithValue("$uid", userId);
        using var r = cmd.ExecuteReader(); var list = new List<Sanction>(); while (r.Read()) list.Add(Json.Read<Sanction>(r.GetString(0))); return list;
    }
    // 撤销处罚记录（管理员误操作或申诉通过；rating/clown 的数值与头衔不自动回滚，需管理员另行调整）。
    public bool DeleteSanction(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM sanctions WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }
    // 贡献值增减（下限 0）。
    public int AddContribution(string userId, int delta)
    {
        var user = User(userId) ?? throw new KeyNotFoundException("用户不存在");
        user.Contribution = Math.Max(0, user.Contribution + delta);
        SaveUser(user, false);
        return user.Contribution;
    }
    // —— 错题本：一人一题一条（GUID 主键；一题一条的唯一性在调用方保证，这里提供按 (user, problem) 取单条） ——
    public List<ReviewItem> ReviewItems(string userId)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT body FROM reviewItems WHERE userId=$uid ORDER BY rowid";
        cmd.Parameters.AddWithValue("$uid", userId);
        using var r = cmd.ExecuteReader(); var list = new List<ReviewItem>(); while (r.Read()) list.Add(Json.Read<ReviewItem>(r.GetString(0))); return list;
    }
    public ReviewItem? ReviewItem(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM reviewItems WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() is string s ? Json.Read<ReviewItem>(s) : null;
    }
    public ReviewItem? ReviewItemFor(string userId, string problemId)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT body FROM reviewItems WHERE userId=$uid AND problemId=$pid LIMIT 1";
        cmd.Parameters.AddWithValue("$uid", userId); cmd.Parameters.AddWithValue("$pid", problemId);
        using var r = cmd.ExecuteReader(); return r.Read() ? Json.Read<ReviewItem>(r.GetString(0)) : null;
    }
    public ReviewItem SaveReviewItem(ReviewItem item)
    {
        if (item.Id.Length == 0) item.Id = Guid.NewGuid().ToString("N");
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO reviewItems(id,userId,problemId,body) VALUES($id,$uid,$pid,$body) ON CONFLICT(id) DO UPDATE SET body=excluded.body";
        cmd.Parameters.AddWithValue("$id", item.Id); cmd.Parameters.AddWithValue("$uid", item.UserId); cmd.Parameters.AddWithValue("$pid", item.ProblemId); cmd.Parameters.AddWithValue("$body", Json.Write(item));
        cmd.ExecuteNonQuery(); return item;
    }
    public bool DeleteReviewItem(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM reviewItems WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }
    // —— 题目笔记：一人一题一条；清空正文即删除 ——
    public Note? Note(string userId, string problemId)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT body FROM notes WHERE userId=$uid AND problemId=$pid LIMIT 1";
        cmd.Parameters.AddWithValue("$uid", userId); cmd.Parameters.AddWithValue("$pid", problemId);
        using var r = cmd.ExecuteReader(); return r.Read() ? Json.Read<Note>(r.GetString(0)) : null;
    }
    public List<Note> Notes(string userId)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT body FROM notes WHERE userId=$uid ORDER BY rowid DESC";
        cmd.Parameters.AddWithValue("$uid", userId);
        using var r = cmd.ExecuteReader(); var list = new List<Note>(); while (r.Read()) list.Add(Json.Read<Note>(r.GetString(0))); return list;
    }
    public Note SaveNote(Note note)
    {
        if (note.Id.Length == 0) note.Id = Guid.NewGuid().ToString("N");
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO notes(id,userId,problemId,body) VALUES($id,$uid,$pid,$body) ON CONFLICT(id) DO UPDATE SET body=excluded.body";
        cmd.Parameters.AddWithValue("$id", note.Id); cmd.Parameters.AddWithValue("$uid", note.UserId); cmd.Parameters.AddWithValue("$pid", note.ProblemId); cmd.Parameters.AddWithValue("$body", Json.Write(note));
        cmd.ExecuteNonQuery(); return note;
    }
    public bool DeleteNote(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM notes WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }
    // —— 题单/收藏夹：一人多个清单（rowid 倒序 = 最新创建在前） ——
    public List<ProblemList> Lists(string userId)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT body FROM lists WHERE userId=$uid ORDER BY rowid DESC";
        cmd.Parameters.AddWithValue("$uid", userId);
        using var r = cmd.ExecuteReader(); var list = new List<ProblemList>(); while (r.Read()) list.Add(Json.Read<ProblemList>(r.GetString(0))); return list;
    }
    public ProblemList? List(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM lists WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() is string s ? Json.Read<ProblemList>(s) : null;
    }
    public ProblemList SaveList(ProblemList list)
    {
        if (list.Id.Length == 0) list.Id = Guid.NewGuid().ToString("N");
        list.Validate();
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO lists(id,userId,body) VALUES($id,$uid,$body) ON CONFLICT(id) DO UPDATE SET body=excluded.body";
        cmd.Parameters.AddWithValue("$id", list.Id); cmd.Parameters.AddWithValue("$uid", list.UserId); cmd.Parameters.AddWithValue("$body", Json.Write(list));
        cmd.ExecuteNonQuery(); return list;
    }
    public bool DeleteList(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM lists WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }
    // —— CF AC 历史清单：每用户每题一条（id = userId:key，同步全量刷新 = 清空重写，单条 upsert 幂等） ——
    public List<CfAcRecord> CfAcItems(string userId)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT body FROM cfAc WHERE userId=$uid ORDER BY rowid DESC";
        cmd.Parameters.AddWithValue("$uid", userId);
        using var r = cmd.ExecuteReader(); var list = new List<CfAcRecord>(); while (r.Read()) list.Add(Json.Read<CfAcRecord>(r.GetString(0))); return list;
    }
    public void SaveCfAc(CfAcRecord record)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO cfAc(id,userId,body) VALUES($id,$uid,$body) ON CONFLICT(id) DO UPDATE SET body=excluded.body";
        cmd.Parameters.AddWithValue("$id", record.UserId + ":" + record.Key); cmd.Parameters.AddWithValue("$uid", record.UserId); cmd.Parameters.AddWithValue("$body", Json.Write(record));
        cmd.ExecuteNonQuery();
    }
    public void ClearCfAc(string userId)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM cfAc WHERE userId=$uid"; cmd.Parameters.AddWithValue("$uid", userId);
        cmd.ExecuteNonQuery();
    }
    public string SubmissionDir(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new KeyNotFoundException("提交不存在");
        return Path.Combine(Data, "submissions", id);
    }
    // Toolkit snapshots are shared: every submission used to carry a private copy of toolkit/
    // (about 1.2 MB) although the vendored headers only change with a toolkit upgrade. The live
    // toolkit is frozen once per content fingerprint under <data>/toolkit/<fingerprint>/, and
    // rejudging passes the original snapshot path through untouched.
    private static readonly object ToolkitGate = new();
    private string ToolkitSnapshot(string source)
    {
        var files = Directory.GetFiles(source).OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal).ToList();
        var stamp = string.Join("\n", files.Select(p => { var info = new FileInfo(p); return info.Name + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks; }));
        var fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(stamp)))[..16].ToLowerInvariant();
        var dir = Path.Combine(Data, "toolkit", fingerprint);
        lock (ToolkitGate)
        {
            if (files.Count > 0 && !File.Exists(Path.Combine(dir, Path.GetFileName(files[0]))))
            {
                Directory.CreateDirectory(dir);
                foreach (var path in files) File.Copy(path, Path.Combine(dir, Path.GetFileName(path)), true);
            }
        }
        return dir;
    }
    public Submission AddSubmission(Problem problem, string source, string compiler, string? userId = null, string? originalToolkit = null)
    {
        if (string.IsNullOrEmpty(source) || source.Length > 1048576) throw new InvalidDataException("代码不能为空或超过 1 MiB");
        if (problem.Tests.Count == 0) throw new InvalidDataException("请先添加测试数据");
        var id = Guid.NewGuid().ToString("N"); var dir = SubmissionDir(id); Directory.CreateDirectory(dir);
        var toolkit = originalToolkit ?? ToolkitSnapshot(Path.Combine(Root, "toolkit"));
        File.WriteAllText(Path.Combine(dir, "source.cpp"), source);
        // meta.json is the small sidecar the submission views read (title, mode, limits, test
        // count); request.json next to it is the full problem snapshot and can be tens of MB.
        File.WriteAllText(Path.Combine(dir, "meta.json"), Json.Write(new SubmissionContext(problem.Title, problem.Mode, problem.Limits, problem.Tests.Count)));
        File.WriteAllText(Path.Combine(dir, "request.json"), Json.Write(new JudgeRequest(id, problem, source, compiler, toolkit, Path.Combine(dir, "work"))));
        File.WriteAllText(Path.Combine(dir, "result.json"), Json.Write(new JudgeResult()));
        var s = new Submission(id, problem.Id, problem.Title, problem.Mode, "Queued", DateTimeOffset.UtcNow, userId);
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "INSERT INTO submissions(id,problemId,title,mode,status,createdAt,userId) VALUES($id,$pid,$title,$mode,$status,$date,$uid)";
        cmd.Parameters.AddWithValue("$id", id); cmd.Parameters.AddWithValue("$pid", s.ProblemId); cmd.Parameters.AddWithValue("$title", s.Title); cmd.Parameters.AddWithValue("$mode", s.Mode.ToString()); cmd.Parameters.AddWithValue("$status", s.Status); cmd.Parameters.AddWithValue("$date", s.CreatedAt.ToString("O")); cmd.Parameters.AddWithValue("$uid", (object?)userId ?? DBNull.Value); cmd.ExecuteNonQuery(); return s;
    }
    private const string SubmissionColumns = "id, problemId, title, mode, status, createdAt, userId";
    private static Submission ReadSubmission(SqliteDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), Enum.Parse<JudgeMode>(r.GetString(3)), r.GetString(4), DateTimeOffset.Parse(r.GetString(5)), r.IsDBNull(6) ? null : r.GetString(6));
    public List<Submission> Submissions()
        => QuerySubmissions();
    public List<Submission> AllSubmissions()
        => QuerySubmissions(limit: null);
    public List<Submission> QuerySubmissions(string? userId = null, string? status = null, string? problemId = null, int? limit = 200)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        List<string> clauses = [];
        if (userId != null) { clauses.Add("userId=$user"); cmd.Parameters.AddWithValue("$user",userId); }
        if (!string.IsNullOrEmpty(status)) { clauses.Add("status=$status"); cmd.Parameters.AddWithValue("$status",status); }
        if (!string.IsNullOrEmpty(problemId)) { clauses.Add("problemId=$problem"); cmd.Parameters.AddWithValue("$problem",problemId); }
        cmd.CommandText = $"SELECT {SubmissionColumns} FROM submissions" + (clauses.Count>0 ? " WHERE "+string.Join(" AND ",clauses) : "") + " ORDER BY createdAt DESC";
        if (limit.HasValue) { cmd.CommandText += " LIMIT $limit"; cmd.Parameters.AddWithValue("$limit",Math.Clamp(limit.Value,1,500)); }
        using var r = cmd.ExecuteReader(); List<Submission> list = []; while (r.Read()) list.Add(ReadSubmission(r)); return list;
    }
    public void DeleteSubmission(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM submissions WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id); cmd.ExecuteNonQuery();
    }
    public Submission? Submission(string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = $"SELECT {SubmissionColumns} FROM submissions WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader(); return r.Read() ? ReadSubmission(r) : null;
    }
    public void Status(string id, string status)
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "UPDATE submissions SET status=$status WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id); cmd.Parameters.AddWithValue("$status", status); cmd.ExecuteNonQuery();
    }
    public JudgeResult Result(string id)
    {
        var s = Submission(id) ?? throw new KeyNotFoundException("提交不存在");
        using var file = new FileStream(Path.Combine(SubmissionDir(id), "result.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file);
        var r = Json.Read<JudgeResult>(reader.ReadToEnd());
        if (s.Status == "Interrupted") { r.Status = "Interrupted"; r.Message = "服务重启时评测未完成，请重新评测"; }
        if (s.Status == "Cancelled") { r.Status = "Cancelled"; r.Message = "评测已取消"; }
        return r;
    }
}
