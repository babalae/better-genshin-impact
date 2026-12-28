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
/// 对外操作的注册表，也是所有接入方式的唯一调用入口：HTTP、MCP 和以后的其他方式都只提供“操作 ID + JSON 参数”。
/// </summary>
public sealed class ExternalOperationRegistry
{
    /// <summary>全部操作，按 ID 索引。</summary>
    private readonly Dictionary<string, ExternalOperation> _operations;

    /// <summary>当前是否为主实例。</summary>
    private readonly bool _isPrimary;

    /// <summary>记录未预期错误的日志。</summary>
    private readonly ILogger<ExternalOperationRegistry> _logger;

    /// <summary>当前实例提供的操作。</summary>
    public IReadOnlyList<ExternalOperation> Available { get; }

    /// <summary>收集各操作类中带声明的方法。</summary>
    /// <param name="groups">操作类；AI 助手用它登记只供自己使用的操作。</param>
    /// <param name="isPrimary">当前是否为主实例。</param>
    /// <param name="logger">日志。</param>
    public ExternalOperationRegistry(IEnumerable<object> groups, bool isPrimary,
        ILogger<ExternalOperationRegistry> logger)
    {
        _isPrimary = isPrimary;
        _logger = logger;
        _operations = (from target in groups
            from method in target.GetType().GetMethods()
            let info = method.GetCustomAttribute<ExternalOperationAttribute>()
            where info is not null
            select new ExternalOperation(info, target, method)).ToDictionary(operation => operation.Id, StringComparer.Ordinal);
        Available = _operations.Values.Where(IsAvailable).OrderBy(operation => operation.Id, StringComparer.Ordinal).ToArray();
    }

    /// <summary>查找操作，包括当前实例不提供的操作。</summary>
    public ExternalOperation? Find(string id) => _operations.GetValueOrDefault(id);

    /// <summary>执行一个操作。</summary>
    /// <param name="id">操作 ID。</param>
    /// <param name="arguments">参数对象。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>响应对象；操作没有返回数据时为 null。</returns>
    /// <exception cref="ExternalAccessException">操作失败，错误码说明原因。</exception>
    public async Task<object?> InvokeAsync(string id, JsonObject arguments, CancellationToken ct = default)
    {
        var operation = Find(id) ?? throw new ExternalAccessException(ExternalErrorCodes.NotFound, $"没有操作 {id}。");
        if (!IsAvailable(operation))
        {
            throw new ExternalAccessException(ExternalErrorCodes.NotAvailable, "该操作只在主实例提供。");
        }

        try
        {
            return await operation.InvokeAsync(arguments, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not (ExternalAccessException or OperationCanceledException))
        {
            throw Translate(id, exception);
        }
    }

    /// <summary>当前实例是否提供该操作。</summary>
    private bool IsAvailable(ExternalOperation operation) => _isPrimary || operation.Info.Scope == ExternalInstanceScope.All;

    /// <summary>把现有服务抛出的异常归类为错误码；这些服务的可预期异常都带有可以展示的说明。</summary>
    private ExternalAccessException Translate(string id, Exception exception)
    {
        _logger.LogDebug(exception, "对外操作 {OperationId} 执行失败", id);
        switch (exception)
        {
            case PuloniaRevisionConflictException:
                return new ExternalAccessException(ExternalErrorCodes.RevisionConflict, exception.Message, innerException: exception);
            case JsonException or Newtonsoft.Json.JsonException or ArgumentException or FormatException or InvalidDataException or PuloniaTaskValidationException:
                return new ExternalAccessException(ExternalErrorCodes.InvalidArgument, exception.Message, innerException: exception);
            case KeyNotFoundException:
                return new ExternalAccessException(ExternalErrorCodes.NotFound, exception.Message, innerException: exception);
            case InvalidOperationException or IOException or TimeoutException or UnauthorizedAccessException:
                return new ExternalAccessException(ExternalErrorCodes.OperationFailed, exception.Message, innerException: exception);
            default:
                _logger.LogError(exception, "对外操作 {OperationId} 发生未预期的错误", id);
                return new ExternalAccessException(ExternalErrorCodes.InternalError, "发生未预期的错误，详情见日志。", innerException: exception);
        }
    }
}
