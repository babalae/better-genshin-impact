using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Core;

/// <summary>
/// 主程序中执行对外操作的入口，HTTP、MCP 和 AI 助手共用：取出 <see cref="AccountArgument"/> 参数找到账号，
/// 与游戏无关的操作直接执行，需要游戏的操作在账号的游戏所在的地方执行。
/// </summary>
/// <param name="registry">全部操作。</param>
/// <param name="host">在账号的游戏所在的地方执行操作。</param>
/// <param name="accounts">查找账号。</param>
/// <param name="logger">日志。</param>
/// <param name="getDefaultAccount">调用方没有指定账号时使用哪个账号；为 null 时使用账号列表中的第一个。</param>
public sealed class ExternalOperationDispatcher(ExternalOperationRegistry registry, IAccountOperationHost host, ExternalAccountFinder accounts,
    ILogger<ExternalOperationDispatcher> logger, Func<string>? getDefaultAccount = null) : IExternalOperationInvoker
{
    /// <summary>指定账号的参数名，全部针对账号的操作都有。</summary>
    public const string AccountArgument = "account";

    /// <inheritdoc />
    public IReadOnlyList<ExternalOperation> Available => registry.Available;

    /// <summary>建立一个入口，只有省略账号时使用的账号不同。</summary>
    /// <param name="getAccount">取得省略账号时使用的账号 ID。</param>
    public ExternalOperationDispatcher WithDefaultAccount(Func<string> getAccount) => new(registry, host, accounts, logger, getAccount);

    /// <summary>找到操作将使用的账号，规则与执行时相同。</summary>
    /// <param name="text">名称、UID 或 ID；没有填写时为省略账号时使用的账号。</param>
    /// <param name="ct">取消令牌。</param>
    /// <exception cref="KeyNotFoundException">没有这个账号。</exception>
    /// <exception cref="ArgumentException">有多个同名的账号。</exception>
    public Task<ExternalAccount> FindAccountAsync(string? text, CancellationToken ct = default)
        => accounts.FindAsync(string.IsNullOrWhiteSpace(text) ? getDefaultAccount?.Invoke() : text, ct);

    /// <inheritdoc />
    public async Task<object?> InvokeAsync(string id, JsonObject arguments, CancellationToken ct = default)
    {
        if (registry.Find(id) is not { TakesAccount: true } operation)
        {
            return await registry.InvokeAsync(id, arguments, ct).ConfigureAwait(false);
        }

        try
        {
            // 1. 找到账号，其余参数由操作检查
            var values = arguments.DeepClone().AsObject();
            var text = values[AccountArgument]?.ToString();
            values.Remove(AccountArgument);
            var account = await FindAccountAsync(text, ct).ConfigureAwait(false);
            if (!operation.Info.RunsInGame)
            {
                return await registry.InvokeAsync(id, values, account, ct).ConfigureAwait(false);
            }

            // 2. 需要游戏的操作
            if (operation.Info.OpensGame)
            {
                await host.PrepareToStartAsync(account.Id, ct).ConfigureAwait(false);
            }
            else if (!host.IsOpen(account.Id))
            {
                throw new ExternalAccessException(ExternalErrorCodes.RuntimeNotRunning, "这个账号的游戏没有打开，请先用 runtime.start 打开。",
                    new { account = account.Id });
            }

            return await host.InvokeAsync(account.Id, operation, values, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not (ExternalAccessException or OperationCanceledException))
        {
            throw ExternalErrorTranslator.Translate(logger, id, exception);
        }
    }
}
