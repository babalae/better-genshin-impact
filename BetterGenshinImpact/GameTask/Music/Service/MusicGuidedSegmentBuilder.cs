using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.Music.Model;

namespace BetterGenshinImpact.GameTask.Music.Service;

/// <summary>
/// 练习模式里「一次按键」：同一时刻按下的所有键（和弦）合并成一次。
/// </summary>
public sealed record MusicGuidedPress
{
    /// <summary>它在原谱里的时间点（练习模式本身不限节奏，只用于让界面按原谱顺序排列）</summary>
    public TimeSpan Time { get; init; }

    /// <summary>这一次需要按下的键（和弦时多于一个）</summary>
    public char[] Keys { get; init; } = [];

    /// <summary>用于界面显示的键位文本，例如 "A" 或 "A + G"</summary>
    public string Display => string.Join(" + ", Keys);

    /// <summary>时值分母：4=四分音符、8=八分音符…；元数据不足时默认为 4</summary>
    public double NoteType { get; init; } = 4;

    public bool IsDotted { get; init; }

    public bool IsGrace { get; init; }

    public bool IsTuplet { get; init; }

    public bool TupletEnd { get; init; }

    /// <summary>小节序号（0 起）；-1 表示该格式没有小节信息</summary>
    public int MeasureIndex { get; init; } = -1;
}

/// <summary>
/// 简谱/五线谱上的一项。休止符的 <see cref="PressIndex"/> 为 -1；其余项指向 <see cref="MusicGuidedPress"/> 的全局序号。
/// </summary>
public sealed record MusicGuidedNotationNote
{
    public int PressIndex { get; init; } = -1;

    public char[] Keys { get; init; } = [];

    public double NoteType { get; init; } = 4;

    public bool IsDotted { get; init; }

    public bool IsGrace { get; init; }

    public bool IsTuplet { get; init; }

    public bool TupletEnd { get; init; }

    public int MeasureIndex { get; init; } = -1;

    public bool IsRest => Keys.Length == 0;
}

/// <summary>
/// 练习模式的可弹奏序列 + 记谱序列。
/// </summary>
public sealed class MusicGuidedChart
{
    public IReadOnlyList<MusicGuidedPress> Presses { get; init; } = [];

    public IReadOnlyList<MusicGuidedNotationNote> NotationNotes { get; init; } = [];

    public bool HasMeasures { get; init; }
}

/// <summary>
/// 一次段落刷新需要的全部显示数据。
/// </summary>
public sealed class MusicGuidedSegmentUpdate
{
    public int Index { get; init; }

    public int Total { get; init; }

    public IReadOnlyList<MusicGuidedPress> Presses { get; init; } = [];

    /// <summary>当前段之前保留的历史按键（只显示，不参与判定）</summary>
    public IReadOnlyList<MusicGuidedPress> HistoryPresses { get; init; } = [];

    /// <summary>本段之后预先展示的按键（只显示，不参与判定）</summary>
    public IReadOnlyList<MusicGuidedPress> PreviewPresses { get; init; } = [];

    /// <summary>历史 + 当前段 + 预览范围内按谱面顺序排列的记谱项（包含休止符）</summary>
    public IReadOnlyList<MusicGuidedNotationNote> NotationNotes { get; init; } = [];

    /// <summary>本段第一个按键在整首曲目中的全局序号</summary>
    public int FirstPressIndex { get; init; }

    /// <summary>当前段之前保留的历史按键数配置（用于按弹奏进度计算滚动窗口）</summary>
    public int HistorySize { get; init; }

    /// <summary>预览按键中属于实际可见预览的数量</summary>
    public int VisiblePreviewCount { get; init; }

    public IReadOnlyDictionary<char, GuidedKeyPosition> Positions { get; init; } = new Dictionary<char, GuidedKeyPosition>();

    public string TrackName { get; init; } = string.Empty;

    /// <summary>本段内已弹完的按键序号（段内序号）</summary>
    public IReadOnlyList<int> SatisfiedPressIndices { get; init; } = [];

    /// <summary>整首曲目的总按键/和弦数</summary>
    public int TotalPressCount { get; init; }

    /// <summary>是否按前后顺序或和弦逐拍渐进显现琴键引导</summary>
    public bool ProgressiveReveal { get; init; } = true;

    /// <summary>按键正确按下后是否以 1:1 原始位置与尺寸固定保留不消失</summary>
    public bool KeepSatisfiedPinned { get; init; } = true;

    /// <summary>段内是否必须严格按从左往右顺序演奏</summary>
    public bool StrictOrder { get; init; } = true;
}

/// <summary>
/// 把演奏时间轴切成「一次按键」的序列。
///
/// 依据 <see cref="MusicTimelineBuilder"/> 的输出约定：同一个时间点上的 KeyDown 就是一次和弦，
/// 而重触发补的 KeyUp 会提前 30ms，所以按时间聚在一起不会误合并。
/// </summary>
public static class MusicGuidedSegmentBuilder
{
    /// <summary>
    /// 允许出现在同一次按键里的时间误差。
    /// 取 25ms：MIDI 里同一个和弦的音符常常有 0～20ms 的先后（分轨导出、量化误差），
    /// 误差太小会把一个和弦拆成好几次按键，玩家就得一根一根手指慢慢按，练习体验很差；
    /// 而 25ms 远小于任何真实节奏间隔（120BPM 的十六分音符也有 125ms），不会把连续音误合并。
    /// </summary>
    private static readonly TimeSpan ChordTolerance = TimeSpan.FromMilliseconds(25);

    /// <summary>
    /// 构建练习模式用按键序列与记谱序列。
    /// yuanqin 等带 <see cref="PerformanceScore.SourceNotes"/> 的格式直接按谱面音符映射，
    /// 能保留小节、时值、休止符等信息；其余格式回退到时间轴，记谱默认按四分音符显示。
    /// </summary>
    public static MusicGuidedChart Build(
        PerformanceScore score,
        PerformanceTimeline timeline,
        InstrumentProfile outputProfile,
        InstrumentProfile sourceProfile,
        int transpose)
    {
        if ((score.Format == MusicScoreFormat.YuanQin || score.Format == MusicScoreFormat.MidiJson)
            && score.SourceNotes.Count > 0)
        {
            var chart = BuildFromScoreNotes(score.SourceNotes, outputProfile, sourceProfile, transpose);
            if (chart.Presses.Count > 0)
            {
                return chart;
            }
        }

        var presses = Build(timeline);
        var notation = new List<MusicGuidedNotationNote>(presses.Count);
        for (var i = 0; i < presses.Count; i++)
        {
            var press = presses[i];
            notation.Add(new MusicGuidedNotationNote
            {
                PressIndex = i,
                Keys = press.Keys,
                NoteType = 4,
                MeasureIndex = -1
            });
        }

        return new MusicGuidedChart
        {
            Presses = presses,
            NotationNotes = notation,
            HasMeasures = false
        };
    }

    public static IReadOnlyList<MusicGuidedPress> Build(PerformanceTimeline timeline)
    {
        var presses = new List<MusicGuidedPress>();
        var currentKeys = new List<char>();
        var currentTime = TimeSpan.Zero;
        var hasCurrent = false;

        // 稳定排序（与 MusicTimelineBuilder.Normalize 一致：同时间的 KeyDown 在前，方便合并和弦）
        var events = timeline.Events
            .OrderBy(x => x.Time)
            .ThenBy(x => x.Type == PerformanceEventType.KeyDown ? 0 : 1);

        foreach (var item in events)
        {
            if (item.Type != PerformanceEventType.KeyDown)
            {
                continue;
            }

            if (!hasCurrent)
            {
                hasCurrent = true;
                currentTime = item.Time;
                currentKeys = [item.Key];
                continue;
            }

            if (item.Time - currentTime <= ChordTolerance)
            {
                if (!currentKeys.Contains(item.Key))
                {
                    currentKeys.Add(item.Key);
                }

                continue;
            }

            presses.Add(new MusicGuidedPress
            {
                Time = currentTime,
                Keys = currentKeys.ToArray()
            });
            currentTime = item.Time;
            currentKeys = [item.Key];
        }

        if (hasCurrent)
        {
            presses.Add(new MusicGuidedPress
            {
                Time = currentTime,
                Keys = currentKeys.ToArray()
            });
        }

        return presses;
    }

    private static MusicGuidedChart BuildFromScoreNotes(
        IReadOnlyList<MusicScoreNote> notes,
        InstrumentProfile outputProfile,
        InstrumentProfile sourceProfile,
        int transpose)
    {
        var isRawPassThrough = ReferenceEquals(sourceProfile, outputProfile) && transpose == 0;
        var presses = new List<MusicGuidedPress>();
        var notation = new List<MusicGuidedNotationNote>(notes.Count);
        var hasMeasures = false;

        foreach (var note in notes)
        {
            if (note.MeasureIndex >= 0)
            {
                hasMeasures = true;
            }

            var noteType = note.NoteType >= 1 ? note.NoteType : 4;
            if (note.IsRest)
            {
                notation.Add(new MusicGuidedNotationNote
                {
                    PressIndex = -1,
                    Keys = [],
                    NoteType = noteType,
                    IsDotted = note.IsDotted,
                    IsGrace = note.IsGrace,
                    IsTuplet = note.IsTuplet,
                    TupletEnd = note.TupletEnd,
                    MeasureIndex = note.MeasureIndex
                });
                continue;
            }

            var mappedKeys = MapKeys(note.Keys, sourceProfile, outputProfile, transpose, isRawPassThrough);
            if (mappedKeys.Length == 0)
            {
                continue;
            }

            var pressIndex = presses.Count;
            presses.Add(new MusicGuidedPress
            {
                Time = note.Time,
                Keys = mappedKeys,
                NoteType = noteType,
                IsDotted = note.IsDotted,
                IsGrace = note.IsGrace,
                IsTuplet = note.IsTuplet,
                TupletEnd = note.TupletEnd,
                MeasureIndex = note.MeasureIndex
            });
            notation.Add(new MusicGuidedNotationNote
            {
                PressIndex = pressIndex,
                Keys = mappedKeys,
                NoteType = noteType,
                IsDotted = note.IsDotted,
                IsGrace = note.IsGrace,
                IsTuplet = note.IsTuplet,
                TupletEnd = note.TupletEnd,
                MeasureIndex = note.MeasureIndex
            });
        }

        return new MusicGuidedChart
        {
            Presses = presses,
            NotationNotes = notation,
            HasMeasures = hasMeasures
        };
    }

    private static char[] MapKeys(
        char[] keys,
        InstrumentProfile sourceProfile,
        InstrumentProfile outputProfile,
        int transpose,
        bool isRawPassThrough)
    {
        var mapped = new List<char>(keys.Length);
        foreach (var key in keys)
        {
            char targetKey;
            if (isRawPassThrough)
            {
                targetKey = key;
            }
            else if (sourceProfile.TryGetNote(key, out var midiNote)
                     && outputProfile.TryGetKey(midiNote + transpose, out targetKey))
            {
                // 已映射到目标乐器
            }
            else
            {
                continue;
            }

            if (!mapped.Contains(targetKey))
            {
                mapped.Add(targetKey);
            }
        }

        return mapped.ToArray();
    }
}
