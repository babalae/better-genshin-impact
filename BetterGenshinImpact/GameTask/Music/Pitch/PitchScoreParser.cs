using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.GameTask.Music.Pitch;

public static class PitchScoreParser
{
    public static NoteDocument Parse(string type, IReadOnlyList<string> lines, double? bpm, string? timeSignature, int? ticks)
    {
        var signature = timeSignature ?? "4/4";
        var tickCount = ticks ?? 480;
        if (tickCount <= 0)
        {
            throw new FormatException("非法 ticks");
        }
        var document = type switch
        {
            "staff" => PitchStaffParser.Parse(lines, bpm, signature, tickCount),
            "jianpu" => PitchJianpuParser.Parse(lines, bpm, signature, tickCount),
            "midi" => PitchMidiParser.Parse(lines, bpm, signature, tickCount),
            _ => throw new FormatException("不支持的音高乐谱类型 " + type)
        };
        if (document.Notes.Count == 0)
        {
            throw new FormatException("曲谱没有音符");
        }
        if (document.Notes.Any(note => note.Duration <= new PitchFraction(0)))
        {
            throw new FormatException("音符时值必须大于 0");
        }
        if (document.TempoChanges.Any(change => double.IsNaN(change.Bpm) || double.IsInfinity(change.Bpm) || change.Bpm <= 0))
        {
            throw new FormatException("非法 BPM");
        }
        return document;
    }
}
