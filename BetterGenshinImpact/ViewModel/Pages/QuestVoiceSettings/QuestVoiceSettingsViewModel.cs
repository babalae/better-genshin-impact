using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.QuestVoice;
using BetterGenshinImpact.GameTask.QuestVoice.Features.Routing;
using BetterGenshinImpact.GameTask.QuestVoice.Features.TTS;
using BetterGenshinImpact.Service;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace BetterGenshinImpact.ViewModel.Pages.QuestVoiceSettings;

/// <summary>
/// 自动配音设置窗口的宿主模型：左侧导航的 6 个页面共用同一实例。
/// 应用级单例：关闭窗口后保留未保存的角色目录草稿，退出守卫也通过它排空草稿；不拥有配音生命周期。
/// </summary>
public partial class QuestVoiceSettingsViewModel : ObservableObject
{
    /// <summary>应用级配音服务，提供状态、校验和试听。</summary>
    private readonly QuestVoiceService _service;
    /// <summary>WPF 调度器只异步投递，避免与核心同步通知互锁。</summary>
    private readonly Dispatcher _dispatcher;
    /// <summary>合并高频采样状态，UI 最多一个待处理通知。</summary>
    private int _updateQueued;

    /// <summary>统一持久化配置，由 AllConfig 自动保存。</summary>
    public QuestVoiceConfig Config { get; }
    /// <summary>不可变状态快照，绑定全部使用 OneWay。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfigEditable))]
    private QuestVoiceStatus _status;
    /// <summary>最近一次操作失败的说明，显示在窗口底部。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommandError))]
    private string _commandError = "";
    /// <summary>当前导航页面的序号，与左侧导航列表一致。</summary>
    [ObservableProperty] private int _selectedPageIndex;
    /// <summary>正在执行配置检查。</summary>
    [ObservableProperty] private bool _isValidating;

    /// <summary>试听或停止排空期间暂时冻结受保护的编辑；设置窗口打开时配音已暂停。</summary>
    public bool IsConfigEditable => !Status.IsRunning && !Status.IsBusy;
    /// <summary>是否存在需要显示的错误。</summary>
    public bool HasCommandError => !string.IsNullOrWhiteSpace(CommandError);

    /// <summary>4 个引擎，GPT-SoVITS 在前。</summary>
    public IReadOnlyList<EngineSettingsViewModel> Engines { get; }
    /// <summary>“语音引擎”页正在查看的引擎，与默认引擎无关。</summary>
    [ObservableProperty] private EngineSettingsViewModel? _selectedEngine;
    /// <summary>角色目录（声线与角色）草稿编辑器。</summary>
    public QuestVoiceCatalogViewModel Catalog { get; }
    /// <summary>当前剧情、剧情原文和预合成。</summary>
    public StoryWorkspaceViewModel Story { get; }

    /// <summary>默认引擎；没有分配声线的角色使用它的默认声音。</summary>
    public EngineSettingsViewModel? DefaultEngine
    {
        get => Engines.FirstOrDefault(x => x.ProviderId == Config.ProviderId);
        set { if (value is not null) Config.ProviderId = value.ProviderId; }
    }

    /// <summary>旅行者：0 空，1 荧；映射到 FemaleTraveler。</summary>
    public int TravelerChoiceIndex
    {
        get => Config.FemaleTraveler ? 1 : 0;
        set { if (value is 0 or 1) Config.FemaleTraveler = value == 1; }
    }

    /// <summary>构造注入；子模型由本模型创建并共享配置与服务。</summary>
    public QuestVoiceSettingsViewModel(AllConfig config, QuestVoiceService service, QuestVoiceSessionFactory factory,
        RoutingCatalogStore store)
    {
        Config = config.QuestVoiceConfig;
        _service = service;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _status = service.Status;
        service.Changed += OnServiceChanged;
        // 旧配置可能仍选中已移除的引擎；打开设置时持久化为安全默认值。
        if (!TtsProviderRegistry.IsRegistered(Config.ProviderId)) Config.ProviderId = "gpt-sovits";
        Engines = TtsProviderRegistry.Providers.Select(x => new EngineSettingsViewModel(x.Id, this, factory, service)).ToArray();
        Catalog = new QuestVoiceCatalogViewModel(this, factory, service, store);
        Story = new StoryWorkspaceViewModel(factory, Config, service, Catalog);
        Config.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(QuestVoiceConfig.ProviderId)) RefreshDefaultEngine();
            if (e.PropertyName == nameof(QuestVoiceConfig.FemaleTraveler)) OnPropertyChanged(nameof(TravelerChoiceIndex));
        };
        RefreshDefaultEngine();
        SelectedEngine = DefaultEngine ?? Engines[0];
    }

    /// <summary>读取最新快照而不是排队时的旧快照，避免多线程事件倒序覆盖。</summary>
    private void OnServiceChanged(QuestVoiceStatus value)
    {
        if (_dispatcher.HasShutdownStarted || Interlocked.Exchange(ref _updateQueued, 1) != 0) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            Interlocked.Exchange(ref _updateQueued, 0);
            Status = _service.Status;
        }));
    }

    /// <summary>按引擎标识取设置模型，供“声线”页读取该引擎的声音列表。</summary>
    public EngineSettingsViewModel? EngineFor(string? providerId) => Engines.FirstOrDefault(x => x.ProviderId == providerId);

    /// <summary>默认引擎变化时同步列表中的“默认”标记。</summary>
    private void RefreshDefaultEngine()
    {
        foreach (var engine in Engines) engine.IsDefault = engine.ProviderId == Config.ProviderId;
        OnPropertyChanged(nameof(DefaultEngine));
    }

    /// <summary>切换到指定页面；卡片和页面间的快捷入口使用。</summary>
    [RelayCommand]
    public void Navigate(QuestVoiceSettingsPage page) => SelectedPageIndex = (int)page;

    /// <summary>从剧情页跳到角色页，并只显示当前剧情出场的角色。</summary>
    [RelayCommand]
    private void ShowStoryRoles()
    {
        Catalog.RoleFilter = QuestVoiceCatalogViewModel.RoleFilterCurrentStory;
        Navigate(QuestVoiceSettingsPage.Roles);
    }

    /// <summary>先保存角色目录草稿，再执行与启动时相同的配置检查，结果显示在“常规”页。</summary>
    [RelayCommand]
    private async Task ValidateAsync(CancellationToken token)
    {
        IsValidating = true;
        CommandError = "";
        try
        {
            await FlushSettingsAsync();
            await _service.ValidateAsync(token);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { CommandError = exception.Message; }
        finally { IsValidating = false; }
    }

    /// <summary>选择角色目录 JSON 文件。</summary>
    [RelayCommand]
    private void BrowseRoutingCatalog()
    {
        if (PickFile("选择角色目录 JSON 文件", "JSON 配置文件 (*.json)|*.json|所有文件 (*.*)|*.*", Config.RoutingCatalogPath, useRelativeIfUnderStartup: true) is { } selected)
        {
            Config.RoutingCatalogPath = selected;
        }
    }

    /// <summary>关闭窗口和退出前排空角色目录草稿；未加载过目录时直接成功。</summary>
    public Task<bool> FlushSettingsAsync() => Catalog.FlushAutoSaveAsync();

    /// <summary>打开文件选择对话框；支持程序目录内路径规范化。</summary>
    internal static string? PickFile(string title, string filter, string? currentPath, bool useRelativeIfUnderStartup)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = filter,
            Multiselect = false
        };
        try
        {
            if (!string.IsNullOrWhiteSpace(currentPath))
            {
                var full = Path.GetFullPath(currentPath, Global.StartUpPath);
                var directory = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                {
                    dialog.InitialDirectory = directory;
                }
            }
        }
        catch
        {
            // 忽略无效初始路径，使用系统默认目录打开对话框。
        }

        if (dialog.ShowDialog() != true) return null;
        if (useRelativeIfUnderStartup)
        {
            try
            {
                var startup = Path.GetFullPath(Global.StartUpPath);
                var chosen = Path.GetFullPath(dialog.FileName);
                if (chosen.StartsWith(startup, StringComparison.OrdinalIgnoreCase))
                {
                    return Path.GetRelativePath(startup, chosen).Replace('\\', '/');
                }
            }
            catch
            {
                // 转换相对路径失败时直接保留完整路径。
            }
        }
        return dialog.FileName;
    }
}
