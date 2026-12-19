using System.Collections.Generic;
using BetterGenshinImpact.GameTask.QuestVoice.Domain;
using BetterGenshinImpact.GameTask.QuestVoice.Genshin;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.QuestVoiceSettings;

/// <summary>剧情列表的一行：一个系列（整组章节）或一个单独章节，点击即选中，不需要展开。</summary>
public sealed record StoryCatalogRow(
    string Key, string Kind, string Title, string Detail, IReadOnlyList<string> ChapterIds,
    YattaChapter? Chapter = null)
{
    /// <summary>行首的类型标签。</summary>
    public string DisplayKind => Kind == "series" ? "系列" : "章节";
}

/// <summary>一条可配音的双语对白，状态由预合成结果更新。</summary>
public partial class DialogueRow(DialogueMapping mapping, string speaker, string chinese, string japanese)
    : ObservableObject
{
    /// <summary>来源节点身份，供结果与剧情选择关联。</summary>
    public DialogueMapping Mapping { get; } = mapping;
    /// <summary>来源图中唯一节点键。</summary>
    public string Key => Mapping.Chs?.Key ?? Mapping.Jp!.Key;
    /// <summary>发言角色。</summary>
    public string Speaker { get; } = speaker;
    /// <summary>简体中文台词。</summary>
    public string Chinese { get; } = chinese;
    /// <summary>日文台词。</summary>
    public string Japanese { get; } = japanese;
    /// <summary>只有结构一致且唯一的双语对白才允许预合成。</summary>
    public bool CanSynthesize => Mapping.Status == MappingStatus.Matched && !string.IsNullOrWhiteSpace(Chinese) && !string.IsNullOrWhiteSpace(Japanese);
    /// <summary>逐条预合成状态。</summary>
    [ObservableProperty] private string _state = mapping.Status == MappingStatus.Matched ? "未生成" : "中日原文无法对应，不会预合成";
}

/// <summary>剧情原文阅读流的一项；类型决定排版（章节、主任务、子任务、对白、选项、提示）。</summary>
public sealed record TranscriptRow(
    string Kind, string Title, string Text, string Speaker = "",
    DialogueRow? Dialogue = null);
