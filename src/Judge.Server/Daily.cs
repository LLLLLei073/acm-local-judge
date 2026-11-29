// 每日一题：一天一题的活动入口。手动指定优先，未指定的日期由 HonorsAuto.PickDaily 按日期哈希
// 从已发布题库自动轮换兜底（同一天所有人看到同一题，稳定可复现）；记录落库后保持稳定。
namespace Judge.Server;

public record DailyChallenge
{
    public string Id { get; set; } = "";   // 即日期 yyyy-MM-dd，一天至多一条记录
    public string Date { get; set; } = "";
    public string ProblemId { get; set; } = "";
    public string Source { get; set; } = "auto"; // manual | auto
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
