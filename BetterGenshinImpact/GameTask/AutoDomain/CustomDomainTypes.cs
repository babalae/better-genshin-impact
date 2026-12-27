namespace BetterGenshinImpact.GameTask.AutoDomain;

/// <summary>
/// 自定义秘境可选的类型，取值与 tp.json 中秘境传送点的 type 一致。
/// </summary>
public static class CustomDomainTypes
{
    /// <summary>圣遗物秘境（祝圣秘境）。</summary>
    public const string Blessing = "BlessDomain";

    /// <summary>武器突破素材秘境（炼武秘境）。</summary>
    public const string Forgery = "ForgeryDomain";

    /// <summary>天赋突破素材秘境（精通秘境）。</summary>
    public const string Mastery = "MasteryDomain";

    /// <summary>是否为支持的秘境类型。</summary>
    /// <param name="type">秘境类型。</param>
    /// <returns>是三种材料秘境之一时返回 true。</returns>
    public static bool IsValid(string? type) => type is Blessing or Forgery or Mastery;

    /// <summary>秘境类型的简体中文名称，用于秘境选择框的标签与日志。</summary>
    /// <param name="type">秘境类型。</param>
    /// <returns>类型名称；无效类型返回“未知类型”。</returns>
    public static string GetLabel(string? type) => type switch
    {
        Blessing => "圣遗物",
        Forgery => "武器突破素材",
        Mastery => "天赋突破素材",
        _ => "未知类型"
    };
}
