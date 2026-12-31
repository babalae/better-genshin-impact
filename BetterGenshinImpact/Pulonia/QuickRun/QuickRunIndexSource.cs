using System;
using System.Collections.Generic;
using BetterGenshinImpact.GameTask.Common.Reward;
using BetterGenshinImpact.GameTask.Cultivation;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>建立条目索引所需的全部数据；来源由 <see cref="QuickRunService"/> 收集，测试可以直接给出。</summary>
public sealed record QuickRunIndexSource
{
    /// <summary>养成资料。</summary>
    public CultivationData Cultivation { get; init; } = CultivationData.BuiltIn;

    /// <summary>天赋书与武器材料的轮换掉落。</summary>
    public IReadOnlyList<DomainDropGroup> DropGroups { get; init; } = TargetItemCatalog.Instance.DomainDropGroups;

    /// <summary>圣遗物秘境与其掉落的套装。</summary>
    public IReadOnlyList<(string Domain, IReadOnlyList<string> Sets)> ArtifactDomains { get; init; } = [];

    /// <summary>秘境、首领和周本材料所在的地区，以名称索引。</summary>
    public IReadOnlyDictionary<string, string> Regions { get; init; } = new Dictionary<string, string>();

    /// <summary>自动首领讨伐支持的首领。</summary>
    public IReadOnlyList<string> SupportedBosses { get; init; } = [];

    /// <summary>角色的别名，以角色名称索引。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> CharacterAliases { get; init; }
        = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>仓库中的全部路线资源。</summary>
    public IReadOnlyList<PuloniaTaskResourceDescriptor> Routes { get; init; } = [];

    /// <summary>仓库中的全部脚本项目。</summary>
    public IReadOnlyList<PuloniaTaskResourceDescriptor> Scripts { get; init; } = [];

    /// <summary>可以在独立任务页打开的独立任务。</summary>
    public IReadOnlyList<PuloniaTaskDefinition> SoloTasks { get; init; } = Array.Empty<PuloniaTaskDefinition>();
}
