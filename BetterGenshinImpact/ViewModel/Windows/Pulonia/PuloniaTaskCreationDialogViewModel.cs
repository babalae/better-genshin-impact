using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Script;
using BetterGenshinImpact.Core.Script.Repositories;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// 任务创建弹窗视图模型，按能力定义展示资源选择与参数表单，并在确认后一次性生成节点数据。
/// </summary>
public partial class PuloniaTaskCreationDialogViewModel : ViewModel
{
    /// <summary>
    /// 本次创建入口请求的具体任务类型；独立任务使用 PuloniaSoloTaskCreationDialog，不经过此弹窗。
    /// </summary>
    private readonly string _creationTaskType;

    /// <summary>
    /// 创建弹窗按当前任务类型使用的轻量资源索引。
    /// </summary>
    private readonly PuloniaTaskResourceCatalog _resourceCatalog;

    /// <summary>
    /// 校验参数并建立任务树的服务；弹窗只负责收集输入。
    /// </summary>
    private readonly PuloniaTaskCreationService _creationService;

    /// <summary>
    /// 尚未过滤的本地资源索引。
    /// </summary>
    private IReadOnlyList<PuloniaTaskResourceDescriptor> _allResources = [];

    /// <summary>
    /// 尚未过滤的资源索引，供派生的添加窗口建立自己的列表；每次重新读取都会换成新的实例。
    /// </summary>
    protected IReadOnlyList<PuloniaTaskResourceDescriptor> AllResources => _allResources;

    /// <summary>
    /// 防止较早的异步预览覆盖用户后来选择的资源。
    /// </summary>
    private int _previewGeneration;

    /// <summary>
    /// 取消已经失去选择的预览，及时释放来源读取锁，避免连续切换时排队。
    /// </summary>
    private CancellationTokenSource? _previewCancellationTokenSource;

    /// <summary>
    /// 取消尚未执行的旧资源搜索，避免大索引在连续输入时反复刷新。
    /// </summary>
    private CancellationTokenSource? _filterCancellationTokenSource;

    /// <summary>
    /// 设置推荐名称时阻止其被误判为用户自定义。
    /// </summary>
    private bool _isSettingSuggestedName;

    /// <summary>
    /// 用户是否已经主动修改任务名称。
    /// </summary>
    private bool _isTaskNameCustomized;

    /// <summary>
    /// 当前 JS 项目声明的设置文件是否解析失败；失败时不能静默创建缺少设置的任务。
    /// </summary>
    private bool _javaScriptSettingsLoadFailed;

    /// <summary>
    /// 与本次创建入口任务类型一致的能力定义，通常只有一项。
    /// </summary>
    public IReadOnlyList<PuloniaTaskDefinition> AvailableDefinitions { get; }

    /// <summary>
    /// 目录资源支持的引用与展开方式。
    /// </summary>
    public IReadOnlyList<PuloniaDirectoryImportModeOption> DirectoryImportModes { get; } =
    [
        new(PuloniaTaskDirectoryImportMode.Reference, "引用目录（推荐）", "资源清单在每次运行前展开，目录内新增或移除的文件自动生效；计划树保持简洁。"),
        new(PuloniaTaskDirectoryImportMode.Structured, "展开为任务并保留目录", "把当前文件清单写成可逐项编辑的任务树，并保留子目录结构。"),
        new(PuloniaTaskDirectoryImportMode.Flat, "展开为扁平任务", "把当前文件清单写入一个分组，不保留子目录层级。")
    ];

    /// <summary>
    /// 当前能力的参数编辑字段。
    /// </summary>
    public ObservableCollection<PuloniaTaskParameterFieldViewModel> ParameterFields { get; } = [];

    /// <summary>
    /// 选中地图追踪资源的路线 CD 识别结果：文件显示刷新规则，目录显示识别与未识别的数量；其他类型为空。
    /// 添加时不填写路线 CD，规则沿用所在分组，添加后在共享设置中修改。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCooldownHint))]
    private string? _cooldownHint;

    /// <summary>是否显示路线 CD 识别结果。</summary>
    public bool HasCooldownHint => !string.IsNullOrEmpty(CooldownHint);

    /// <summary>
    /// 当前 JS 项目从 manifest.settings_ui 解析出的自定义设置字段。
    /// </summary>
    public ObservableCollection<PuloniaJsScriptSettingFieldViewModel> JavaScriptSettingFields { get; } = [];

    /// <summary>
    /// 用户确认后的创建结果；取消或校验失败时为空。
    /// </summary>
    public PuloniaTaskCreationResult? Result { get; private set; }

    /// <summary>
    /// 请求宿主窗口按确认或取消结果关闭。
    /// </summary>
    public event EventHandler<bool>? RequestClose;

    /// <summary>
    /// 弹窗标题。
    /// </summary>
    public string WindowTitle => _creationTaskType switch
    {
        "pathing" => "添加地图追踪任务",
        "javascript" => "添加 JS 脚本任务",
        "keymouse" => "添加录制回放任务",
        "shell" => "添加 Shell 任务",
        _ => "添加任务"
    };

    /// <summary>
    /// 当前能力是否必须选择本地资源。
    /// </summary>
    public bool RequiresResource => SelectedDefinition?.TaskType is "pathing" or "javascript" or "keymouse";

    /// <summary>
    /// 当前能力是否声明了可编辑参数。
    /// </summary>
    public bool HasParameters => ParameterFields.Count > 0 || JavaScriptSettingFields.Count > 0;

    /// <summary>
    /// 当前能力是否使用地图追踪树形资源选择器。
    /// </summary>
    public bool IsPathingResourceSelector => SelectedDefinition?.TaskType == "pathing";

    /// <summary>
    /// 当前能力是否为 JS 脚本。
    /// </summary>
    public bool IsJavaScriptTask => SelectedDefinition?.TaskType == "javascript";

    /// <summary>
    /// 当前 JS 项目是否声明了可展示的自定义设置项。
    /// </summary>
    public bool HasJavaScriptSettings => JavaScriptSettingFields.Count > 0;

    /// <summary>
    /// 任务计划新增弹窗是否展示能力参数：地图追踪与 JS 的运行设置添加后在“编辑配置”中修改；
    /// 录制回放的“按录制延时回放”暂无其他可视化入口，仍在添加时设置。新一条龙弹窗不使用此属性，照常展示全部字段。
    /// </summary>
    public bool ShowCreationParameters => SelectedDefinition?.TaskType == "keymouse";

    /// <summary>
    /// 任务计划新增弹窗的运行设置提示：说明地图追踪与 JS 的运行设置去向，以及 JS 自定义设置会在添加后弹窗填写。
    /// 录制回放没有需要说明的设置，返回空字符串。
    /// </summary>
    public string RunSettingsHint => SelectedDefinition?.TaskType switch
    {
        "pathing" => "队伍、拾取、战斗与路线 CD 等共享设置沿用所在分组或计划的设置，添加后可在“编辑配置 → 共享设置”中单独修改。",
        "javascript" => (HasJavaScriptSettings
                            ? "此脚本提供自定义设置，点击“添加任务”后会弹出设置窗口。"
                            : JavaScriptSettingsMessage)
                        + "\n队伍、拾取与战斗等共享设置沿用所在分组或计划的设置，添加后可在“编辑配置 → 共享设置”中单独修改。",
        _ => string.Empty
    };

    /// <summary>
    /// 当前资源详情区标题；JS 详情只展示 README.md。
    /// </summary>
    public string ResourcePreviewTitle => IsJavaScriptTask ? "README.md" : "资源详情";

    /// <summary>
    /// 当前资源是否可以使用原生 Markdown 控件展示 README.md。
    /// </summary>
    public bool ShowMarkdownPreview => IsJavaScriptTask && !string.IsNullOrWhiteSpace(ReadmeFilePath);

    /// <summary>
    /// 当前资源是否使用普通文本详情或 README 空状态。
    /// </summary>
    public bool ShowTextResourcePreview => !ShowMarkdownPreview;

    /// <summary>
    /// 资源索引或当前选中资源详情是否仍在加载。
    /// </summary>
    public bool IsLoading => !IsRepositoryManagerOpen && (IsBusy || IsResourceDetailsLoading);

    /// <summary>
    /// 当前能力说明。
    /// </summary>
    public string DefinitionDescription => SelectedDefinition?.Description ?? string.Empty;

    /// <summary>
    /// 资源搜索框提示文本。
    /// </summary>
    public string ResourceSearchPlaceholder => SelectedDefinition?.TaskType switch
    {
        "pathing" => "搜索路线名称或相对路径",
        "javascript" => "搜索脚本名称或目录",
        "keymouse" => "搜索录制名称或相对路径",
        _ => "搜索资源"
    };

    /// <summary>
    /// 当前选择是否是支持批量导入的路线或录制目录。
    /// </summary>
    public bool IsDirectoryImport => PuloniaTaskCreationService.IsDirectoryImport(SelectedDefinition?.TaskType, SelectedResource);

    /// <summary>
    /// 当前目录添加方式的说明。
    /// </summary>
    public string DirectoryImportModeDescription => SelectedDirectoryImportMode?.Description ?? string.Empty;

    /// <summary>
    /// 当前选中的能力定义。
    /// </summary>
    [ObservableProperty]
    private PuloniaTaskDefinition? _selectedDefinition;

    /// <summary>
    /// 用户确认的任务名称。
    /// </summary>
    [ObservableProperty]
    private string _taskName = string.Empty;

    /// <summary>
    /// 资源搜索关键字。
    /// </summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>
    /// 过滤后展示的资源列表。
    /// </summary>
    [ObservableProperty]
    private ObservableCollection<PuloniaTaskResourceDescriptor> _filteredResources = [];

    /// <summary>
    /// 过滤后的地图追踪目录树根节点；只保存层级与展开状态，界面显示 <see cref="VisibleResourceNodes"/>。
    /// </summary>
    private IReadOnlyList<PuloniaTaskResourceTreeNodeViewModel> _resourceTreeRoots = [];

    /// <summary>
    /// 地图追踪目录树按展开状态平铺后的可见节点。
    /// 嵌套 TreeView 的分层虚拟化在数千条路线时展开和滚动明显卡顿；平铺后列表按行虚拟化，展开、折叠只插入或移除对应的行。
    /// </summary>
    [ObservableProperty]
    private ObservableCollection<PuloniaTaskResourceTreeNodeViewModel> _visibleResourceNodes = [];

    /// <summary>
    /// 当前目录树对应的搜索关键字；按新关键字重建列表后才改变，视图据此滚动到选中项或列表顶部。
    /// </summary>
    [ObservableProperty]
    private string _resourceTreeKeyword = string.Empty;

    /// <summary>
    /// 地图追踪目录树中当前选中的节点。
    /// </summary>
    [ObservableProperty]
    private PuloniaTaskResourceTreeNodeViewModel? _selectedResourceTreeNode;

    /// <summary>
    /// 当前选中的资源。
    /// </summary>
    [ObservableProperty]
    private PuloniaTaskResourceDescriptor? _selectedResource;

    /// <summary>
    /// 当前资源的按需预览。
    /// </summary>
    [ObservableProperty]
    private string _resourcePreview = "请选择一项资源查看详情。";

    /// <summary>
    /// 当前 JS 项目的 README.md 完整路径。
    /// </summary>
    [ObservableProperty]
    private string? _readmeFilePath;

    /// <summary>
    /// 当前显示的资源预览；仓库 JS 预览持有一次性预览目录，切换或关闭时释放。
    /// </summary>
    private PuloniaTaskResourcePreview? _currentPreview;

    /// <summary>
    /// 当前显示的资源预览；正在读取或读取失败时为空。
    /// </summary>
    protected PuloniaTaskResourcePreview? CurrentPreview => _currentPreview;

    /// <summary>
    /// 最近一次资源详情读取；失败和取消都写入界面状态，等待它不会抛出异常。
    /// </summary>
    protected Task ResourcePreviewTask { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// 当前 JS 项目自定义设置的加载状态或空状态说明。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RunSettingsHint))]
    private string _javaScriptSettingsMessage = "请选择一个 JS 项目。";

    /// <summary>
    /// 弹窗底部的加载或校验状态。
    /// </summary>
    [ObservableProperty]
    private string _statusMessage = string.Empty;

    /// <summary>
    /// 是否正在后台建立轻量资源索引。
    /// </summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>
    /// 是否正在读取当前资源的 README、清单和脚本设置定义。
    /// </summary>
    [ObservableProperty]
    private bool _isResourceDetailsLoading;

    /// <summary>
    /// 当前选择的目录添加方式。
    /// </summary>
    [ObservableProperty]
    private PuloniaDirectoryImportModeOption? _selectedDirectoryImportMode;

    /// <summary>
    /// 批量添加目录时是否包含全部子目录。
    /// </summary>
    [ObservableProperty]
    private bool _includeSubdirectories = true;

    /// <summary>
    /// 使用当前已注册能力建立任务创建视图模型。
    /// </summary>
    public PuloniaTaskCreationDialogViewModel(IReadOnlyList<PuloniaTaskDefinition> definitions,
        PuloniaTaskResourceCatalog resourceCatalog, string creationTaskType)
    {
        _creationTaskType = creationTaskType;
        _resourceCatalog = resourceCatalog;
        _creationService = new PuloniaTaskCreationService(resourceCatalog);
        // 菜单直接传入具体任务类型，这里只按类型精确匹配
        AvailableDefinitions = definitions
            .Where(definition => definition.TaskType == creationTaskType)
            .ToList();
        if (AvailableDefinitions.Count == 0)
            throw new InvalidOperationException($"没有注册 Pulonia 任务类型 {creationTaskType}。");

        SelectedDirectoryImportMode = DirectoryImportModes[0];
        SelectedDefinition = AvailableDefinitions[0];
    }

    /// <summary>
    /// 弹窗显示后在后台建立当前类型的轻量资源索引。
    /// </summary>
    public async Task InitializeAsync(bool forceRefresh = false)
    {
        if (!RequiresResource || SelectedDefinition is null || IsBusy || _isClosed)
            return;
        var definition = SelectedDefinition;
        var cancellationTokenSource = new CancellationTokenSource();
        _resourceLoadCancellationTokenSource = cancellationTokenSource;
        var ct = cancellationTokenSource.Token;
        IsBusy = true;
        StatusMessage = "正在读取已拉取的资源清单…";
        try
        {
            if (SupportsRepositories)
            {
                await ReloadRepositoriesAsync(ct);
                if (SelectedRepository is null)
                {
                    ClearResourceSelection();
                    StatusMessage = "尚未添加仓库，请添加远程仓库或已拉取的本地仓库。";
                    return;
                }
                await _resourceCatalog.Repositories.SelectRepositoryAsync(definition.TaskType, SelectedRepository.Id, ct);
                if (SelectedRepository.IsRemote && !Directory.Exists(SelectedRepository.Directory))
                {
                    ClearResourceSelection();
                    StatusMessage = "所选仓库尚未下载，请打开仓库管理进行下载。";
                    return;
                }
            }
            var repositoryId = SupportsRepositories ? SelectedRepository?.Id : null;
            var index = await _resourceCatalog.GetIndexAsync(definition, forceRefresh, ct, repositoryId);
            ct.ThrowIfCancellationRequested();
            _allResources = index.Resources;
            ApplyResourceFilter();
            StatusMessage = index.IsTruncated
                ? $"资源超过安全扫描上限，仅显示已建立索引的 {_allResources.Count} 项。"
                : $"已找到 {_allResources.Count} 项可用资源。";
            if (index.SkippedDirectoryCount > 0)
                StatusMessage += $" 已跳过 {index.SkippedDirectoryCount} 个不可访问目录。";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 关闭弹窗后取消索引请求，不回写已经关闭页面的资源状态。
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
                                   or Newtonsoft.Json.JsonException or LibGit2Sharp.LibGit2SharpException)
        {
            _allResources = [];
            ApplyResourceFilter();
            StatusMessage = "读取资源失败：" + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_resourceLoadCancellationTokenSource, cancellationTokenSource))
                _resourceLoadCancellationTokenSource = null;
            cancellationTokenSource.Dispose();
            IsBusy = false;
        }
    }

    /// <summary>
    /// 丢弃当前类型的界面筛选结果并显式刷新共享资源索引。
    /// </summary>
    [RelayCommand]
    private async Task RefreshResourcesAsync()
    {
        await InitializeAsync(forceRefresh: true);
    }

    /// <summary>
    /// 打开现有脚本仓库获取更多资源，并在仓库关闭后刷新当前类型清单。
    /// </summary>
    [RelayCommand]
    private async Task OpenResourceRepositoryAsync()
    {
        if (SupportsRepositories) await OpenRepositoryManagerAsync();
        else
        {
            ScriptRepoUpdater.Instance.OpenScriptRepoWindow();
            await InitializeAsync(forceRefresh: true);
        }
    }

    /// <summary>
    /// 能力选择变化后重建 Schema 表单并更新推荐名称。
    /// </summary>
    partial void OnSelectedDefinitionChanged(PuloniaTaskDefinition? value)
    {
        ParameterFields.Clear();
        JavaScriptSettingFields.Clear();
        ReleasePreview();
        if (value is not null)
        {
            var properties = value.ParameterSchema["properties"] as JObject ?? new JObject();
            var required = new HashSet<string>(
                (value.ParameterSchema["required"] as JArray ?? new JArray()).Values<string>()
                .Where(name => name is not null).Cast<string>(), StringComparer.Ordinal);
            var sharedRoots = value.SettingBindings.Values.Select(path => path.Split('.')[0]).ToHashSet(StringComparer.Ordinal);
            foreach (var property in properties.Properties())
            {
                if (property.Value is not JObject fieldSchema)
                    continue;
                if (value.TaskType == "pathing" && property.Name == PuloniaRouteCooldown.ParameterName)
                    continue;
                // 战斗队伍默认跟随计划，创建后在任务设置中选择；适配这台电脑的参数在高级设置中修改
                if (value.CombatSetupPaths.Contains(property.Name) || value.AdvancedParameters.Contains(property.Name))
                    continue;
                // JS 的 settings 对象由所选项目自己的 settings_ui 表单生成，不显示通用 JSON 编辑框。
                if (value.TaskType == "javascript" && property.Name == "settings")
                    continue;
                // 共享设置覆盖的参数默认沿用插入位置的继承值，创建后在共享设置中修改；
                // 只保留少数常用项，填写后写成新任务自身的共享设置。
                if (sharedRoots.Contains(property.Name)
                    && property.Name is not ("party_name" or "skip_party_switch" or "auto_pick_enabled" or "auto_skip_enabled" or "with_delay"))
                    continue;
                var defaultProperty = value.DefaultParameters.Property(property.Name);
                ParameterFields.Add(new PuloniaTaskParameterFieldViewModel(property.Name,
                    property.Name is "strategy_name" or "combat_strategy_path" or "resin_usage"
                        ? BetterGenshinImpact.ViewModel.Pages.Pulonia.PuloniaOneDragonSettingChoices.Decorate(property.Name, fieldSchema, defaultProperty?.Value, value.TaskType)
                        : fieldSchema,
                    defaultProperty?.Value, defaultProperty is not null, required.Contains(property.Name)));
            }
            SetSuggestedName(value.DisplayName);
        }
        OnPropertyChanged(nameof(RequiresResource));
        OnPropertyChanged(nameof(SupportsRepositories));
        NotifyRepositoryCommands();
        OnPropertyChanged(nameof(HasParameters));
        OnPropertyChanged(nameof(IsPathingResourceSelector));
        OnPropertyChanged(nameof(IsJavaScriptTask));
        OnPropertyChanged(nameof(HasJavaScriptSettings));
        OnPropertyChanged(nameof(ShowCreationParameters));
        OnPropertyChanged(nameof(RunSettingsHint));
        OnPropertyChanged(nameof(ResourcePreviewTitle));
        OnPropertyChanged(nameof(ShowMarkdownPreview));
        OnPropertyChanged(nameof(ShowTextResourcePreview));
        OnPropertyChanged(nameof(DefinitionDescription));
        OnPropertyChanged(nameof(ResourceSearchPlaceholder));
    }

    /// <summary>
    /// 记录用户对推荐名称的主动修改。
    /// </summary>
    partial void OnTaskNameChanged(string value)
    {
        if (!_isSettingSuggestedName)
            _isTaskNameCustomized = true;
    }

    /// <summary>
    /// 搜索文字变化后仅过滤缓存索引，不重新扫描磁盘。
    /// </summary>
    partial void OnSearchTextChanged(string value)
    {
        _filterCancellationTokenSource?.Cancel();
        var cancellationTokenSource = new CancellationTokenSource();
        _filterCancellationTokenSource = cancellationTokenSource;
        _ = ApplyResourceFilterDebouncedAsync(cancellationTokenSource);
    }

    /// <summary>
    /// 资源选择变化后异步加载该项详情，并在名称未自定义时使用资源名称。
    /// </summary>
    partial void OnSelectedResourceChanged(PuloniaTaskResourceDescriptor? value)
    {
        CooldownHint = DescribeCooldownRule(value);
        OnPropertyChanged(nameof(IsDirectoryImport));
        var generation = ++_previewGeneration;
        _previewCancellationTokenSource?.Cancel();
        ReleasePreview();
        JavaScriptSettingFields.Clear();
        _javaScriptSettingsLoadFailed = false;
        JavaScriptSettingsMessage = IsJavaScriptTask ? "正在读取脚本设置…" : string.Empty;
        OnPropertyChanged(nameof(HasParameters));
        OnPropertyChanged(nameof(HasJavaScriptSettings));
        OnPropertyChanged(nameof(RunSettingsHint));
        if (value is null)
        {
            IsResourceDetailsLoading = false;
            ResourcePreview = _allResources.Count == 0 ? "没有可预览的资源。" : "请选择一项资源查看详情。";
            if (IsJavaScriptTask)
                JavaScriptSettingsMessage = "请选择一个 JS 项目。";
            return;
        }

        SetSuggestedName(value.DisplayName);
        var cancellationTokenSource = new CancellationTokenSource();
        _previewCancellationTokenSource = cancellationTokenSource;
        ResourcePreviewTask = LoadResourcePreviewAsync(value, generation, cancellationTokenSource);
    }

    /// <summary>
    /// 按目录自动识别选中地图追踪资源的刷新规则，只读取索引中的路径，不读取路线正文。
    /// </summary>
    /// <param name="resource">选中的资源。</param>
    /// <returns>识别说明；不是地图追踪资源时为空。</returns>
    private string? DescribeCooldownRule(PuloniaTaskResourceDescriptor? resource)
    {
        if (resource is null || SelectedDefinition?.TaskType != "pathing")
            return null;
        try
        {
            return DescribeCooldownRuleCore(resource);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // 路径无法规范化时不显示识别结果，不影响添加。
            return null;
        }
    }

    /// <summary>按文件或目录生成识别说明。</summary>
    private string? DescribeCooldownRuleCore(PuloniaTaskResourceDescriptor resource)
    {
        if (!resource.IsDirectory)
        {
            var policy = PuloniaRouteCooldown.Resolve(resource.FullPath, resource.Resource, new JObject());
            return policy.Source == PuloniaRouteRefreshRuleSource.Unmatched
                ? "路线 CD：未识别刷新规则，成功后不会跳过；添加后可在“共享设置 → 路线 CD”中选择自定义周期。"
                : $"路线 CD：{policy.MaterialName} · {policy.Description}";
        }
        // 目录：统计索引中目录下的路线文件按自动识别的结果。
        // 只按路径识别材料，不逐个建立刷新规则；选中整个仓库时也要统计数千条路线，需在点击时即时完成。
        var prefix = resource.RelativePath.TrimEnd('/', '\\').Replace('\\', '/') + "/";
        var fileCount = 0;
        var unmatched = 0;
        var materialCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in _allResources)
        {
            if (item.IsDirectory || !item.RelativePath.Replace('\\', '/').StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            fileCount++;
            if (PuloniaRouteCooldown.TryRecognizeMaterial(item.FullPath, item.Resource, out var materialName))
                materialCounts[materialName] = materialCounts.GetValueOrDefault(materialName) + 1;
            else
                unmatched++;
        }
        if (fileCount == 0)
            return null;
        // 数量相同时保持首次出现的顺序
        var groups = materialCounts.OrderByDescending(pair => pair.Value).ToArray();
        var recognized = string.Join("、", groups.Take(4).Select(pair => $"{pair.Key} {pair.Value}")) + (groups.Length > 4 ? " 等" : "");
        return $"路线 CD：{fileCount} 个路线文件，识别 {fileCount - unmatched} 个"
               + (recognized.Length > 0 ? $"（{recognized}）" : string.Empty)
               + (unmatched > 0 ? $"，{unmatched} 个未识别刷新规则（成功后不会跳过）" : string.Empty) + "。";
    }

    /// <summary>
    /// 树中选择变化后同步当前资源，后续预览和创建逻辑仍只处理统一资源描述。
    /// </summary>
    partial void OnSelectedResourceTreeNodeChanged(PuloniaTaskResourceTreeNodeViewModel? value)
    {
        if (IsPathingResourceSelector)
            SelectedResource = value?.Resource;
    }

    /// <summary>
    /// 资源索引加载状态变化后刷新统一加载状态。
    /// </summary>
    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsLoading));
        NotifyRepositoryCommands();
    }

    /// <summary>
    /// 资源详情加载状态变化后刷新统一加载状态。
    /// </summary>
    partial void OnIsResourceDetailsLoadingChanged(bool value) => OnPropertyChanged(nameof(IsLoading));

    /// <summary>
    /// 先清除 README 路径让 Markdown 控件停止读取，再释放当前预览，删除其一次性预览目录。
    /// </summary>
    private void ReleasePreview()
    {
        ReadmeFilePath = null;
        _currentPreview?.Dispose();
        _currentPreview = null;
    }

    /// <summary>
    /// README 文件变化后切换原生 Markdown 预览和普通文本空状态。
    /// </summary>
    partial void OnReadmeFilePathChanged(string? value)
    {
        OnPropertyChanged(nameof(ShowMarkdownPreview));
        OnPropertyChanged(nameof(ShowTextResourcePreview));
    }

    /// <summary>
    /// 目录添加方式变化后更新说明文本。
    /// </summary>
    partial void OnSelectedDirectoryImportModeChanged(PuloniaDirectoryImportModeOption? value)
        => OnPropertyChanged(nameof(DirectoryImportModeDescription));

    /// <summary>
    /// 确认名称、资源和参数均有效后生成一次性结果并关闭弹窗。
    /// </summary>
    [RelayCommand]
    private async Task ConfirmAsync()
    {
        Result = null;
        if (IsRepositoryManagerOpen)
        {
            StatusMessage = "请先关闭仓库管理窗口。";
            return;
        }
        if (IsLoading)
        {
            StatusMessage = "资源仍在加载，请稍候。";
            return;
        }
        if (SelectedDefinition is null)
        {
            StatusMessage = "请选择任务类型。";
            return;
        }
        var name = TaskName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            StatusMessage = "任务名称不能为空。";
            return;
        }
        if (RequiresResource && SelectedResource is null)
        {
            StatusMessage = "请先选择要执行的资源。";
            return;
        }
        if (SelectedDefinition.TaskType == "javascript" && _javaScriptSettingsLoadFailed)
        {
            StatusMessage = "脚本设置文件解析失败，请修复脚本配置或选择其他脚本。";
            return;
        }
        // 仓库资源由执行时读取本机仓库确认存在性；传统资源在这里检查磁盘。
        if (SelectedResource is { Resource: null } resource
            && resource.IsDirectory != Directory.Exists(resource.FullPath))
        {
            StatusMessage = "选中的资源已经不存在，请刷新后重新选择。";
            return;
        }
        if (SelectedResource is { Resource: null, IsDirectory: false } fileResource && !File.Exists(fileResource.FullPath))
        {
            StatusMessage = "选中的资源已经不存在，请刷新后重新选择。";
            return;
        }

        try
        {
            // 节点只保存相对能力默认值发生变化的字段，来源预览仍能区分默认值与显式设置。
            var overrides = new JObject();
            foreach (var field in ParameterFields)
            {
                var value = field.BuildValue();
                if (field.ShouldPersist(value))
                    overrides[field.Name] = value;
            }
            if (SelectedDefinition.TaskType == "javascript")
            {
                var scriptSettings = BuildJavaScriptSettings();
                if (scriptSettings.Count > 0)
                    overrides["settings"] = scriptSettings;
            }

            // 参数合并校验和任务树建立由服务完成；服务先校验参数，失败时不会读取资源。
            IsBusy = true;
            StatusMessage = "正在创建任务…";
            var task = await _creationService.BuildAsync(new PuloniaTaskCreationRequest
                {
                    Name = name,
                    Definition = SelectedDefinition,
                    Resource = SelectedResource,
                    Overrides = overrides,
                    DirectoryImportMode = SelectedDirectoryImportMode?.Mode ?? PuloniaTaskDirectoryImportMode.Reference,
                    IncludeSubdirectories = IncludeSubdirectories
                });
            if (_isClosed) return;
            // 设置定义只是内存对象，不依赖随弹窗释放的预览目录；任务计划据此在添加后弹出脚本设置窗口。
            var isJavaScript = SelectedDefinition.TaskType == "javascript";
            Result = new PuloniaTaskCreationResult(task, isJavaScript ? _currentPreview?.JavaScriptSettingItems : null,
                isJavaScript && _currentPreview?.HasSettingsHtml == true);
            StatusMessage = string.Empty;
            IsBusy = false;
            RequestClose?.Invoke(this, true);
        }
        catch (Exception ex) when (ex is FormatException or PuloniaTaskValidationException or IOException
                                   or UnauthorizedAccessException or InvalidOperationException or ArgumentException
                                   or LibGit2Sharp.LibGit2SharpException or System.Text.Json.JsonException or Newtonsoft.Json.JsonException)
        {
            StatusMessage = ex.Message;
            IsBusy = false;
        }
    }

    /// <summary>
    /// 取消创建，不产生任何任务树变更。
    /// </summary>
    [RelayCommand]
    private void Cancel()
    {
        // 关闭弹窗后不再继续读取、刷新预览或执行尚未完成的搜索。
        Close();
        RequestClose?.Invoke(this, false);
    }

    /// <summary>
    /// 使用推荐名称，但不覆盖用户已经输入的自定义名称。
    /// </summary>
    private void SetSuggestedName(string suggestedName)
    {
        if (_isTaskNameCustomized || string.IsNullOrWhiteSpace(suggestedName))
            return;
        _isSettingSuggestedName = true;
        try
        {
            TaskName = suggestedName;
        }
        finally
        {
            _isSettingSuggestedName = false;
        }
    }

    /// <summary>
    /// 使用缓存索引完成不区分大小写的名称和路径过滤；重新读取索引后也会调用。
    /// </summary>
    protected virtual void ApplyResourceFilter()
    {
        var keyword = SearchText.Trim();
        if (IsPathingResourceSelector)
        {
            var selectedRelativePath = SelectedResource?.RelativePath;
            FilteredResources = [];
            _resourceTreeRoots = BuildPathingResourceTree(keyword);
            var selectedNode = FindTreeNode(_resourceTreeRoots, selectedRelativePath);
            // 恢复的选中项可能位于折叠的目录中（例如清空搜索后），展开其上级，让它在列表中可见并保持选中
            for (var parent = selectedNode?.Parent; parent is not null; parent = parent.Parent)
                parent.IsExpanded = true;
            // 先换列表再恢复选中：列表控件只能选中已在列表中的节点
            VisibleResourceNodes = new ObservableCollection<PuloniaTaskResourceTreeNodeViewModel>(
                FlattenVisibleNodes(_resourceTreeRoots));
            SelectedResourceTreeNode = selectedNode;
            if (selectedNode is null)
                SelectedResource = null;
            ResourceTreeKeyword = keyword;
            return;
        }

        SelectedResourceTreeNode = null;
        _resourceTreeRoots = [];
        VisibleResourceNodes = [];
        var matches = string.IsNullOrWhiteSpace(keyword)
            ? _allResources
            : _allResources.Where(resource => resource.SearchText.Contains(keyword,
                StringComparison.OrdinalIgnoreCase)).ToList();
        FilteredResources = new ObservableCollection<PuloniaTaskResourceDescriptor>(matches);
        SelectedResource = FilteredResources.FirstOrDefault();
    }

    /// <summary>
    /// 资源搜索输入短暂停顿后再过滤缓存，并丢弃已经过时的查询。
    /// </summary>
    private async Task ApplyResourceFilterDebouncedAsync(CancellationTokenSource cancellationTokenSource)
    {
        try
        {
            await Task.Delay(180, cancellationTokenSource.Token);
            ApplyResourceFilter();
        }
        catch (OperationCanceledException)
        {
            // 连续输入会主动替换旧查询，这是预期控制流。
        }
        finally
        {
            if (ReferenceEquals(_filterCancellationTokenSource, cancellationTokenSource))
                _filterCancellationTokenSource = null;
            cancellationTokenSource.Dispose();
        }
    }

    /// <summary>
    /// 加载当前选择的轻量详情；JS 只读取清单、设置定义和 README 路径。
    /// </summary>
    private async Task LoadResourcePreviewAsync(PuloniaTaskResourceDescriptor resource, int generation,
        CancellationTokenSource cancellationTokenSource)
    {
        IsResourceDetailsLoading = true;
        ResourcePreview = "正在读取资源详情…";
        var taskType = SelectedDefinition?.TaskType;
        try
        {
            var preview = await PuloniaTaskResourcePreviewLoader.LoadAsync(resource, taskType,
                cancellationTokenSource.Token, _resourceCatalog.Repositories);
            if (generation != _previewGeneration)
            {
                // 已切换选择或关闭弹窗，这份预览不会显示，立即删除其预览目录。
                preview.Dispose();
                return;
            }
            ReleasePreview();
            _currentPreview = preview;
            ResourcePreview = preview.Text;
            ReadmeFilePath = preview.MarkdownFilePath;
            // 声明了 HTML 设置页时不显示基础表单，点击“添加任务”后打开设置页面
            if (!preview.HasSettingsHtml)
            {
                foreach (var item in preview.JavaScriptSettingItems)
                    JavaScriptSettingFields.Add(new PuloniaJsScriptSettingFieldViewModel(item));
            }
            JavaScriptSettingsMessage = preview.JavaScriptSettingsError
                                        ?? (preview.HasSettingsHtml
                                            ? "此脚本提供设置页面，点击“添加任务”后会打开。"
                                            : JavaScriptSettingFields.Count == 0
                                                ? "此脚本未提供自定义设置。"
                                                : string.Empty);
            _javaScriptSettingsLoadFailed = !string.IsNullOrWhiteSpace(preview.JavaScriptSettingsError);
            OnPropertyChanged(nameof(HasParameters));
            OnPropertyChanged(nameof(HasJavaScriptSettings));
            OnPropertyChanged(nameof(RunSettingsHint));
            if (!string.IsNullOrWhiteSpace(preview.SuggestedName))
                SetSuggestedName(preview.SuggestedName);
        }
        catch (OperationCanceledException) when (cancellationTokenSource.IsCancellationRequested)
        {
            // 切换选择或关闭弹窗属于预期取消，不显示资源读取失败。
        }
        catch (Exception ex)
        {
            if (generation == _previewGeneration)
            {
                ResourcePreview = "无法读取资源详情：" + ex.Message;
                JavaScriptSettingsMessage = IsJavaScriptTask ? "无法读取脚本设置。" : string.Empty;
                _javaScriptSettingsLoadFailed = IsJavaScriptTask;
            }
        }
        finally
        {
            if (generation == _previewGeneration)
                IsResourceDetailsLoading = false;
            if (ReferenceEquals(_previewCancellationTokenSource, cancellationTokenSource))
                _previewCancellationTokenSource = null;
            cancellationTokenSource.Dispose();
        }
    }

    /// <summary>
    /// 将脚本专用表单汇总为执行器读取的 settings JSON 对象。
    /// </summary>
    private JObject BuildJavaScriptSettings()
    {
        var settings = new JObject();
        foreach (var field in JavaScriptSettingFields)
        {
            if (!field.IsSupported)
                throw new FormatException($"脚本设置“{field.Label}”使用了不支持的类型：{field.Type}。");
            var value = field.BuildValue();
            if (value is not null)
                settings[field.Name] = value;
        }
        return settings;
    }

    /// <summary>
    /// 切换目录的展开状态：点击展开箭头或双击目录时使用；路线文件没有子项，不处理。
    /// </summary>
    [RelayCommand]
    private void ToggleResourceNode(PuloniaTaskResourceTreeNodeViewModel? node)
    {
        if (node is not null)
            SetResourceNodeExpanded(node, !node.IsExpanded);
    }

    /// <summary>
    /// 展开目录：在列表中按方向键右时使用。
    /// </summary>
    [RelayCommand]
    private void ExpandResourceNode(PuloniaTaskResourceTreeNodeViewModel? node)
    {
        if (node is not null)
            SetResourceNodeExpanded(node, true);
    }

    /// <summary>
    /// 折叠目录：在列表中按方向键左时使用。
    /// 暂不像 TreeView 那样在文件上按左键跳到上级目录：列表的键盘焦点不会跟随选中项移动，跳转后上下键会从原位置继续。
    /// </summary>
    [RelayCommand]
    private void CollapseResourceNode(PuloniaTaskResourceTreeNodeViewModel? node)
    {
        if (node is not null)
            SetResourceNodeExpanded(node, false);
    }

    /// <summary>
    /// 修改目录的展开状态，只在列表中插入或移除它下面的可见行，其余行和滚动位置保持不变。
    /// </summary>
    private void SetResourceNodeExpanded(PuloniaTaskResourceTreeNodeViewModel node, bool isExpanded)
    {
        if (!node.HasChildren || node.IsExpanded == isExpanded)
            return;
        var index = VisibleResourceNodes.IndexOf(node);
        if (isExpanded)
        {
            node.IsExpanded = true;
            if (index < 0)
                return;
            // 子目录保留各自的展开状态，重新展开时恢复原来的层级
            var rows = new List<PuloniaTaskResourceTreeNodeViewModel>();
            AppendVisibleDescendants(node, rows);
            for (var i = 0; i < rows.Count; i++)
                VisibleResourceNodes.Insert(index + 1 + i, rows[i]);
            return;
        }

        // 1. 选中项在被折叠的目录中时改为选中该目录，与原目录树一致，避免选中项从列表中消失
        if (IsDescendantOf(SelectedResourceTreeNode, node))
            SelectedResourceTreeNode = node;
        node.IsExpanded = false;
        if (index < 0)
            return;
        // 2. 紧随其后、层级更深的连续行就是它的可见后代，从后往前移除
        var end = index + 1;
        while (end < VisibleResourceNodes.Count && VisibleResourceNodes[end].Depth > node.Depth)
            end++;
        for (var i = end - 1; i > index; i--)
            VisibleResourceNodes.RemoveAt(i);
    }

    /// <summary>
    /// 判断节点是否位于指定目录之下。
    /// </summary>
    private static bool IsDescendantOf(PuloniaTaskResourceTreeNodeViewModel? node, PuloniaTaskResourceTreeNodeViewModel ancestor)
    {
        for (var parent = node?.Parent; parent is not null; parent = parent.Parent)
        {
            if (ReferenceEquals(parent, ancestor))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 按展开状态把目录树平铺为列表中的可见行，顺序与目录树自上而下一致。
    /// </summary>
    private static List<PuloniaTaskResourceTreeNodeViewModel> FlattenVisibleNodes(
        IEnumerable<PuloniaTaskResourceTreeNodeViewModel> roots)
    {
        var rows = new List<PuloniaTaskResourceTreeNodeViewModel>();
        foreach (var root in roots)
        {
            rows.Add(root);
            AppendVisibleDescendants(root, rows);
        }
        return rows;
    }

    /// <summary>
    /// 追加展开节点下当前可见的后代；折叠的节点不追加其子项。
    /// </summary>
    private static void AppendVisibleDescendants(PuloniaTaskResourceTreeNodeViewModel node,
        List<PuloniaTaskResourceTreeNodeViewModel> rows)
    {
        if (!node.IsExpanded)
            return;
        foreach (var child in node.Children)
        {
            rows.Add(child);
            AppendVisibleDescendants(child, rows);
        }
    }

    /// <summary>
    /// 从轻量资源索引建立地图追踪目录树，并在搜索时保留命中项的祖先链。
    /// </summary>
    private IReadOnlyList<PuloniaTaskResourceTreeNodeViewModel> BuildPathingResourceTree(string keyword)
    {
        var childrenByParent = new Dictionary<string, List<PuloniaTaskResourceDescriptor>>(
            StringComparer.OrdinalIgnoreCase);
        var roots = new List<PuloniaTaskResourceDescriptor>();
        foreach (var resource in _allResources)
        {
            if (resource.IsRootDirectory)
            {
                roots.Add(resource);
                continue;
            }

            var normalizedPath = NormalizeRelativePath(resource.RelativePath);
            var separatorIndex = normalizedPath.LastIndexOf('/');
            var parentPath = separatorIndex < 0 ? "." : normalizedPath[..separatorIndex];
            if (!childrenByParent.TryGetValue(parentPath, out var children))
            {
                children = [];
                childrenByParent[parentPath] = children;
            }
            children.Add(resource);
        }

        var result = new List<PuloniaTaskResourceTreeNodeViewModel>();
        foreach (var root in roots)
        {
            var node = BuildFilteredTreeNode(root, null, childrenByParent, keyword, includeCompleteSubtree: false);
            if (node is not null)
                result.Add(node);
        }
        return result;
    }

    /// <summary>
    /// 递归建立一个筛选后的树节点；目录自身命中时展示其完整子树。
    /// </summary>
    private static PuloniaTaskResourceTreeNodeViewModel? BuildFilteredTreeNode(
        PuloniaTaskResourceDescriptor resource, PuloniaTaskResourceTreeNodeViewModel? parent,
        IReadOnlyDictionary<string, List<PuloniaTaskResourceDescriptor>> childrenByParent,
        string keyword, bool includeCompleteSubtree)
    {
        var currentMatches = string.IsNullOrWhiteSpace(keyword)
                             || resource.SearchText.Contains(keyword, StringComparison.OrdinalIgnoreCase);
        var includeAllChildren = includeCompleteSubtree || currentMatches;
        // 先建立当前节点，子节点才能记录上一级；没有命中的分支随后整体丢弃。
        // 搜索时展开全部命中目录，否则只展开仓库根目录。
        var node = new PuloniaTaskResourceTreeNodeViewModel(resource, parent,
            resource.IsRootDirectory || !string.IsNullOrWhiteSpace(keyword));
        var relativePath = NormalizeRelativePath(resource.RelativePath);
        if (childrenByParent.TryGetValue(relativePath, out var children))
        {
            foreach (var child in children.OrderByDescending(item => item.IsDirectory)
                         .ThenBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase))
            {
                var childNode = BuildFilteredTreeNode(child, node, childrenByParent, keyword, includeAllChildren);
                if (childNode is not null)
                    node.Children.Add(childNode);
            }
        }

        if (!includeCompleteSubtree && !currentMatches && node.Children.Count == 0)
            return null;
        return node;
    }

    /// <summary>
    /// 在当前筛选树中按相对路径恢复选择。
    /// </summary>
    private static PuloniaTaskResourceTreeNodeViewModel? FindTreeNode(
        IEnumerable<PuloniaTaskResourceTreeNodeViewModel> nodes, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return null;
        foreach (var node in nodes)
        {
            if (string.Equals(node.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase))
                return node;
            var child = FindTreeNode(node.Children, relativePath);
            if (child is not null)
                return child;
        }
        return null;
    }

    /// <summary>
    /// 将资源相对路径统一为树索引使用的正斜杠形式。
    /// </summary>
    private static string NormalizeRelativePath(string path)
    {
        if (path == ".")
            return path;
        return path.Replace('\\', '/').Trim('/');
    }
}
