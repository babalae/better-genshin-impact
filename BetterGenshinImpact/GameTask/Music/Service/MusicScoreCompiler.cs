using BetterGenshinImpact.GameTask.Music.Model;
using BetterGenshinImpact.GameTask.Music.Pitch;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GameTask.Music.Service;

/// <summary>一次编译（曲谱 × 输出乐器 × 移调）的全部产物，供自动演奏与练习模式分别消费。</summary>
public sealed class CompiledScore
{
    public PerformanceTimeline Timeline { get; init; } = PerformanceTimeline.Empty;

    public MusicGuidedChart Chart { get; init; } = new();

    public IReadOnlyList<PitchDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>标准 .mid：成功映射到按键的源音符数。</summary>
    public int MappedNoteCount { get; init; }

    /// <summary>标准 .mid：各轨道成功映射到按键的源音符数。</summary>
    public IReadOnlyDictionary<int, int> TrackMappedNoteCounts { get; init; } = new Dictionary<int, int>();
}

/// <summary>
/// 统一编译入口：解析只产出源数据，这里按输出乐器与移调一次产出演奏时间线、引导谱与诊断。
/// 不写入 PerformanceScore 的展示状态。
/// </summary>
public sealed class MusicScoreCompiler : IMusicScoreCompiler
{
    public CompiledScore Compile(PerformanceScore score, InstrumentProfile outputProfile, int transpose)
    {
        if (score.IsPitchScore && score.PitchDocument is { } document)
        {
            return CompilePitch(document, outputProfile, transpose);
        }
        return score.IsMidi
            ? CompileMidi(score, outputProfile, transpose)
            : new CompiledScore();
    }

    private static CompiledScore CompilePitch(NoteDocument document, InstrumentProfile outputProfile, int transpose)
    {
        if (!outputProfile.IsPitched)
        {
            return new CompiledScore
            {
                Diagnostics = [new PitchDiagnostic("warning", "instrument-not-pitched", "乐器 " + outputProfile.Name + " 不是音高乐器，不能用于演奏音高曲谱")]
            };
        }

        try
        {
            var fit = PitchFitter.FitNotes(document.Notes, outputProfile, transpose);
            var (timeline, scheduleDiagnostics) = PitchScheduler.ScheduleKeys(fit.Notes, document);
            return new CompiledScore
            {
                Timeline = timeline,
                Chart = MusicGuidedChartBuilder.Build(document, fit),
                Diagnostics = [.. document.Diagnostics, .. fit.Diagnostics, .. scheduleDiagnostics]
            };
        }
        catch (FormatException ex)
        {
            return new CompiledScore
            {
                Diagnostics = [new PitchDiagnostic("warning", "compile-error", ex.Message)]
            };
        }
    }

    private static CompiledScore CompileMidi(PerformanceScore score, InstrumentProfile outputProfile, int transpose)
    {
        var enabledTracks = score.Tracks.Where(track => track.IsEnabled).Select(track => track.Index).ToHashSet();
        var selectedNotes = score.MidiNotes.Where(note => enabledTracks.Contains(note.TrackIndex)).ToList();
        var trackCounts = score.Tracks.ToDictionary(track => track.Index, _ => 0);
        var intervals = new List<KeyInterval>();
        var mappedNotes = new List<MidiNoteData>();
        var mappedTotal = 0;
        foreach (var note in selectedNotes)
        {
            if (!outputProfile.TryGetKey(note.NoteNumber + transpose, out var key))
            {
                continue;
            }
            mappedTotal++;
            if (trackCounts.ContainsKey(note.TrackIndex))
            {
                trackCounts[note.TrackIndex]++;
            }
            intervals.Add(new KeyInterval(key, note.Start.TotalMilliseconds, note.End.TotalMilliseconds));
            mappedNotes.Add(note);
        }

        var durationMs = selectedNotes.Count == 0 ? 0 : selectedNotes.Max(note => note.End.TotalMilliseconds);
        var (timeline, diagnostics) = PitchScheduler.Schedule(intervals, KeyOverlapPolicy.Retrigger, durationMs);
        return new CompiledScore
        {
            Timeline = timeline,
            // 音高乐器按原谱 MIDI 音符生成引导记谱；鼓类等打击乐器没有音高，只给按键提示。
            Chart = MusicGuidedChartBuilder.Build(timeline, outputProfile.IsPitched ? mappedNotes : null, score.TicksPerQuarterNote),
            Diagnostics = diagnostics,
            MappedNoteCount = mappedTotal,
            TrackMappedNoteCounts = trackCounts
        };
    }
}
