using System;
using System.Linq;
using BetterGenshinImpact.GameTask.QuestVoice.Core.Routing;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.QuestVoiceSettings;

/// <summary>“角色”页的一项草稿；每个角色独立保留输入，切换列表选中项不会丢失编辑。</summary>
public partial class SpeakerItem : ObservableObject
{
    /// <summary>载入时的身份，用于保存时迁移引用。</summary>
    public string OriginalId { get; }
    /// <summary>角色身份。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    private string _id;
    /// <summary>角色正式名称，一行一项。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    private string _names;
    /// <summary>列表显示用的名称：第一条正式名称，没有时显示角色 ID。</summary>
    public string DisplayName => Names.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? Id;
    /// <summary>角色别名，一行一项。</summary>
    [ObservableProperty] private string _aliases;
    /// <summary>识别时容易认错的名称，一行一项。</summary>
    [ObservableProperty] private string _corrections;
    /// <summary>声线引用的存储字段。</summary>
    private string _voiceId;
    /// <summary>声线引用，空字符串表示使用“其他角色”的声线；下拉列表重建时的暂时 null 被忽略，不丢失分配。</summary>
    public string VoiceId
    {
        get => _voiceId;
        set
        {
            if (value is null || !SetProperty(ref _voiceId, value)) return;
            OnPropertyChanged(nameof(HasVoice));
        }
    }
    /// <summary>重新通知声线引用，让下拉列表在选项重建后恢复显示当前值。</summary>
    public void RefreshVoice() => OnPropertyChanged(nameof(VoiceId));
    /// <summary>是否已分配专属声线，供“未分配”筛选和列表提示使用。</summary>
    public bool HasVoice => !string.IsNullOrWhiteSpace(VoiceId);

    /// <summary>从不可变目录创建独立草稿。</summary>
    public SpeakerItem(SpeakerDefinition speaker)
    {
        OriginalId = _id = speaker.Id;
        _names = string.Join("\n", speaker.Names);
        _aliases = string.Join("\n", speaker.Aliases);
        _corrections = string.Join("\n", speaker.Corrections);
        _voiceId = speaker.VoiceId ?? "";
    }
}
