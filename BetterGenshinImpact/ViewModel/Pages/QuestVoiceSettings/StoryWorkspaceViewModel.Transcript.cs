using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using BetterGenshinImpact.GameTask.QuestVoice.Domain;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.QuestVoiceSettings;

/// <summary>剧情原文阅读流：章节、主任务、子任务、对白、选项排成一条连续列表，不需要逐级展开。</summary>
public partial class StoryWorkspaceViewModel
{
    /// <summary>阅读流的全部行。</summary>
    public ObservableCollection<TranscriptRow> TranscriptRows { get; private set; } = [];
    /// <summary>阅读流中选中的行；选中对白时同步到 SelectedLine。</summary>
    [ObservableProperty] private TranscriptRow? _selectedTranscriptRow;

    /// <summary>选中对白行时显示其中日原文和预合成状态。</summary>
    partial void OnSelectedTranscriptRowChanged(TranscriptRow? value) => SelectedLine = value?.Dialogue;

    /// <summary>按 Yatta 原有顺序为所有已加载章节生成一条虚拟化阅读流。</summary>
    private void RebuildTranscript()
    {
        var rows = new List<TranscriptRow>();
        var byNode = Lines.ToDictionary(line => line.Key, line => line, StringComparer.Ordinal);
        var context = TextContext();

        foreach (var pair in _loadedPairs)
        {
            var doc = pair.Chs;
            var chapterRows = new List<TranscriptRow>();
            var shown = new HashSet<string>(StringComparer.Ordinal);
            foreach (var story in doc.Stories)
            {
                var storyNodes = doc.Nodes.Where(node => node.StoryId == story.StoryId).ToArray();
                if (storyNodes.Length == 0) continue;
                var storyRows = new List<TranscriptRow>();
                foreach (var task in story.Tasks)
                {
                    var taskNodes = storyNodes.Where(node => node.TaskId == task.TaskId).ToArray();
                    if (taskNodes.Length == 0) continue;
                    var taskRows = new List<TranscriptRow>();
                    foreach (var node in taskNodes)
                    {
                        shown.Add(node.Key);
                        AddTranscriptNode(taskRows, node, byNode, context);
                    }
                    // 只含空脚本或占位节点的子任务不显示标题。
                    if (taskRows.Count == 0) continue;
                    storyRows.Add(new("task", task.Title ?? "未命名子任务", ""));
                    storyRows.AddRange(taskRows);
                }
                if (storyRows.Count == 0) continue;
                chapterRows.Add(new("story", story.Title ?? "未命名任务", ""));
                chapterRows.AddRange(storyRows);
            }

            // 没有关联任务的节点有内容时也要显示。
            var extras = new List<TranscriptRow>();
            foreach (var node in doc.Nodes.Where(node => !shown.Contains(node.Key)))
                AddTranscriptNode(extras, node, byNode, context);
            if (extras.Count > 0)
            {
                chapterRows.Add(new("task", "其他剧情", ""));
                chapterRows.AddRange(extras);
            }
            if (chapterRows.Count == 0) continue;
            var title = Chapters.FirstOrDefault(c => c.Id == doc.ChapterId)?.Title ?? doc.QuestName ?? doc.ChapterId;
            rows.Add(new("chapter", title, ""));
            rows.AddRange(chapterRows);
        }

        TranscriptRows = new ObservableCollection<TranscriptRow>(rows);
        OnPropertyChanged(nameof(TranscriptRows));
    }

    /// <summary>把一个剧情节点转成阅读行：对白、对话选项或剧情提示。</summary>
    private static void AddTranscriptNode(List<TranscriptRow> rows, QuestNode node, IReadOnlyDictionary<string, DialogueRow> byNode,
        QuestTextContext context)
    {
        if (node.Type == "SingleDialog" && byNode.TryGetValue(node.Key, out var dialogue))
        {
            if (!string.IsNullOrWhiteSpace(dialogue.Chinese))
                rows.Add(new("dialogue", "", dialogue.Chinese, dialogue.Speaker, dialogue));
            return;
        }
        if (node.Texts.Count == 0) return;
        var isChoice = node.Texts.Count > 1 ||
            node.Type.Contains("Option", StringComparison.OrdinalIgnoreCase) ||
            node.Type.Contains("Select", StringComparison.OrdinalIgnoreCase) ||
            node.Type.Contains("Multi", StringComparison.OrdinalIgnoreCase);
        foreach (var text in node.Texts)
        {
            var rendered = text.Template.Render(context)?.Trim();
            if (string.IsNullOrWhiteSpace(rendered)) continue;
            rows.Add(new(isChoice ? "choice" : "hint", "", rendered, node.Role));
        }
    }
}
