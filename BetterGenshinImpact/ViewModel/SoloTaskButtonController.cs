using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.GameTask.SoloTask.Execution;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service.ExternalAccess.Operations;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.ViewModel.Games;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel;

/// <summary>
/// 独立任务按钮（<see cref="BetterGenshinImpact.View.Controls.SoloTaskButton"/>）的行为：
/// 为界面选择的账号启动或停止任务，并按它正在做的事刷新按钮。独立任务页与一条龙页共用
/// </summary>
public sealed class SoloTaskButtonController
{
    /// <summary>
    /// 各账号的游戏
    /// </summary>
    private readonly AccountGameActions _games;

    /// <summary>
    /// 独立任务注册表，提供显示名与参数序列化
    /// </summary>
    private readonly SoloTaskRegistry _registry;

    /// <summary>
    /// 配置服务，生成启动定义前把配置落盘，任务从文件读取其余配置
    /// </summary>
    private readonly IConfigService _configService;

    /// <summary>
    /// 由本控制器刷新的按钮状态
    /// </summary>
    private readonly IReadOnlyList<SoloTaskButtonState> _states;

    /// <summary>
    /// 本控制器发出的、还没有完成的请求所属的任务；没有时为 null
    /// </summary>
    private string? _pendingTaskId;

    /// <summary>
    /// 按钮状态刷新完成后在 UI 线程触发
    /// </summary>
    public event EventHandler? Refreshed;

    /// <summary>
    /// 创建按钮控制器，订阅游戏状态和账号变化并立即刷新一次
    /// </summary>
    /// <param name="games">各账号的游戏</param>
    /// <param name="registry">独立任务注册表</param>
    /// <param name="configService">配置服务</param>
    /// <param name="states">由本控制器刷新的按钮状态</param>
    public SoloTaskButtonController(AccountGameActions games, SoloTaskRegistry registry, IConfigService configService,
        IEnumerable<SoloTaskButtonState> states)
    {
        _games = games;
        _registry = registry;
        _configService = configService;
        _states = states.ToList();
        _games.Changed += () => UIDispatcherHelper.BeginInvoke(Refresh);
        _configService.Get().AccountChanged += _ => Refresh();
        Refresh();
    }

    /// <summary>
    /// 根据当前账号正在做的事刷新全部按钮
    /// </summary>
    public void Refresh()
    {
        var activity = _games.Find(_games.CurrentAccountId)?.Report.Activity;
        foreach (var state in _states)
        {
            state.IsRunning = activity?.SoloTaskId == state.TaskId;
            state.IsPending = _pendingTaskId == state.TaskId;
            state.BlockedReason = activity is not null && !state.IsRunning
                ? string.Format(I18nService.Instance.Translate("正在做 {0}"), activity.Name ?? I18nService.Instance.Translate("任务"))
                : null;
        }

        Refreshed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 按参数对象生成启动定义。生成前把配置落盘：任务从文件读取用到的其余配置
    /// </summary>
    /// <param name="taskId">任务标识</param>
    /// <param name="param">参数对象，类型必须是该任务的参数类型</param>
    /// <returns>启动定义</returns>
    public SoloTaskStartDefinition CreateDefinition(string taskId, object param)
    {
        var descriptor = _registry.Get(taskId);
        _configService.Flush();
        return new SoloTaskStartDefinition
        {
            TaskId = taskId,
            Parameters = JObject.Parse(descriptor.SerializeParam(param))
        };
    }

    /// <summary>
    /// 处理按钮点击：正在做这个任务时停止，否则启动
    /// </summary>
    /// <param name="taskId">任务标识</param>
    /// <param name="definitionFactory">启动前生成启动定义；返回 null 表示校验失败或用户取消</param>
    public async Task ToggleAsync(string taskId, Func<Task<SoloTaskStartDefinition?>> definitionFactory)
    {
        if (_pendingTaskId is not null)
        {
            return;
        }

        _pendingTaskId = taskId;
        Refresh();
        try
        {
            if (_games.Find(_games.CurrentAccountId)?.Report.Activity is { } activity && activity.SoloTaskId == taskId)
            {
                await _games.ExecuteAsync(_games.CurrentAccountId, GameActionKind.StopActivity);
            }
            else if (await definitionFactory() is { } definition)
            {
                await StartAsync(definition);
            }
        }
        finally
        {
            _pendingTaskId = null;
            Refresh();
        }
    }

    /// <summary>
    /// 为界面选择的账号启动任务
    /// </summary>
    /// <param name="definition">启动定义</param>
    private Task StartAsync(SoloTaskStartDefinition definition)
        => _games.StartAsync(_games.CurrentAccountId, _registry.GetDisplayName(definition.TaskId), "soloRuns.start",
            new StartSoloRunRequest(definition.TaskId, definition.Parameters is { } parameters
                ? JsonNode.Parse(parameters.ToString())!.AsObject()
                : null));
}
