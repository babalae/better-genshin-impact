using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace BetterGenshinImpact.GameTask.Music.Pitch;

/// <summary>简谱解析：@key/@octave/@bpm/@track 指令、和弦、休止、减时线、附点、显式拍数与三连音。</summary>
public static class PitchJianpuParser
{
    private static readonly Dictionary<char, int> LetterSemitones = new()
    {
        ['C'] = 0, ['D'] = 2, ['E'] = 4, ['F'] = 5, ['G'] = 7, ['A'] = 9, ['B'] = 11
    };

    private static readonly int[] MajorScale = [0, 2, 4, 5, 7, 9, 11];

    private sealed class TrackState
    {
        public string Name { get; init; } = "1";
        public PitchFraction Cursor { get; set; }
        public List<PitchNote> Notes { get; } = [];
        public int KeySemitone { get; set; }
        public int Octave { get; set; }
        public LastEvent? LastEvent { get; set; }
    }

    private sealed class LastEvent
    {
        public List<PitchNote> Notes { get; init; } = [];
        public bool Rest { get; init; }
        public PitchRest? RestEvent { get; init; }
    }

    public static NoteDocument Parse(IReadOnlyList<string> lines, double? bpm, string? timeSignature, int? ticks)
    {
        var source = string.Join("\n", lines);
        var signature = timeSignature ?? "4/4";
        var tickCount = ticks ?? 480;
        var index = 0;
        var line = 1;
        var column = 1;
        var initialBpm = bpm ?? 90;
        var defaultKeySemitone = 0;
        var defaultOctave = 4;
        var tempoChanges = new List<TempoChange>();
        var rests = new List<PitchRest>();
        var finishedTracks = new List<TrackState>();
        var nextTupletGroupId = 1;

        TrackState MakeTrack(string name) => new()
        {
            Name = name,
            Cursor = new PitchFraction(0),
            KeySemitone = defaultKeySemitone,
            Octave = defaultOctave
        };

        var current = MakeTrack("1");

        static char CharAt(string text, int at) => at >= 0 && at < text.Length ? text[at] : '\0';

        static bool IsSpace(char c) => c is ' ' or '\t' or '\r' or '\n';

        void Fail(string message) => throw new FormatException(message + "（第 " + line + " 行第 " + column + " 列）");

        char Advance()
        {
            var c = source[index];
            index++;
            if (c == '\n')
            {
                line++;
                column = 1;
            }
            else
            {
                column++;
            }
            return c;
        }

        void SkipSpaceAndComments()
        {
            while (index < source.Length)
            {
                var c = source[index];
                if (IsSpace(c))
                {
                    Advance();
                }
                else if (c == '/' && index + 1 < source.Length && source[index + 1] == '/')
                {
                    while (index < source.Length && source[index] != '\n')
                    {
                        Advance();
                    }
                }
                else
                {
                    break;
                }
            }
        }

        void Emit(int[] pitches, PitchFraction duration, bool rest, int? tupletGroupId = null, int? tupletSize = null)
        {
            if (rest)
            {
                var restEvent = new PitchRest(
                    current.Name,
                    PitchNotation.BeatToPosition(current.Cursor, signature),
                    duration,
                    current.Cursor)
                {
                    TupletGroupId = tupletGroupId,
                    TupletSize = tupletSize
                };
                rests.Add(restEvent);
                current.Cursor += duration;
                current.LastEvent = new LastEvent { Rest = true, RestEvent = restEvent };
                return;
            }
            var start = PitchNotation.BeatToPosition(current.Cursor, signature);
            var notation = new PitchNotationInfo(current.KeySemitone, current.Octave);
            var created = pitches.Select(pitch => new PitchNote
            {
                Pitch = pitch,
                Voice = current.Name,
                Start = start,
                Duration = duration,
                AbsoluteBeat = current.Cursor,
                Notation = notation,
                TupletGroupId = tupletGroupId,
                TupletSize = tupletSize
            }).ToList();
            current.Notes.AddRange(created);
            current.Cursor += duration;
            current.LastEvent = new LastEvent { Notes = created, Rest = false };
        }

        void ExtendLast()
        {
            var last = current.LastEvent ?? throw new FormatException("延音线前面没有音符");
            if (last.RestEvent != null)
            {
                var extended = last.RestEvent with { Duration = last.RestEvent.Duration + new PitchFraction(1) };
                var index = rests.IndexOf(last.RestEvent);
                if (index >= 0)
                {
                    rests[index] = extended;
                }
                current.LastEvent = new LastEvent { Rest = true, RestEvent = extended };
            }
            foreach (var note in last.Notes)
            {
                note.Duration += new PitchFraction(1);
            }
            current.Cursor += new PitchFraction(1);
        }

        (bool IsRest, int Pitch, int Consumed) ReadPitchSpec(string token, TrackState track)
        {
            var at = 0;
            var accidental = 0;
            while (at < token.Length && (token[at] == '#' || token[at] == 'b'))
            {
                accidental += token[at] == '#' ? 1 : -1;
                at++;
            }
            if (at >= token.Length || !"01234567".Contains(token[at]))
            {
                throw new FormatException("升降号后面应该是 1–7 的数字");
            }
            var digit = token[at];
            at++;
            var octaveShift = 0;
            while (at < token.Length && (token[at] == '\'' || token[at] == ','))
            {
                octaveShift += token[at] == '\'' ? 1 : -1;
                at++;
            }
            if (digit == '0')
            {
                if (accidental != 0 || octaveShift != 0)
                {
                    throw new FormatException("休止符不能带升降号或八度标记");
                }
                return (true, 0, at);
            }
            var degree = digit - '0';
            var pitch = 12 * (track.Octave + 1) + track.KeySemitone + MajorScale[degree - 1] + accidental + octaveShift * 12;
            if (pitch < 0 || pitch > 127)
            {
                throw new FormatException("音高超出 MIDI 范围");
            }
            return (false, pitch, at);
        }

        while (true)
        {
            SkipSpaceAndComments();
            if (index >= source.Length)
            {
                break;
            }
            var c = source[index];
            if (c == '|')
            {
                Advance();
                continue;
            }
            if (c == '@')
            {
                var token = "@";
                Advance();
                while (index < source.Length && !IsSpace(source[index]) && source[index] != '|')
                {
                    token += Advance();
                }
                var equal = token.IndexOf('=');
                if (equal < 0)
                {
                    Fail("指令缺少等号");
                }
                var name = token.Substring(1, equal - 1);
                var value = token[(equal + 1)..];
                if (name == "bpm")
                {
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var tempo) || tempo <= 0 || double.IsNaN(tempo) || double.IsInfinity(tempo))
                    {
                        Fail("非法 BPM");
                    }
                    tempoChanges.Add(new TempoChange { At = PitchNotation.BeatToPosition(current.Cursor, signature), AbsoluteBeat = current.Cursor, Bpm = tempo });
                }
                else if (name == "key")
                {
                    var semitone = ParseKeySemitone(value);
                    current.KeySemitone = semitone;
                    defaultKeySemitone = semitone;
                }
                else if (name == "octave")
                {
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var octave) || octave < -1 || octave > 8)
                    {
                        Fail("@octave 应为 -1 到 8 的整数");
                    }
                    current.Octave = octave;
                    defaultOctave = octave;
                }
                else if (name == "track")
                {
                    if (string.IsNullOrEmpty(value))
                    {
                        Fail("@track 缺少轨道名");
                    }
                    if (current.Notes.Count == 0 && current.Cursor == new PitchFraction(0))
                    {
                        current = MakeTrack(value);
                    }
                    else
                    {
                        finishedTracks.Add(current);
                        current = MakeTrack(value);
                    }
                }
                else
                {
                    Fail("未知指令 @" + name);
                }
                continue;
            }
            if (c == '-')
            {
                Advance();
                ExtendLast();
                continue;
            }
            if (c == '[')
            {
                Advance();
                var inner = string.Empty;
                while (index < source.Length && source[index] != ']')
                {
                    inner += Advance();
                }
                if (index >= source.Length)
                {
                    Fail("和弦没有闭合");
                }
                Advance();
                var suffix = string.Empty;
                while (index < source.Length && "_.:0123456789/".Contains(source[index]))
                {
                    suffix += Advance();
                }
                var duration = ParseDurationSuffix(suffix);
                var parts = SplitTokens(inner);
                if (parts.Count == 0)
                {
                    Fail("和弦不能为空");
                }
                var pitches = new List<int>();
                foreach (var part in parts)
                {
                    var spec = ReadPitchSpec(part, current);
                    if (spec.IsRest)
                    {
                        Fail("和弦内不能包含休止符");
                    }
                    if (spec.Consumed != part.Length)
                    {
                        Fail("和弦内不能写时值标记");
                    }
                    pitches.Add(spec.Pitch);
                }
                Emit(pitches.ToArray(), duration, false);
                continue;
            }
            if (c == '{')
            {
                Advance();
                var inner = string.Empty;
                while (index < source.Length && source[index] != '}')
                {
                    if (source[index] == '{')
                    {
                        Fail("不支持嵌套三连音");
                    }
                    inner += Advance();
                }
                if (index >= source.Length)
                {
                    Fail("三连音没有闭合");
                }
                Advance();
                var parts = SplitTokens(inner);
                if (parts.Count == 0)
                {
                    Fail("三连音不能为空");
                }
                var tupletGroupId = nextTupletGroupId++;
                var tupletSize = parts.Count;
                foreach (var part in parts)
                {
                    var spec = ReadPitchSpec(part, current);
                    var baseDuration = ParseDurationSuffix(part[spec.Consumed..]);
                    var duration = baseDuration * new PitchFraction(2, 3);
                    if (spec.IsRest)
                    {
                        Emit([], duration, true, tupletGroupId, tupletSize);
                    }
                    else
                    {
                        Emit([spec.Pitch], duration, false, tupletGroupId, tupletSize);
                    }
                }
                continue;
            }
            if (c == ']' || c == '}')
            {
                Fail("无法识别的符号 " + c);
            }
            var plain = string.Empty;
            while (index < source.Length)
            {
                var currentChar = source[index];
                if (IsSpace(currentChar) || currentChar is '|' or '[' or ']' or '{' or '}' or '-' or '@')
                {
                    break;
                }
                plain += Advance();
            }
            if (plain.Length == 0)
            {
                Fail("无法识别的符号 " + c);
            }
            if (plain.StartsWith("1=", StringComparison.Ordinal))
            {
                var semitone = ParseKeySemitone(plain[2..]);
                current.KeySemitone = semitone;
                defaultKeySemitone = semitone;
                continue;
            }
            var plainSpec = ReadPitchSpec(plain, current);
            var plainDuration = ParseDurationSuffix(plain[plainSpec.Consumed..]);
            if (plainSpec.IsRest)
            {
                Emit([], plainDuration, true);
            }
            else
            {
                Emit([plainSpec.Pitch], plainDuration, false);
            }
        }

        if (current.Notes.Count > 0)
        {
            finishedTracks.Add(current);
        }
        var notes = finishedTracks
            .SelectMany(track => track.Notes)
            .OrderBy(note => PitchNotation.PositionToBeat(note.Start, signature))
            .ThenBy(note => note.Voice, StringComparer.Ordinal)
            .ThenBy(note => note.Pitch)
            .ToList();
        return new NoteDocument
        {
            Bpm = initialBpm,
            TimeSignature = signature,
            Ticks = tickCount,
            Notes = notes,
            Rests = rests,
            TempoChanges = PitchNotation.SortTempoChanges(tempoChanges, signature)
        };
    }

    private static int ParseKeySemitone(string text)
    {
        var value = text.Trim();
        if (value.Length < 1)
        {
            throw new FormatException("调号写法错误");
        }
        var accidental = 0;
        var index = 0;
        if (value[0] == '#' || value[0] == 'b')
        {
            accidental += value[0] == '#' ? 1 : -1;
            index++;
        }
        if (index >= value.Length || !LetterSemitones.TryGetValue(value[index], out var semitone))
        {
            throw new FormatException("调号写法错误");
        }
        index++;
        while (index < value.Length)
        {
            if (value[index] == '#')
            {
                accidental++;
            }
            else if (value[index] == 'b')
            {
                accidental--;
            }
            else
            {
                throw new FormatException("调号写法错误");
            }
            index++;
        }
        return (semitone + accidental + 120) % 12;
    }

    private static PitchFraction ParseDurationSuffix(string text)
    {
        var index = 0;
        var halves = 0;
        var dots = 0;
        PitchFraction? explicitValue = null;
        while (index < text.Length)
        {
            var c = text[index];
            if (c == '_')
            {
                halves++;
                index++;
            }
            else if (c == '.')
            {
                dots++;
                index++;
            }
            else if (c == ':')
            {
                index++;
                var start = index;
                while (index < text.Length && text[index] != ':' && text[index] != '_' && text[index] != '.')
                {
                    index++;
                }
                if (index == start)
                {
                    throw new FormatException("显式时值缺少拍数");
                }
                explicitValue = PitchFraction.Parse(text[start..index]);
            }
            else
            {
                throw new FormatException("无法识别的时值符号 " + c);
            }
        }
        if (explicitValue.HasValue && (halves != 0 || dots != 0))
        {
            throw new FormatException("显式时值不能与减时线或附点叠加");
        }
        if (explicitValue.HasValue)
        {
            if (explicitValue.Value <= new PitchFraction(0))
            {
                throw new FormatException("时值必须大于 0");
            }
            return explicitValue.Value;
        }
        var baseValue = new PitchFraction(1);
        for (var i = 0; i < halves; i++)
        {
            baseValue *= new PitchFraction(1, 2);
        }
        var multiplier = new PitchFraction(1);
        for (var i = 1; i <= dots; i++)
        {
            multiplier += new PitchFraction(1, BigInteger.One << i);
        }
        return baseValue * multiplier;
    }

    private static List<string> SplitTokens(string text)
    {
        var result = new List<string>();
        var token = string.Empty;
        foreach (var c in text)
        {
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                if (token.Length > 0)
                {
                    result.Add(token);
                    token = string.Empty;
                }
            }
            else
            {
                token += c;
            }
        }
        if (token.Length > 0)
        {
            result.Add(token);
        }
        return result;
    }
}
