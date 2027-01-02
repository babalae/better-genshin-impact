using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BetterGenshinImpact.GameTask.Music.Pitch;

/// <summary>新版 MIDI 音符行解析：voice|startTick|durationTick|pitch 与 @tempo|tick|bpm。</summary>
public static class PitchMidiParser
{
    public static NoteDocument Parse(IReadOnlyList<string> lines, double? bpm, string? timeSignature, int? ticks)
    {
        var signature = timeSignature ?? "4/4";
        var tickCount = ticks ?? 480;
        if (tickCount <= 0)
        {
            throw new FormatException("非法 ticks");
        }
        var initialBpm = bpm ?? 120;
        var notes = new List<PitchNote>();
        var tempoChanges = new List<TempoChange>();
        for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
        {
            var text = lines[lineIndex].Trim();
            if (string.IsNullOrEmpty(text) || text.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }
            var parts = text.Split('|').Select(part => part.Trim()).ToArray();
            if (parts[0] == "@tempo")
            {
                if (parts.Length != 3
                    || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var tick)
                    || tick < 0
                    || !TryParseDouble(parts[2], out var tempo)
                    || tempo <= 0)
                {
                    throw new FormatException("非法 MIDI 变速（第 " + (lineIndex + 1) + " 行）");
                }
                var tempoBeat = new PitchFraction(tick, tickCount);
                tempoChanges.Add(new TempoChange { At = PitchNotation.BeatToPosition(tempoBeat, signature), AbsoluteBeat = tempoBeat, Bpm = tempo });
                continue;
            }
            if (parts.Length != 4
                || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var startTick)
                || startTick < 0
                || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var durationTick)
                || durationTick <= 0
                || !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pitch)
                || pitch < 0 || pitch > 127)
            {
                throw new FormatException("MIDI 音符行应为 voice|startTick|durationTick|pitch（第 " + (lineIndex + 1) + " 行）");
            }
            var voice = string.IsNullOrEmpty(parts[0]) ? "1" : parts[0];
            var beat = new PitchFraction(startTick, tickCount);
            notes.Add(new PitchNote
            {
                Pitch = pitch,
                Voice = voice,
                Start = PitchNotation.BeatToPosition(beat, signature),
                Duration = new PitchFraction(durationTick, tickCount),
                AbsoluteBeat = beat
            });
        }
        var sorted = notes
            .OrderBy(note => note.AbsoluteBeat)
            .ThenBy(note => note.Voice, StringComparer.Ordinal)
            .ThenBy(note => note.Pitch)
            .ToList();
        return new NoteDocument
        {
            Bpm = initialBpm,
            TimeSignature = signature,
            Ticks = tickCount,
            Notes = sorted,
            TempoChanges = PitchNotation.SortTempoChanges(tempoChanges, signature)
        };
    }

    private static bool TryParseDouble(string text, out double value)
    {
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
