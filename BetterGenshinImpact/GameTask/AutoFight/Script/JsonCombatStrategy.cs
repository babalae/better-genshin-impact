using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GameTask.AutoFight.Script;

/// <summary>
/// JSON 战斗策略 — 顶层模型
/// </summary>
public class JsonCombatStrategy
{
    public JsonInfo Info { get; set; } = new();
    public List<JsonAction> Actions { get; set; } = [];

    /// <summary>
    /// 从所有动作节点的 Character 字段合并去重，得到策略涉及的角色列表
    /// </summary>
    public List<string> GetCharacterNames()
    {
        return Actions
            .Select(a => a.Character)
            .Where(c => !string.IsNullOrEmpty(c))
            .Distinct()
            .ToList();
    }
}

/// <summary>
/// 策略元信息
/// </summary>
public class JsonInfo
{
    /// <summary>策略名称</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>作者</summary>
    public string Author { get; set; } = string.Empty;

    /// <summary>自定义配置</summary>
    public Dictionary<string, object>? Config { get; set; }

    /// <summary>战斗前动作列表</summary>
    public List<string> PreActions { get; set; } = [];
}

/// <summary>
/// 单个动作节点
/// </summary>
public class JsonAction
{
    /// <summary>
    /// 动作名称（可选）：用于日志输出、按名称查询执行历史（since/count/last-exec）及条件词法的连字符合并；
    /// 不允许与内置条件函数同名，不允许包含逗号或无法作为条件标识符解析的字符（解析策略时校验）
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>执行动作的角色名（为空时使用当前角色）</summary>
    public string Character { get; set; } = string.Empty;

    /// <summary>动作指令字符串（如：keydown(VK_LBUTTON),wait(1),keyup(VK_LBUTTON)）</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>触发条件</summary>
    public JsonCondition Condition { get; set; } = new();

    /// <summary>动作索引（用于排序和引用）</summary>
    public int Index { get; set; }

    /// <summary>
    /// 动作执行后确保E技能进入冷却（释放成功），至多重试3次
    /// </summary>
    public bool EnsureCast { get; set; } = false;

    /// <summary>
    /// 红箭头索敌：off 禁用，aim 持续对准，aimAndMove 额外在红箭头可见时按住前进键。
    /// 兼容旧布尔值 false/true，分别映射为 off/aim。开启时动作开始前用 moveby 单次大位移将视角拉到最低俯视，
    /// 动作执行期间启动异步任务持续用 moveby 左右旋转视角（每次附带向下下压保持最低），
    /// 使最接近屏幕正上方的红色箭头尽量对准屏幕正上方；动作期间持续索敌循环被排他关闭。
    /// 该动作结束后，若下一动作未开启本字段，则在下一动作开始时点按一次鼠标中键回正视角；
    /// 战斗结束（最后执行的动作仍开启本字段）时同样回正一次。
    /// </summary>
    [JsonConverter(typeof(RedArrowAimConverter))]
    public string RedArrowAim
    {
        get => _redArrowAim;
        set => _redArrowAim = value?.Trim().ToLowerInvariant() switch
        {
            "true" or "aim" => "aim",
            "aimandmove" => "aimAndMove",
            _ => "off"
        };
    }

    // 缺省和未知模式均不开启索敌。
    private string _redArrowAim = "off";

    /// <summary>
    /// 额外优先级条目：同一动作在不同条件下有不同的优先级位置
    /// 主循环会将这些条目与原动作一起展开，按 priority 排序后依次检查
    /// </summary>
    public List<JsonMorePriority> MorePriorities { get; set; } = [];
}

// 仅兼容本字段的旧格式。无效的对象、数组要跳过整段，避免影响同一动作的后续字段。
internal sealed class RedArrowAimConverter : JsonConverter<string>
{
    // 仅接受布尔值或字符串，字符串的归一化由属性统一处理。
    public override string ReadJson(JsonReader reader, Type objectType, string? existingValue,
        bool hasExistingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Boolean) return reader.Value is true ? "aim" : "off";
        if (reader.TokenType == JsonToken.String) return (string)reader.Value!;
        reader.Skip();
        return "off";
    }

    // 保存时统一写回规范化的模式名。
    public override void WriteJson(JsonWriter writer, string? value, JsonSerializer serializer) =>
        writer.WriteValue(value);
}

/// <summary>
/// 动作触发条件
/// </summary>
public class JsonCondition
{
    /// <summary>条件表达式（如：t>5 && q-ready()）</summary>
    public string Expression { get; set; } = string.Empty;
}

/// <summary>
/// 额外优先级条目：同一动作在不同条件下有不同的优先级位置
/// </summary>
public class JsonMorePriority
{
    /// <summary>条件表达式</summary>
    public string Expression { get; set; } = string.Empty;

    /// <summary>优先级值（越小越优先）</summary>
    public int Priority { get; set; }
}
