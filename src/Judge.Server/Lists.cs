// 题单/收藏夹：个人自建的练习清单（如「CF 1500–1600 DP 专题」），题目顺序即练习顺序；
// 勾题进度不落库，由提交状态（AC/尝试过）实时推导。一人可建多个，归属校验在端点层。
namespace Judge.Server;

public record ProblemList
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> ProblemIds { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > 60) throw new InvalidDataException("题单标题应为 1–60 字符");
        if (Description.Length > 500) throw new InvalidDataException("题单描述不能超过 500 字符");
        if (ProblemIds.Count > 200) throw new InvalidDataException("单个题单最多 200 道题");
        if (ProblemIds.Distinct().Count() != ProblemIds.Count) throw new InvalidDataException("题单内题目不能重复");
    }
}
