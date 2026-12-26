using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.GameTask.AutoFight.Script;

/// <summary>按文本策略相同的队伍匹配规则选择 JSON 策略。</summary>
internal static class JsonCombatStrategySelector
{
    /// <summary>扫描范围内的 JSON 策略，跳过解析失败的文件并尝试返回匹配结果。</summary>
    internal static bool TrySelect(string directory, IReadOnlyCollection<string> avatarNames, CancellationToken ct,
        ILogger logger, [NotNullWhen(true)] out JsonCombatStrategy? selectedStrategy)
    {
        selectedStrategy = null;
        ct.ThrowIfCancellationRequested();
        var scripts = new List<CombatScript>();
        var strategies = new Dictionary<string, JsonCombatStrategy>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var strategy = JsonCombatStrategyParser.ParseFile(file, logger);
                var names = new HashSet<string>(strategy.GetCharacterNames(), StringComparer.OrdinalIgnoreCase);
                scripts.Add(new CombatScript(names, []) { Path = file, Name = Path.GetFileNameWithoutExtension(file) });
                strategies.Add(file, strategy);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("解析 JSON 战斗策略文件失败：{Path}，{Msg}", file, ex.Message);
            }
        }

        ct.ThrowIfCancellationRequested();
        if (!new CombatScriptBag(scripts).TrySelectCombatScript(avatarNames, out var selected, out var matchCount))
        {
            logger.LogWarning("未找到匹配当前队伍的 JSON 战斗策略：{Directory}", directory);
            return false;
        }

        if (matchCount == avatarNames.Count)
            logger.LogInformation("匹配到 JSON 战斗策略：{Path}", selected.Path);
        else
            logger.LogWarning("未完整匹配到当前队伍，使用匹配度最高的 JSON 战斗策略：{Path}", selected.Path);
        selectedStrategy = strategies[selected.Path];
        return true;
    }
}
