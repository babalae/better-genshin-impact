using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>测试操作的处理委托，显式接收执行上下文、节点参数和取消令牌。</summary>
public delegate Task<PuloniaTaskOutcome> PuloniaTestTaskHandler(
    PuloniaTaskExecutionContext context, JObject parameters, CancellationToken ct);

/// <summary>
/// 按名称登记测试操作；内置 <c>sample.sum</c> 求和，不访问游戏。所有登记都在建立任务服务之前完成，之后只读，因此不加锁。
/// </summary>
public sealed class PuloniaTestTaskRegistry
{
    /// <summary>操作名到处理委托的映射。</summary>
    private readonly Dictionary<string, PuloniaTestTaskHandler> _handlers = new(StringComparer.Ordinal);

    /// <summary>建立登记表并加入求和操作。</summary>
    public PuloniaTestTaskRegistry()
        => Register("sample.sum", (_, parameters, _) =>
        {
            var sum = ((JArray)parameters["values"]!).Values<decimal>().Sum();
            return Task.FromResult(PuloniaTaskOutcome.Success($"计算完成，合计为 {sum}。", new JObject { ["sum"] = sum }));
        });

    /// <summary>登记一个测试操作，重名时抛出异常。</summary>
    public void Register(string operation, PuloniaTestTaskHandler handler) => _handlers.Add(operation, handler);

    /// <summary>查找测试操作，不存在时抛出异常。</summary>
    internal PuloniaTestTaskHandler Get(string operation) => _handlers[operation];
}

/// <summary>
/// 单元测试使用的执行器替身：不需要游戏会话，按节点参数 <c>operation</c> 调用登记的测试操作。
/// </summary>
public sealed class PuloniaTestTaskExecutor(PuloniaTestTaskRegistry registry) : IPuloniaTaskExecutor
{
    /// <summary>测试任务类型。</summary>
    public const string TaskType = "test.operation";

    /// <inheritdoc />
    public IReadOnlyList<PuloniaTaskDefinition> Definitions { get; } = [new()
    {
        TaskType = TaskType,
        DisplayName = "测试操作",
        ParameterSchema = new JObject
        {
            ["type"] = "object",
            ["properties"] = new JObject { ["operation"] = new JObject { ["type"] = "string" } },
            ["required"] = new JArray("operation"),
            ["additionalProperties"] = true
        }
    }];

    /// <inheritdoc />
    public Task<PuloniaTaskOutcome> ExecuteAsync(PuloniaTaskPreparedTask task, PuloniaTaskExecutionContext context, CancellationToken ct)
        => registry.Get(task.Parameters.Value<string>("operation")!)(context, task.Parameters, ct);
}
