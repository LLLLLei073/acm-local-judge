// 题目笔记：一人一题一条的 Markdown 便签（解题思路/坑点）；清空正文即删除，随错题本复习时查看。
namespace Judge.Server;

public record Note
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string ProblemId { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
