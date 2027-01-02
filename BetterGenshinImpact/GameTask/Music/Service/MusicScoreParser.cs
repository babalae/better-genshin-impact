using BetterGenshinImpact.GameTask.Music.Model;
using BetterGenshinImpact.GameTask.Music.Pitch;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask.Music.Service;

public sealed class MusicScoreParser : IMusicScoreParser
{
    private const double LowestLatencyMilliseconds = 30;

    public bool CanParse(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".json", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".mid", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".midi", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<PerformanceScore> ParseAsync(
        string path,
        string rootFolder,
        CancellationToken cancellationToken)
    {
        try
        {
            var extension = Path.GetExtension(path);
            return extension.Equals(".json", StringComparison.OrdinalIgnoreCase)
                ? await ParseJsonAsync(path, rootFolder, cancellationToken)
                : await Task.Run(() => ParseMidiFile(path, rootFolder, cancellationToken), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            return CreateInvalidScore(path, rootFolder, e.Message);
        }
    }

    private static async Task<PerformanceScore> ParseJsonAsync(
        string path,
        string rootFolder,
        CancellationToken cancellationToken)
    {
        var text = await File.ReadAllTextAsync(path, cancellationToken);
        var json = JObject.Parse(text);
        var type = GetString(json, "type", string.Empty).Trim().ToLowerInvariant();
        var format = type switch
        {
            "staff" => MusicScoreFormat.Staff,
            "jianpu" => MusicScoreFormat.Jianpu,
            "midi" => MusicScoreFormat.PitchMidi,
            _ => throw new FormatException($"不支持的 AutoYuanQin 曲谱类型：{type}")
        };
        var timeSignature = GetString(json, "time_signature", "4/4");
        var notes = json["notes"] ?? throw new FormatException("曲谱缺少 notes 字段");
        if (notes.Type != JTokenType.Array)
        {
            throw new FormatException($"{format} 曲谱的 notes 必须是字符串列表");
        }

        var lines = new List<string>();
        foreach (var token in notes)
        {
            if (token.Type != JTokenType.String)
            {
                throw new FormatException($"{format} 曲谱的 notes 行必须是字符串");
            }
            lines.Add(token.Value<string>() ?? string.Empty);
        }

        double? explicitBpm = null;
        var bpmToken = json["bpm"];
        if (bpmToken != null && bpmToken.Type != JTokenType.Null)
        {
            if (!double.TryParse(bpmToken.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedBpm)
                || double.IsNaN(parsedBpm) || double.IsInfinity(parsedBpm) || parsedBpm <= 0)
            {
                throw new FormatException("非法 BPM");
            }
            explicitBpm = parsedBpm;
        }

        var tickCount = 480;
        var ticksToken = json["ticks"];
        if (ticksToken != null && ticksToken.Type != JTokenType.Null)
        {
            if (!double.TryParse(ticksToken.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedTicks)
                || double.IsNaN(parsedTicks) || double.IsInfinity(parsedTicks) || parsedTicks <= 0)
            {
                throw new FormatException("非法 ticks");
            }
            tickCount = (int)Math.Round(parsedTicks);
            if (tickCount <= 0)
            {
                throw new FormatException("非法 ticks");
            }
        }

        var document = PitchScoreParser.Parse(type, lines, explicitBpm, timeSignature, tickCount);
        var instrument = GetString(json, "instrument", "风物之诗琴");
        return new PerformanceScore
        {
            FullPath = path,
            RelativePath = Path.GetRelativePath(rootFolder, path),
            Name = GetString(json, "name", Path.GetFileNameWithoutExtension(path)),
            Author = GetString(json, "author", "未知作者"),
            Instrument = instrument,
            Description = GetString(json, "description", "无描述"),
            Composer = GetString(json, "composer", "未知作曲者"),
            Arranger = GetString(json, "arranger", "未知编曲者"),
            Format = format,
            Bpm = document.Bpm,
            TimeSignature = document.TimeSignature,
            TicksPerQuarterNote = document.Ticks,
            PitchDocument = document
        };
    }

    private static PerformanceScore ParseMidiFile(
        string path,
        string rootFolder,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var midiFile = MidiFile.Read(path);
        if (midiFile.TimeDivision is not TicksPerQuarterNoteTimeDivision division)
        {
            throw new FormatException("不支持 SMPTE 时间分辨率的 MIDI 文件");
        }
        var tempoMap = midiFile.GetTempoMap();
        var ticksPerQuarterNote = (int)division.TicksPerQuarterNote;
        var notes = new List<MidiNoteData>();
        var tracks = new ObservableCollection<MusicTrackInfo>();
        var trackChunks = midiFile.GetTrackChunks().ToList();

        for (var trackIndex = 0; trackIndex < trackChunks.Count; trackIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunk = trackChunks[trackIndex];
            var trackNotes = chunk.GetNotes().ToList();
            if (trackNotes.Count == 0)
            {
                continue;
            }

            foreach (var note in trackNotes)
            {
                var start = note.TimeAs<MetricTimeSpan>(tempoMap);
                var length = note.LengthAs<MetricTimeSpan>(tempoMap);
                var startTime = ToTimeSpan(start);
                var lengthTime = ToTimeSpan(length);
                if (lengthTime <= TimeSpan.Zero)
                {
                    lengthTime = TimeSpan.FromMilliseconds(LowestLatencyMilliseconds);
                }
                // 小节号由 MIDI 的拍号变化换算；记谱时值直接用原始拍数（ticks / 四分音符 ticks），不受上面为按键最短时长做的保底影响。
                var barBeat = TimeConverter.ConvertTo<BarBeatTicksTimeSpan>(note.Time, tempoMap);

                notes.Add(new MidiNoteData(
                    trackIndex,
                    note.NoteNumber,
                    startTime,
                    startTime + lengthTime,
                    note.Length,
                    (int)barBeat.Bars));
            }

            var trackName = chunk.Events
                .OfType<SequenceTrackNameEvent>()
                .FirstOrDefault()?.Text;
            tracks.Add(new MusicTrackInfo
            {
                Index = trackIndex,
                Name = string.IsNullOrWhiteSpace(trackName) ? $"轨道 {trackIndex + 1}" : trackName,
                NoteCount = trackNotes.Count,
                MinNoteNumber = trackNotes.Min(x => (int)x.NoteNumber),
                MaxNoteNumber = trackNotes.Max(x => (int)x.NoteNumber)
            });
        }

        return new PerformanceScore
        {
            FullPath = path,
            RelativePath = Path.GetRelativePath(rootFolder, path),
            Name = Path.GetFileNameWithoutExtension(path),
            Author = "MIDI",
            Instrument = "风物之诗琴",
            Description = "标准 MIDI 文件",
            Format = MusicScoreFormat.MidiFile,
            TicksPerQuarterNote = ticksPerQuarterNote,
            MidiNotes = notes,
            Tracks = tracks
        };
    }

    private static TimeSpan ToTimeSpan(MetricTimeSpan time)
    {
        return TimeSpan.FromMicroseconds(time.TotalMicroseconds);
    }

    private static string GetString(JObject json, string propertyName, string fallback)
    {
        var token = json[propertyName];
        return token == null || token.Type == JTokenType.Null
            ? fallback
            : token.ToString();
    }

    private static PerformanceScore CreateInvalidScore(string path, string rootFolder, string error)
    {
        return new PerformanceScore
        {
            FullPath = path,
            RelativePath = Path.GetRelativePath(rootFolder, path),
            Name = Path.GetFileNameWithoutExtension(path),
            Format = Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)
                ? MusicScoreFormat.Unknown
                : MusicScoreFormat.MidiFile,
            Error = error
        };
    }
}
