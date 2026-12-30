using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Core;

/// <summary>一个已登记的对外操作：说明、请求类型和调用入口。</summary>
public sealed class ExternalOperation
{
    /// <summary>操作所在的对象。</summary>
    private readonly object _target;

    /// <summary>实现操作的方法。</summary>
    private readonly MethodInfo _method;

    /// <summary>读取 <c>Task&lt;T&gt;</c> 结果的属性；方法不返回数据时为 null。</summary>
    private readonly PropertyInfo? _taskResult;

    /// <summary>操作声明。</summary>
    public ExternalOperationAttribute Info { get; }

    /// <summary>操作 ID。</summary>
    public string Id => Info.Id;

    /// <summary>请求类型；没有参数时为 null。</summary>
    public Type? RequestType { get; }

    /// <summary>是否针对一个账号；调用方可以用 <c>account</c> 参数指定。</summary>
    public bool TakesAccount { get; }

    /// <summary>返回的数据类型；没有返回数据时为 null。</summary>
    public Type? ResultType => _taskResult?.PropertyType
        ?? (_method.ReturnType == typeof(void) || _method.ReturnType == typeof(Task) ? null : _method.ReturnType);

    /// <summary>按带声明的方法建立操作。</summary>
    internal ExternalOperation(ExternalOperationAttribute info, object target, MethodInfo method)
    {
        Info = info;
        _target = target;
        _method = method;
        RequestType = method.GetParameters().Select(parameter => parameter.ParameterType)
            .SingleOrDefault(type => type != typeof(CancellationToken) && type != typeof(ExternalAccount));
        TakesAccount = info.RunsInGame || method.GetParameters().Any(parameter => parameter.ParameterType == typeof(ExternalAccount));
        _taskResult = method.ReturnType.IsGenericType && method.ReturnType.GetGenericTypeDefinition() == typeof(Task<>)
            ? method.ReturnType.GetProperty(nameof(Task<object>.Result))
            : null;
    }

    /// <summary>读取参数并执行操作。</summary>
    /// <param name="arguments">合并后的参数对象，不含账号。</param>
    /// <param name="account">操作针对的账号；与账号无关的操作为 null。</param>
    /// <param name="ct">取消令牌，只取消本次调用，不取消已经开始的后台工作。</param>
    /// <returns>响应对象；操作没有返回数据时为 null。</returns>
    internal async Task<object?> InvokeAsync(JsonObject arguments, ExternalAccount? account, CancellationToken ct)
    {
        if (RequestType is null && arguments.Count > 0)
        {
            throw new ArgumentException($"操作 {Id} 没有参数 {string.Join("、", arguments.Select(item => item.Key))}。");
        }

        var values = _method.GetParameters().Select(object? (parameter) => parameter.ParameterType switch
        {
            var type when type == typeof(CancellationToken) => ct,
            var type when type == typeof(ExternalAccount) => account ?? throw new InvalidOperationException("没有指定账号。"),
            var type => arguments.Deserialize(type, ExternalAccessJson.ReadOptions)
        }).ToArray();
        var result = _method.Invoke(_target, BindingFlags.DoNotWrapExceptions, null, values, null);
        if (result is not Task task)
        {
            return result;
        }

        await task.ConfigureAwait(false);
        return _taskResult?.GetValue(task);
    }
}
