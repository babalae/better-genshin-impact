using BetterGenshinImpact.GameTask.Music.Pitch;
using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Media;

namespace BetterGenshinImpact.GameTask.Music.Model;

public enum MusicScoreFormat
{
    // ── 现行格式 ──
    MidiFile,
    Staff,
    Jianpu,
    PitchMidi,
    Unknown
}

public enum MusicInputMode
{
    BackgroundPostMessage,
    ForegroundSendInput
}

public enum MusicPlaybackMode
{
    Sequential,
    SingleLoop,
    Shuffle
}

public enum MusicSortMode
{
    FavoriteFirst,
    RecentlyPlayed,
    MostPlayed,
    Name
}

public enum MusicPlaybackState
{
    Stopped,
    Playing,
    Paused
}

public enum InstrumentMappingMode
{
    MelodicOctaveFold,
    Exact
}

public enum PerformanceEventType
{
    KeyDown,
    KeyUp
}

public sealed record PerformanceEvent(TimeSpan Time, char Key, PerformanceEventType Type);

public sealed class PerformanceTimeline
{
    public static readonly PerformanceTimeline Empty = new([], TimeSpan.Zero);

    public PerformanceTimeline(IReadOnlyList<PerformanceEvent> events, TimeSpan duration)
    {
        Events = events;
        Duration = duration;
    }

    public IReadOnlyList<PerformanceEvent> Events { get; }

    public TimeSpan Duration { get; }
}

public sealed record MidiNoteData(
    int TrackIndex,
    int NoteNumber,
    TimeSpan Start,
    TimeSpan End,
    long LengthTicks = 0,
    int MeasureIndex = -1);

public partial class MusicTrackInfo : ObservableObject
{
    public int Index { get; init; }

    public string Name { get; init; } = string.Empty;

    public int NoteCount { get; init; }

    public int MinNoteNumber { get; init; }

    public int MaxNoteNumber { get; init; }

    [ObservableProperty]
    private bool _isEnabled = true;

    [ObservableProperty]
    private int _mappedNoteCount;

    public double PlayableRatio => NoteCount == 0 ? 0 : (double)MappedNoteCount / NoteCount;

    public string PlayableRatioText => $"{PlayableRatio:P1}";

    partial void OnMappedNoteCountChanged(int value)
    {
        OnPropertyChanged(nameof(PlayableRatio));
        OnPropertyChanged(nameof(PlayableRatioText));
    }
}

public partial class PerformanceScore : ObservableObject
{
    public string FullPath { get; init; } = string.Empty;

    public string RelativePath { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Author { get; init; } = string.Empty;

    public string Instrument { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public string Composer { get; init; } = string.Empty;

    public string Arranger { get; init; } = string.Empty;

    public MusicScoreFormat Format { get; init; }

    public double Bpm { get; init; } = 120;

    public string TimeSignature { get; init; } = "4/4";

    public int TicksPerQuarterNote { get; init; } = 480;

    /// <summary>staff / jianpu / 新版 midi 音高引擎的中间文档；标准 .mid 文件为 null</summary>
    public NoteDocument? PitchDocument { get; init; }

    public string? Error { get; init; }

    public IReadOnlyList<MidiNoteData> MidiNotes { get; init; } = [];

    public ObservableCollection<MusicTrackInfo> Tracks { get; init; } = [];

    [ObservableProperty]
    private string _outputProfileName = string.Empty;

    [ObservableProperty]
    private int _transpose;

    [ObservableProperty]
    private int _mappedNoteCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DiagnosticsText))]
    [NotifyPropertyChangedFor(nameof(HasDiagnostics))]
    private IReadOnlyList<PitchDiagnostic> _diagnostics = [];

    [ObservableProperty]
    private ImageSource? _artwork;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FavoriteToolTip))]
    [NotifyPropertyChangedFor(nameof(FavoriteActionText))]
    private bool _isFavorite;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayCountSuffixText))]
    private int _playCount;

    [ObservableProperty]
    private DateTime? _lastPlayedAt;

    public string FavoriteToolTip => IsFavorite ? "取消收藏" : "收藏并置顶";

    public string FavoriteActionText => IsFavorite ? "取消收藏" : "收藏并置顶";

    public string PlayCountSuffixText => PlayCount > 0 ? $"  ·  已演奏 {PlayCount} 次" : string.Empty;

    public bool IsValid => string.IsNullOrEmpty(Error);

    public bool IsMidi => Format == MusicScoreFormat.MidiFile;

    public bool IsPitchScore => Format is MusicScoreFormat.Staff or MusicScoreFormat.Jianpu or MusicScoreFormat.PitchMidi;

    public bool IsGuidedModeFullySupported => IsValid && Format is MusicScoreFormat.Staff or MusicScoreFormat.Jianpu or MusicScoreFormat.PitchMidi;

    public bool HasDiagnostics => Diagnostics.Count > 0;

    public string DiagnosticsText => string.Join("；", Diagnostics.Select(x => x.Message));

    public int NoteCount => IsMidi
        ? MidiNotes.Count
        : PitchDocument?.Notes.Count ?? 0;

    public int ActiveNoteCount => IsMidi
        ? Tracks.Where(x => x.IsEnabled).Sum(x => x.NoteCount)
        : NoteCount;

    /// <summary>只有标准 .mid 才有「可演奏比例」：音高曲谱的每个音都会被拟合到某个按键，比例恒为 100%，不显示。</summary>
    public bool ShowPlayableRatio => IsMidi && ActiveNoteCount > 0;

    public double PlayableRatio => !IsMidi || ActiveNoteCount == 0
        ? 0
        : (double)MappedNoteCount / ActiveNoteCount;

    public string PlayableRatioText => $"{PlayableRatio:P1}";

    public TimeSpan Duration => IsMidi
        ? (MidiNotes.Count == 0 ? TimeSpan.Zero : MidiNotes.Max(x => x.End))
        : PitchDocument is { } document
            ? TimeSpan.FromMilliseconds(PitchScheduler.DocumentDurationMs(document))
            : TimeSpan.Zero;

    public string DurationText => Duration.ToString(@"mm\:ss", CultureInfo.InvariantCulture);

    public string FormatName => Format switch
    {
        MusicScoreFormat.MidiFile => "MIDI",
        MusicScoreFormat.Staff => "ABC 五线谱",
        MusicScoreFormat.Jianpu => "简谱",
        MusicScoreFormat.PitchMidi => "新版 MIDI JSON",
        MusicScoreFormat.Unknown => "未知格式",
        _ => Format.ToString()
    };

    public string DisplayTitle => string.IsNullOrWhiteSpace(Name)
        ? System.IO.Path.GetFileNameWithoutExtension(FullPath)
        : Name;

    partial void OnMappedNoteCountChanged(int value)
    {
        OnPropertyChanged(nameof(ActiveNoteCount));
        OnPropertyChanged(nameof(ShowPlayableRatio));
        OnPropertyChanged(nameof(PlayableRatio));
        OnPropertyChanged(nameof(PlayableRatioText));
    }

    public void RefreshPlayableRatio()
    {
        OnPropertyChanged(nameof(ActiveNoteCount));
        OnPropertyChanged(nameof(ShowPlayableRatio));
        OnPropertyChanged(nameof(PlayableRatio));
        OnPropertyChanged(nameof(PlayableRatioText));
    }
}

public partial class InstrumentKeyMapping : ObservableObject
{
    public InstrumentKeyMapping()
    {
    }

    public InstrumentKeyMapping(char key, int midiNote)
    {
        Key = key.ToString();
        MidiNote = midiNote;
    }

    public InstrumentKeyMapping(char key, int[] pitches)
    {
        Key = key.ToString();
        Pitches = pitches;
    }

    [ObservableProperty]
    private string _key = string.Empty;

    private int _midiNote;
    private int[] _pitches = [];

    public int MidiNote
    {
        get => _midiNote;
        set
        {
            if (!SetProperty(ref _midiNote, value))
            {
                return;
            }
            _pitches = [value];
            OnPropertyChanged(nameof(Pitches));
            OnPropertyChanged(nameof(PitchListText));
            OnPropertyChanged(nameof(NoteName));
            OnPropertyChanged(nameof(IsChord));
        }
    }

    public int[] Pitches
    {
        get => _pitches;
        set
        {
            var normalized = value is { Length: > 0 }
                ? value.Distinct().ToArray()
                : [];
            _pitches = normalized;
            if (normalized.Length > 0 && _midiNote != normalized[0])
            {
                _midiNote = normalized[0];
                OnPropertyChanged(nameof(MidiNote));
            }
            OnPropertyChanged(nameof(Pitches));
            OnPropertyChanged(nameof(PitchListText));
            OnPropertyChanged(nameof(NoteName));
            OnPropertyChanged(nameof(IsChord));
        }
    }

    [JsonIgnore]
    public bool IsChord => _pitches.Length > 1;

    /// <summary>映射列表里只读显示的完整音高（和弦如 48/52/55）。</summary>
    [JsonIgnore]
    public string PitchListText => string.Join("/", _pitches);

    /// <summary>可参与单音映射的键：单字符、有音高且不是和弦键。</summary>
    [JsonIgnore]
    public bool IsSingleKey => Key.Length == 1 && Pitches.Length > 0 && !IsChord;

    public string NoteName
    {
        get
        {
            string[] names = ["C", "C♯", "D", "D♯", "E", "F", "F♯", "G", "G♯", "A", "A♯", "B"];
            var normalized = Math.Clamp(MidiNote, 0, 127);
            return $"{names[normalized % 12]}{normalized / 12 - 1}";
        }
    }

}

public partial class InstrumentProfile : ObservableObject
{
    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private InstrumentMappingMode _mappingMode = InstrumentMappingMode.MelodicOctaveFold;

    [ObservableProperty]
    private string _kind = "pitched";

    [JsonIgnore]
    public bool IsPitched => !string.Equals(Kind, "percussion", StringComparison.OrdinalIgnoreCase) && Mappings.Count > 0;

    public ObservableCollection<string> Aliases { get; set; } = [];

    public ObservableCollection<InstrumentKeyMapping> Mappings { get; set; } = [];

    public bool TryGetNote(char key, out int note)
    {
        var mapping = Mappings.FirstOrDefault(x =>
            x.Key.Length == 1 && char.ToUpperInvariant(x.Key[0]) == char.ToUpperInvariant(key));
        if (mapping == null)
        {
            note = 0;
            return false;
        }

        note = mapping.MidiNote;
        return true;
    }

    /// <summary>按音高找标准 .mid 用的按键：只匹配单音键；和弦键一键发多个音，不能用来演奏单个音符。</summary>
    public bool TryGetKey(int midiNote, out char key)
    {
        var singleKeys = Mappings.Where(x => x.IsSingleKey).ToList();
        if (singleKeys.Count == 0)
        {
            key = default;
            return false;
        }

        var mapping = singleKeys.FirstOrDefault(x => x.MidiNote == midiNote);
        if (mapping == null && MappingMode == InstrumentMappingMode.MelodicOctaveFold)
        {
            var pitchClass = ((midiNote % 12) + 12) % 12;
            mapping = singleKeys
                .Where(x => ((x.MidiNote % 12) + 12) % 12 == pitchClass)
                .OrderBy(x => Math.Abs(x.MidiNote - midiNote))
                .ThenBy(x => x.MidiNote)
                .FirstOrDefault();
        }

        if (mapping != null)
        {
            key = char.ToUpperInvariant(mapping.Key[0]);
            return true;
        }

        key = default;
        return false;
    }

    public bool Matches(string? instrumentName)
    {
        if (string.IsNullOrWhiteSpace(instrumentName))
        {
            return false;
        }

        return string.Equals(Name, instrumentName, StringComparison.OrdinalIgnoreCase)
               || Aliases.Any(x => string.Equals(x, instrumentName, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class PlaybackSnapshot
{
    public MusicPlaybackState State { get; init; } = MusicPlaybackState.Stopped;

    public TimeSpan Position { get; init; }

    public TimeSpan Duration { get; init; }

    public double Speed { get; init; } = 1.0;

    public string TrackName { get; init; } = string.Empty;

    public int QueueIndex { get; init; } = -1;
}

public sealed class MusicPlaybackOptions
{
    public MusicInputMode InputMode { get; init; } = MusicInputMode.BackgroundPostMessage;

    public MusicPlaybackMode PlaybackMode { get; init; } = MusicPlaybackMode.Sequential;

    public double Speed { get; init; } = 1.0;

    public double? CustomBpm { get; init; }

    public bool AutoSwitchInstrument { get; init; }

    public TimeSpan StartPosition { get; init; }
}
