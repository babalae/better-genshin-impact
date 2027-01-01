using BetterGenshinImpact.Pulonia.Models;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Core;

/// <summary>
/// 当前进程的操作注册表。HTTP、MCP 和 AI 助手都经过 <see cref="ExternalOperationDispatcher"/>，由它找到账号后再到这里执行；
/// 后台进程执行主程序转来的操作时直接使用。
/// </summary>
public sealed class ExternalOperationRegistry : IExternalOperationInvoker
{
    /// <summary>全部操作，按 ID 索引。</summary>
    private readonly Dictionary<string, ExternalOperation> _operations;

    /// <summary>记录未预期错误的日志。</summary>
    private readonly ILogger<ExternalOperationRegistry> _logger;

    /// <summary>全部操作，按 ID 排序。</summary>
    public IReadOnlyList<ExternalOperation> Available { get; }

    /// <summary>收集各操作类中带声明的方法。</summary>
    /// <param name="groups">操作类；AI 助手用它登记只供自己使用的操作。</param>
    /// <param name="logger">日志。</param>
    public ExternalOperationRegistry(IEnumerable<object> groups, ILogger<ExternalOperationRegistry> logger)
    {
        _logger = logger;
        _operations = (from target in groups
            from method in target.GetType().GetMethods()
            let info = method.GetCustomAttribute<ExternalOperationAttribute>()
            where info is not null
            select new ExternalOperation(info, target, method)).ToDictionary(operation => operation.Id, StringComparer.Ordinal);
        Available = _operations.Values.OrderBy(operation => operation.Id, StringComparer.Ordinal).ToArray();
    }

    /// <summary>查找操作；没有时为 null。</summary>
    public ExternalOperation? Find(string id) => _operations.GetValueOrDefault(id);

    /// <inheritdoc />
    public Task<object?> InvokeAsync(string id, JsonObject arguments, CancellationToken ct = default) => InvokeAsync(id, arguments, null, ct);

    /// <summary>执行一个操作。</summary>
    /// <param name="id">操作 ID。</param>
    /// <param name="arguments">参数对象，不含账号。</param>
    /// <param name="account">操作针对的账号；与账号无关的操作为 null。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>响应对象；操作没有返回数据时为 null。</returns>
    /// <exception cref="ExternalAccessException">操作失败，错误码说明原因。</exception>
    public async Task<object?> InvokeAsync(string id, JsonObject arguments, ExternalAccount? account, CancellationToken ct = default)
    {
        var operation = Find(id) ?? throw new ExternalAccessException(ExternalErrorCodes.NotFound, $"没有操作 {id}。");
        try
        {
            return await operation.InvokeAsync(arguments, account, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not (ExternalAccessException or OperationCanceledException))
        {
            throw ExternalErrorTranslator.Translate(_logger, id, exception);
        }
    }
}
