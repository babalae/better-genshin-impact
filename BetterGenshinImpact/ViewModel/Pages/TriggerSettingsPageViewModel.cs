using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoPick;
using BetterGenshinImpact.GameTask.AutoSkip.Assets;
using BetterGenshinImpact.GameTask.AutoSkip.Audio;
using BetterGenshinImpact.GameTask.AutoSkip.Model;
using BetterGenshinImpact.GameTask.AutoSkip;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.View.Pages;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using BetterGenshinImpact.ViewModel.Message;
using System.Linq;
using System.Windows;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.MapMask;
using BetterGenshinImpact.GameTask.MapMask.Track;
using Microsoft.Win32;
using BetterGenshinImpact.GameTask.SkillCd;
using Microsoft.Extensions.Logging;
using Wpf.Ui;
using Wpf.Ui.Violeta.Controls;
using System.Threading.Tasks;
using Windows.System;

namespace BetterGenshinImpact.ViewModel.Pages;

public partial class TriggerSettingsPageViewModel : ViewModel
{
    [ObservableProperty] private string[] _clickChatOptionNames = [.. SettingChoices.ClickChatOptions];

    [ObservableProperty] private string[] _selectChatOptionTypeNames = [SelectChatOptionTypes.UseMouse, SelectChatOptionTypes.UseInteractionKey];

    [ObservableProperty] private bool _isBlacklistAutoPickMode;

    [ObservableProperty] private bool _isWhitelistAutoPickMode;

    [ObservableProperty] private List<string> _pickButtonNames;

    [ObservableProperty] private Dictionary<string, string> _pictureInPictureSourceTypeDict =
        new(SettingChoices.PictureInPictureSourceTypes);
    
    [ObservableProperty] private string[] _synopsisPerformanceModels = [.. SettingChoices.SynopsisPerformances];
    
    [ObservableProperty] private Dictionary<string, string> _synopsisStyleDict =
        new(SettingChoices.SynopsisStyles);

    public AllConfig Config { get; set; }

    public DialogueOptionVoiceDiagnosticState VoiceDiagnosticState { get; }

    private readonly INavigationService _navigationService;

    /// <summary>
    /// 神瞳与宝箱的拾取记录，用于导入和导出
    /// </summary>
    private readonly MapPickupService _mapPickups;

    [ObservableProperty] private List<string> _hangoutCharacters;

    [ObservableProperty] private List<string> _hangoutEndings = [];

    [ObservableProperty] private string? _hangoutCharacter;

    /// <summary>自动配音卡片的模型：开关、运行状态与设置入口。</summary>
    public QuestVoiceCardViewModel QuestVoice { get; }

    public TriggerSettingsPageViewModel(
        IConfigService configService,
        INavigationService navigationService,
        DialogueOptionVoiceDiagnosticState voiceDiagnosticState,
        QuestVoiceCardViewModel questVoice,
        MapPickupService mapPickups)
    {
        Config = configService.Get();
        QuestVoice = questVoice;
        _mapPickups = mapPickups;
        VoiceDiagnosticState = voiceDiagnosticState;
        _navigationService = navigationService;
        _hangoutCharacters = HangoutConfig.Instance.HangoutCharacters;
        _hangoutCharacter = Config.AutoSkipConfig.AutoHangoutCharacterChoose;
        UpdateHangoutEndings();
        UpdateAutoPickModeVisibility();

        _pickButtonNames = CreatePickButtonNames();
        Config.AccountChanged += _ => LoadAccountSettings();
    }

    /// <summary>切换账号后重新读取不能直接绑定到设置的部分。</summary>
    private void LoadAccountSettings()
    {
        HangoutCharacter = Config.AutoSkipConfig.AutoHangoutCharacterChoose;
        UpdateHangoutEndings();
        UpdateAutoPickModeVisibility();
        PickButtonNames = CreatePickButtonNames();
        // 候选内容更新之后再让下拉框读取一次选中的值
        OnPropertyChanged(nameof(Config));
    }

    /// <summary>可以选择的拾取按键：常用按键，加上用户在设置文件中自行填写的字母。</summary>
    private List<string> CreatePickButtonNames()
    {
        List<string> names = [.. SettingChoices.PickKeys];
        var key = Config.AutoPickConfig.PickKey;
        if (key is { Length: 1 } && char.IsUpper(key[0]) && !names.Contains(key))
        {
            names.Add(key);
        }

        return names;
    }

    partial void OnHangoutCharacterChanged(string? value)
    {
        Config.AutoSkipConfig.AutoHangoutCharacterChoose = value ?? string.Empty;
        UpdateHangoutEndings();
    }

    private void UpdateHangoutEndings()
    {
        var character = Config.AutoSkipConfig.AutoHangoutCharacterChoose;
        // 更换候选内容时下拉框会先清空选中的结局，所以提前取出
        var ending = Config.AutoSkipConfig.AutoHangoutEndChoose;
        HangoutEndings = !string.IsNullOrEmpty(character)
                         && HangoutConfig.Instance.HangoutEndings.TryGetValue(character, out var endings)
            ? endings
            : [];

        Config.AutoSkipConfig.AutoHangoutEndChoose = HangoutEndings.Contains(ending)
            ? ending
            : HangoutEndings.Count > 0 ? HangoutEndings[0] : string.Empty;
    }

    [RelayCommand]
    private void OnOpenBlacklistModeConfig()
    {
        var window = new AutoPickBlacklistConfigWindow(Config.Account)
        {
            Owner = Application.Current.MainWindow
        };
        window.ShowDialog();
    }

    [RelayCommand]
    private void OnOpenWhitelistModeConfig()
    {
        var window = new AutoPickWhitelistConfigWindow(Config.Account)
        {
            Owner = Application.Current.MainWindow
        };
        window.ShowDialog();
    }

    [RelayCommand]
    private void OnAutoPickModeChanged(AutoPickMode mode)
    {
        // 拾取模式是名单缓存键的一部分，自动拾取下一次拾取时按新模式重读名单
        Config.AutoPickConfig.Mode = mode;
        UpdateAutoPickModeVisibility();
    }

    private void UpdateAutoPickModeVisibility()
    {
        IsBlacklistAutoPickMode = Config.AutoPickConfig.Mode == AutoPickMode.Blacklist;
        IsWhitelistAutoPickMode = Config.AutoPickConfig.Mode == AutoPickMode.Whitelist;
    }

    // [RelayCommand]
    // private void OnOpenReExploreCharacterBox(object sender)
    // {
    //     var str = PromptDialog.Prompt("请使用派遣界面展示的角色名，英文逗号分割，从左往右优先级依次降低。\n示例：菲谢尔,班尼特,夜兰,申鹤,久岐忍",
    //         "派遣角色优先级配置", Config.AutoSkipConfig.AutoReExploreCharacter);
    //     Config.AutoSkipConfig.AutoReExploreCharacter = str.Replace("，", ",").Replace(" ", "");
    // }

    [RelayCommand]
    private void OnRemoveSkillCdRule(SkillCdRule rule)
    {
        if (TemporarySkillCdCollection != null && rule != null)
        {
            TemporarySkillCdCollection.Remove(rule);
        }
    }

    [ObservableProperty]
    private System.Collections.ObjectModel.ObservableCollection<SkillCdRule> _temporarySkillCdCollection;

    [RelayCommand]
    private void OnEditSkillCdConfig()
    {
        var configList = Config.SkillCdConfig.CustomCdList;
        
        var window = new SkillCdConfigWindow(configList)
        {
            Owner = Application.Current.MainWindow
        };
        
        window.Closed += (s, e) => 
        {
            // 技能 CD 每次都实时读取 CustomCdList，不需要刷新触发器
            Config.SkillCdConfig.CustomCdList = window.GetValidRules();
        };

        window.ShowDialog();
    }

    /// <summary>
    /// 进入遮罩编辑模式，在游戏画面上拖动示例计时器调整技能冷却提示的位置
    /// </summary>
    [RelayCommand]
    private void OnEnterSkillCdLayoutEdit()
    {
        Config.MaskWindowConfig.OverlayLayoutEditEnabled = true;
    }

    /// <summary>
    /// 技能冷却计时器位置恢复默认
    /// </summary>
    [RelayCommand]
    private void OnResetSkillCdLayout()
    {
        Config.SkillCdConfig.ResetLayout();
    }

    /// <summary>
    /// 选择文件，把其中的神瞳与宝箱记录合并到当前账号
    /// </summary>
    [RelayCommand]
    private void ImportMapPickups()
    {
        var i18n = I18nService.Instance;
        var dialog = new OpenFileDialog
        {
            Title = i18n.Translate("导入神瞳与宝箱记录"),
            Filter = "JSON (*.json)|*.json"
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var count = _mapPickups.Import(Config.Account, dialog.FileName);
            Toast.Success(string.Format(i18n.Translate("已导入 {0} 条拾取记录"), count));
        }
        catch (Exception ex)
        {
            Toast.Error(string.Format(i18n.Translate("导入拾取记录失败：{0}"), ex.Message));
        }
    }

    /// <summary>
    /// 选择保存位置，导出当前账号的全部神瞳与宝箱记录
    /// </summary>
    [RelayCommand]
    private void ExportMapPickups()
    {
        var i18n = I18nService.Instance;
        var dialog = new SaveFileDialog
        {
            Title = i18n.Translate("导出神瞳与宝箱记录"),
            Filter = "JSON (*.json)|*.json",
            FileName = $"MapPickups-{DateTime.Now:yyyyMMdd-HHmmss}.json",
            DefaultExt = ".json"
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var count = _mapPickups.Export(Config.Account, dialog.FileName);
            Toast.Success(string.Format(i18n.Translate("已导出 {0} 条拾取记录"), count));
        }
        catch (Exception ex)
        {
            Toast.Error(string.Format(i18n.Translate("导出拾取记录失败：{0}"), ex.Message));
        }
    }

    /// <summary>
    /// 在资源管理器中打开移动轨迹目录
    /// </summary>
    [RelayCommand]
    private void OpenMapTrackFolder()
    {
        try
        {
            Directory.CreateDirectory(MapTrackRecorder.DefaultDirectory);
            Process.Start("explorer.exe", MapTrackRecorder.DefaultDirectory)?.Dispose();
        }
        catch (Exception e)
        {
            Toast.Error(string.Format(I18nService.Instance.Translate("无法打开目录：{0}"), e.Message));
        }
    }

    [RelayCommand]
    private void ToggleVoiceDiagnosticRecording()
    {
        VoiceDiagnosticState.ToggleRecording();
    }

    [RelayCommand]
    public void OnGoToHotKeyPage()
    {
        _navigationService.Navigate(typeof(HotKeyPage));
    }

    /// <summary>
    /// 跳转到设置页，并展开定位到遮罩设置中的剧情简介样式
    /// </summary>
    [RelayCommand]
    private void OnGoToSynopsisOverlaySettings()
    {
        _navigationService.Navigate(typeof(CommonSettingsPage));
        WeakReferenceMessenger.Default.Send(new OverlaySettingsFocusMessage(OverlayStyleSettingGroupKind.Synopsis));
    }

    
    [RelayCommand]
    public async Task OnGoToCustomSynopsisUrlAsync()
    {
        await Launcher.LaunchUriAsync(new Uri("https://www.bettergi.com/feats/timer/skip.html#剧情简介自定义"));
    }
}
