using BetterGenshinImpact.Service.ExternalAccess.Core;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.Service.Agent.Tools;

/// <summary>
/// 助手可以使用的全部工具：对外操作，加上只供助手使用的源码、日志、等待和打开页面的操作。新增公开的或给自家程序使用的操作后，助手自动可以使用。
/// 部分操作类的依赖要在界面线程创建，因此第一次使用时才建立。
/// </summary>
/// <param name="getOperations">取得执行对外操作的入口，省略账号时使用窗口当前的账号。</param>
/// <param name="privacy">个人信息的替换。</param>
/// <param name="images">保存截取的画面。</param>
/// <param name="logDirectory">日志目录。</param>
/// <param name="getNavigator">取得打开页面和设置的入口；它依赖界面，用到时才取。</param>
/// <param name="logger">日志。</param>
public sealed class AgentToolbox(Func<ExternalOperationDispatcher> getOperations, AgentPrivacyFilter privacy, AgentImageStore images, string logDirectory,
    Func<IAgentNavigator> getNavigator, ILogger<ExternalOperationRegistry> logger)
{
    /// <summary>执行对外操作的入口。</summary>
    private readonly Lazy<ExternalOperationDispatcher> _operations = new(getOperations);

    /// <summary>全部工具，按名称索引。</summary>
    private IReadOnlyDictionary<string, AgentTool>? _tools;

    /// <summary>执行对外操作的入口。</summary>
    public ExternalOperationDispatcher Operations => _operations.Value;

    /// <summary>全部工具，按名称索引。</summary>
    public IReadOnlyDictionary<string, AgentTool> Tools => _tools ??= CreateTools();

    /// <summary>
    /// 取得交给模型的工具；模型不能看图时去掉返回图片的工具。顺序固定，模型服务才能重复使用已处理过的开头部分。
    /// 会产生影响的工具不论什么模式都加上确认要求，由 <see cref="AgentService"/> 在每次执行前判断是否真的要问：
    /// 这样回复途中切换模式也有效，直接执行的操作也有卡片，可以查看和撤销。
    /// </summary>
    /// <param name="config">助手设置。</param>
    public IList<AITool> CreateModelTools(AgentConfig config) => Tools.Values.Where(tool => config.SupportsImages || !tool.ReturnsImage).Select(AITool (tool)
        => AgentApprovalPolicy.IsAlwaysDirect(tool.Category) ? tool : new ApprovalRequiredAIFunction(tool)).ToArray();

    /// <summary>建立全部工具。</summary>
    private IReadOnlyDictionary<string, AgentTool> CreateTools()
    {
        // 源码是公开内容，不替换，避免用户的账号名恰好与代码中的文字相同
        var code = new ExternalOperationRegistry([new AgentCodeOperations()], logger);
        var local = new ExternalOperationRegistry([new AgentLogOperations(logDirectory), new AgentRunOperations(Operations), new AgentAppOperations(getNavigator())], logger);
        return code.Available.Select(operation => new AgentTool(code, operation, null, images))
            .Concat(local.Available.Select(operation => new AgentTool(local, operation, privacy, images)))
            .Concat(Operations.Available.Where(operation => operation.Info.Exposure != ExternalExposure.Internal && AgentApprovalPolicy.IsOffered(operation.Id))
                .Select(operation => new AgentTool(Operations, operation, privacy, images)))
            .OrderBy(tool => tool.Name, StringComparer.Ordinal)
            .ToDictionary(tool => tool.Name, StringComparer.Ordinal);
    }
}
