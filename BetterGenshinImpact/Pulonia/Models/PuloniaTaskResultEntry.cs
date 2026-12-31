using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 按任务类型从节点结果中解释出的一项字段；只包含执行器实际返回、对用户有意义的内容。
/// </summary>
/// <param name="Label">中文标签。</param>
/// <param name="Value">执行器返回的值。</param>
public sealed record PuloniaTaskResultEntry(string Label, JToken Value);
