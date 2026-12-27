using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.AccountRecords;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>指定一个账户。</summary>
/// <param name="AccountId">账户 ID。</param>
public sealed record AccountRequest([property: Description("账户 ID，取自 accounts.list")] string AccountId);

/// <summary>账户，不含登录资料。</summary>
/// <param name="Id">账户 ID。</param>
/// <param name="Name">名称。</param>
/// <param name="Uid">UID。</param>
/// <param name="ServerTimeZone">服务器时区。</param>
public sealed record AccountDto(string Id, string Name, string? Uid, PuloniaTaskServerTimeZone ServerTimeZone);

/// <summary>一条路线完成记录。</summary>
/// <param name="Route">路线标识。</param>
/// <param name="CompletedAt">最近一次完成的时间。</param>
/// <param name="RunId">完成它的运行。</param>
/// <param name="Instance">执行实例的实例键。</param>
public sealed record RouteCompletionDto(string Route, DateTimeOffset CompletedAt, string RunId, string Instance);

/// <summary>清除路线完成记录的参数。</summary>
/// <param name="AccountId">账户 ID。</param>
/// <param name="Routes">要清除的路线。</param>
public sealed record ClearRouteCompletionsRequest([property: Description("账户 ID")] string AccountId,
    [property: Description("要清除的路线标识，取自 accounts.listRouteCompletions")] string[] Routes);

/// <summary>清除结果。</summary>
/// <param name="ClearedCount">清除的记录数。</param>
public sealed record ClearRouteCompletionsDto(int ClearedCount);

/// <summary>账户库存。</summary>
/// <param name="UpdatedAt">最近更新时间；还没有记录时为 null。</param>
/// <param name="Items">物品。</param>
public sealed record InventoryDto(DateTimeOffset? UpdatedAt, IReadOnlyList<InventoryItemDto> Items);

/// <summary>一种物品。</summary>
/// <param name="Name">名称。</param>
/// <param name="Category">分类。</param>
/// <param name="Quantity">数量。</param>
/// <param name="RecordedAt">记录时间。</param>
public sealed record InventoryItemDto(string Name, string? Category, long Quantity, DateTimeOffset RecordedAt);

/// <summary>账户、路线完成记录和库存。</summary>
public sealed class AccountOperations(IPuloniaAccountService accounts, InventoryStore inventory) : IExternalOperations
{
    /// <summary>列出账户。</summary>
    [ExternalOperation("accounts.list", ExternalAccessLevel.Read, "列出软件中的原神账户，不包含登录资料")]
    public async Task<IReadOnlyList<AccountDto>> ListAsync(CancellationToken ct)
        => (await accounts.LoadAccountsAsync(ct).ConfigureAwait(false)).Accounts
            .Select(account => new AccountDto(account.Id, account.Name, account.Uid, account.ServerTimeZone)).ToArray();

    /// <summary>列出路线完成记录。</summary>
    [ExternalOperation("accounts.listRouteCompletions", ExternalAccessLevel.Read, "列出账户各条路线最近一次完成的时间")]
    public async Task<IReadOnlyList<RouteCompletionDto>> ListRouteCompletionsAsync(AccountRequest request, CancellationToken ct)
    {
        await RequireAccountAsync(request.AccountId, ct).ConfigureAwait(false);
        return (await accounts.ListRouteCompletionsAsync(request.AccountId, ct).ConfigureAwait(false))
            .OrderByDescending(item => item.CompletedAt)
            .Select(item => new RouteCompletionDto(item.Route, item.CompletedAt, item.RunId, item.Instance)).ToArray();
    }

    /// <summary>清除路线完成记录。</summary>
    [ExternalOperation("accounts.clearRouteCompletions", ExternalAccessLevel.Manage, "清除指定路线的完成记录，下次运行时会重新执行这些路线")]
    public async Task<ClearRouteCompletionsDto> ClearRouteCompletionsAsync(ClearRouteCompletionsRequest request, CancellationToken ct)
    {
        await RequireAccountAsync(request.AccountId, ct).ConfigureAwait(false);
        return new ClearRouteCompletionsDto(await accounts.ClearRouteCompletionsAsync(request.AccountId, request.Routes, ct).ConfigureAwait(false));
    }

    /// <summary>取得库存。</summary>
    [ExternalOperation("accounts.getInventory", ExternalAccessLevel.Read, "取得账户各种物品最近一次记录的数量")]
    public async Task<InventoryDto> GetInventoryAsync(AccountRequest request, CancellationToken ct)
    {
        await RequireAccountAsync(request.AccountId, ct).ConfigureAwait(false);
        var workspace = await inventory.ReadAsync(request.AccountId, includeHistory: false).ConfigureAwait(false);
        var items = workspace.Inventory.Items.Where(item => item.Value.Count > 0)
            .Select(item => new InventoryItemDto(item.Key, workspace.Definitions.GetValueOrDefault(item.Key),
                item.Value[0].Quantity, item.Value[0].RecordedAt)).ToArray();
        return new InventoryDto(items.Length == 0 ? null : items.Max(item => item.RecordedAt), items);
    }

    /// <summary>确认账户存在。</summary>
    private async Task RequireAccountAsync(string accountId, CancellationToken ct)
    {
        if ((await accounts.LoadAccountsAsync(ct).ConfigureAwait(false)).Accounts.All(account => account.Id != accountId))
        {
            throw new KeyNotFoundException($"没有账户 {accountId}。");
        }
    }
}
