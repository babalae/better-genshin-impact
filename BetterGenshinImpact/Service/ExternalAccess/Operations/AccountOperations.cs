using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.AccountRecords;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.GameHosting;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>账号和它的游戏现在的状态，不含登录资料。</summary>
/// <param name="Id">账号 ID。</param>
/// <param name="Name">名称。</param>
/// <param name="Uid">UID。</param>
/// <param name="ServerTimeZone">服务器时区。</param>
/// <param name="Place">在哪里玩：本机、桌面分身或网页版云原神。</param>
/// <param name="State">游戏的状态。</param>
/// <param name="Activity">正在做的任务；空闲时为 null。</param>
/// <param name="QueuedRuns">在排队、还没有开始的计划数量。</param>
/// <param name="Error">最近一次打开失败的原因；重新打开后清除。</param>
/// <param name="Reconnecting">是否正在重新连接后台进程；此时游戏和任务可能仍在继续，但不能操作。</param>
public sealed record AccountDto(string Id, string Name, string? Uid, PuloniaTaskServerTimeZone ServerTimeZone, GamePlace Place, GameState State,
    AccountActivityDto? Activity, int QueuedRuns, string? Error, bool Reconnecting);

/// <summary>账号正在做的任务。</summary>
/// <param name="Kind">任务种类。</param>
/// <param name="Id">运行 ID，可用于查询和停止；从旧界面启动的任务没有。</param>
/// <param name="Name">计划或任务的名称；不知道时为 null。</param>
/// <param name="Paused">是否已暂停。</param>
/// <param name="StartedAt">开始时间。</param>
/// <param name="TaskName">计划中正在执行的任务；还没有开始第一个任务，或不是计划时为 null。</param>
/// <param name="Index">计划中的第几个任务，从 1 开始；还没有开始第一个任务，或不是计划时为 0。</param>
/// <param name="Total">计划的任务总数；不是计划时为 0。</param>
/// <param name="LoginRequest">正在等用户在游戏里登录这个账号时，给用户的说明。</param>
public sealed record AccountActivityDto(ActivityKind Kind, string? Id, string? Name, bool Paused, DateTimeOffset StartedAt, string? TaskName,
    int Index, int Total, string? LoginRequest);

/// <summary>改变账号在哪里玩的参数。</summary>
/// <param name="Place">在哪里玩。</param>
public sealed record SetAccountPlaceRequest(
    [property: Description("在哪里玩：local 本机，会占用鼠标键盘；desktop 桌面分身，不占用鼠标键盘；cloud 网页版云原神，不用安装游戏")] GamePlace Place);

/// <summary>改变后的结果。</summary>
/// <param name="Place">账号所选的地方。</param>
/// <param name="NeedsReopen">游戏是否还开在原来的地方；为 true 时要关闭后重新打开才会换过去。</param>
public sealed record AccountPlaceDto(GamePlace Place, bool NeedsReopen);

/// <summary>一条路线完成记录。</summary>
/// <param name="Route">路线标识。</param>
/// <param name="CompletedAt">最近一次完成的时间。</param>
/// <param name="RunId">完成它的运行。</param>
public sealed record RouteCompletionDto(string Route, DateTimeOffset CompletedAt, string RunId);

/// <summary>清除路线完成记录的参数。</summary>
/// <param name="Routes">要清除的路线。</param>
public sealed record ClearRouteCompletionsRequest(
    [property: Description("要清除的路线标识，取自 accounts.listRouteCompletions")] string[] Routes);

/// <summary>清除结果。</summary>
/// <param name="ClearedCount">清除的记录数。</param>
public sealed record ClearRouteCompletionsDto(int ClearedCount);

/// <summary>账号库存。</summary>
/// <param name="UpdatedAt">最近更新时间；还没有记录时为 null。</param>
/// <param name="Items">物品。</param>
public sealed record InventoryDto(DateTimeOffset? UpdatedAt, IReadOnlyList<InventoryItemDto> Items);

/// <summary>一种物品。</summary>
/// <param name="Name">名称。</param>
/// <param name="Category">分类。</param>
/// <param name="Quantity">数量。</param>
/// <param name="RecordedAt">记录时间。</param>
public sealed record InventoryItemDto(string Name, string? Category, long Quantity, DateTimeOffset RecordedAt);

/// <summary>账号的状态、路线完成记录和库存。</summary>
public sealed class AccountOperations(AccountReader reader, IPuloniaAccountService accounts, InventoryStore inventory, Lazy<AccountGameService> games)
    : IExternalOperations
{
    /// <summary>列出账号。</summary>
    [ExternalOperation("accounts.list", ExternalEffect.Read,
        "列出全部账号：在哪里玩、游戏是否打开、正在做什么、有多少计划在排队；不包含登录资料。省略 account 参数的操作使用其中第一个账号", Permission = ExternalPermission.Basic)]
    public Task<IReadOnlyList<AccountDto>> ListAsync(CancellationToken ct) => reader.ListAsync(ct);

    /// <summary>改变账号在哪里玩。</summary>
    [ExternalOperation("accounts.setPlace", ExternalEffect.Manage, "改变账号在哪里玩：本机、桌面分身或网页版云原神；下次打开游戏时生效，不影响已经打开的游戏",
        Permission = ExternalPermission.Settings)]
    public async Task<AccountPlaceDto> SetPlaceAsync(SetAccountPlaceRequest request, ExternalAccount account, CancellationToken ct)
    {
        await accounts.SetPlaceAsync(account.Id, request.Place, ct).ConfigureAwait(false);
        return new AccountPlaceDto(request.Place, games.Value.Find(account.Id) is { IsOpen: true } game && game.Place != request.Place);
    }

    /// <summary>列出路线完成记录。</summary>
    [ExternalOperation("accounts.listRouteCompletions", ExternalEffect.Read, "列出账号各条路线最近一次完成的时间", Permission = ExternalPermission.Settings)]
    public async Task<IReadOnlyList<RouteCompletionDto>> ListRouteCompletionsAsync(ExternalAccount account, CancellationToken ct)
        => (await accounts.ListRouteCompletionsAsync(account.Id, ct).ConfigureAwait(false))
            .OrderByDescending(item => item.CompletedAt)
            .Select(item => new RouteCompletionDto(item.Route, item.CompletedAt, item.RunId)).ToArray();

    /// <summary>清除路线完成记录。</summary>
    [ExternalOperation("accounts.clearRouteCompletions", ExternalEffect.Manage, "清除指定路线的完成记录，下次运行时会重新执行这些路线", Permission = ExternalPermission.Settings)]
    public async Task<ClearRouteCompletionsDto> ClearRouteCompletionsAsync(ClearRouteCompletionsRequest request, ExternalAccount account, CancellationToken ct)
        => new(await accounts.ClearRouteCompletionsAsync(account.Id, request.Routes, ct).ConfigureAwait(false));

    /// <summary>取得库存。</summary>
    [ExternalOperation("accounts.getInventory", ExternalEffect.Read, "取得账号各种物品最近一次记录的数量", Permission = ExternalPermission.Basic)]
    public async Task<InventoryDto> GetInventoryAsync(ExternalAccount account, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var workspace = await inventory.ReadAsync(account.Id, includeHistory: false).ConfigureAwait(false);
        var items = workspace.Inventory.Items.Where(item => item.Value.Count > 0)
            .Select(item => new InventoryItemDto(item.Key, workspace.Definitions.GetValueOrDefault(item.Key),
                item.Value[0].Quantity, item.Value[0].RecordedAt)).ToArray();
        return new InventoryDto(items.Length == 0 ? null : items.Max(item => item.RecordedAt), items);
    }
}
