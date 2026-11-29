// 站内消息：事件驱动的一次性通知（评论/回复/官方回答/rating 结算与处罚/荣誉授予）。
// 在事件发生的写入点创建；Read 由用户在消息中心标记。
namespace Judge.Server;

public record Notification
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Type { get; set; } = ""; // comment | reply | answer | rating | sanction | honor
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string? ContestId { get; set; }  // 关联比赛（前端按类型跳转：讨论页/排行榜/个人设置）
    public bool Read { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
