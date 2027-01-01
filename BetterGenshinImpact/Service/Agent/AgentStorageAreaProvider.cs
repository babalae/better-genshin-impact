using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>
/// 把 AI 助手的对话登记为存储区域。清理交给助手执行，不直接删除文件：正在显示的对话要一起换掉，否则之后又会写回。
/// </summary>
/// <param name="getService">取得助手，清理时才用到。</param>
public sealed class AgentStorageAreaProvider(Func<AgentService> getService) : IStorageAreaProvider
{
    /// <inheritdoc />
    public IEnumerable<StorageArea> GetAreas() =>
    [
        new("user:agent-sessions", "AI 助手的对话", StorageGroup.UserData, [AgentConversationStore.DefaultDirectory])
        {
            Description = "与 AI 助手的历史对话，包括其中的图片",
            CleanupEffect = "删除后无法找回",
            RequiresConfirmation = true,
            IncludedInQuickCleanup = false,
            GetBusyReason = () => getService().IsBusy ? "AI 助手正在回复，请等它说完或先停止" : null,
            CleanupAsync = async ct => await await ExternalDispatch.OnUiAsync<Task<StorageCleanupResult>>(() => getService().ClearAsync(ct)).ConfigureAwait(false)
        }
    ];
}
