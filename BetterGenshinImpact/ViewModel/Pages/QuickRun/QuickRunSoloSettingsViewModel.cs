using BetterGenshinImpact.Service.I18n;
using System;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.ViewModel.SoloTaskSettings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>
/// 秘境、首领和地脉花的单项设置：队伍、树脂和领奖后的处理，与独立任务使用同一组设置；去哪个秘境由条目决定，不在这里修改。
/// </summary>
public sealed partial class QuickRunSoloSettingsViewModel : QuickRunPanelViewModel
{
    /// <summary>由条目决定、不保存为用户设置的参数。</summary>
    private static readonly string[] TargetParameterNames = ["domain_name", "sunday_selected_value", "boss_name", "ley_line_outcrop_type"];

    /// <summary>快速运行服务。</summary>
    private readonly QuickRunService _service;

    /// <summary>条目。</summary>
    private readonly QuickRunItem _item;

    /// <summary>建立任务设置的方法，参数为当前有效参数。</summary>
    private readonly Func<JObject, SoloTaskSettingsViewModel> _createSettings;

    /// <summary>任务的默认参数。</summary>
    private readonly JObject _defaults;

    /// <summary>任务设置。</summary>
    [ObservableProperty] private SoloTaskSettingsViewModel _settings = null!;

    /// <summary>是否为圣遗物秘境，显示“结束后分解圣遗物”。</summary>
    public bool IsArtifactDomain => _item.Kind == QuickRunItemKind.Artifact;

    /// <summary>建立秘境、首领或地脉花条目的设置。</summary>
    /// <param name="item">条目。</param>
    /// <param name="service">快速运行服务。</param>
    /// <param name="tasks">任务服务，提供默认参数。</param>
    /// <param name="registry">独立任务注册表，提供设置界面。</param>
    /// <param name="services">创建设置所用的服务容器；为空时使用应用容器。</param>
    /// <param name="run">运行按钮的处理方法。</param>
    public QuickRunSoloSettingsViewModel(QuickRunItem item, QuickRunService service, IPuloniaTaskService tasks,
        SoloTaskRegistry registry, IServiceProvider? services, Func<Task> run) : base(item, run, service.Index.GetUsers(item))
    {
        _item = item;
        _service = service;
        var taskType = QuickRunPlanBuilder.GetSoloTaskType(item.Kind);
        _defaults = tasks.Definitions.First(definition => definition.TaskType == taskType).DefaultParameters;
        _createSettings = parameters => SoloTaskSettingsFactory.Create(registry, PuloniaSoloTaskExecutor.ToTaskId(taskType), parameters, services)
                                        ?? throw new InvalidOperationException(string.Format(I18nService.Instance.Translate("任务 {0} 没有设置界面。"), taskType));
        Load();
    }

    /// <summary>恢复默认设置。</summary>
    [RelayCommand]
    private async Task ResetAsync()
    {
        await SaveAsync(() => _service.UpdateAsync(settings => settings.GetOrAddEntry(_item.Key).ResetOptions()));
        Load();
    }

    /// <summary>用默认参数加上用户改过的内容建立设置，之后的修改立即保存。</summary>
    private void Load()
    {
        var saved = _service.GetEntry(_item).Parameters;
        var effective = (JObject)_defaults.DeepClone();
        effective.Merge(QuickRunPlanBuilder.BuildSoloParameters(_item, _service.GetEntry(_item)),
            new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
        var settings = _createSettings(effective);
        settings.Edited += (_, _) => Save(settings, saved);
        Settings = settings;
    }

    /// <summary>把修改过的参数并入条目设置；改回默认队伍时设置给出 null，表示移除单独的选择。</summary>
    private void Save(SoloTaskSettingsViewModel settings, JObject? saved)
    {
        var parameters = (JObject?)saved?.DeepClone() ?? new JObject();
        var changes = new JObject();
        settings.CollectChanges(changes);
        foreach (var change in changes.Properties().Where(change => !TargetParameterNames.Contains(change.Name)))
            if (change.Value.Type == JTokenType.Null) parameters.Remove(change.Name);
            else parameters[change.Name] = change.Value.DeepClone();
        _ = SaveAsync(() => _service.UpdateAsync(value =>
            value.GetOrAddEntry(_item.Key).Parameters = parameters.Count > 0 ? (JObject)parameters.DeepClone() : null));
    }
}
