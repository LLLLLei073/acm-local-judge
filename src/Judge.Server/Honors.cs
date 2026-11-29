// 荣誉与处罚域：管理员可定制的勋章/头衔目录、用户授予记录、警告与处罚记录。
namespace Judge.Server;

// 荣誉目录项（管理员定制）：medal=勋章（资料页勋章墙），title=头衔（名字旁 chip）。
public record HonorDef
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "medal"; // medal | title
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "";      // emoji
    public string Color { get; set; } = "";     // hex，如 #d97a1a
    public string Description { get; set; } = "";

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 40) throw new InvalidDataException("荣誉名称应为 1–40 字符");
        if (Type is not ("medal" or "title")) throw new InvalidDataException("荣誉类型应为 medal 或 title");
        if (Icon.Length > 16) throw new InvalidDataException("图标过长");
        if (Color is { Length: > 0 } c && !System.Text.RegularExpressions.Regex.IsMatch(c, @"^#[0-9a-fA-F]{6}$")) throw new InvalidDataException("颜色应为 #RRGGBB 格式");
        if (Description.Length > 200) throw new InvalidDataException("描述不能超过 200 字符");
    }
}

// 用户获得的荣誉（勋章或头衔）。
public record UserHonor
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string HonorId { get; set; } = "";
    public string? ContestId { get; set; }   // 关联比赛（自动规则/处罚溯源）
    public string ProblemId { get; set; } = ""; // 关联题目（一血溯源；body JSON 存储，旧记录默认空串）
    public string Source { get; set; } = "manual"; // manual | auto
    public DateTimeOffset GrantedAt { get; set; } = DateTimeOffset.UtcNow;
}

// 警告与处罚记录：warn=警告，rating=扣 rating 处罚，clown=小丑头衔（娱乐赛作弊）。
public record Sanction
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Kind { get; set; } = "warn"; // warn | rating | clown
    public string Reason { get; set; } = "";
    public string? ContestId { get; set; }
    public int? RatingDelta { get; set; }      // rating 处罚的实际扣分数（负数）
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
