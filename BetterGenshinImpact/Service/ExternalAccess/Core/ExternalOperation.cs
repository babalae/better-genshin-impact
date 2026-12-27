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
            .SingleOrDefault(type => type != typeof(CancellationToken));
        _taskResult = method.ReturnType.IsGenericType && method.ReturnType.GetGenericTypeDefinition() == typeof(Task<>)
            ? method.ReturnType.GetProperty(nameof(Task<object>.Result))
            : null;
    }

    /// <summary>读取参数并执行操作。</summary>
    /// <param name="arguments">合并后的参数对象。</param>
    /// <param name="ct">取消令牌，只取消本次调用，不取消已经开始的后台工作。</param>
    /// <returns>响应对象；操作没有返回数据时为 null。</returns>
    internal async Task<object?> InvokeAsync(JsonObject arguments, CancellationToken ct)
    {
        var values = _method.GetParameters().Select(parameter => parameter.ParameterType == typeof(CancellationToken)
            ? ct
            : arguments.Deserialize(parameter.ParameterType, ExternalAccessJson.ReadOptions)).ToArray();
        var result = _method.Invoke(_target, BindingFlags.DoNotWrapExceptions, null, values, null);
        if (result is not Task task)
        {
            return result;
        }

        await task.ConfigureAwait(false);
        return _taskResult?.GetValue(task);
    }
}
