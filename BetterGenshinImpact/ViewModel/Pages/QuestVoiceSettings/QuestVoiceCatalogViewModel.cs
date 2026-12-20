using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.QuestVoice;
using BetterGenshinImpact.GameTask.QuestVoice.Core.Routing;
using BetterGenshinImpact.GameTask.QuestVoice.Features.Routing;
using BetterGenshinImpact.GameTask.QuestVoice.Features.TTS;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace BetterGenshinImpact.ViewModel.Pages.QuestVoiceSettings;

/// <summary>
/// 角色目录（routing.json）的草稿编辑器，“声线”和“角色”两页共用：
/// 修改先进入草稿，校验通过后自动保存；不直接改动正在运行的会话。
/// 本文件负责加载、文件操作、特殊角色和草稿与目录的互相转换；
/// 声线见 .Voices.cs，角色见 .Roles.cs，自动保存见 .AutoSave.cs。
/// </summary>
public partial class QuestVoiceCatalogViewModel : ObservableObject
{
    /// <summary>设置窗口宿主，提供配置、运行状态和错误显示。</summary>
    private readonly QuestVoiceSettingsViewModel _owner;
    /// <summary>解析目录路径和引擎设置。</summary>
    private readonly QuestVoiceSessionFactory _factory;
    /// <summary>试听入口。</summary>
    private readonly QuestVoiceService _service;
    /// <summary>负责严格校验、乐观锁和备份的存储边界。</summary>
    private readonly RoutingCatalogStore _store;
    /// <summary>真正加载的目标，防止修改路径后将旧草稿误写新文件。</summary>
    private string? _loadedPath;
    /// <summary>加载时摘要，保存时拒绝覆盖外部更新。</summary>
    private string? _expectedSha256;
    /// <summary>填充草稿时抑制修改标记和旅行者自动补齐。</summary>
    private bool _loading;

    /// <summary>是否已经加载或明确新建了目录。</summary>
    [ObservableProperty] private bool _isLoaded;
    /// <summary>编辑器自身文件操作期间也禁止写入。</summary>
    [ObservableProperty] private bool _isWorking;
    /// <summary>是否存在尚未保存的修改。</summary>
    [ObservableProperty] private bool _hasChanges;
    /// <summary>编辑器最近操作的结果。</summary>
    [ObservableProperty] private string _editStatus = "";
    /// <summary>旅行者的其他称呼，一行一项；第一项与“常规”页的昵称同步。</summary>
    [ObservableProperty] private string _playerNames = "";
    /// <summary>旅行者角色引用，空表示未指定。</summary>
    [ObservableProperty] private string _travelerId = "";
    /// <summary>“其他角色”声线引用：没有专属声线的角色使用它。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedFallbackVoiceId))]
    private string _fallbackVoiceId = "";
    /// <summary>旁白声线引用。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedNarratorVoiceId))]
    private string _narratorVoiceId = "";
    /// <summary>角色引用的声线不存在时的处理方式。</summary>
    [ObservableProperty] private MissingVoicePolicy _missingVoicePolicy;

    /// <summary>全部角色草稿，不随搜索过滤丢失。</summary>
    public ObservableCollection<SpeakerItem> Speakers { get; } = [];
    /// <summary>全部声线草稿，可被多个角色共享。</summary>
    public ObservableCollection<VoiceProfileItem> Profiles { get; } = [];
    /// <summary>找不到声线时的处理方式。</summary>
    public IReadOnlyList<KeyValuePair<MissingVoicePolicy, string>> MissingPolicyChoices { get; } =
        [new(MissingVoicePolicy.Fallback, "改用“其他角色”的声线"), new(MissingVoicePolicy.Fail, "不朗读并提示错误")];
    /// <summary>运行、试听和编辑器文件操作期间冻结写入。</summary>
    public bool IsEditingAllowed => _owner.IsConfigEditable && !IsWorking;
    /// <summary>有实际草稿才允许编辑内容。</summary>
    public bool CanEditDraft => IsEditingAllowed && IsLoaded;
    /// <summary>窗口底部显示的保存状态。</summary>
    public string SaveSummary => !IsLoaded ? (SaveStatus == "尚未加载" ? "" : SaveStatus) : HasChanges ? SaveStatus : "角色与声线已保存";

    /// <summary>“其他角色”下拉的暂时空选择不能覆盖已有草稿。</summary>
    public string? SelectedFallbackVoiceId { get => FallbackVoiceId; set { if (CanEditDraft && value is not null) FallbackVoiceId = value; } }
    /// <summary>旁白下拉的暂时空选择不能覆盖已有草稿。</summary>
    public string? SelectedNarratorVoiceId { get => NarratorVoiceId; set { if (CanEditDraft && value is not null) NarratorVoiceId = value; } }

    /// <summary>绑定宿主状态，不创建或销毁生产服务；目录在首次打开设置窗口时才加载。</summary>
    public QuestVoiceCatalogViewModel(QuestVoiceSettingsViewModel owner, QuestVoiceSessionFactory factory,
        QuestVoiceService service, RoutingCatalogStore store)
    {
        _owner = owner; _factory = factory; _service = service; _store = store;
        owner.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(QuestVoiceSettingsViewModel.IsConfigEditable)) RefreshAvailability();
        };
        owner.Config.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(QuestVoiceConfig.TravelerNickname))
            {
                if (!_loading && IsLoaded && IsEditingAllowed) SynchronizeTravelerNickname();
                return;
            }
            // 跟随引擎实例的 GPT 声线需要刷新本机资源检查。
            if (e.PropertyName is nameof(QuestVoiceConfig.Engines) or nameof(QuestVoiceConfig.ProviderId)) NotifyVoiceChoices();
        };
        _factory.Engine("gpt-sovits").PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(QuestVoiceEngineConfig.UseRemote)) NotifyVoiceChoices();
        };
        InitializeAutoSave();
    }

    /// <summary>本模型字段改变时维护草稿状态。</summary>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_loading && IsLoaded && e.PropertyName is nameof(PlayerNames) or nameof(TravelerId)
            or nameof(FallbackVoiceId) or nameof(NarratorVoiceId) or nameof(MissingVoicePolicy)) MarkDraftChanged();
        if (e.PropertyName is nameof(IsWorking) or nameof(IsLoaded)) RefreshAvailability();
        if (e.PropertyName is nameof(HasChanges) or nameof(SaveStatus) or nameof(IsLoaded)) OnPropertyChanged(nameof(SaveSummary));
        if (e.PropertyName == nameof(TravelerId))
        {
            RefreshSpeakerFilter();
            OnPropertyChanged(nameof(TravelerVoiceId));
        }
    }

    /// <summary>同步所有命令以及内容冻结状态。</summary>
    private void RefreshAvailability()
    {
        OnPropertyChanged(nameof(IsEditingAllowed)); OnPropertyChanged(nameof(CanEditDraft));
        DiscardAndReloadCommand.NotifyCanExecuteChanged(); NewCatalogCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged(); ExportCommand.NotifyCanExecuteChanged();
        AddSpeakerCommand.NotifyCanExecuteChanged(); DeleteSpeakerCommand.NotifyCanExecuteChanged();
        AddProfileCommand.NotifyCanExecuteChanged(); DeleteProfileCommand.NotifyCanExecuteChanged();
        PreviewProfileCommand.NotifyCanExecuteChanged(); AutoBindStoryVoicesCommand.NotifyCanExecuteChanged();
    }

    /// <summary>所有写命令都在执行入口再次检查冻结状态。</summary>
    private void RequireEditable(bool requireDraft = true)
    {
        if (!_owner.IsConfigEditable || _service.Status.IsRunning || _service.Status.IsBusy || IsWorking)
            throw new InvalidOperationException("正在试听或停止配音，请稍后再编辑。");
        if (requireDraft && !IsLoaded) throw new InvalidOperationException("角色目录尚未加载，请在「高级」页重新加载或新建。");
    }

    /// <summary>将错误同时显示在编辑器和窗口底部。</summary>
    private void Report(Exception exception) { EditStatus = exception.Message; _owner.CommandError = exception.Message; }

    /// <summary>统一执行编辑命令，将异常转为可见提示。</summary>
    private void Edit(Action action)
    {
        try { RequireEditable(); _owner.CommandError = ""; action(); } catch (Exception exception) { Report(exception); }
    }

    /// <summary>文件操作期间冻结编辑并保证异常不会离开异步命令。</summary>
    private async Task FileOperation(Func<Task> action)
    {
        var started = false;
        try
        {
            RequireEditable(false); _owner.CommandError = ""; IsWorking = true; started = true;
            await _saveGate.WaitAsync();
            try { await action(); } finally { _saveGate.Release(); }
        }
        catch (OperationCanceledException) { EditStatus = "操作已取消，草稿保留。"; }
        catch (Exception exception) { Report(exception); }
        finally { if (started) IsWorking = false; }
    }

    /// <summary>不隐式丢弃未保存内容。</summary>
    private void RequireCleanDraft()
    {
        if (HasChanges) throw new InvalidOperationException("有尚未保存的修改。请先修正输入，或点击“放弃修改并重新加载”。");
    }

    /// <summary>破坏性操作使用主题确认框；无窗口的组件测试不弹出界面。</summary>
    private static bool ConfirmChange(string message) => Application.Current?.MainWindow is null
        || ThemedMessageBox.Question(message, "确认操作", MessageBoxButton.YesNo, MessageBoxResult.No) == MessageBoxResult.Yes;

    /// <summary>读取当前目录文件，不覆盖已有未保存输入。</summary>
    private Task LoadAsync() => FileOperation(async () =>
    {
        RequireCleanDraft();
        var snapshot = await _store.LoadAsync(_factory.RoutingCatalogPath, serverSidePaths: _factory.RoutingServerSidePaths);
        Apply(snapshot.Catalog); _loadedPath = snapshot.CatalogPath; _expectedSha256 = snapshot.CatalogSha256;
        EditStatus = "已加载：" + snapshot.CatalogPath;
    });

    /// <summary>
    /// 用户明确点击才允许丢弃草稿；读取失败仍保留旧草稿。
    /// 文件已被删除时：默认位置重新部署示例，自定义位置建立空目录草稿，避免旧草稿反复保存失败。
    /// </summary>
    [RelayCommand(CanExecute = nameof(IsEditingAllowed))]
    private Task DiscardAndReloadAsync() => FileOperation(async () =>
    {
        if (HasChanges && !ConfirmChange("确定放弃未保存的修改并重新加载吗？")) return;
        var path = _factory.RoutingCatalogPath;
        if (!_store.Exists(path)) await _factory.EnsureResourcesAsync(default);
        if (!_store.Exists(path))
        {
            Apply(EmptyCatalog()); _loadedPath = path; _expectedSha256 = null; MarkDraftChanged();
            EditStatus = "目录文件不存在，已新建空目录。";
            return;
        }
        var snapshot = await _store.LoadAsync(path, serverSidePaths: _factory.RoutingServerSidePaths);
        Apply(snapshot.Catalog); _loadedPath = snapshot.CatalogPath; _expectedSha256 = snapshot.CatalogSha256;
        EditStatus = "已重新加载。";
        _owner.CommandError = "";
    });

    /// <summary>没有任何角色和声线的版本 2 目录。</summary>
    private static RoutingCatalog EmptyCatalog() => new(2, "genshin", null, Array.Empty<string>(), null, null, MissingVoicePolicy.Fallback,
        Array.Empty<SpeakerDefinition>(), Array.Empty<RoutingVoice>());

    /// <summary>仅允许在目标文件不存在时新建，避免绕过文件乐观锁。</summary>
    [RelayCommand(CanExecute = nameof(IsEditingAllowed))]
    private void NewCatalog()
    {
        try
        {
            RequireEditable(false); RequireCleanDraft();
            var path = _factory.RoutingCatalogPath;
            if (_store.Exists(path)) throw new InvalidOperationException("该路径已有目录文件，请重新加载，不能直接覆盖新建。");
            Apply(EmptyCatalog());
            _loadedPath = path; _expectedSha256 = null; MarkDraftChanged(); EditStatus = "已新建空目录。";
        }
        catch (Exception exception) { Report(exception); }
    }

    /// <summary>从其他文件导入角色与声线；有效内容自动保存到当前目录并保留备份。</summary>
    [RelayCommand(CanExecute = nameof(IsEditingAllowed))]
    private Task ImportAsync() => FileOperation(async () =>
    {
        RequireCleanDraft();
        var dialog = new OpenFileDialog { Title = "导入角色与声线", Filter = "JSON 文件 (*.json)|*.json", Multiselect = false };
        if (dialog.ShowDialog() != true) return;
        var target = _factory.RoutingCatalogPath;
        var targetHash = await _store.ReadSha256Async(target);
        var imported = await _store.LoadAsync(dialog.FileName, serverSidePaths: _factory.RoutingServerSidePaths);
        if (!ConfirmChange("导入后将替换当前全部角色与声线（旧文件保留备份），确定继续吗？")) return;
        Apply(imported.Catalog); _loadedPath = target; _expectedSha256 = targetHash; MarkDraftChanged();
        EditStatus = "已导入，校验通过后自动保存。";
    });

    /// <summary>导出为独立文件，便于分享；不影响当前目录。</summary>
    [RelayCommand(CanExecute = nameof(CanEditDraft))]
    private Task ExportAsync() => FileOperation(async () =>
    {
        var dialog = new SaveFileDialog { Title = "导出角色与声线", Filter = "JSON 文件 (*.json)|*.json", FileName = "routing.export.json", AddExtension = true };
        if (dialog.ShowDialog() != true) return;
        if (string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(_factory.RoutingCatalogPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("导出目标不能是当前目录文件。");
        var hash = await _store.ReadSha256Async(dialog.FileName);
        await _store.SaveAsync(dialog.FileName, BuildCatalog(), hash, serverSidePaths: _factory.RoutingServerSidePaths);
        EditStatus = "已导出。";
    });

    /// <summary>用各自草稿构造 v2 目录，并迁移用户重命名的身份引用。</summary>
    private RoutingCatalog BuildCatalog()
    {
        string? VoiceReference(string value) => Optional(Profiles.FirstOrDefault(x => Same(x.OriginalId, value))?.Id ?? value);
        var traveler = Speakers.FirstOrDefault(x => Same(x.OriginalId, TravelerId))?.Id ?? TravelerId;
        return new(2, "genshin", Optional(traveler), Lines(PlayerNames), VoiceReference(NarratorVoiceId),
            VoiceReference(FallbackVoiceId), MissingVoicePolicy,
            Speakers.Select(x => new SpeakerDefinition(x.Id.Trim(), Lines(x.Names), Lines(x.Aliases), Lines(x.Corrections), VoiceReference(x.VoiceId))),
            Profiles.Select(BuildProfile));
    }

    /// <summary>成功读取后整体替换草稿；文件读取失败前不触碰旧输入。</summary>
    private void Apply(RoutingCatalog catalog)
    {
        var nicknameNeedsSave = false;
        var obsoleteTravelerRows = catalog.Speakers.Count(speaker =>
            IsSafeObsoleteTravelerAutoRow(speaker, catalog.ProtagonistId));
        _loading = true;
        try
        {
            SelectedSpeaker = null; SelectedProfile = null;
            foreach (var item in Speakers) item.PropertyChanged -= OnSpeakerChanged;
            foreach (var item in Profiles) item.PropertyChanged -= OnProfileChanged;
            Speakers.Clear(); Profiles.Clear();
            foreach (var item in catalog.Speakers.Where(speaker =>
                !IsSafeObsoleteTravelerAutoRow(speaker, catalog.ProtagonistId)))
                AddSpeakerItem(new(item));
            foreach (var item in catalog.Voices) AddProfileItem(new(item));
            PlayerNames = string.Join("\n", catalog.PlayerNames); TravelerId = catalog.ProtagonistId ?? "";
            // 旧文件的昵称迁移到“常规”页的唯一入口，已填写的新昵称则优先同步到草稿。
            if (string.IsNullOrWhiteSpace(_owner.Config.TravelerNickname) && catalog.PlayerNames.Count > 0)
                _owner.Config.TravelerNickname = catalog.PlayerNames[0];
            nicknameNeedsSave = SynchronizeTravelerNickname();
            FallbackVoiceId = catalog.FallbackVoiceId ?? ""; NarratorVoiceId = catalog.NarratorVoiceId ?? "";
            MissingVoicePolicy = catalog.MissingVoicePolicy; IsLoaded = true; HasChanges = false;
            SelectedProfile = Profiles.FirstOrDefault();
            NotifyLists();
        }
        finally { _loading = false; }
        if (nicknameNeedsSave || obsoleteTravelerRows > 0) MarkDraftChanged();
    }

    /// <summary>昵称变化时只替换 PlayerNames 的第一项，保留目录里原有的其他称呼。</summary>
    private bool SynchronizeTravelerNickname()
    {
        var name = _owner.Config.TravelerNickname?.Trim() ?? "";
        var saved = Lines(PlayerNames);
        var extras = saved.Skip(1).Where(alias => !Same(alias, name)).ToArray();
        var updated = string.Join("\n", (name.Length > 0 ? new[] { name } : Array.Empty<string>()).Concat(extras));
        if (PlayerNames == updated) return false;
        PlayerNames = updated;
        return true;
    }

    /// <summary>通知所有计算列表，避免另建一份会丢编辑的集合。</summary>
    private void NotifyLists() { NotifyVoiceChoices(); NotifyStorySpeakersChanged(); }
    /// <summary>新行使用不会冲突的短身份。</summary>
    private static string UniqueId(string prefix, IEnumerable<string> existing)
    {
        var ids = existing.ToHashSet(StringComparer.OrdinalIgnoreCase); var index = 1;
        while (ids.Contains(prefix + index)) index++;
        return prefix + index;
    }
    /// <summary>集合采用一行一项，保留名称内部标点。</summary>
    private static string[] Lines(string value) => value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    /// <summary>可选引用将空白归一为空值。</summary>
    private static string? Optional(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    /// <summary>引用比较与目录校验使用相同的不区分大小写和边缘空白规则。</summary>
    private static bool Same(string? left, string? right) => string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);
}
