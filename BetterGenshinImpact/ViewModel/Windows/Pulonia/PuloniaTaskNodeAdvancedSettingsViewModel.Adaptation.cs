using System;
using System.Collections.ObjectModel;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// 高级设置中“适配这台电脑”的参数，例如秘境结束后的等待时间。平时跟随独立任务页的全局配置，
/// 需要时可以只为这个任务单独设置；修改立即生效。
/// </summary>
public partial class PuloniaTaskNodeAdvancedSettingsViewModel
{
    /// <summary>正在提交适配参数；期间的内容变化不重建输入，避免打断正在编辑的控件。</summary>
    private bool _isApplyingAdaptation;

    /// <summary>适配参数；任务没有这类参数时为空。</summary>
    public ObservableCollection<PuloniaAdaptationParameterViewModel> AdaptationParameters { get; } = [];

    /// <summary>是否显示适配参数。</summary>
    public bool HasAdaptationParameters => AdaptationParameters.Count > 0;

    /// <summary>按节点参数和当前全局配置重新读取适配参数。</summary>
    private void RefreshAdaptationParameters()
    {
        if (_isApplyingAdaptation)
        {
            foreach (var item in AdaptationParameters)
                item.IsOverridden = Node.Model.Parameters.ContainsKey(item.Field.Name);
            return;
        }
        AdaptationParameters.Clear();
        if (Node.IsLeaf && Document.GetDefinition(Node.Model) is { AdvancedParameters.Count: > 0 } definition
                        && definition.ParameterSchema["properties"] is JObject properties)
        {
            var globals = definition.ReadAdvancedDefaults?.Invoke() ?? new JObject();
            foreach (var name in definition.AdvancedParameters)
            {
                if (properties[name] is not JObject schema)
                    continue;
                var own = Node.Model.Parameters[name];
                var value = own ?? globals[name];
                AdaptationParameters.Add(new PuloniaAdaptationParameterViewModel(name,
                    PuloniaOneDragonSettingChoices.Decorate(name, schema, value, Node.TaskType), value, own is not null,
                    ApplyAdaptation, RestoreAdaptation));
            }
        }
        OnPropertyChanged(nameof(HasAdaptationParameters));
    }

    /// <summary>把一项输入写成本任务的单独设置；输入无效时保留上次的值。</summary>
    private void ApplyAdaptation(PuloniaAdaptationParameterViewModel item)
    {
        _isApplyingAdaptation = true;
        try
        {
            // 控件可能在值没有变化时也发出通知，此时继续跟随全局配置
            if (item.Field.BuildValue() is not { } value || !item.IsOverridden && !item.Field.HasChanges())
                return;
            var parameters = (JObject)Node.Model.Parameters.DeepClone();
            parameters[item.Field.Name] = value;
            Document.ReplaceOneDragonParameters(Node, parameters);
            Message = null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or PuloniaTaskValidationException or InvalidOperationException)
        {
            Message = $"“{item.Field.DisplayName}”未生效：{ex.Message}";
        }
        finally
        {
            _isApplyingAdaptation = false;
        }
    }

    /// <summary>移除一项单独设置，内容变化事件随后按全局配置重新显示。</summary>
    private void RestoreAdaptation(PuloniaAdaptationParameterViewModel item)
    {
        try
        {
            var parameters = (JObject)Node.Model.Parameters.DeepClone();
            parameters.Remove(item.Field.Name);
            Document.ReplaceOneDragonParameters(Node, parameters);
        }
        catch (Exception ex) when (ex is PuloniaTaskValidationException or InvalidOperationException)
        {
            Message = ex.Message;
        }
    }
}
