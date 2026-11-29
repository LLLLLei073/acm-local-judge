namespace Judge.Server;

// 比赛公告与提问：管理员发公告（UserId=null、Public=true 即公告）；选手提问可关联某题，
// 管理员回答后可设为公开（所有登录选手可见），未公开的仅提问者与管理员可见。
// Kind 区分渠道：question=赛时问题反馈（running/open 可提问）；discussion=讨论版（开赛前/结束后
// 可发言、互相评论，赛时锁定以防讨论泄露题解）。Official=出题组或管理员发布的讨论帖（声明/题解）。
public record Clarification
{
    public string Id { get; set; } = "";
    public string ContestId { get; set; } = "";
    public string? UserId { get; set; }
    public string? ProblemId { get; set; }
    public string Question { get; set; } = "";
    public string Answer { get; set; } = "";
    public bool Public { get; set; }
    public string Kind { get; set; } = "question"; // question | discussion
    public bool Official { get; set; }
    public List<ClarificationComment> Comments { get; set; } = []; // 讨论帖的评论（嵌入 body JSON，无需新表）
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? AnsweredAt { get; set; }
}

// 讨论帖评论：CF 式层级回复——ParentId 为空是顶层评论，否则为对某条评论的回复；作者与管理员可删除。
// 官方身份不在评论上存储：投影时按「作者是否在本场出题/内测名单」动态判定（名单变动即时生效）。
public record ClarificationComment
{
    public string Id { get; set; } = "";
    public string ParentId { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Content { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
