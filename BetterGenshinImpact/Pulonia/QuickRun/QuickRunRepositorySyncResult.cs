using System.Collections.Generic;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>一次仓库同步的结果。</summary>
/// <param name="Total">尝试同步的远程仓库数量。</param>
/// <param name="Updated">拉到新内容的仓库数量。</param>
/// <param name="Failures">同步失败的仓库及原因。</param>
/// <param name="HasRepository">重建索引后是否有可用的脚本仓库。</param>
public sealed record QuickRunRepositorySyncResult(int Total, int Updated,
    IReadOnlyList<QuickRunRepositorySyncFailure> Failures, bool HasRepository);

/// <summary>同步失败的仓库。</summary>
/// <param name="Id">仓库 ID。</param>
/// <param name="Name">仓库名称。</param>
/// <param name="Message">失败原因。</param>
public sealed record QuickRunRepositorySyncFailure(string Id, string Name, string Message);
