using BetterGenshinImpact.GameTask.Music.Model;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GameTask.Music.Pitch;

public sealed class FittedNote
{
    public required PitchNote Source { get; init; }

    public int TargetPitch { get; set; }

    public char Key { get; set; }

    public int ResidualDelta { get; set; }
}

public sealed class PitchFitResult
{
    public List<FittedNote> Notes { get; init; } = [];

    public List<PitchDiagnostic> Diagnostics { get; init; } = [];
}

/// <summary>把音高音符拟合到乐器档案的可用按键（与 AutoYuanQin fit.ts 同构）。</summary>
public static class PitchFitter
{
    private static IEnumerable<InstrumentKeyMapping> SingleKeys(InstrumentProfile profile)
    {
        return profile.Mappings.Where(mapping => mapping.IsSingleKey);
    }

    private static IEnumerable<InstrumentKeyMapping> ChordKeys(InstrumentProfile profile)
    {
        return profile.Mappings.Where(mapping => mapping.Key.Length == 1 && mapping.IsChord);
    }

    private static (char Key, int Pitch)? NearestPitchKey(InstrumentProfile profile, int pitch)
    {
        (char Key, int Pitch)? best = null;
        foreach (var mapping in SingleKeys(profile))
        {
            var candidate = mapping.Pitches[0];
            if (best == null
                || Math.Abs(candidate - pitch) < Math.Abs(best.Value.Pitch - pitch)
                || (Math.Abs(candidate - pitch) == Math.Abs(best.Value.Pitch - pitch) && candidate < best.Value.Pitch))
            {
                best = (char.ToUpperInvariant(mapping.Key[0]), candidate);
            }
        }
        return best;
    }

    private static int ChooseTransposition(IReadOnlyList<PitchNote> notes, InstrumentProfile profile)
    {
        var bestOffset = 0;
        var bestCost = int.MaxValue;
        for (var offset = -36; offset <= 36; offset++)
        {
            var cost = 0;
            foreach (var note in notes)
            {
                var desired = note.Pitch + offset;
                var nearest = NearestPitchKey(profile, desired);
                if (nearest == null)
                {
                    throw new FormatException("乐器没有可用的单音键");
                }
                cost += Math.Abs(nearest.Value.Pitch - desired);
            }
            if (cost < bestCost || (cost == bestCost && Math.Abs(offset) < Math.Abs(bestOffset)))
            {
                bestCost = cost;
                bestOffset = offset;
            }
        }
        return bestOffset;
    }

    private static int PitchClass(int pitch) => ((pitch % 12) + 12) % 12;

    public static PitchFitResult FitNotes(IReadOnlyList<PitchNote> notes, InstrumentProfile profile, int userTranspose = 0)
    {
        if (!profile.IsPitched || !SingleKeys(profile).Any())
        {
            throw new FormatException("目标乐器 " + profile.Name + " 没有可用的音高键，不能拟合音高乐谱");
        }

        var shift = ChooseTransposition(notes, profile) + userTranspose;
        var fitted = new List<FittedNote>(notes.Count);
        foreach (var note in notes)
        {
            var transposedPitch = note.Pitch + shift;
            var nearest = NearestPitchKey(profile, transposedPitch);
            if (nearest == null)
            {
                throw new FormatException("乐器没有可用的单音键");
            }
            fitted.Add(new FittedNote
            {
                Source = note,
                TargetPitch = nearest.Value.Pitch,
                Key = nearest.Value.Key,
                ResidualDelta = nearest.Value.Pitch - transposedPitch
            });
        }

        var chordDiagnostics = new List<PitchDiagnostic>();
        ApplyChordKeys(fitted, profile, chordDiagnostics, shift);

        var diagnostics = new List<PitchDiagnostic>();
        if (shift != 0)
        {
            diagnostics.Add(new PitchDiagnostic("warning", "transpose", "为适配乐器，整体移调 " + shift + " 半音"));
        }
        var changes = fitted.Where(note => note.ResidualDelta != 0).ToList();
        if (changes.Count > 0)
        {
            var maxDelta = changes.Max(note => Math.Abs(note.ResidualDelta));
            diagnostics.Add(new PitchDiagnostic("warning", "nearest-pitch", changes.Count + " 个音不在乐器可演奏音高上，已就近匹配，最大偏移 " + maxDelta + " 半音"));
        }
        diagnostics.AddRange(chordDiagnostics);
        return new PitchFitResult { Notes = fitted, Diagnostics = diagnostics };
    }

    private static void ApplyChordKeys(
        List<FittedNote> notes,
        InstrumentProfile profile,
        List<PitchDiagnostic> diagnostics,
        int shift)
    {
        var groups = new Dictionary<string, List<FittedNote>>();
        foreach (var note in notes)
        {
            var key = note.Source.AbsoluteBeat + ":" + note.Source.Duration;
            if (!groups.TryGetValue(key, out var group))
            {
                group = [];
                groups[key] = group;
            }
            group.Add(note);
        }

        foreach (var group in groups.Values)
        {
            var targetPitchClasses = group.Select(note => PitchClass(note.TargetPitch)).Distinct().OrderBy(value => value).ToList();
            if (targetPitchClasses.Count < 2)
            {
                continue;
            }

            (InstrumentKeyMapping Chord, List<int> Covered, List<int> Extra, int Score)? best = null;
            foreach (var chord in ChordKeys(profile))
            {
                var chordClasses = chord.Pitches.Select(PitchClass).Distinct().OrderBy(value => value).ToList();
                var covered = targetPitchClasses.Where(chordClasses.Contains).ToList();
                var extra = chordClasses.Where(value => !targetPitchClasses.Contains(value)).ToList();
                var savings = covered.Count - 1;
                if (covered.Count < 2 || savings <= extra.Count)
                {
                    continue;
                }
                var score = savings - extra.Count;
                if (best == null || score > best.Value.Score
                    || (score == best.Value.Score && extra.Count < best.Value.Extra.Count)
                    || (score == best.Value.Score && extra.Count == best.Value.Extra.Count && covered.Count > best.Value.Covered.Count))
                {
                    best = (chord, covered, extra, score);
                }
            }
            if (best == null)
            {
                continue;
            }

            var chosen = best.Value;
            var chordClassSet = chosen.Chord.Pitches.Select(PitchClass).ToHashSet();
            foreach (var note in group)
            {
                var pitchClass = PitchClass(note.TargetPitch);
                if (!chordClassSet.Contains(pitchClass))
                {
                    continue;
                }
                var soundingPitch = chosen.Chord.Pitches.First(pitch => PitchClass(pitch) == pitchClass);
                note.Key = char.ToUpperInvariant(chosen.Chord.Key[0]);
                note.TargetPitch = soundingPitch;
                note.ResidualDelta = soundingPitch - (note.Source.Pitch + shift);
            }
            var label = chosen.Chord.Key;
            if (chosen.Extra.Count > 0)
            {
                diagnostics.Add(new PitchDiagnostic("warning", "chord-extra", "和弦键 " + label + " 比源谱多出音级 " + string.Join(",", chosen.Extra) + "，仍按匹配度使用"));
            }
            else if (chosen.Covered.Count < targetPitchClasses.Count)
            {
                diagnostics.Add(new PitchDiagnostic("warning", "chord-partial", "和弦键 " + label + " 只覆盖部分音，其余音继续用单键演奏"));
            }
        }
    }
}

/// <summary>一个键需要按下到抬起的毫秒区间。</summary>
public readonly record struct KeyInterval(char Key, double StartMs, double EndMs);

/// <summary>同一键多个区间重叠时的处理策略。</summary>
public enum KeyOverlapPolicy
{
    /// <summary>合并为一次连续按住（AutoYuanQin 新版音高谱语义）。</summary>
    Merge,

    /// <summary>每个音单独按下/抬起，重叠时提前释放前一个音（标准 MIDI 键盘谱语义）。</summary>
    Retrigger
}

/// <summary>唯一的键区间调度实现：输入毫秒级按下/抬起区间，输出排序好的按键事件与时长。</summary>
public static class PitchScheduler
{
    public const double KeyGapMs = 30;

    private readonly record struct TempoPoint(PitchFraction Beat, double Bpm);

    private static List<TempoPoint> BuildTempoPoints(double bpm, NoteDocument document)
    {
        if (double.IsNaN(bpm) || double.IsInfinity(bpm) || bpm <= 0)
        {
            throw new FormatException("非法 BPM " + bpm);
        }
        var points = new List<TempoPoint> { new(new PitchFraction(0), bpm) };
        foreach (var change in PitchNotation.SortTempoChanges(document.TempoChanges, document.TimeSignature))
        {
            if (double.IsNaN(change.Bpm) || double.IsInfinity(change.Bpm) || change.Bpm <= 0)
            {
                throw new FormatException("非法 BPM " + change.Bpm);
            }
            var last = points[^1];
            if (change.AbsoluteBeat == last.Beat)
            {
                points[^1] = last with { Bpm = change.Bpm };
            }
            else if (change.AbsoluteBeat > last.Beat)
            {
                points.Add(new TempoPoint(change.AbsoluteBeat, change.Bpm));
            }
        }
        return points;
    }

    private static double BeatToMs(PitchFraction beat, List<TempoPoint> points)
    {
        var ms = 0.0;
        var from = new PitchFraction(0);
        var bpm = points[0].Bpm;
        for (var i = 1; i < points.Count; i++)
        {
            var boundary = points[i].Beat;
            if (beat <= boundary)
            {
                break;
            }
            ms += (boundary - from).ToDouble() * 60000.0 / bpm;
            from = boundary;
            bpm = points[i].Bpm;
        }
        ms += (beat - from).ToDouble() * 60000.0 / bpm;
        return ms;
    }

    /// <summary>曲谱本身的时长（含音符与休止符，只看速度，与乐器、移调无关），供列表展示。</summary>
    public static double DocumentDurationMs(NoteDocument document)
    {
        if (DocumentEndBeat(document) is not { } end)
        {
            return 0;
        }
        var points = BuildTempoPoints(document.Bpm, document);
        return BeatToMs(end, points);
    }

    private static PitchFraction? DocumentEndBeat(NoteDocument document)
    {
        PitchFraction? end = null;
        foreach (var note in document.Notes)
        {
            var candidate = note.AbsoluteBeat + note.Duration;
            if (end == null || candidate > end.Value)
            {
                end = candidate;
            }
        }
        foreach (var rest in document.Rests)
        {
            var candidate = rest.AbsoluteBeat + rest.Duration;
            if (end == null || candidate > end.Value)
            {
                end = candidate;
            }
        }
        return end;
    }

    public static (PerformanceTimeline Timeline, List<PitchDiagnostic> Diagnostics) ScheduleKeys(IReadOnlyList<FittedNote> notes, NoteDocument document)
    {
        var points = BuildTempoPoints(document.Bpm, document);
        var intervals = notes.Select(note => new KeyInterval(
            note.Key,
            BeatToMs(note.Source.AbsoluteBeat, points),
            BeatToMs(note.Source.AbsoluteBeat + note.Source.Duration, points))).ToList();
        var totalDurationMs = DocumentEndBeat(document) is { } end ? BeatToMs(end, points) : 0;
        return Schedule(intervals, KeyOverlapPolicy.Merge, totalDurationMs);
    }

    public static (PerformanceTimeline Timeline, List<PitchDiagnostic> Diagnostics) Schedule(
        IReadOnlyList<KeyInterval> intervals,
        KeyOverlapPolicy policy,
        double totalDurationMs = 0)
    {
        var diagnostics = new List<PitchDiagnostic>();
        var timed = new List<(double AtMs, PerformanceEventType Type, char Key, int Seq)>();
        var seq = 0;
        void Emit(double atMs, PerformanceEventType type, char key)
        {
            timed.Add((atMs, type, key, ++seq));
        }

        foreach (var group in intervals.GroupBy(item => item.Key).OrderBy(item => item.Key))
        {
            var key = group.Key;
            var list = group.OrderBy(item => item.StartMs).ThenBy(item => item.EndMs).ToList();
            if (policy == KeyOverlapPolicy.Merge)
            {
                EmitMerged(list, key, diagnostics, Emit);
            }
            else
            {
                EmitRetriggered(list, key, Emit);
            }
        }

        var sorted = timed.OrderBy(item => item.AtMs).ThenBy(item => item.Seq).ToList();
        var events = sorted.Select(item => new PerformanceEvent(TimeSpan.FromMilliseconds(item.AtMs), item.Key, item.Type)).ToList();
        var lastMs = sorted.Count == 0 ? 0 : sorted[^1].AtMs;
        var durationMs = Math.Max(totalDurationMs, lastMs);
        return (new PerformanceTimeline(events, TimeSpan.FromMilliseconds(durationMs)), diagnostics);
    }

    private static void EmitMerged(
        List<KeyInterval> list,
        char key,
        List<PitchDiagnostic> diagnostics,
        Action<double, PerformanceEventType, char> emit)
    {
        var unique = list.Where((item, index) => index == 0 || item.StartMs != list[index - 1].StartMs || item.EndMs != list[index - 1].EndMs).ToList();
        var merged = new List<KeyInterval>();
        var overlapMerged = 0;
        foreach (var item in unique)
        {
            var normalized = item with { EndMs = Math.Max(item.StartMs, item.EndMs) };
            if (merged.Count > 0 && normalized.StartMs < merged[^1].EndMs)
            {
                overlapMerged++;
                merged[^1] = merged[^1] with { EndMs = Math.Max(merged[^1].EndMs, normalized.EndMs) };
            }
            else
            {
                merged.Add(normalized);
            }
        }
        for (var i = 0; i < merged.Count - 1; i++)
        {
            merged[i] = merged[i] with { EndMs = Math.Max(merged[i].StartMs, merged[i].EndMs - KeyGapMs) };
        }
        var retriggers = 0;
        for (var i = 0; i < merged.Count - 1; i++)
        {
            if (merged[i + 1].StartMs - merged[i].EndMs < KeyGapMs)
            {
                retriggers++;
            }
        }
        if (overlapMerged > 0)
        {
            diagnostics.Add(new PitchDiagnostic("warning", "key-overlap", overlapMerged + " 处同键重叠已合并为一次连续按键"));
        }
        if (retriggers > 0)
        {
            diagnostics.Add(new PitchDiagnostic("warning", "key-retrigger", retriggers + " 处同键重按间隔不足 " + KeyGapMs + "ms"));
        }
        foreach (var item in merged)
        {
            emit(item.StartMs, PerformanceEventType.KeyDown, key);
            emit(item.EndMs, PerformanceEventType.KeyUp, key);
        }
    }

    private static void EmitRetriggered(List<KeyInterval> list, char key, Action<double, PerformanceEventType, char> emit)
    {
        var hasHold = false;
        var holdStart = 0.0;
        var holdEnd = 0.0;
        foreach (var item in list)
        {
            var start = item.StartMs;
            var end = Math.Max(start, item.EndMs);
            if (hasHold)
            {
                // 仍在上一个音的按住区间内（含首尾相接）：在按下的 KeyGapMs 之前先松开，
                // 重叠时松开的时刻不能早于上一音的按下时刻。
                var upAt = start <= holdEnd ? Math.Max(holdStart, start - KeyGapMs) : holdEnd;
                emit(upAt, PerformanceEventType.KeyUp, key);
            }
            emit(start, PerformanceEventType.KeyDown, key);
            holdStart = start;
            holdEnd = end;
            hasHold = true;
        }
        if (hasHold)
        {
            emit(holdEnd, PerformanceEventType.KeyUp, key);
        }
    }
}
