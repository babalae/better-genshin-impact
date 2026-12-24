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
using BetterGenshinImpact.GameTask.MapMask.Track;
using BetterGenshinImpact.GameTask.SkillCd;
using Microsoft.Extensions.Logging;
using Wpf.Ui;
using Wpf.Ui.Violeta.Controls;

namespace BetterGenshinImpact.ViewModel.Pages;

public partial class TriggerSettingsPageViewModel : ViewModel
{
    [ObservableProperty] private string[] _clickChatOptionNames = ["优先选择第一个选项", "随机选择选项", "优先选择最后一个选项", "不选择选项"];

    [ObservableProperty] private string[] _selectChatOptionTypeNames = [SelectChatOptionTypes.UseMouse, SelectChatOptionTypes.UseInteractionKey];

    [ObservableProperty] private string[] _pickOcrEngineNames = [PickOcrEngineEnum.Paddle.ToString(), PickOcrEngineEnum.Yap.ToString()];

    [ObservableProperty] private bool _isBlacklistAutoPickMode;

    [ObservableProperty] private bool _isWhitelistAutoPickMode;

    [ObservableProperty] private List<string> _pickButtonNames;

    [ObservableProperty] private Dictionary<string, string> _pictureInPictureSourceTypeDict =
        new()
        {
            { nameof(PictureSourceType.CaptureLoop), "60帧模式" },
            { nameof(PictureSourceType.TriggerDispatcher), "截图器供图" }
        };
    
    [ObservableProperty] private string[] _synopsisPerformanceModels = ["低", "中", "高"];
    
    [ObservableProperty] private Dictionary<string, string> _synopsisStyleDict =
        new()
        {
            { nameof(SynopsisStyleType.Serious), "正经风格" },
            { nameof(SynopsisStyleType.Funny), "搞笑风格" }
        };

    public AllConfig Config { get; set; }

    public DialogueOptionVoiceDiagnosticState VoiceDiagnosticState { get; }

    private readonly INavigationService _navigationService;

    [ObservableProperty] private List<string> _hangoutCharacters;

    [ObservableProperty] private List<string> _hangoutEndings = [];

    [ObservableProperty] private string? _hangoutCharacter;

    /// <summary>自动配音卡片的模型：开关、运行状态与设置入口。</summary>
    public QuestVoiceCardViewModel QuestVoice { get; }

    public TriggerSettingsPageViewModel(
        IConfigService configService,
        INavigationService navigationService,
        DialogueOptionVoiceDiagnosticState voiceDiagnosticState,
        QuestVoiceCardViewModel questVoice)
    {
        Config = configService.Get();
        QuestVoice = questVoice;
        VoiceDiagnosticState = voiceDiagnosticState;
        _navigationService = navigationService;
        _hangoutCharacters = HangoutConfig.Instance.HangoutCharacters;
        _hangoutCharacter = Config.AutoSkipConfig.AutoHangoutCharacterChoose;
        UpdateHangoutEndings();
        UpdateAutoPickModeVisibility();

        _pickButtonNames = new List<string> { "F", "E", "G" };
        if (!string.IsNullOrEmpty(Config.AutoPickConfig.PickKey)
            && Config.AutoPickConfig.PickKey.Length == 1
            && char.IsUpper(Config.AutoPickConfig.PickKey[0])
            && !_pickButtonNames.Contains(Config.AutoPickConfig.PickKey))
        {
            _pickButtonNames.Add(Config.AutoPickConfig.PickKey);
        }
    }

    partial void OnHangoutCharacterChanged(string? value)
    {
        Config.AutoSkipConfig.AutoHangoutCharacterChoose = value ?? string.Empty;
        UpdateHangoutEndings();
    }

    private void UpdateHangoutEndings()
    {
        var character = Config.AutoSkipConfig.AutoHangoutCharacterChoose;
        HangoutEndings = !string.IsNullOrEmpty(character)
                         && HangoutConfig.Instance.HangoutEndings.TryGetValue(character, out var endings)
            ? endings
            : [];

        if (!HangoutEndings.Contains(Config.AutoSkipConfig.AutoHangoutEndChoose))
        {
            Config.AutoSkipConfig.AutoHangoutEndChoose = HangoutEndings.Count > 0 ? HangoutEndings[0] : string.Empty;
        }
    }

    [RelayCommand]
    private void OnOpenBlacklistModeConfig()
    {
        var window = new AutoPickBlacklistConfigWindow(Config.AutoPickConfig)
        {
            Owner = Application.Current.MainWindow
        };
        window.ShowDialog();
    }

    [RelayCommand]
    private void OnOpenWhitelistModeConfig()
    {
        var window = new AutoPickWhitelistConfigWindow(Config.AutoPickConfig)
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
            Toast.Error($"无法打开目录：{e.Message}");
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
}
