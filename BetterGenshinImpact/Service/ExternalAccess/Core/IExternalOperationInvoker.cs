using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Core;

/// <summary>可以按“操作 ID + JSON 参数”执行的一组操作。</summary>
public interface IExternalOperationInvoker
{
    /// <summary>全部操作，按 ID 排序。</summary>
    IReadOnlyList<ExternalOperation> Available { get; }

    /// <summary>执行一个操作。</summary>
    /// <param name="id">操作 ID。</param>
    /// <param name="arguments">参数对象，不会被修改。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>响应对象；操作没有返回数据时为 null。</returns>
    /// <exception cref="ExternalAccessException">操作失败，错误码说明原因。</exception>
    Task<object?> InvokeAsync(string id, JsonObject arguments, CancellationToken ct = default);
}
