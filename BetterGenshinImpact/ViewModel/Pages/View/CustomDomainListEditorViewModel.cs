using System.Collections.ObjectModel;
using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service.I18n;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wpf.Ui.Violeta.Controls;

namespace BetterGenshinImpact.ViewModel.Pages.View;

/// <summary>
/// 独立任务页的“自定义秘境”列表编辑器：直接读写配置中的自定义秘境集合。
/// 添加后会出现在各处秘境选择框的「自定义秘境」分组中。
/// </summary>
public partial class CustomDomainListEditorViewModel : ObservableObject
{
    /// <summary>
    /// 配置中的自定义秘境集合。
    /// </summary>
    public ObservableCollection<CustomDomainEntry> Items { get; }

    /// <summary>
    /// 新增自定义秘境时选择的类型（BlessDomain / ForgeryDomain / MasteryDomain）。
    /// </summary>
    [ObservableProperty]
    private string _newType = CustomDomainTypes.Blessing;

    /// <summary>
    /// 新增自定义秘境时输入的完整名称（需与游戏内一致，按完整名称精确匹配）。
    /// </summary>
    [ObservableProperty]
    private string _newName = string.Empty;

    /// <summary>
    /// 绑定配置中的自定义秘境集合。
    /// </summary>
    /// <param name="items">自动秘境配置里的自定义秘境集合。</param>
    public CustomDomainListEditorViewModel(ObservableCollection<CustomDomainEntry> items)
    {
        Items = items;
    }

    /// <summary>
    /// 校验并添加一个自定义秘境；名称去除空白后保存，添加成功后清空输入框。
    /// </summary>
    [RelayCommand]
    private void Add()
    {
        var error = CustomDomainCatalog.Validate(NewType, NewName, Items);
        if (error != null)
        {
            Toast.Warning(I18nService.Instance.Translate(error));
            return;
        }

        var name = CustomDomainCatalog.Normalize(NewName);
        Items.Add(new CustomDomainEntry { Type = NewType, Name = name });
        NewName = string.Empty;
        Toast.Success(string.Format(I18nService.Instance.Translate("已添加自定义秘境「{0}」，可在秘境选择框的「{1}」分组中选择"),
            name, DomainCascadingItems.CustomGroupLabel));
    }

    /// <summary>
    /// 删除一个自定义秘境。已选择它的任务需要重新选择秘境，否则运行时会提示找不到秘境。
    /// </summary>
    /// <param name="entry">要删除的自定义秘境。</param>
    [RelayCommand]
    private void Delete(CustomDomainEntry? entry)
    {
        if (entry == null || !Items.Remove(entry))
        {
            return;
        }

        Toast.Information(string.Format(I18nService.Instance.Translate("已删除自定义秘境「{0}」，已选择它的任务需要重新选择秘境"),
            entry.Name));
    }
}
