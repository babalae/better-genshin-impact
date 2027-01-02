using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace BetterGenshinImpact.GameTask.Music.Pitch;

/// <summary>ABC 五线谱解析器，文法与 AutoYuanQin 新版 staff 格式一致。</summary>
public static class PitchStaffParser
{
    private static readonly Dictionary<char, int> LetterSemitones = new()
    {
        ['C'] = 0, ['D'] = 2, ['E'] = 4, ['F'] = 5, ['G'] = 7, ['A'] = 9, ['B'] = 11
    };

    private static readonly Dictionary<char, int> StaffOctaveBase = new()
    {
        ['C'] = 60, ['D'] = 62, ['E'] = 64, ['F'] = 65, ['G'] = 67, ['A'] = 69, ['B'] = 71
    };

    private static readonly Dictionary<string, string[]> MajorKeySignatures = new()
    {
        ["C"] = [], ["G"] = ["F#"], ["D"] = ["F#", "C#"], ["A"] = ["F#", "C#", "G#"],
        ["E"] = ["F#", "C#", "G#", "D#"], ["B"] = ["F#", "C#", "G#", "D#", "A#"],
        ["F#"] = ["F#", "C#", "G#", "D#", "A#", "E#"], ["C#"] = ["F#", "C#", "G#", "D#", "A#", "E#", "B#"],
        ["F"] = ["Bb"], ["Bb"] = ["Bb", "Eb"], ["Eb"] = ["Bb", "Eb", "Ab"], ["Ab"] = ["Bb", "Eb", "Ab", "Db"],
        ["Db"] = ["Bb", "Eb", "Ab", "Db", "Gb"], ["Gb"] = ["Bb", "Eb", "Ab", "Db", "Gb", "Cb"], ["Cb"] = ["Bb", "Eb", "Ab", "Db", "Gb", "Cb", "Fb"]
    };

    private static readonly Dictionary<string, int> ModeToMajor = new()
    {
        ["ionian"] = 0, ["major"] = 0, ["dorian"] = -2, ["phrygian"] = -4, ["lydian"] = -5,
        ["mixolydian"] = -7, ["aeolian"] = -9, ["minor"] = -9, ["min"] = -9, ["locrian"] = -11
    };

    private const string LetterOrder = "CDEFGAB";

    private static readonly Dictionary<string, int> ModeRelativeLetterSteps = new()
    {
        ["major"] = 0, ["ionian"] = 0, ["dorian"] = -1, ["phrygian"] = -2, ["lydian"] = -3,
        ["mixolydian"] = -4, ["minor"] = -5, ["min"] = -5, ["aeolian"] = -5, ["locrian"] = -6
    };

    private static readonly Dictionary<string, string> StaffModeMap = new()
    {
        [""] = "major", ["maj"] = "major", ["major"] = "major", ["ion"] = "ionian", ["ionian"] = "ionian",
        ["m"] = "minor", ["min"] = "minor", ["minor"] = "minor", ["aeo"] = "aeolian", ["aeolian"] = "aeolian",
        ["dor"] = "dorian", ["dorian"] = "dorian", ["phr"] = "phrygian", ["phrygian"] = "phrygian",
        ["lyd"] = "lydian", ["lydian"] = "lydian", ["mix"] = "mixolydian", ["mixolydian"] = "mixolydian",
        ["loc"] = "locrian", ["locrian"] = "locrian"
    };

    private static readonly Dictionary<string, string> DecorationNames = new()
    {
        ["arpeggio"] = "arpeggio", ["arp"] = "arpeggio", ["trill"] = "trill", ["tr"] = "trill",
        ["mordent"] = "mordent", ["lowermordent"] = "mordent", ["pralltriller"] = "pralltriller",
        ["uppermordent"] = "pralltriller", ["turn"] = "turn", ["staccato"] = "staccato",
        ["staccatissimo"] = "staccatissimo", ["tenuto"] = "tenuto"
    };

    private static readonly HashSet<string> DynamicNames =
    [
        "p", "pp", "ppp", "pppp", "mp", "mf", "f", "ff", "fff", "ffff", "sf", "sfz", "fp",
        "sforzando", "piano", "forte", "accent", "marcato", "strongaccent"
    ];

    private static readonly Dictionary<int, int> TupletDefaultQ = new()
    {
        [2] = 3, [3] = 2, [4] = 3, [5] = 4, [6] = 4, [7] = 4, [8] = 3, [9] = 8
    };

    private static readonly PitchFraction OrnamentStep = new(1, 8);

    private static readonly PitchFraction GraceHalf = new(1, 2);

    private readonly record struct StaffPitch(int Pitch, char Letter, int Octave);

    private sealed class PendingGrace
    {
        public List<StaffPitch> Pitches { get; init; } = [];
        public PitchFraction Weight { get; init; } = new(1);
    }

    private sealed class VoiceEvent
    {
        public List<PitchNote> Notes { get; init; } = [];
        public bool Rest { get; init; }
        public bool Tied { get; set; }
    }

    private sealed class TupletState
    {
        public int Remaining { get; set; }
        public PitchFraction Factor { get; init; } = new(1);
        public int GroupId { get; init; }
        public int Size { get; init; }
    }

    private sealed class VoiceState
    {
        public string Name { get; init; } = "1";
        public PitchFraction Cursor { get; set; }
        public List<PitchNote> Notes { get; } = [];
        public Dictionary<char, int> KeySignature { get; set; } = [];
        public Dictionary<string, int> Accidentals { get; } = [];
        public List<PendingGrace> PendingGraces { get; } = [];
        public List<string> PendingDecorations { get; } = [];
        public TupletState? Tuplet { get; set; }
        public VoiceEvent? LastEvent { get; set; }
        public int SlurDepth { get; set; }
    }

    private sealed class MeterSegment
    {
        public PitchFraction StartBeat { get; init; }
        public string TimeSignature { get; set; } = "4/4";
        public PitchFraction BarBeats { get; set; }
        public int StartBar { get; init; }
    }

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\r' or '\n';

    private static bool IsDigit(char c) => c >= '0' && c <= '9';

    private static bool IsAsciiLetter(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

    private static Dictionary<char, int> CloneSignature(Dictionary<char, int> source) => new(source);

    private static string NormalizeMeter(string value)
    {
        var token = value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        return token switch { "C" => "4/4", "C|" => "2/2", _ => token };
    }

    private static int DefaultTupletQ(int count)
    {
        if (TupletDefaultQ.TryGetValue(count, out var known))
        {
            return known;
        }
        var q = 1;
        while (q * 2 < count)
        {
            q *= 2;
        }
        return q;
    }

    private static Dictionary<char, int> ParseStaffKey(string value)
    {
        var result = new Dictionary<char, int>();
        var tokens = value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var token = tokens.Length > 0 ? tokens[0] : string.Empty;
        if (token.Length == 0 || string.Equals(token, "none", StringComparison.OrdinalIgnoreCase))
        {
            return result;
        }
        var index = 0;
        var letter = char.ToUpperInvariant(token[0]);
        if (!LetterSemitones.ContainsKey(letter))
        {
            throw new FormatException("调号写法错误 " + value);
        }
        index++;
        var accidental = 0;
        while (index < token.Length && (token[index] == '#' || token[index] == 'b'))
        {
            accidental += token[index] == '#' ? 1 : -1;
            index++;
        }
        var modeText = index < token.Length ? token[index..].ToLowerInvariant() : string.Empty;
        if (modeText.Length == 0 && tokens.Length > 1)
        {
            var spaced = tokens[1].ToLowerInvariant();
            if (StaffModeMap.ContainsKey(spaced))
            {
                modeText = spaced;
            }
        }
        if (!StaffModeMap.TryGetValue(modeText, out var mode))
        {
            throw new FormatException("不支持的调式 " + modeText);
        }
        var tonic = ((LetterSemitones[letter] + accidental) % 12 + 12) % 12;
        var relativeIndex = (LetterOrder.IndexOf(letter) + ModeRelativeLetterSteps[mode] + 7) % 7;
        var relativeLetter = LetterOrder[relativeIndex];
        var relativeAccidental = ((tonic + ModeToMajor[mode]) % 12 + 12) % 12 - LetterSemitones[relativeLetter];
        if (relativeAccidental > 5)
        {
            relativeAccidental -= 12;
        }
        if (relativeAccidental < -6)
        {
            relativeAccidental += 12;
        }
        var relativeMajor = relativeLetter + (relativeAccidental > 0 ? new string('#', relativeAccidental) : new string('b', -relativeAccidental));
        if (!MajorKeySignatures.TryGetValue(relativeMajor, out var signature))
        {
            throw new FormatException("不支持的调号 " + value);
        }
        foreach (var item in signature)
        {
            result[item[0]] = item[1] == '#' ? 1 : -1;
        }
        return result;
    }

    private static double ParseTempo(string value)
    {
        var equal = value.LastIndexOf('=');
        var text = (equal >= 0 ? value[(equal + 1)..] : value).Trim();
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var bpm) || double.IsNaN(bpm) || double.IsInfinity(bpm) || bpm <= 0)
        {
            throw new FormatException("非法 BPM " + value);
        }
        return bpm;
    }

    private static (PitchFraction Value, int Next) ReadMultiplier(string text, int start)
    {
        var index = start;
        var numeratorText = string.Empty;
        while (index < text.Length && IsDigit(text[index]))
        {
            numeratorText += text[index++];
        }
        var slashes = 0;
        while (index < text.Length && text[index] == '/')
        {
            slashes++;
            index++;
        }
        var denominator = BigInteger.One;
        if (slashes == 1)
        {
            var denominatorText = string.Empty;
            while (index < text.Length && IsDigit(text[index]))
            {
                denominatorText += text[index++];
            }
            denominator = denominatorText.Length > 0 ? BigInteger.Parse(denominatorText, CultureInfo.InvariantCulture) : new BigInteger(2);
        }
        else if (slashes > 1)
        {
            denominator = BigInteger.One << slashes;
        }
        var numerator = numeratorText.Length > 0 ? BigInteger.Parse(numeratorText, CultureInfo.InvariantCulture) : BigInteger.One;
        if (denominator <= 0)
        {
            throw new FormatException("非法时值");
        }
        var value = new PitchFraction(numerator, denominator);
        if (value <= new PitchFraction(0))
        {
            throw new FormatException("时值必须大于 0");
        }
        return (value, index);
    }

    public static NoteDocument Parse(IReadOnlyList<string> lines, double? bpm, string? timeSignature, int? ticks)
    {
        var signature = timeSignature ?? "4/4";
        var unitLength = new PitchFraction(1, 4);
        var initialBpm = bpm ?? 120;
        var tickCount = ticks ?? 480;
        var defaultKeySignature = new Dictionary<char, int>();
        var voices = new Dictionary<string, VoiceState>();
        var tempoChanges = new List<TempoChange>();
        var diagnostics = new List<PitchDiagnostic>();
        var rests = new List<PitchRest>();
        var meters = new List<MeterSegment>
        {
            new() { StartBeat = new PitchFraction(0), TimeSignature = signature, BarBeats = PitchNotation.ParseTimeSignature(signature).BarBeats, StartBar = 1 }
        };
        var musicStarted = false;
        var nextTupletGroupId = 1;

        void Warn(string code, string message, int line, int column)
        {
            diagnostics.Add(new PitchDiagnostic("warning", code, message + "（第 " + line + " 行第 " + column + " 列）"));
        }

        VoiceState MakeVoice(string name) => new()
        {
            Name = name,
            Cursor = new PitchFraction(0),
            KeySignature = CloneSignature(defaultKeySignature)
        };

        VoiceState EnsureVoice(string name)
        {
            if (!voices.TryGetValue(name, out var voice))
            {
                voice = MakeVoice(name);
                voices[name] = voice;
            }
            return voice;
        }

        var currentVoice = EnsureVoice("1");

        PitchFraction UnitBeats() => new PitchFraction(4) * unitLength;

        ScorePosition PositionFor(PitchFraction beat)
        {
            var segment = meters[0];
            foreach (var candidate in meters)
            {
                if (candidate.StartBeat <= beat)
                {
                    segment = candidate;
                }
                else
                {
                    break;
                }
            }
            var delta = beat - segment.StartBeat;
            var barOffset = (delta.N * segment.BarBeats.D) / (delta.D * segment.BarBeats.N);
            var inBar = delta - new PitchFraction(barOffset) * segment.BarBeats;
            return new ScorePosition(segment.StartBar + (int)barOffset, inBar + new PitchFraction(1));
        }

        void AddMeterSegment(PitchFraction beat, string meter)
        {
            var barBeats = PitchNotation.ParseTimeSignature(meter).BarBeats;
            if (beat == new PitchFraction(0))
            {
                meters.Clear();
                meters.Add(new MeterSegment { StartBeat = new PitchFraction(0), TimeSignature = meter, BarBeats = barBeats, StartBar = 1 });
                return;
            }
            var last = meters[^1];
            if (beat == last.StartBeat)
            {
                last.TimeSignature = meter;
                last.BarBeats = barBeats;
                return;
            }
            var position = PositionFor(beat);
            meters.Add(new MeterSegment { StartBeat = beat, TimeSignature = meter, BarBeats = barBeats, StartBar = position.Bar });
        }

        void SetTempo(double value)
        {
            tempoChanges.Add(new TempoChange
            {
                At = new ScorePosition(1, new PitchFraction(1)),
                AbsoluteBeat = currentVoice.Cursor,
                Bpm = value
            });
        }

        void ApplyField(char fieldChar, string value, int line, int column)
        {
            var field = char.ToUpperInvariant(fieldChar);
            if (field == 'M')
            {
                var meter = NormalizeMeter(value);
                PitchNotation.ParseTimeSignature(meter);
                if (!musicStarted)
                {
                    signature = meter;
                    meters.Clear();
                    meters.Add(new MeterSegment { StartBeat = new PitchFraction(0), TimeSignature = meter, BarBeats = PitchNotation.ParseTimeSignature(meter).BarBeats, StartBar = 1 });
                }
                else
                {
                    AddMeterSegment(currentVoice.Cursor, meter);
                }
            }
            else if (field == 'L')
            {
                var token = value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
                var length = PitchFraction.Parse(token);
                if (length <= new PitchFraction(0))
                {
                    throw new FormatException("非法单位时值 " + value);
                }
                unitLength = length;
            }
            else if (field == 'Q')
            {
                SetTempo(ParseTempo(value));
            }
            else if (field == 'K')
            {
                var parsed = ParseStaffKey(value);
                if (!musicStarted)
                {
                    foreach (var voice in voices.Values)
                    {
                        voice.KeySignature = CloneSignature(parsed);
                        voice.Accidentals.Clear();
                    }
                    defaultKeySignature = parsed;
                }
                else
                {
                    currentVoice.KeySignature = parsed;
                    defaultKeySignature = parsed;
                    currentVoice.Accidentals.Clear();
                }
            }
            else if (field == 'V')
            {
                var name = value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "1";
                currentVoice = EnsureVoice(name);
            }
        }

        (int Pitch, char Letter, int Octave, int Next) ParseNoteAt(string text, int start, int line)
        {
            var index = start;
            int? explicitAccidental = null;
            while (index < text.Length && (text[index] == '^' || text[index] == '_' || text[index] == '='))
            {
                var c = text[index];
                if (c == '=')
                {
                    explicitAccidental = 0;
                    index++;
                }
                else if (c == '^')
                {
                    var count = 0;
                    while (index < text.Length && text[index] == '^')
                    {
                        count++;
                        index++;
                    }
                    explicitAccidental = count;
                }
                else
                {
                    var count = 0;
                    while (index < text.Length && text[index] == '_')
                    {
                        count++;
                        index++;
                    }
                    explicitAccidental = -count;
                }
            }
            if (index >= text.Length)
            {
                throw new FormatException("缺少音名（第 " + line + " 行）");
            }
            var rawLetter = text[index];
            var upper = char.ToUpperInvariant(rawLetter);
            if (!StaffOctaveBase.TryGetValue(upper, out var letterBase))
            {
                throw new FormatException("无法识别的音名 " + rawLetter + "（第 " + line + " 行）");
            }
            index++;
            var lower = rawLetter != upper;
            var baseNote = letterBase + (lower ? 12 : 0);
            while (index < text.Length && (text[index] == '\'' || text[index] == ','))
            {
                baseNote += text[index] == '\'' ? 12 : -12;
                index++;
            }
            var octave = 4 + (int)Math.Round((baseNote - letterBase) / 12.0);
            var accidentalKey = upper + ":" + (int)Math.Floor((baseNote - 60) / 12.0);
            int accidental;
            if (explicitAccidental.HasValue)
            {
                accidental = explicitAccidental.Value;
                currentVoice.Accidentals[accidentalKey] = accidental;
            }
            else if (currentVoice.Accidentals.TryGetValue(accidentalKey, out var remembered))
            {
                accidental = remembered;
            }
            else
            {
                accidental = currentVoice.KeySignature.TryGetValue(upper, out var keyAccidental) ? keyAccidental : 0;
            }
            var pitch = baseNote + accidental;
            if (pitch < 0 || pitch > 127)
            {
                throw new FormatException("音高超出 MIDI 范围（第 " + line + " 行）");
            }
            return (pitch, upper, octave, index);
        }

        int NeighborPitch(VoiceState voice, StaffPitch info, int direction)
        {
            var index = LetterOrder.IndexOf(info.Letter) + direction;
            var octave = info.Octave;
            while (index < 0)
            {
                index += 7;
                octave--;
            }
            while (index >= 7)
            {
                index -= 7;
                octave++;
            }
            var letter = LetterOrder[index];
            var accidental = voice.Accidentals.TryGetValue(letter + ":" + (octave - 4), out var acc)
                ? acc
                : voice.KeySignature.TryGetValue(letter, out var keyAcc) ? keyAcc : 0;
            var pitch = 12 * (octave + 1) + LetterSemitones[letter] + accidental;
            if (pitch < 0 || pitch > 127)
            {
                throw new FormatException("装饰音音高超出 MIDI 范围");
            }
            return pitch;
        }

        PitchNote PushPitch(VoiceState voice, PitchFraction atBeat, PitchFraction duration, int pitch)
        {
            var note = new PitchNote
            {
                Pitch = pitch,
                Voice = voice.Name,
                Start = new ScorePosition(1, new PitchFraction(1)),
                Duration = duration,
                AbsoluteBeat = atBeat
            };
            voice.Notes.Add(note);
            return note;
        }

        List<PitchNote> EmitOrnament(VoiceState voice, StaffPitch info, PitchFraction start, PitchFraction duration, string ornament)
        {
            var created = new List<PitchNote>();
            void Push(PitchFraction offset, PitchFraction length, int pitch)
            {
                created.Add(PushPitch(voice, start + offset, length, pitch));
            }
            var main = info.Pitch;
            var upper = NeighborPitch(voice, info, 1);
            if (ornament == "trill")
            {
                var steps = duration / OrnamentStep;
                var count = (int)(steps.N / steps.D);
                if (count < 1)
                {
                    count = 1;
                }
                if (count % 2 == 0)
                {
                    count++;
                }
                var stepDuration = duration / new PitchFraction(count);
                for (var i = 0; i < count; i++)
                {
                    Push(stepDuration * new PitchFraction(i), stepDuration, i % 2 == 0 ? main : upper);
                }
                return created;
            }
            if (ornament == "turn")
            {
                var lower = NeighborPitch(voice, info, -1);
                var quarter = duration / new PitchFraction(4);
                var pitches = new[] { upper, main, lower, main };
                for (var i = 0; i < pitches.Length; i++)
                {
                    Push(quarter * new PitchFraction(i), quarter, pitches[i]);
                }
                return created;
            }
            var lowerNeighbor = NeighborPitch(voice, info, -1);
            var third = duration / new PitchFraction(3);
            var unit = OrnamentStep < third ? OrnamentStep : third;
            var rest = duration - unit * new PitchFraction(2);
            var middle = ornament == "mordent" ? lowerNeighbor : upper;
            Push(new PitchFraction(0), unit, main);
            Push(unit, unit, middle);
            Push(unit * new PitchFraction(2), rest, main);
            return created;
        }

        void ConsumeTuplet(VoiceState voice)
        {
            if (voice.Tuplet == null)
            {
                return;
            }
            voice.Tuplet.Remaining--;
            if (voice.Tuplet.Remaining <= 0)
            {
                voice.Tuplet = null;
            }
        }

        void EmitEvent(List<StaffPitch> pitches, PitchFraction written, int line, int column)
        {
            var voice = currentVoice;
            var tuplet = voice.Tuplet;
            var start = voice.Cursor;
            var decorations = voice.PendingDecorations.ToList();
            voice.PendingDecorations.Clear();
            var graces = voice.PendingGraces.ToList();
            voice.PendingGraces.Clear();
            var isRest = pitches.Count == 0;
            if (isRest)
            {
                if (voice.LastEvent is { Tied: true, Rest: false })
                {
                    Warn("tie", "延音线后没有同音高的音符，已按原时值结束", line, column);
                }
                if (graces.Count > 0)
                {
                    Warn("grace", "装饰音后面是休止符，已忽略装饰音", line, column);
                }
                voice.LastEvent = new VoiceEvent { Rest = true, Tied = false };
                rests.Add(new PitchRest(voice.Name, new ScorePosition(1, new PitchFraction(1)), written, start)
                {
                    TupletGroupId = tuplet?.GroupId,
                    TupletSize = tuplet?.Size
                });
                voice.Cursor = start + written;
                ConsumeTuplet(voice);
                return;
            }

            var arpeggio = false;
            string? ornament = null;
            var lengthFactor = new PitchFraction(1);
            foreach (var decoration in decorations)
            {
                if (decoration == "arpeggio")
                {
                    arpeggio = true;
                }
                else if (decoration is "trill" or "mordent" or "pralltriller" or "turn")
                {
                    ornament = decoration;
                }
                else if (decoration == "staccato")
                {
                    lengthFactor = new PitchFraction(1, 2);
                }
                else if (decoration == "staccatissimo")
                {
                    lengthFactor = new PitchFraction(1, 4);
                }
            }

            var principalStart = start;
            var principalSlot = written;
            if (graces.Count > 0)
            {
                var totalWeight = new PitchFraction(0);
                foreach (var grace in graces)
                {
                    totalWeight += grace.Weight;
                }
                var graceTotal = written * GraceHalf;
                principalSlot = written - graceTotal;
                var graceStart = start;
                foreach (var grace in graces)
                {
                    var graceDuration = graceTotal * (grace.Weight / totalWeight);
                    foreach (var gracePitch in grace.Pitches)
                    {
                        PushPitch(voice, graceStart, graceDuration, gracePitch.Pitch);
                    }
                    graceStart += graceDuration;
                }
                principalStart = graceStart;
            }
            var soundingDuration = principalSlot * lengthFactor;
            var previous = voice.LastEvent is { Rest: false, Tied: true } ? voice.LastEvent : null;
            var tiedByPitch = new Dictionary<int, PitchNote>();
            if (previous != null)
            {
                foreach (var note in previous.Notes)
                {
                    tiedByPitch[note.Pitch] = note;
                }
            }
            var matchedTied = new HashSet<PitchNote>();
            var continuedNotes = new List<PitchNote>();
            var freshPitches = new List<StaffPitch>();
            var seenFresh = new HashSet<int>();
            foreach (var pitch in pitches)
            {
                if (tiedByPitch.TryGetValue(pitch.Pitch, out var tied) && !matchedTied.Contains(tied))
                {
                    tied.Duration += soundingDuration;
                    matchedTied.Add(tied);
                    continuedNotes.Add(tied);
                }
                else if (seenFresh.Add(pitch.Pitch))
                {
                    freshPitches.Add(pitch);
                }
            }
            if (previous != null)
            {
                foreach (var tied in previous.Notes)
                {
                    if (!matchedTied.Contains(tied))
                    {
                        Warn("tie", "延音线连接的音高没有紧接着重复，已按原时值结束", line, column);
                    }
                }
            }
            var arpeggioStep = new PitchFraction(0);
            if (arpeggio && freshPitches.Count > 1)
            {
                var fitted = soundingDuration / new PitchFraction(freshPitches.Count);
                arpeggioStep = OrnamentStep < fitted ? OrnamentStep : fitted;
                freshPitches = freshPitches.OrderBy(pitch => pitch.Pitch).ToList();
            }
            var freshNotes = new List<PitchNote>();
            for (var i = 0; i < freshPitches.Count; i++)
            {
                var offset = arpeggioStep * new PitchFraction(i);
                var noteStart = principalStart + offset;
                var noteDuration = soundingDuration - offset;
                if (ornament != null)
                {
                    freshNotes.AddRange(EmitOrnament(voice, freshPitches[i], noteStart, noteDuration, ornament));
                }
                else
                {
                    freshNotes.Add(PushPitch(voice, noteStart, noteDuration, freshPitches[i].Pitch));
                }
            }
            if (tuplet != null)
            {
                foreach (var note in freshNotes)
                {
                    note.TupletGroupId = tuplet.GroupId;
                    note.TupletSize = tuplet.Size;
                }
            }
            var eventNotes = new List<PitchNote>(continuedNotes);
            eventNotes.AddRange(freshNotes);
            voice.LastEvent = new VoiceEvent { Notes = eventNotes, Rest = false, Tied = false };
            voice.Cursor = start + written;
            ConsumeTuplet(voice);
        }

        void ParseGraceGroup(string inner, int line)
        {
            var index = 0;
            var found = 0;
            while (index < inner.Length)
            {
                while (index < inner.Length && (IsSpace(inner[index]) || inner[index] == '/'))
                {
                    index++;
                }
                if (index >= inner.Length)
                {
                    break;
                }
                var pitches = new List<StaffPitch>();
                if (inner[index] == '[')
                {
                    var close = inner.IndexOf(']', index + 1);
                    if (close < 0)
                    {
                        throw new FormatException("装饰音和弦没有闭合（第 " + line + " 行）");
                    }
                    var chord = inner.Substring(index + 1, close - index - 1);
                    var j = 0;
                    while (j < chord.Length)
                    {
                        if (IsSpace(chord[j]))
                        {
                            j++;
                            continue;
                        }
                        var note = ParseNoteAt(chord, j, line);
                        pitches.Add(new StaffPitch(note.Pitch, note.Letter, note.Octave));
                        j = note.Next;
                    }
                    if (pitches.Count == 0)
                    {
                        throw new FormatException("装饰音和弦不能为空（第 " + line + " 行）");
                    }
                    index = close + 1;
                }
                else
                {
                    if (!IsAsciiLetter(inner[index]) && inner[index] != '^' && inner[index] != '_' && inner[index] != '=')
                    {
                        throw new FormatException("装饰音只能包含音符（第 " + line + " 行）");
                    }
                    var note = ParseNoteAt(inner, index, line);
                    pitches.Add(new StaffPitch(note.Pitch, note.Letter, note.Octave));
                    index = note.Next;
                }
                var weight = new PitchFraction(1);
                if (index < inner.Length && (IsDigit(inner[index]) || inner[index] == '/'))
                {
                    var multiplier = ReadMultiplier(inner, index);
                    weight = multiplier.Value;
                    index = multiplier.Next;
                }
                currentVoice.PendingGraces.Add(new PendingGrace { Pitches = pitches, Weight = weight });
                found++;
            }
            if (found == 0)
            {
                throw new FormatException("装饰音不能为空（第 " + line + " 行）");
            }
        }

        void ParseBodyLine(string text, int lineNumber)
        {
            var index = 0;
            while (index < text.Length)
            {
                var c = text[index];
                if (IsSpace(c))
                {
                    index++;
                    continue;
                }
                if (c == '%')
                {
                    break;
                }
                if (c == '|' || c == ':')
                {
                    currentVoice.Accidentals.Clear();
                    while (index < text.Length && (text[index] == '|' || text[index] == ':'))
                    {
                        index++;
                    }
                    if (index < text.Length && text[index] == ']')
                    {
                        index++;
                    }
                    continue;
                }
                if (c == '[' && index + 1 < text.Length && text[index + 1] == '|')
                {
                    currentVoice.Accidentals.Clear();
                    index += 2;
                    continue;
                }
                if (c == '!' || c == '+')
                {
                    var close = text.IndexOf(c, index + 1);
                    if (close < 0)
                    {
                        Warn("decoration", "装饰标记没有闭合，已忽略", lineNumber, index + 1);
                        break;
                    }
                    var name = text.Substring(index + 1, close - index - 1).Trim().ToLowerInvariant();
                    if (DecorationNames.TryGetValue(name, out var mapped))
                    {
                        currentVoice.PendingDecorations.Add(mapped);
                    }
                    else if (DynamicNames.Contains(name))
                    {
                        Warn("unsupported-technique", "游戏乐器无法改变力度，已忽略 " + name + "，按原谱时值演奏", lineNumber, index + 1);
                    }
                    else if (name == "fermata")
                    {
                        Warn("decoration", "延长记号没有固定时值，已按原谱时值演奏", lineNumber, index + 1);
                    }
                    else if (name == "breath")
                    {
                        Warn("decoration", "换气记号无法在游戏内表现，已忽略", lineNumber, index + 1);
                    }
                    else
                    {
                        Warn("decoration", "不支持装饰 " + name + "，已忽略", lineNumber, index + 1);
                    }
                    index = close + 1;
                    continue;
                }
                if (c == '{')
                {
                    var close = text.IndexOf('}', index + 1);
                    if (close < 0)
                    {
                        throw new FormatException("装饰音没有闭合（第 " + lineNumber + " 行）");
                    }
                    ParseGraceGroup(text.Substring(index + 1, close - index - 1), lineNumber);
                    index = close + 1;
                    continue;
                }
                if (c == '(')
                {
                    if (index + 1 < text.Length && IsDigit(text[index + 1]))
                    {
                        index++;
                        var countText = string.Empty;
                        while (index < text.Length && IsDigit(text[index]))
                        {
                            countText += text[index++];
                        }
                        if (!int.TryParse(countText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count < 2)
                        {
                            throw new FormatException("非法连音数（第 " + lineNumber + " 行）");
                        }
                        var inTimeText = string.Empty;
                        var affectedText = string.Empty;
                        if (index < text.Length && text[index] == ':')
                        {
                            index++;
                            while (index < text.Length && IsDigit(text[index]))
                            {
                                inTimeText += text[index++];
                            }
                            if (index < text.Length && text[index] == ':')
                            {
                                index++;
                                while (index < text.Length && IsDigit(text[index]))
                                {
                                    affectedText += text[index++];
                                }
                            }
                        }
                        var inTime = inTimeText.Length > 0 ? int.Parse(inTimeText, CultureInfo.InvariantCulture) : DefaultTupletQ(count);
                        var affected = affectedText.Length > 0 ? int.Parse(affectedText, CultureInfo.InvariantCulture) : count;
                        if (inTime <= 0)
                        {
                            throw new FormatException("非法连音比例（第 " + lineNumber + " 行）");
                        }
                        if (affected <= 0)
                        {
                            throw new FormatException("非法连音音符数（第 " + lineNumber + " 行）");
                        }
                        currentVoice.Tuplet = new TupletState
                        {
                            Remaining = affected,
                            Factor = new PitchFraction(inTime, count),
                            GroupId = nextTupletGroupId++,
                            Size = affected
                        };
                    }
                    else
                    {
                        currentVoice.SlurDepth++;
                        Warn("slur", "游戏乐器无法连奏，圆滑线按普通逐音演奏", lineNumber, index + 1);
                        index++;
                    }
                    continue;
                }
                if (c == ')')
                {
                    if (currentVoice.SlurDepth > 0)
                    {
                        currentVoice.SlurDepth--;
                    }
                    else
                    {
                        Warn("slur", "多余的圆滑线结束括号，已忽略", lineNumber, index + 1);
                    }
                    index++;
                    continue;
                }
                if (c == '-')
                {
                    var last = currentVoice.LastEvent;
                    if (last != null && !last.Rest)
                    {
                        last.Tied = true;
                    }
                    else
                    {
                        Warn("tie", "延音线前面没有可延长的音符，已忽略", lineNumber, index + 1);
                    }
                    index++;
                    continue;
                }
                if (c == '[')
                {
                    var close = text.IndexOf(']', index + 1);
                    if (close < 0)
                    {
                        throw new FormatException("和弦或行内字段没有闭合（第 " + lineNumber + " 行）");
                    }
                    var inner = text.Substring(index + 1, close - index - 1);
                    if (inner.Length >= 2 && IsAsciiLetter(inner[0]) && inner[1] == ':')
                    {
                        ApplyField(inner[0], inner[2..], lineNumber, index + 1);
                        index = close + 1;
                        continue;
                    }
                    var chordPitches = new List<StaffPitch>();
                    var j = 0;
                    while (j < inner.Length)
                    {
                        if (IsSpace(inner[j]))
                        {
                            j++;
                            continue;
                        }
                        var chordNote = ParseNoteAt(inner, j, lineNumber);
                        chordPitches.Add(new StaffPitch(chordNote.Pitch, chordNote.Letter, chordNote.Octave));
                        j = chordNote.Next;
                    }
                    if (chordPitches.Count == 0)
                    {
                        throw new FormatException("和弦不能为空（第 " + lineNumber + " 行）");
                    }
                    var chordMultiplier = ReadMultiplier(text, close + 1);
                    var chordFactor = currentVoice.Tuplet?.Factor ?? new PitchFraction(1);
                    EmitEvent(chordPitches, UnitBeats() * chordMultiplier.Value * chordFactor, lineNumber, index + 1);
                    index = chordMultiplier.Next;
                    continue;
                }
                if (c == 'z' || c == 'x')
                {
                    var restMultiplier = ReadMultiplier(text, index + 1);
                    var restFactor = currentVoice.Tuplet?.Factor ?? new PitchFraction(1);
                    EmitEvent([], UnitBeats() * restMultiplier.Value * restFactor, lineNumber, index + 1);
                    index = restMultiplier.Next;
                    continue;
                }
                if (c == ']' || c == '}')
                {
                    throw new FormatException("无法识别的符号 " + c + "（第 " + lineNumber + " 行）");
                }
                var single = ParseNoteAt(text, index, lineNumber);
                var singleMultiplier = ReadMultiplier(text, single.Next);
                var singleFactor = currentVoice.Tuplet?.Factor ?? new PitchFraction(1);
                EmitEvent([new StaffPitch(single.Pitch, single.Letter, single.Octave)], UnitBeats() * singleMultiplier.Value * singleFactor, lineNumber, index + 1);
                index = singleMultiplier.Next;
            }
        }

        for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
        {
            var raw = lines[lineIndex];
            var trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('%'))
            {
                continue;
            }
            if (trimmed.Length >= 2 && trimmed[0] >= 'A' && trimmed[0] <= 'Z' && trimmed[1] == ':')
            {
                ApplyField(trimmed[0], trimmed[2..], lineIndex + 1, 1);
                continue;
            }
            musicStarted = true;
            ParseBodyLine(raw, lineIndex + 1);
        }

        foreach (var voice in voices.Values)
        {
            foreach (var note in voice.Notes)
            {
                note.Start = PositionFor(note.AbsoluteBeat);
            }
        }
        foreach (var change in tempoChanges)
        {
            change.At = PositionFor(change.AbsoluteBeat);
        }
        for (var i = 0; i < rests.Count; i++)
        {
            rests[i] = rests[i] with { Start = PositionFor(rests[i].AbsoluteBeat) };
        }
        var notes = voices.Values
            .SelectMany(voice => voice.Notes)
            .OrderBy(note => note.AbsoluteBeat)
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
            Diagnostics = diagnostics,
            TempoChanges = PitchNotation.SortTempoChanges(tempoChanges, signature)
        };
    }
}
