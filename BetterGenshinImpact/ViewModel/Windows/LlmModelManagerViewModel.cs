using BetterGenshinImpact.Core.Llm;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Service.Llm;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace BetterGenshinImpact.ViewModel.Windows;

/// <summary>添加供应商时的一组选项。</summary>
/// <param name="Name">分组名称。</param>
/// <param name="Options">供应商。</param>
public sealed record LlmPresetGroup(string Name, IReadOnlyList<LlmPresetOption> Options);

/// <summary>添加供应商时的一个选项。</summary>
/// <param name="Preset">预置供应商。</param>
/// <param name="Name">显示的名称，也是添加后的默认名称。</param>
public sealed record LlmPresetOption(LlmProviderPreset Preset, string Name);

/// <summary>供应商提供的一个模型。</summary>
/// <param name="name">模型名称。</param>
/// <param name="isAdded">是否已经加入。</param>
public sealed partial class LlmOfferedModel(string name, bool isAdded) : ObservableObject
{
    /// <summary>模型名称。</summary>
    public string Name { get; } = name;

    /// <summary>是否已经加入。</summary>
    [ObservableProperty]
    private bool _isAdded = isAdded;
}

/// <summary>模型管理：左侧为供应商，右侧为密钥、地址和模型。所有修改立即保存。</summary>
public sealed partial class LlmModelManagerViewModel : ObservableObject
{
    /// <summary>供应商和模型。</summary>
    private readonly LlmModelCatalog _catalog;

    /// <summary>取消正在获取的模型列表，换成别的供应商或关闭窗口时使用。</summary>
    private CancellationTokenSource _fetching = new();

    /// <summary>供应商提供的全部模型。</summary>
    private IReadOnlyList<LlmOfferedModel> _offered = [];

    /// <summary>已经添加的供应商。</summary>
    public ObservableCollection<LlmProvider> Providers => _catalog.Config.Providers;

    /// <summary>可以添加的供应商。</summary>
    public IReadOnlyList<LlmPresetGroup> PresetGroups { get; } = LlmProviderPreset.All.GroupBy(preset => preset.Region)
        .Select(group => new LlmPresetGroup(GetRegionName(group.Key), group.Select(preset => new LlmPresetOption(preset, GetPresetName(preset))).ToArray()))
        .ToArray();

    /// <summary>选中的供应商；为 null 时显示可以添加的供应商。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFishRelief))]
    [NotifyCanExecuteChangedFor(nameof(RemoveProviderCommand))]
    private LlmProvider? _selected;

    /// <summary>选中的供应商的密钥。</summary>
    [ObservableProperty]
    private string _apiKey = string.Empty;

    /// <summary>手动填写的模型名称。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddModelCommand))]
    private string _newModelName = string.Empty;

    /// <summary>供应商提供的模型中，符合搜索的部分；还没有获取时为 null。</summary>
    [ObservableProperty]
    private IReadOnlyList<LlmOfferedModel>? _offeredModels;

    /// <summary>搜索供应商提供的模型。</summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>没有取得模型列表，或密钥没有保存的原因；没有问题时为 null。</summary>
    [ObservableProperty]
    private string? _error;

    /// <summary>选中的是否为发鱼站：不需要密钥和地址，也不用测试。</summary>
    public bool IsFishRelief => Selected?.Api == LlmApi.FishRelief;

    /// <summary>建立窗口的内容。</summary>
    /// <param name="catalog">供应商和模型。</param>
    /// <param name="selected">打开时选中的供应商；为 null 时选中第一个。</param>
    public LlmModelManagerViewModel(LlmModelCatalog catalog, LlmProvider? selected)
    {
        _catalog = catalog;
        Selected = selected ?? Providers.FirstOrDefault();
    }

    /// <summary>显示可以添加的供应商。</summary>
    [RelayCommand]
    private void ShowPresets() => Selected = null;

    /// <summary>添加供应商，接着填写密钥。</summary>
    [RelayCommand]
    private void AddProvider(LlmPresetOption option) => Selected = _catalog.AddProvider(option.Preset, option.Name);

    /// <summary>删除选中的供应商。</summary>
    [RelayCommand(CanExecute = nameof(CanRemoveProvider))]
    private async Task RemoveProviderAsync()
    {
        var provider = Selected!;
        var result = await ThemedMessageBox.QuestionAsync(
            string.Format(I18nService.Instance.Translate("删除供应商“{0}”？它的密钥和已加入的模型会一起删除。"), provider.Name),
            I18nService.Instance.Translate("删除供应商"), MessageBoxButton.OKCancel);
        if (result == MessageBoxResult.OK)
        {
            _catalog.RemoveProvider(provider);
            Selected = Providers.FirstOrDefault();
        }
    }

    /// <summary>选中了供应商才能删除。</summary>
    private bool CanRemoveProvider() => Selected is not null;

    /// <summary>在浏览器中打开申请密钥的网页。</summary>
    [RelayCommand]
    private void OpenKeyPage() => Process.Start(new ProcessStartInfo(Selected!.Preset.KeyPage!) { UseShellExecute = true });

    /// <summary>恢复预置的服务地址。</summary>
    [RelayCommand]
    private void ResetEndpoint() => Selected!.Endpoint = Selected.Preset.Endpoint;

    /// <summary>获取供应商提供的全部模型。</summary>
    [RelayCommand]
    private async Task FetchModelsAsync()
    {
        var provider = Selected!;
        var cancellation = _fetching;
        Error = null;
        try
        {
            var names = await _catalog.FetchModelsAsync(provider, cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            _offered = names.Select(name => new LlmOfferedModel(name, provider.Models.Any(model => model.Name == name))).ToArray();
            UpdateOffered();
        }
        catch (Exception exception) when (!cancellation.IsCancellationRequested)
        {
            Error = LlmErrors.Describe(exception);
        }
        catch (Exception)
        {
            // 已经换成别的供应商或关闭了窗口，不用再显示
        }
    }

    /// <summary>加入或移除供应商提供的一个模型。</summary>
    [RelayCommand]
    private void ToggleModel(LlmOfferedModel offered)
    {
        if (Selected!.Models.FirstOrDefault(model => model.Name == offered.Name) is { } added)
        {
            RemoveModel(added);
            return;
        }

        _catalog.AddModel(Selected, offered.Name);
        offered.IsAdded = true;
    }

    /// <summary>加入手动填写的模型。</summary>
    [RelayCommand(CanExecute = nameof(CanAddModel))]
    private void AddModel()
    {
        var name = NewModelName.Trim();
        _catalog.AddModel(Selected!, name);
        MarkOffered(name, true);
        NewModelName = string.Empty;
    }

    /// <summary>填写了名称才能加入。</summary>
    private bool CanAddModel() => !string.IsNullOrWhiteSpace(NewModelName);

    /// <summary>移除一个模型。</summary>
    [RelayCommand]
    private void RemoveModel(LlmModel model)
    {
        _catalog.RemoveModel(Selected!, model);
        MarkOffered(model.Name, false);
    }

    /// <summary>重新测试一个模型。各模型分别测试，所以允许同时执行。</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task TestModelAsync(LlmModel model) => _catalog.TestAsync(Selected!, model);

    /// <summary>测试选中的供应商的全部模型。</summary>
    [RelayCommand]
    private Task TestAllAsync()
    {
        var provider = Selected!;
        return Task.WhenAll(provider.Models.ToArray().Select(model => _catalog.TestAsync(provider, model)));
    }

    /// <summary>关闭窗口时不再等待模型列表；测试继续在后台进行。</summary>
    [RelayCommand]
    private void Close() => _fetching.Cancel();

    /// <summary>换成别的供应商：读取它的密钥，清空上一个供应商的内容。</summary>
    partial void OnSelectedChanged(LlmProvider? value)
    {
        _fetching.Cancel();
        _fetching = new CancellationTokenSource();
        ApiKey = value is null ? string.Empty : LlmApiKeyStore.Read(value.Id);
        Error = null;
        NewModelName = SearchText = string.Empty;
        _offered = [];
        OfferedModels = null;
    }

    /// <summary>修改密钥后立即保存。</summary>
    partial void OnApiKeyChanged(string value)
    {
        if (Selected is not { } provider || value.Trim() == LlmApiKeyStore.Read(provider.Id))
        {
            return;
        }

        try
        {
            LlmApiKeyStore.Save(provider, value);
            Error = null;
        }
        catch (Exception exception)
        {
            Error = string.Format(I18nService.Instance.Translate("密钥没有保存：{0}"), exception.Message);
        }
    }

    /// <summary>搜索时更新列表。</summary>
    partial void OnSearchTextChanged(string value) => UpdateOffered();

    /// <summary>按搜索的文字更新供应商提供的模型。</summary>
    private void UpdateOffered() => OfferedModels = _offered.Count == 0 ? null
        : _offered.Where(model => model.Name.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();

    /// <summary>更新供应商提供的模型是否已经加入。</summary>
    private void MarkOffered(string name, bool isAdded)
    {
        if (_offered.FirstOrDefault(model => model.Name == name) is { } offered)
        {
            offered.IsAdded = isAdded;
        }
    }

    /// <summary>取得分组名称。</summary>
    private static string GetRegionName(LlmProviderRegion region) => region switch
    {
        LlmProviderRegion.China => I18nService.Instance.Translate("国内服务"),
        LlmProviderRegion.Global => I18nService.Instance.Translate("国际服务"),
        LlmProviderRegion.Local => I18nService.Instance.Translate("在自己电脑上运行"),
        _ => I18nService.Instance.Translate("其他")
    };

    /// <summary>取得供应商的显示名称；品牌名不翻译。</summary>
    private static string GetPresetName(LlmProviderPreset preset) => preset.Id switch
    {
        "custom" => I18nService.Instance.Translate("OpenAI 兼容"),
        "custom-anthropic" => I18nService.Instance.Translate("Anthropic 兼容"),
        "fishrelief" => I18nService.Instance.Translate("FishRelief 发鱼站"),
        _ => preset.Name
    };
}
