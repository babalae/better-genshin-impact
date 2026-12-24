using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Script.Repositories;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.Service.I18n;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// 任务计划“添加 JS 脚本”窗口的视图模型：以卡片浏览当前仓库的脚本，按用途分类和搜索。
/// 仓库切换、脚本详情读取和任务创建沿用 <see cref="PuloniaTaskCreationDialogViewModel"/>。
/// </summary>
public sealed partial class PuloniaJavaScriptTaskCreationDialogViewModel : PuloniaTaskCreationDialogViewModel
{
    /// <summary>读取脚本自定义封面的仓库存储。</summary>
    private readonly ScriptRepositoryStore _repositories;

    /// <summary>已建立卡片的资源索引，用于判断索引是否更换。</summary>
    private IReadOnlyList<PuloniaTaskResourceDescriptor> _indexedResources = [];

    /// <summary>当前仓库的全部脚本，最近更新的在前。</summary>
    private IReadOnlyList<PuloniaJavaScriptCardViewModel> _allScripts = [];

    /// <summary>正在替换列表内容；列表控件此时会先清空选择，不能当作用户操作。</summary>
    private bool _isUpdatingLists;

    /// <summary>筛选后显示的脚本。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    [NotifyPropertyChangedFor(nameof(ShowNoMatch))]
    private IReadOnlyList<PuloniaJavaScriptCardViewModel> _scripts = [];

    /// <summary>当前选中的脚本；没有匹配的脚本时为空。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedScript))]
    [NotifyCanExecuteChangedFor(nameof(AddScriptCommand))]
    private PuloniaJavaScriptCardViewModel? _selectedScript;

    /// <summary>分类筛选项，只包含当前仓库中有脚本的分类。</summary>
    [ObservableProperty]
    private IReadOnlyList<PuloniaJavaScriptCategoryOption> _categories = [new(null)];

    /// <summary>当前分类。</summary>
    [ObservableProperty]
    private PuloniaJavaScriptCategoryOption? _selectedCategory = new(null);

    /// <summary>当前列表内容的标识，在列表更新之后改变；界面据此把滚动位置移到选中的脚本。</summary>
    [ObservableProperty]
    private string _listKey = string.Empty;

    /// <summary>选中的脚本有自定义设置或设置页面，添加后会接着打开设置窗口。</summary>
    [ObservableProperty]
    private bool _needsSettings;

    /// <summary>没有说明文档或读取失败时，在说明区域显示的文字。</summary>
    [ObservableProperty]
    private string _documentMessage = string.Empty;

    /// <summary>脚本设置无法读取或添加失败的原因；没有错误时为空。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorMessage = string.Empty;

    /// <summary>
    /// 建立视图模型；脚本列表在窗口显示后由 <see cref="PuloniaTaskCreationDialogViewModel.InitializeAsync"/> 读取。
    /// </summary>
    /// <param name="definitions">已注册的任务能力。</param>
    /// <param name="resourceCatalog">资源索引服务。</param>
    public PuloniaJavaScriptTaskCreationDialogViewModel(IReadOnlyList<PuloniaTaskDefinition> definitions,
        PuloniaTaskResourceCatalog resourceCatalog) : base(definitions, resourceCatalog, "javascript")
    {
        _repositories = resourceCatalog.Repositories;
    }

    /// <summary>是否有选中的脚本。</summary>
    public bool HasSelectedScript => SelectedScript is not null;

    /// <summary>是否显示错误信息。</summary>
    public bool HasError => ErrorMessage.Length > 0;

    /// <summary>脚本数量或读取状态。</summary>
    public string CountText => IsBusy
        ? I18nService.Instance.Translate("正在读取…")
        : string.Format(I18nService.Instance.Translate("{0} 个脚本"), Scripts.Count);

    /// <summary>仓库中有脚本，但没有符合筛选条件的。</summary>
    public bool ShowNoMatch => !IsBusy && AllResources.Count > 0 && Scripts.Count == 0;

    /// <summary>
    /// 添加选中的脚本。刚选中（包括双击）时设置定义可能还没读完，先等待读取。
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasSelectedScript))]
    private async Task AddScriptAsync()
    {
        var script = SelectedScript;
        await ResourcePreviewTask;
        // 等待期间又选择了其他脚本，不添加
        if (script is null || !ReferenceEquals(script, SelectedScript))
            return;
        ErrorMessage = string.Empty;
        await ConfirmCommand.ExecuteAsync(null);
        if (Result is null)
            ErrorMessage = StatusMessage;
    }

    /// <summary>
    /// 按分类和关键字筛选脚本；仓库索引更换后先重新建立卡片与分类。
    /// </summary>
    protected override void ApplyResourceFilter()
    {
        // 1. 索引更换：重新建立卡片与分类，尽量保留当前分类
        if (!ReferenceEquals(_indexedResources, AllResources))
        {
            _indexedResources = AllResources;
            _allScripts = AllResources.Select(resource => new PuloniaJavaScriptCardViewModel(resource))
                .OrderByDescending(script => script.Resource.LastWriteTime)
                .ThenBy(script => script.Name, StringComparer.CurrentCulture)
                .ToArray();
            UpdateCategories();
            _ = LoadCustomCoversAsync(_allScripts);
        }

        // 2. 筛选；原来选中的脚本仍在结果中时保留选择，否则选中第一项
        var keyword = SearchText.Trim();
        var category = SelectedCategory?.Category;
        var scripts = _allScripts.Where(script => (category is null || script.Category == category) && script.Matches(keyword)).ToArray();
        var selectedPath = SelectedResource?.RelativePath;
        _isUpdatingLists = true;
        try
        {
            Scripts = scripts;
            SelectedScript = scripts.FirstOrDefault(script => script.Resource.RelativePath == selectedPath) ?? scripts.FirstOrDefault();
        }
        finally
        {
            _isUpdatingLists = false;
        }

        // 3. 显示选中脚本的详情，并让列表滚动到选中项
        ShowSelectedScript();
        ListKey = category + "/" + keyword;
    }

    /// <summary>
    /// 在后台读取作者提供的封面，读到后替换自动封面；读取失败时保留自动封面。
    /// </summary>
    /// <param name="scripts">同一仓库的脚本卡片。</param>
    private async Task LoadCustomCoversAsync(IReadOnlyList<PuloniaJavaScriptCardViewModel> scripts)
    {
        if (scripts.FirstOrDefault()?.Resource.Resource is not { } reference)
            return;
        try
        {
            var covers = await _repositories.ReadCoversAsync(reference.RepositoryId,
                scripts.Select(script => script.Resource.Resource!.RelativePath).ToArray());
            foreach (var script in scripts)
            {
                if (!covers.TryGetValue(script.Resource.Resource!.RelativePath, out var bytes))
                    continue;
                try
                {
                    script.SetCustomCover(await ImageSourceDecoder.DecodeAsync(bytes));
                }
                catch (Exception)
                {
                    // 图片损坏或格式不支持，继续处理其他脚本
                }
            }
        }
        catch (Exception)
        {
            // 仓库暂时无法读取，全部保留自动封面
        }
    }

    /// <summary>
    /// 切换仓库或仓库不可用时清空脚本列表。
    /// </summary>
    protected override void ClearResourceSelection()
    {
        base.ClearResourceSelection();
        ApplyResourceFilter();
    }

    /// <summary>
    /// 读取状态变化后刷新数量文字和空结果提示。
    /// </summary>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(ShowNoMatch));
        }
    }

    /// <summary>
    /// 切换分类后立即筛选。
    /// </summary>
    partial void OnSelectedCategoryChanged(PuloniaJavaScriptCategoryOption? value)
    {
        if (!_isUpdatingLists)
            ApplyResourceFilter();
    }

    /// <summary>
    /// 用户选择脚本后显示其详情。
    /// </summary>
    partial void OnSelectedScriptChanged(PuloniaJavaScriptCardViewModel? value)
    {
        if (!_isUpdatingLists)
            ShowSelectedScript();
    }

    /// <summary>
    /// 按当前仓库的脚本更新分类；原来的分类已没有脚本时回到“全部”。
    /// </summary>
    private void UpdateCategories()
    {
        var selected = SelectedCategory;
        _isUpdatingLists = true;
        try
        {
            Categories =
            [
                new PuloniaJavaScriptCategoryOption(null),
                .. _allScripts.Select(script => script.Category).Distinct().Order()
                    .Select(category => new PuloniaJavaScriptCategoryOption(category))
            ];
            SelectedCategory = Categories.FirstOrDefault(option => option == selected) ?? Categories[0];
        }
        finally
        {
            _isUpdatingLists = false;
        }
    }

    /// <summary>
    /// 把选中的卡片同步为当前资源并开始读取详情；资源没有变化时不重复读取。
    /// </summary>
    private void ShowSelectedScript()
    {
        if (ReferenceEquals(SelectedResource, SelectedScript?.Resource))
            return;
        ErrorMessage = string.Empty;
        DocumentMessage = string.Empty;
        SelectedResource = SelectedScript?.Resource;
        if (SelectedScript is { } script)
            _ = UpdateDetailsAsync(script);
        else
            NeedsSettings = false;
    }

    /// <summary>
    /// 详情读取完成后更新添加按钮、说明区域和错误信息；读取期间保持原来的按钮文字，避免闪烁。
    /// </summary>
    /// <param name="script">开始读取时选中的脚本。</param>
    private async Task UpdateDetailsAsync(PuloniaJavaScriptCardViewModel script)
    {
        await ResourcePreviewTask;
        // 已经选择了其他脚本，由那次读取负责更新
        if (!ReferenceEquals(script, SelectedScript) || IsResourceDetailsLoading)
            return;
        var preview = CurrentPreview;
        NeedsSettings = preview is not null && (preview.HasSettingsHtml || preview.JavaScriptSettingItems.Count > 0);
        ErrorMessage = preview?.JavaScriptSettingsError ?? string.Empty;
        if (preview is null)
            DocumentMessage = ResourcePreview;
        else if (preview.MarkdownFilePath is null)
            DocumentMessage = (script.Description + "\n\n" + I18nService.Instance.Translate("作者没有提供说明文档。")).Trim();
    }
}
