using BetterGenshinImpact.GameTask.Music.Model;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace BetterGenshinImpact.GameTask.Music.Pitch;

/// <summary>精确拍位用的有理数，分母始终为正且已约分。</summary>
public readonly struct PitchFraction : IEquatable<PitchFraction>, IComparable<PitchFraction>
{
    public PitchFraction(BigInteger numerator) : this(numerator, BigInteger.One)
    {
    }

    public PitchFraction(BigInteger numerator, BigInteger denominator)
    {
        if (denominator.IsZero)
        {
            throw new DivideByZeroException("分母为零");
        }

        if (denominator.Sign < 0)
        {
            numerator = -numerator;
            denominator = -denominator;
        }

        var gcd = BigInteger.GreatestCommonDivisor(numerator, denominator);
        if (gcd.IsZero)
        {
            gcd = BigInteger.One;
        }

        N = numerator / gcd;
        D = denominator / gcd;
    }

    public BigInteger N { get; }

    public BigInteger D { get; }

    public static implicit operator PitchFraction(int value) => new(value);

    public static PitchFraction operator +(PitchFraction a, PitchFraction b) => new(a.N * b.D + b.N * a.D, a.D * b.D);

    public static PitchFraction operator -(PitchFraction a, PitchFraction b) => new(a.N * b.D - b.N * a.D, a.D * b.D);

    public static PitchFraction operator *(PitchFraction a, PitchFraction b) => new(a.N * b.N, a.D * b.D);

    public static PitchFraction operator /(PitchFraction a, PitchFraction b)
    {
        if (b.N.IsZero)
        {
            throw new DivideByZeroException("分母为零");
        }
        return new PitchFraction(a.N * b.D, a.D * b.N);
    }

    public static PitchFraction operator -(PitchFraction a) => new(-a.N, a.D);

    public static bool operator ==(PitchFraction a, PitchFraction b) => a.N == b.N && a.D == b.D;

    public static bool operator !=(PitchFraction a, PitchFraction b) => !(a == b);

    public static bool operator <(PitchFraction a, PitchFraction b) => a.CompareTo(b) < 0;

    public static bool operator >(PitchFraction a, PitchFraction b) => a.CompareTo(b) > 0;

    public static bool operator <=(PitchFraction a, PitchFraction b) => a.CompareTo(b) <= 0;

    public static bool operator >=(PitchFraction a, PitchFraction b) => a.CompareTo(b) >= 0;

    public static PitchFraction Parse(string text)
    {
        var value = text.Trim();
        var slash = value.IndexOf('/');
        if (slash >= 0)
        {
            if (value.IndexOf('/', slash + 1) >= 0)
            {
                throw new FormatException("非法分数 " + text);
            }
            var n = BigInteger.Parse(value[..slash].Trim(), CultureInfo.InvariantCulture);
            var d = BigInteger.Parse(value[(slash + 1)..].Trim(), CultureInfo.InvariantCulture);
            return new PitchFraction(n, d);
        }
        return new PitchFraction(BigInteger.Parse(value, CultureInfo.InvariantCulture));
    }

    public static bool TryParse(string text, out PitchFraction value)
    {
        try
        {
            value = Parse(text);
            return true;
        }
        catch (Exception e) when (e is FormatException or DivideByZeroException or OverflowException)
        {
            value = default;
            return false;
        }
    }

    public double ToDouble() => (double)N / (double)D;

    public int CompareTo(PitchFraction other) => (N * other.D).CompareTo(other.N * D);

    public bool Equals(PitchFraction other) => N == other.N && D == other.D;

    public override bool Equals(object? obj) => obj is PitchFraction other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(N, D);

    public override string ToString() => D.IsOne ? N.ToString(CultureInfo.InvariantCulture) : N.ToString(CultureInfo.InvariantCulture) + "/" + D.ToString(CultureInfo.InvariantCulture);
}

public readonly record struct ScorePosition(int Bar, PitchFraction Beat);

public readonly record struct PitchNotationInfo(int KeyTonic, int KeyOctave);

public sealed class PitchNote
{
    public int Pitch { get; set; }

    public string Voice { get; set; } = "1";

    public ScorePosition Start { get; set; }

    public PitchFraction Duration { get; set; }

    /// <summary>相对全曲起点的绝对拍位；是音符时间的唯一权威值，Start 仅用于显示小节/拍位。</summary>
    public PitchFraction AbsoluteBeat { get; set; }

    /// <summary>简谱音符记录所属调号主音与基准八度；五线谱/MIDI 为 null。</summary>
    public PitchNotationInfo? Notation { get; set; }

    /// <summary>连音组标识（同一份文档内唯一）；非连音为 null。</summary>
    public int? TupletGroupId { get; set; }

    /// <summary>连音组的记谱项数量（和弦、休止符各算一项）。</summary>
    public int? TupletSize { get; set; }
}

public sealed record PitchRest(string Voice, ScorePosition Start, PitchFraction Duration, PitchFraction AbsoluteBeat)
{
    public int? TupletGroupId { get; init; }

    public int? TupletSize { get; init; }
}

public sealed class TempoChange
{
    public ScorePosition At { get; set; }

    public PitchFraction AbsoluteBeat { get; set; }

    public double Bpm { get; set; }
}

public sealed class NoteDocument
{
    public double Bpm { get; set; } = 120;

    public string TimeSignature { get; set; } = "4/4";

    public int Ticks { get; set; } = 480;

    public List<PitchNote> Notes { get; set; } = [];

    public List<TempoChange> TempoChanges { get; set; } = [];

    public List<PitchRest> Rests { get; set; } = [];

    public List<PitchDiagnostic> Diagnostics { get; set; } = [];
}

public sealed record PitchDiagnostic(string Severity, string Code, string Message);

public readonly record struct TimeSignatureInfo(int Numerator, int Denominator, PitchFraction BarBeats);

public static class PitchNotation
{
    public static TimeSignatureInfo ParseTimeSignature(string text)
    {
        var parts = (text ?? string.Empty).Trim().Split('/');
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var numerator)
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var denominator)
            || numerator <= 0 || denominator <= 0)
        {
            throw new FormatException("非法拍号 " + text);
        }
        return new TimeSignatureInfo(numerator, denominator, new PitchFraction(4 * numerator, denominator));
    }

    public static PitchFraction PositionToBeat(ScorePosition position, string timeSignature)
    {
        if (position.Bar < 1)
        {
            throw new FormatException("非法小节 " + position.Bar);
        }
        var barBeats = ParseTimeSignature(timeSignature).BarBeats;
        var offset = position.Beat - new PitchFraction(1);
        if (offset < new PitchFraction(0))
        {
            throw new FormatException("拍位不能小于 1");
        }
        return new PitchFraction(position.Bar - 1) * barBeats + offset;
    }

    public static ScorePosition BeatToPosition(PitchFraction beat, string timeSignature)
    {
        if (beat < new PitchFraction(0))
        {
            throw new FormatException("绝对拍位不能小于 0");
        }
        var barBeats = ParseTimeSignature(timeSignature).BarBeats;
        var barIndex = (beat.N * barBeats.D) / (beat.D * barBeats.N);
        var inBar = beat - new PitchFraction(barIndex) * barBeats;
        return new ScorePosition((int)barIndex + 1, inBar + new PitchFraction(1));
    }

    public static List<TempoChange> SortTempoChanges(IEnumerable<TempoChange> changes, string timeSignature)
    {
        return changes
            .Select((change, seq) => (change, seq))
            .OrderBy(x => x.change.AbsoluteBeat)
            .ThenBy(x => x.seq)
            .Select(x => x.change)
            .ToList();
    }

    /// <summary>记谱显示用的节奏标记：1=全音符、2=二分、4=四分、8=八分……</summary>
    public readonly record struct RhythmMarks(double NoteType, bool IsDotted, bool IsTuplet);

    private static readonly int[] NoteTypes = [1, 2, 4, 8, 16, 32, 64, 128];

    /// <summary>
    /// 由精确时值推导节奏标记：先按普通音符/附点匹配，再按三连音（写出时值 × 2/3）匹配；
    /// 无法表示时（装饰音等非常规时值）退回最接近的普通音符，只影响显示。
    /// </summary>
    public static RhythmMarks DescribeRhythm(PitchFraction duration)
    {
        if (duration <= new PitchFraction(0))
        {
            return new RhythmMarks(4, false, false);
        }

        foreach (var isTuplet in new[] { false, true })
        {
            var written = isTuplet ? duration / new PitchFraction(2, 3) : duration;
            foreach (var noteType in NoteTypes)
            {
                var plain = new PitchFraction(4, noteType);
                if (written == plain)
                {
                    return new RhythmMarks(noteType, false, isTuplet);
                }
                if (written == plain * new PitchFraction(3, 2))
                {
                    return new RhythmMarks(noteType, true, isTuplet);
                }
            }
        }

        var quarters = duration.ToDouble();
        var bestType = 4;
        var bestDotted = false;
        var bestDelta = double.PositiveInfinity;
        foreach (var noteType in NoteTypes)
        {
            var plain = 4.0 / noteType;
            foreach (var dotted in new[] { false, true })
            {
                var delta = Math.Abs(plain * (dotted ? 1.5 : 1.0) - quarters);
                if (delta < bestDelta)
                {
                    bestDelta = delta;
                    bestType = noteType;
                    bestDotted = dotted;
                }
            }
        }
        return new RhythmMarks(bestType, bestDotted, false);
    }
}

/// <summary>把 MIDI 音高按简谱调号主音与基准八度换算为数字与八度点偏移。</summary>
public static class PitchNumberedNotation
{
    public static (int Digit, bool Sharp) ToNumbered(int midi, int keyTonic = 0)
    {
        var interval = ((midi - keyTonic) % 12 + 12) % 12;
        return interval switch
        {
            0 => (1, false),
            1 => (1, true),
            2 => (2, false),
            3 => (2, true),
            4 => (3, false),
            5 => (4, false),
            6 => (4, true),
            7 => (5, false),
            8 => (5, true),
            9 => (6, false),
            10 => (6, true),
            11 => (7, false),
            _ => (1, false)
        };
    }

    public static int OctaveOffset(int midi, int keyTonic = 0, int keyOctave = 4)
    {
        return (int)Math.Floor((midi - keyTonic) / 12.0) - keyOctave - 1;
    }
}

/// <summary>内置乐器档案种子（与 AutoYuanQin src/domain/instruments/data.ts 同源）。</summary>
/// <remarks>
/// 仅用于首次运行时写入用户档案；之后用户档案（<see cref="InstrumentProfile"/>）就是唯一模型，
/// 音高拟合与标准 .mid 键盘映射都直接消费它。鼓类档案只保留标准 .mid 可用的 21 键键盘映射。
/// </remarks>
public static class BuiltInInstruments
{
    public const string DefaultName = "风物之诗琴";

    private static readonly (char Key, int[] Pitches)[] NaturalHigh =
    [
        ('Q', [72]), ('W', [74]), ('E', [76]), ('R', [77]), ('T', [79]), ('Y', [81]), ('U', [83])
    ];

    private static readonly (char Key, int[] Pitches)[] NaturalMiddle =
    [
        ('A', [60]), ('S', [62]), ('D', [64]), ('F', [65]), ('G', [67]), ('H', [69]), ('J', [71])
    ];

    private static readonly (char Key, int[] Pitches)[] NaturalLow =
    [
        ('Z', [48]), ('X', [50]), ('C', [52]), ('V', [53]), ('B', [55]), ('N', [57]), ('M', [59])
    ];

    private static readonly (char Key, int[] Pitches)[] NaturalKeys = [.. NaturalHigh, .. NaturalMiddle, .. NaturalLow];

    private static readonly (char Key, int[] Pitches)[] ChordRow =
    [
        ('Q', [48, 52, 55]), ('W', [50, 53, 57]), ('E', [52, 55, 59]), ('R', [53, 57, 60]),
        ('T', [55, 59, 62]), ('Y', [57, 60, 64]), ('U', [59, 62, 65])
    ];

    private static readonly (char Key, int[] Pitches)[] ChordLyreKeys = [.. ChordRow, .. NaturalMiddle, .. NaturalLow];

    private static readonly (char Key, int[] Pitches)[] HornKeys =
    [
        ('Q', [60]), ('W', [62]), ('E', [64]), ('R', [65]), ('T', [67]), ('Y', [69]), ('U', [71]),
        ('A', [48]), ('S', [50]), ('D', [52]), ('F', [53]), ('G', [55]), ('H', [57]), ('J', [59])
    ];

    private static readonly (char Key, int[] Pitches)[] VintageKeys =
    [
        ('Q', [72]), ('W', [73]), ('E', [75]), ('R', [77]), ('T', [79]), ('Y', [80]), ('U', [82]),
        ('A', [60]), ('S', [62]), ('D', [63]), ('F', [65]), ('G', [67]), ('H', [69]), ('J', [70]),
        ('Z', [48]), ('X', [50]), ('C', [51]), ('V', [53]), ('B', [55]), ('N', [57]), ('M', [58])
    ];

    private static readonly (char Key, int[] Pitches)[] StandardKeyboard =
    [
        ('Z', [48]), ('X', [50]), ('C', [52]), ('V', [53]), ('B', [55]), ('N', [57]), ('M', [59]),
        ('A', [60]), ('S', [62]), ('D', [64]), ('F', [65]), ('G', [67]), ('H', [69]), ('J', [71]),
        ('Q', [72]), ('W', [74]), ('E', [76]), ('R', [77]), ('T', [79]), ('Y', [81]), ('U', [83])
    ];

    /// <summary>每次返回一份全新的档案副本，调用方可以直接交给用户档案集合。</summary>
    public static IReadOnlyList<InstrumentProfile> CreateAll()
    {
        return
        [
            Create("风物之诗琴", ["风物诗琴"], "pitched", NaturalKeys),
            Create("镜花之琴", [], "pitched", NaturalKeys),
            Create("谐律键琴", [], "pitched", NaturalKeys),
            Create("跃律琴", [], "pitched", NaturalKeys),
            Create("老旧的诗琴", [], "pitched", VintageKeys),
            Create("晚风圆号", [], "pitched", HornKeys),
            Create("悠可琴", [], "pitched", ChordLyreKeys),
            Create("余音", [], "pitched", ChordLyreKeys),
            Create("荒泷·盛世豪鼓", ["荒泷盛世豪鼓"], "percussion", StandardKeyboard),
            Create("绮筵之鼓", [], "percussion", StandardKeyboard),
            Create("聚聚鼓", [], "percussion", StandardKeyboard)
        ];
    }

    public static InstrumentProfile Create(string name)
    {
        return CreateAll().First(profile => string.Equals(profile.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private static InstrumentProfile Create(string name, string[] aliases, string kind, (char Key, int[] Pitches)[] keys)
    {
        var profile = new InstrumentProfile
        {
            Name = name,
            Kind = kind,
            MappingMode = kind == "pitched" ? InstrumentMappingMode.MelodicOctaveFold : InstrumentMappingMode.Exact,
            Aliases = new ObservableCollection<string>(aliases),
            Mappings = new ObservableCollection<InstrumentKeyMapping>()
        };
        foreach (var (key, pitches) in keys)
        {
            profile.Mappings.Add(new InstrumentKeyMapping(key, pitches));
        }
        return profile;
    }

    private static bool SameMappings(InstrumentProfile left, InstrumentProfile right)
    {
        return left.Mappings.Count == right.Mappings.Count
               && left.Mappings.All(mapping => mapping.Key.Length == 1
                   && right.Mappings.Any(target => target.Key.Length == 1
                       && char.ToUpperInvariant(target.Key[0]) == char.ToUpperInvariant(mapping.Key[0])
                       && target.Pitches.SequenceEqual(mapping.Pitches)));
    }

    /// <summary>旧版内置音高档案全部照搬了这份 21 键自然音键盘映射（每个键单音）。</summary>
    public static bool IsLegacyStandardKeyboard(InstrumentProfile profile)
    {
        return profile.Mappings.Count == StandardKeyboard.Length
               && profile.Mappings.All(mapping =>
                   mapping.Key.Length == 1
                   && mapping.Pitches.Length <= 1
                   && StandardKeyboard.Any(standard =>
                       standard.Key == char.ToUpperInvariant(mapping.Key[0])
                       && standard.Pitches[0] == mapping.MidiNote));
    }

    /// <summary>
    /// 把内置乐器种子同步进用户档案：缺的补上；旧版 21 键自然音映射刷新为内置定义；
    /// 鼓类档案固定为精确映射。用户改过的映射保持不动。返回是否有改动。
    /// </summary>
    public static bool SyncProfiles(ObservableCollection<InstrumentProfile> profiles)
    {
        var changed = false;
        foreach (var builtIn in CreateAll())
        {
            var existing = profiles.FirstOrDefault(profile => string.Equals(profile.Name, builtIn.Name, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                profiles.Add(builtIn);
                changed = true;
                continue;
            }

            if (!string.Equals(existing.Kind, builtIn.Kind, StringComparison.OrdinalIgnoreCase))
            {
                existing.Kind = builtIn.Kind;
                changed = true;
            }
            foreach (var alias in builtIn.Aliases)
            {
                if (!existing.Aliases.Contains(alias, StringComparer.OrdinalIgnoreCase))
                {
                    existing.Aliases.Add(alias);
                    changed = true;
                }
            }

            var isPercussion = builtIn.MappingMode == InstrumentMappingMode.Exact;
            var legacyKeyboard = builtIn.Kind == "pitched" && IsLegacyStandardKeyboard(existing) && !SameMappings(existing, builtIn);
            if (existing.Mappings.Count == 0)
            {
                existing.Mappings = builtIn.Mappings;
                existing.MappingMode = builtIn.MappingMode;
                changed = true;
            }
            else if (legacyKeyboard)
            {
                existing.Mappings = builtIn.Mappings;
                changed = true;
            }
            else if (isPercussion && existing.MappingMode != InstrumentMappingMode.Exact)
            {
                existing.MappingMode = InstrumentMappingMode.Exact;
                changed = true;
            }
        }
        return changed;
    }
}
