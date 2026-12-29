using System.Collections.Generic;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 让后台进程连续执行旧调度器的配置组。
/// </summary>
/// <param name="Names">配置组名称，按顺序执行</param>
/// <param name="Loop">是否循环执行</param>
public sealed record ScriptGroupRunRequest(IReadOnlyList<string> Names, bool Loop);
