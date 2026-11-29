// 查重域：源码归一化 → token n-gram 集合 → 两两 Jaccard 相似度报告。
namespace Judge.Server;

public static class Plagiarism
{
    // 归一化：去 // 与 /* */ 注释、去字符串字面量内容、折叠所有空白，便于结构比对。
    public static string Normalize(string source)
    {
        var noBlock = System.Text.RegularExpressions.Regex.Replace(source, @"/\*[\s\S]*?\*/", " ");
        var noLine = System.Text.RegularExpressions.Regex.Replace(noBlock, @"//[^\n]*", "");
        // 去字符串字面量内容（保留引号占位），避免字符串恰好相同导致误报放大。
        var noStr = System.Text.RegularExpressions.Regex.Replace(noLine, @"""(?:[^""\\]|\\.)*""", @"""""");
        var tokens = System.Text.RegularExpressions.Regex.Matches(noStr, @"[A-Za-z_][A-Za-z0-9_]*|\d+|[^\s]");
        return string.Join(" ", tokens.Select(m => m.Value.ToLowerInvariant()));
    }

    public static HashSet<string> NGrams(string normalizedText, int n = 4)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var parts = normalizedText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i + n <= parts.Length; i++)
            set.Add(string.Join(' ', parts.Skip(i).Take(n)));
        return set;
    }

    public static double Jaccard(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return 0;
        int inter = a.Count(x => b.Contains(x));
        return (double)inter / (a.Count + b.Count - inter);
    }

    // 报告：对提交按用户聚合（每用户保留 gram 最多的最新代表提交），两两 Jaccard ≥ threshold 的用户对。
    public static List<(string UserA, string SubA, string UserB, string SubB, double Similarity)> FindPairs(
        List<(string UserId, string SubmissionId, string Source)> submissions, double threshold)
    {
        var best = new Dictionary<string, (string SubId, HashSet<string> Grams)>(StringComparer.Ordinal);
        foreach (var (userId, subId, source) in submissions)
        {
            var grams = NGrams(Normalize(source));
            if (!best.TryGetValue(userId, out var prev) || grams.Count > prev.Grams.Count)
                best[userId] = (subId, grams);
        }
        var users = best.Keys.OrderBy(x => x, StringComparer.Ordinal).ToList();
        var report = new List<(string UserA, string SubA, string UserB, string SubB, double Sim)>();
        for (int i = 0; i < users.Count; i++)
            for (int j = i + 1; j < users.Count; j++)
            {
                var sim = Jaccard(best[users[i]].Grams, best[users[j]].Grams);
                if (sim >= threshold)
                    report.Add((users[i], best[users[i]].SubId, users[j], best[users[j]].SubId, Math.Round(sim, 4)));
            }
        return report;
    }
}
