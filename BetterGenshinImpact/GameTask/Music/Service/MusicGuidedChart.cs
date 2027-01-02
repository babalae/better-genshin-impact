using BetterGenshinImpact.GameTask.Music.Model;
using BetterGenshinImpact.GameTask.Music.Pitch;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GameTask.Music.Service;

/// <summary>练习模式里「一次按键」：同一时刻需要按下的所有键（和弦）合并成一次。</summary>
public sealed record MusicGuidedPress
{
    /// <summary>这一次需要按下的键（和弦时多于一个）</summary>
    public char[] Keys { get; init; } = [];

    /// <summary>用于界面显示的键位文本，例如 "A" 或 "A + G"</summary>
    public string Display => string.Join(" + ", Keys);

    /// <summary>小节序号（0 起）；-1 表示该格式没有小节信息</summary>
    public int MeasureIndex { get; init; } = -1;
}

/// <summary>
/// 简谱/五线谱上的一项：音符来自原谱（音高、调号、精确时值），休止符只有时值与小节。
/// <see cref="PressIndex"/> 指向它所属的按键（休止符指向其后的第一个按键，末尾休止指向最后一个按键），
/// 使可见按键窗口可以直接按序号切片。
/// </summary>
public sealed record MusicGuidedNotationNote
{
    public int PressIndex { get; init; }

    public char[] Keys { get; init; } = [];

    /// <summary>原谱音高（未拟合、未移调）；休止符为空。</summary>
    public int[] Pitches { get; init; } = [];

    /// <summary>简谱调号主音；五线谱为 null。</summary>
    public int? KeyTonic { get; init; }

    /// <summary>简谱基准八度；五线谱为 null。</summary>
    public int? KeyOctave { get; init; }

    /// <summary>原谱时值（拍），节奏标记由它精确推导。</summary>
    public PitchFraction Duration { get; init; } = new PitchFraction(1);

    public int MeasureIndex { get; init; } = -1;

    /// <summary>连音组标识；同一组内的记谱项共享该值，null 表示没有组信息。</summary>
    public int? TupletGroupId { get; init; }

    /// <summary>连音组的记谱项数量（和弦、休止符各算一项）；没有组信息时由渲染层按连续连音项回退计数。</summary>
    public int? TupletSize { get; init; }

    public bool IsRest => Keys.Length == 0;

    private PitchNotation.RhythmMarks Rhythm => PitchNotation.DescribeRhythm(Duration);

    public double NoteType => Rhythm.NoteType;

    public bool IsDotted => Rhythm.IsDotted;

    public bool IsTuplet => TupletGroupId.HasValue || Rhythm.IsTuplet;
}

/// <summary>练习模式的可弹奏序列 + 记谱序列。</summary>
public sealed class MusicGuidedChart
{
    public IReadOnlyList<MusicGuidedPress> Presses { get; init; } = [];

    public IReadOnlyList<MusicGuidedNotationNote> NotationNotes { get; init; } = [];
}

/// <summary>一次段落刷新需要的全部显示数据。</summary>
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
}

/// <summary>
/// 把一次编译的结果整理成练习模式消费的数据：
/// 音高曲谱的按键来自拟合结果，记谱来自原谱 NoteDocument；
/// 标准 .mid 等其余格式只从时间线按时间分组按键，不生成记谱。
/// </summary>
public static class MusicGuidedChartBuilder
{
    /// <summary>
    /// 允许出现在同一次按键里的时间误差。MIDI 里同一个和弦的音符常有 0～20ms 的先后，
    /// 25ms 远小于真实节奏间隔（120BPM 的十六分音符也有 125ms），不会把连续音误合并。
    /// </summary>
    private static readonly TimeSpan ChordTolerance = TimeSpan.FromMilliseconds(25);

    /// <summary>音高曲谱：按键来自拟合结果，记谱项全部来自原谱（含休止符）。</summary>
    public static MusicGuidedChart Build(NoteDocument document, PitchFitResult fit)
    {
        var fittedByBeat = fit.Notes
            .GroupBy(note => note.Source.AbsoluteBeat)
            .ToDictionary(group => group.Key, group => group.ToList());
        var sourceGroups = document.Notes
            .GroupBy(note => note.AbsoluteBeat)
            .OrderBy(group => group.Key)
            .ToList();
        var presses = new List<MusicGuidedPress>();
        var pressBeats = new List<PitchFraction>();
        var notation = new List<(PitchFraction Beat, MusicGuidedNotationNote Note)>();

        foreach (var group in sourceGroups)
        {
            if (!fittedByBeat.TryGetValue(group.Key, out var fitted))
            {
                continue;
            }
            var keys = fitted.Select(note => note.Key).Distinct().ToArray();
            if (keys.Length == 0)
            {
                continue;
            }
            var sourceNotes = group.ToList();
            var duration = sourceNotes.Select(note => note.Duration).OrderByDescending(value => value).First();
            var notationInfo = sourceNotes.Select(note => note.Notation).FirstOrDefault(value => value.HasValue);
            var tupletNote = sourceNotes.FirstOrDefault(note => note.TupletGroupId.HasValue);
            var measureIndex = sourceNotes[0].Start.Bar - 1;
            var pressIndex = presses.Count;
            presses.Add(new MusicGuidedPress { Keys = keys, MeasureIndex = measureIndex });
            pressBeats.Add(group.Key);
            notation.Add((group.Key, new MusicGuidedNotationNote
            {
                PressIndex = pressIndex,
                Keys = keys,
                Pitches = sourceNotes.Select(note => note.Pitch).Distinct().OrderBy(value => value).ToArray(),
                KeyTonic = notationInfo?.KeyTonic,
                KeyOctave = notationInfo?.KeyOctave,
                Duration = duration,
                TupletGroupId = tupletNote?.TupletGroupId,
                TupletSize = tupletNote?.TupletSize,
                MeasureIndex = measureIndex
            }));
        }

        if (presses.Count == 0)
        {
            return new MusicGuidedChart();
        }

        // 休止符按拍位去重（多声部同拍休止取最长时值），与发声音符同拍的休止不显示。
        var noteBeats = sourceGroups.Select(group => group.Key).ToHashSet();
        foreach (var restGroup in document.Rests.GroupBy(rest => rest.AbsoluteBeat).OrderBy(group => group.Key))
        {
            if (noteBeats.Contains(restGroup.Key))
            {
                continue;
            }
            var rests = restGroup.ToList();
            var tupletRest = rests.FirstOrDefault(rest => rest.TupletGroupId.HasValue);
            var attach = pressBeats.FindIndex(beat => beat > restGroup.Key);
            if (attach < 0)
            {
                attach = presses.Count - 1;
            }
            notation.Add((restGroup.Key, new MusicGuidedNotationNote
            {
                PressIndex = attach,
                Keys = [],
                Pitches = [],
                Duration = rests.Select(rest => rest.Duration).OrderByDescending(value => value).First(),
                TupletGroupId = tupletRest?.TupletGroupId,
                TupletSize = tupletRest?.TupletSize,
                MeasureIndex = rests[0].Start.Bar - 1
            }));
        }

        return new MusicGuidedChart
        {
            Presses = presses,
            NotationNotes = notation.OrderBy(item => item.Beat).Select(item => item.Note).ToList()
        };
    }

    /// <summary>
    /// 标准 .mid：同一个时间点上的 KeyDown 就是一次按键。
    /// <paramref name="mappedNotes"/> 传入实际产生按键的源音符（仅音高乐器）时，同时按原谱生成记谱：
    /// 源音高、原始拍数时值（ticks / 四分音符 ticks）与解析时算好的小节号；鼓类等打击乐器没有音高，传空只保留按键。
    /// </summary>
    public static MusicGuidedChart Build(
        PerformanceTimeline timeline,
        IReadOnlyList<MidiNoteData>? mappedNotes = null,
        int ticksPerQuarterNote = 480)
    {
        var presses = new List<MusicGuidedPress>();
        var currentKeys = new List<char>();
        var currentTime = TimeSpan.Zero;
        var hasCurrent = false;

        var events = timeline.Events
            .OrderBy(item => item.Time)
            .ThenBy(item => item.Type == PerformanceEventType.KeyDown ? 0 : 1);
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

            presses.Add(new MusicGuidedPress { Keys = currentKeys.ToArray() });
            currentTime = item.Time;
            currentKeys = [item.Key];
        }

        if (hasCurrent)
        {
            presses.Add(new MusicGuidedPress { Keys = currentKeys.ToArray() });
        }

        if (mappedNotes is not { Count: > 0 } || ticksPerQuarterNote <= 0)
        {
            return new MusicGuidedChart { Presses = presses };
        }

        // 与按键相同的排序和 25ms 分组：每个按键组对应一次按键，源音符即为产生这次按键的音符。
        var ordered = mappedNotes.OrderBy(note => note.Start).ToList();
        var notation = new List<MusicGuidedNotationNote>();
        var cursor = 0;
        var pressIndex = 0;
        while (cursor < ordered.Count && pressIndex < presses.Count)
        {
            var groupStart = ordered[cursor].Start;
            var end = cursor;
            while (end < ordered.Count && ordered[end].Start - groupStart <= ChordTolerance)
            {
                end++;
            }
            var group = ordered.GetRange(cursor, end - cursor);
            notation.Add(new MusicGuidedNotationNote
            {
                PressIndex = pressIndex,
                Keys = presses[pressIndex].Keys,
                Pitches = group.Select(note => note.NoteNumber).Distinct().OrderBy(pitch => pitch).ToArray(),
                Duration = new PitchFraction(group.Max(note => note.LengthTicks), ticksPerQuarterNote),
                MeasureIndex = group[0].MeasureIndex
            });
            cursor = end;
            pressIndex++;
        }

        return new MusicGuidedChart { Presses = presses, NotationNotes = notation };
    }
}
