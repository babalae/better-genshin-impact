using BetterGenshinImpact.GameTask.Music.Model;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask.Music.Service;

public sealed partial class MusicScoreParser : IMusicScoreParser
{
    private const double LowestLatencyMilliseconds = 30;
    private const string SupportedKeys = "QWERTYUASDFGHJZXCVBNM";
    private static readonly (double Quarters, double NoteType, bool IsDotted)[] MidiDurationCandidates =
    [
        (6.0, 1, true),
        (4.0, 1, false),
        (3.0, 2, true),
        (2.0, 2, false),
        (1.5, 4, true),
        (1.0, 4, false),
        (0.75, 8, true),
        (0.5, 8, false),
        (0.375, 16, true),
        (0.25, 16, false),
        (0.1875, 32, true),
        (0.125, 32, false),
        (0.09375, 64, true),
        (0.0625, 64, false)
    ];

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
        var type = ResolveJsonType(json);
        var bpm = GetDouble(json, "bpm", 120);
        var ticks = Math.Max(1, (int)Math.Round(GetDouble(json, "ticks", 480)));
        var timeSignature = GetString(json, "time_signature", "4/4");

        var format = type switch
        {
            "yuanqin" => MusicScoreFormat.YuanQin,
            "midi" => MusicScoreFormat.MidiJson,
            "keyboard" => MusicScoreFormat.Keyboard,
            "motick" or "mo_tick" or "mo-tick" or "yqrec" or "tick" => MusicScoreFormat.MoTick,
            _ => ResolveUnsupportedType(json, type)
        };

        var timeline = PerformanceTimeline.Empty;
        var sourceNotes = new List<MusicScoreNote>();
        switch (format)
        {
            case MusicScoreFormat.YuanQin:
                (timeline, sourceNotes) = ParseYuanQinTimeline(RequireNotes(json), bpm, timeSignature);
                break;
            case MusicScoreFormat.MidiJson:
            {
                var sheet = GetNotesString(RequireNotes(json), format);
                timeline = ParseMidiJsonTimeline(sheet, bpm, ticks);
                sourceNotes = ParseMidiJsonNotes(sheet, bpm, ticks, timeSignature);
                break;
            }
            case MusicScoreFormat.Keyboard:
                timeline = ParseKeyboardTimeline(GetNotesString(RequireNotes(json), format), bpm);
                break;
            case MusicScoreFormat.MoTick:
                timeline = ParseMoTickTimeline(json);
                break;
        }

        return new PerformanceScore
        {
            FullPath = path,
            RelativePath = Path.GetRelativePath(rootFolder, path),
            Name = GetString(json, "name", Path.GetFileNameWithoutExtension(path)),
            Author = GetString(json, "author", "未知作者"),
            Instrument = GetInstrumentName(json),
            Description = GetString(json, "description", "无描述"),
            Composer = GetString(json, "composer", "未知作曲者"),
            Arranger = GetString(json, "arranger", "未知编曲者"),
            Format = format,
            Bpm = bpm,
            TimeSignature = timeSignature,
            TicksPerQuarterNote = ticks,
            SourceTimeline = timeline,
            SourceNotes = sourceNotes,
            MappedNoteCount = timeline.Events.Count(x => x.Type == PerformanceEventType.KeyDown)
        };
    }

    /// <summary>
    /// 解析谱面的格式标识：优先取 type 字段；缺失时按结构嗅探
    /// （YQ_moTools 录制文件没有 type），都不匹配则回退 AutoYuanQin，保持历史行为。
    /// </summary>
    /// <param name="json">整份谱面 JSON</param>
    /// <returns>用于格式分派的标识</returns>
    private static string ResolveJsonType(JObject json)
    {
        var type = GetString(json, "type", string.Empty).Trim().ToLowerInvariant();
        if (type.Length > 0)
        {
            return type;
        }

        return IsMoTickJson(json) ? MoTickTypeName : "yuanqin";
    }

    /// <summary>
    /// 处理不认识的 type 值：谱面若带有 YQ_moTools 的结构标记，仍按 mo-Tick 解析，
    /// 避免对方新增一个与演奏无关的 type 字段就把整份谱面判为不支持；
    /// 其余情况保持原有的报错行为。其它无关键值对本分支没有影响。
    /// </summary>
    /// <param name="json">整份谱面 JSON</param>
    /// <param name="type">原始 type 值，仅用于报错</param>
    /// <returns>识别出的格式</returns>
    private static MusicScoreFormat ResolveUnsupportedType(JObject json, string type)
    {
        return IsMoTickJson(json)
            ? MusicScoreFormat.MoTick
            : throw new FormatException($"不支持的 AutoYuanQin 曲谱类型：{type}");
    }

    /// <summary>
    /// 读取 notes 节点，缺失时给出统一的解析错误。
    /// </summary>
    /// <param name="json">整份谱面 JSON</param>
    /// <returns>notes 节点</returns>
    private static JToken RequireNotes(JObject json)
    {
        return json["notes"] ?? throw new FormatException("曲谱缺少 notes 字段");
    }

    /// <summary>
    /// 读取乐器名：既支持字符串写法，也支持 YQ_moTools 的 {"id","name","key_count"} 对象写法。
    /// </summary>
    /// <param name="json">整份谱面 JSON</param>
    /// <returns>乐器名</returns>
    private static string GetInstrumentName(JObject json)
    {
        return json["instrument"] switch
        {
            JObject instrument => GetString(instrument, "name", "风物之诗琴"),
            null or { Type: JTokenType.Null } => "风物之诗琴",
            var token => token.ToString()
        };
    }

    private static PerformanceScore ParseMidiFile(
        string path,
        string rootFolder,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var midiFile = MidiFile.Read(path);
        var tempoMap = midiFile.GetTempoMap();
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

                notes.Add(new MidiNoteData(
                    trackIndex,
                    note.NoteNumber,
                    startTime,
                    startTime + lengthTime));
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
            MidiNotes = notes,
            Tracks = tracks
        };
    }

    private static (PerformanceTimeline Timeline, List<MusicScoreNote> Notes) ParseYuanQinTimeline(
        JToken sheet,
        double initialBpm,
        string timeSignature)
    {
        var tokens = sheet.Type switch
        {
            JTokenType.String => ParseYuanQinTokens(sheet.Value<string>() ?? string.Empty),
            JTokenType.Array => ParseYuanQinTokens((JArray)sheet),
            _ => throw new FormatException("yuanqin 曲谱的 notes 必须是字符串或音符对象数组")
        };
        var events = new List<PerformanceEvent>();
        var notes = new List<MusicScoreNote>();
        var cursor = TimeSpan.Zero;
        var bpm = initialBpm;
        var beatDenominator = ParseBeatDenominator(timeSignature);

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Special == "%")
            {
                bpm = token.Denominator > 0 ? token.Denominator : bpm;
                continue;
            }

            if (token.Special is "^" or "&")
            {
                AddExplicitEvents(events, cursor, token.Keys, token.Special == "^");
                if (token.Special == "^")
                {
                    notes.Add(CreateScoreNote(cursor, TimeSpan.Zero, token, 4));
                }
                else
                {
                    cursor += TimeSpan.FromMilliseconds(LowestLatencyMilliseconds);
                }

                continue;
            }

            if (TupletSpecialRegex().IsMatch(token.Special))
            {
                var group = new List<YuanQinToken>();
                while (i < tokens.Count)
                {
                    group.Add(tokens[i]);
                    if (tokens[i].Special.EndsWith('$'))
                    {
                        break;
                    }

                    i++;
                }

                if (!group[^1].Special.EndsWith('$'))
                {
                    throw new FormatException("连音缺少 .$ 结束标记");
                }

                var totalDuration = GetNoteDuration(bpm, beatDenominator, token.Denominator);
                var weights = group.Select(x =>
                {
                    var match = TupletSpecialRegex().Match(x.Special);
                    return 1d / double.Parse(match.Groups["display"].Value, CultureInfo.InvariantCulture);
                }).ToList();
                var weightSum = weights.Sum();

                for (var groupIndex = 0; groupIndex < group.Count; groupIndex++)
                {
                    var duration = TimeSpan.FromTicks(
                        (long)Math.Round(totalDuration.Ticks * weights[groupIndex] / weightSum));
                    var groupToken = group[groupIndex];
                    AddNote(events, cursor, duration, groupToken.Keys);
                    var displayMatch = TupletSpecialRegex().Match(groupToken.Special);
                    var displayType = displayMatch.Success
                        ? double.Parse(displayMatch.Groups["display"].Value, CultureInfo.InvariantCulture)
                        : token.Denominator;
                    notes.Add(CreateScoreNote(cursor, duration, groupToken, displayType,
                        isTuplet: true, tupletEnd: groupToken.Special.EndsWith('$')));
                    cursor += duration;
                }

                continue;
            }

            var noteDuration = token.Special == "#"
                ? TimeSpan.FromMilliseconds(60000d / bpm / 16d)
                : GetNoteDuration(bpm, beatDenominator, token.Denominator);
            if (token.Special == "*")
            {
                noteDuration = TimeSpan.FromTicks((long)Math.Round(noteDuration.Ticks * 1.5));
            }

            if (token.Special is "none" or "*")
            {
                var ornamentCount = 0;
                for (var next = i + 1; next < tokens.Count && tokens[next].Special == "#"; next++)
                {
                    ornamentCount++;
                }

                var ornamentsDuration = TimeSpan.FromMilliseconds(60000d / bpm / 16d * ornamentCount);
                if (ornamentsDuration < noteDuration)
                {
                    noteDuration -= ornamentsDuration;
                }
            }

            AddNote(events, cursor, noteDuration, token.Keys);
            notes.Add(CreateScoreNote(cursor, noteDuration, token, token.Denominator,
                isDotted: token.Special == "*",
                isGrace: token.Special == "#"));
            cursor += noteDuration;
        }

        return (new PerformanceTimeline(ApplyRepeatedKeyGap(events), cursor), notes);
    }

    private static List<YuanQinToken> ParseYuanQinTokens(string sheet)
    {
        var normalized = sheet.Replace("\r", string.Empty);
        var hasBars = normalized.Contains('|');
        var segments = hasBars ? normalized.Split('|') : normalized.Split('\n');
        var tokens = new List<YuanQinToken>();
        var measureIndex = -1;
        foreach (var segment in segments)
        {
            // 有 | 时小节内部可能还夹着换行；没有 | 的旧谱把换行当作小节分隔。
            var measure = segment.Replace("\n", string.Empty).Trim();
            if (measure.Length == 0)
            {
                continue;
            }

            measureIndex++;
            ParseYuanQinMeasureTokens(measure, measureIndex, tokens);
        }

        return tokens;
    }

    private static void ParseYuanQinMeasureTokens(string sheet, int measureIndex, List<YuanQinToken> tokens)
    {
        var index = 0;
        while (index < sheet.Length)
        {
            string keys;
            if (sheet[index] == '(')
            {
                var end = sheet.IndexOf(')', index + 1);
                if (end < 0)
                {
                    throw new FormatException("和弦缺少右括号");
                }

                keys = sheet[(index + 1)..end];
                index = end + 1;
            }
            else
            {
                keys = sheet[index].ToString();
                index++;
            }

            if (index >= sheet.Length || sheet[index] != '[')
            {
                throw new FormatException($"音符 {keys} 缺少时值");
            }

            var bracketEnd = sheet.IndexOf(']', index + 1);
            if (bracketEnd < 0)
            {
                throw new FormatException($"音符 {keys} 的时值缺少右方括号");
            }

            var value = sheet[(index + 1)..bracketEnd];
            index = bracketEnd + 1;
            if (value is "^" or "&")
            {
                tokens.Add(new YuanQinToken(keys, 0, value, measureIndex));
                continue;
            }

            var separator = value.IndexOf('-');
            var denominatorText = separator >= 0 ? value[..separator] : value;
            var special = separator >= 0 ? value[(separator + 1)..] : "none";
            if (!double.TryParse(denominatorText, NumberStyles.Float, CultureInfo.InvariantCulture,
                    out var denominator))
            {
                throw new FormatException($"无法解析音符 {keys} 的时值：{value}");
            }

            tokens.Add(new YuanQinToken(keys, denominator, special, measureIndex));
        }
    }

    private static List<YuanQinToken> ParseYuanQinTokens(JArray notes)
    {
        var tokens = new List<YuanQinToken>(notes.Count);
        foreach (var item in notes)
        {
            if (item is not JObject note)
            {
                throw new FormatException("yuanqin 音符数组中包含非对象元素");
            }

            var keys = GetString(note, "note", string.Empty);
            if (string.IsNullOrWhiteSpace(keys))
            {
                throw new FormatException("yuanqin 音符对象缺少 note 字段");
            }

            var special = GetString(note, "spl", "none");
            if (special is "^" or "&")
            {
                tokens.Add(new YuanQinToken(keys, 0, special, -1));
                continue;
            }

            if (!double.TryParse(
                    note["type"]?.ToString(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var denominator))
            {
                throw new FormatException($"无法解析音符 {keys} 的时值");
            }

            tokens.Add(new YuanQinToken(keys, denominator, special, -1));
        }

        return tokens;
    }

    private static PerformanceTimeline ParseMidiJsonTimeline(string sheet, double initialBpm, int ticks)
    {
        var events = new List<PerformanceEvent>();
        var cursor = TimeSpan.Zero;
        var bpm = initialBpm;
        string previousStatus = string.Empty;
        string previousKeys = string.Empty;
        var previousWasEvent = false;
        var rawParts = sheet.Split(
            '|',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        for (var index = 0; index < rawParts.Length; index++)
        {
            var rawPart = rawParts[index];
            if (rawPart.StartsWith('*'))
            {
                if (!double.TryParse(rawPart[1..], NumberStyles.Float, CultureInfo.InvariantCulture, out bpm)
                    || bpm <= 0)
                {
                    throw new FormatException($"无法解析 MIDI JSON 变速标记：{rawPart}");
                }

                previousWasEvent = false;
                continue;
            }

            var match = MidiJsonEventRegex().Match(rawPart);
            if (!match.Success)
            {
                throw new FormatException($"无法解析 MIDI JSON 事件：{rawPart}");
            }

            var status = match.Groups["status"].Value;
            var keys = match.Groups["keys"].Value;
            var deltaTicks = long.Parse(match.Groups["ticks"].Value, CultureInfo.InvariantCulture);
            var delay = TimeSpan.FromMilliseconds(deltaTicks * 60000d / (bpm * ticks));
            cursor += delay;

            if (status == "D"
                && previousWasEvent
                && previousStatus == "U"
                && previousKeys.Any(keys.Contains)
                && delay.TotalMilliseconds < LowestLatencyMilliseconds)
            {
                cursor += TimeSpan.FromMilliseconds(LowestLatencyMilliseconds);
            }
            else if (status == "U"
                     && keys != "@"
                     && delay.TotalMilliseconds >= LowestLatencyMilliseconds
                     && index + 1 < rawParts.Length)
            {
                var nextMatch = MidiJsonEventRegex().Match(rawParts[index + 1]);
                if (nextMatch.Success
                    && nextMatch.Groups["status"].Value == "D"
                    && nextMatch.Groups["keys"].Value.Any(keys.Contains))
                {
                    cursor -= TimeSpan.FromMilliseconds(LowestLatencyMilliseconds);
                }
            }

            if (keys != "@")
            {
                AddExplicitEvents(events, cursor, keys, status == "D");
            }

            previousStatus = status;
            previousKeys = keys;
            previousWasEvent = true;
        }

        return new PerformanceTimeline(events, cursor);
    }

    private static List<MusicScoreNote> ParseMidiJsonNotes(
        string sheet,
        double initialBpm,
        int ticks,
        string timeSignature)
    {
        var rawParts = sheet.Split(
            '|',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var tempoChanges = new SortedDictionary<long, double> { [0] = initialBpm };
        var pending = new Dictionary<char, Queue<(long StartTick, int Order)>>();
        var intervals = new List<(long StartTick, long EndTick, char Key, int Order)>();
        var currentTick = 0L;
        var nextOrder = 0;

        foreach (var rawPart in rawParts)
        {
            if (rawPart.StartsWith('*'))
            {
                if (!double.TryParse(rawPart[1..], NumberStyles.Float, CultureInfo.InvariantCulture, out var bpm)
                    || bpm <= 0)
                {
                    throw new FormatException($"无法解析 MIDI JSON 变速标记：{rawPart}");
                }

                tempoChanges[currentTick] = bpm;
                continue;
            }

            var match = MidiJsonEventRegex().Match(rawPart);
            if (!match.Success)
            {
                throw new FormatException($"无法解析 MIDI JSON 事件：{rawPart}");
            }

            var status = match.Groups["status"].Value;
            var keys = match.Groups["keys"].Value;
            var deltaTicks = long.Parse(match.Groups["ticks"].Value, CultureInfo.InvariantCulture);
            currentTick += deltaTicks;

            var distinctKeys = keys
                .Select(char.ToUpperInvariant)
                .Where(SupportedKeys.Contains)
                .Distinct()
                .ToArray();
            if (distinctKeys.Length == 0)
            {
                continue;
            }

            if (status == "D")
            {
                foreach (var key in distinctKeys)
                {
                    if (!pending.TryGetValue(key, out var queue))
                    {
                        queue = new Queue<(long, int)>();
                        pending[key] = queue;
                    }

                    queue.Enqueue((currentTick, nextOrder++));
                }
            }
            else
            {
                foreach (var key in distinctKeys)
                {
                    if (pending.TryGetValue(key, out var queue) && queue.Count > 0)
                    {
                        var start = queue.Dequeue();
                        if (currentTick > start.StartTick)
                        {
                            intervals.Add((start.StartTick, currentTick, key, start.Order));
                        }
                    }
                }
            }
        }

        foreach (var pair in pending)
        {
            while (pair.Value.Count > 0)
            {
                var start = pair.Value.Dequeue();
                if (currentTick > start.StartTick)
                {
                    intervals.Add((start.StartTick, currentTick, pair.Key, start.Order));
                }
            }
        }

        if (intervals.Count == 0)
        {
            return [];
        }

        var (numerator, denominator) = ParseTimeSignature(timeSignature);
        var ticksPerMeasure = ticks * numerator * 4d / denominator;
        var orderedTempos = tempoChanges.ToArray();
        var notes = new List<MusicScoreNote>();

        foreach (var group in intervals.GroupBy(x => x.StartTick).OrderBy(x => x.Key))
        {
            var groupNotes = group.OrderBy(x => x.Order).ToList();
            var keys = groupNotes
                .Select(x => x.Key)
                .Distinct()
                .ToArray();
            var durations = groupNotes
                .Select(x => x.EndTick - x.StartTick)
                .OrderBy(x => x)
                .ToArray();
            var durationTicks = durations[durations.Length / 2];
            var (noteType, isDotted) = QuantizeMidiDuration(durationTicks, ticks);
            var startTime = MidiTickToTime(group.Key, orderedTempos, ticks);
            var endTime = MidiTickToTime(group.Key + durationTicks, orderedTempos, ticks);
            var duration = endTime - startTime;
            if (duration <= TimeSpan.Zero)
            {
                duration = TimeSpan.FromMilliseconds(LowestLatencyMilliseconds);
            }

            notes.Add(new MusicScoreNote
            {
                Time = startTime,
                Duration = duration,
                Keys = keys,
                NoteType = noteType,
                IsDotted = isDotted,
                MeasureIndex = ticksPerMeasure > 0 ? (int)Math.Floor(group.Key / ticksPerMeasure) : -1
            });
        }

        return notes;
    }

    private static (double NoteType, bool IsDotted) QuantizeMidiDuration(long durationTicks, int ticks)
    {
        if (durationTicks <= 0 || ticks <= 0)
        {
            return (4, false);
        }

        var quarters = durationTicks / (double)ticks;
        var bestType = 4d;
        var bestDotted = false;
        var bestError = double.MaxValue;
        foreach (var (candidateQuarters, noteType, isDotted) in MidiDurationCandidates)
        {
            var error = Math.Abs(quarters - candidateQuarters) / candidateQuarters;
            if (isDotted)
            {
                error *= 1.15;
            }

            if (error < bestError)
            {
                bestError = error;
                bestType = noteType;
                bestDotted = isDotted;
            }
        }

        return (bestType, bestDotted);
    }

    private static TimeSpan MidiTickToTime(
        long tick,
        IReadOnlyList<KeyValuePair<long, double>> tempoChanges,
        int ticks)
    {
        if (tick <= 0 || tempoChanges.Count == 0)
        {
            return TimeSpan.Zero;
        }

        var totalMilliseconds = 0d;
        var previousTick = 0L;
        var bpm = tempoChanges[0].Value;
        for (var i = 1; i < tempoChanges.Count; i++)
        {
            var change = tempoChanges[i];
            if (change.Key >= tick)
            {
                break;
            }

            if (change.Key > previousTick)
            {
                totalMilliseconds += (change.Key - previousTick) * 60000d / (bpm * ticks);
                previousTick = change.Key;
            }

            bpm = change.Value;
        }

        if (tick > previousTick)
        {
            totalMilliseconds += (tick - previousTick) * 60000d / (bpm * ticks);
        }

        return TimeSpan.FromMilliseconds(totalMilliseconds);
    }

    private static PerformanceTimeline ParseKeyboardTimeline(string sheet, double bpm)
    {
        var processed = Regex.Replace(sheet, @"/\(([^)]+)\)", "{$1}");
        processed = Regex.Replace(processed, @"/([A-Z])", "{$1}");
        processed = processed.Replace(" ", "0");
        processed = Regex.Replace(processed, @"/\[([^\]]+)\]", "{[$1]}");
        processed = processed.Replace("/", string.Empty).Replace(">", string.Empty);

        var index = 0;
        var nodes = ParseKeyboardNodes(processed, ref index, null);
        var notes = new List<KeyboardNote>();
        var cumulativeBeats = 0d;
        foreach (var node in nodes)
        {
            UnfoldKeyboardNode(node, cumulativeBeats, node.Multiplier, notes);
            cumulativeBeats += node.Multiplier;
        }

        var beatDuration = 60000d / bpm;
        var events = new List<PerformanceEvent>();
        foreach (var note in notes)
        {
            var start = TimeSpan.FromMilliseconds((note.StartBeat + note.OffsetBeat) * beatDuration);
            var duration = TimeSpan.FromMilliseconds(note.DurationBeat * beatDuration);
            AddNote(events, start, duration, note.Key.ToString());
        }

        var totalDuration = TimeSpan.FromMilliseconds(cumulativeBeats * beatDuration);
        return new PerformanceTimeline(ApplyRepeatedKeyGap(events), totalDuration);
    }

    private static List<KeyboardNode> ParseKeyboardNodes(string text, ref int index, char? closing)
    {
        var nodes = new List<KeyboardNode>();
        while (index < text.Length)
        {
            var current = text[index];
            if (closing.HasValue && current == closing.Value)
            {
                index++;
                return nodes;
            }

            KeyboardNode node;
            if (current is '(' or '[' or '{')
            {
                index++;
                var expectedClosing = current switch
                {
                    '(' => ')',
                    '[' => ']',
                    '{' => '}',
                    _ => throw new InvalidOperationException()
                };
                node = new KeyboardNode(current, null, ParseKeyboardNodes(text, ref index, expectedClosing));
            }
            else if (current is ')' or ']' or '}')
            {
                throw new FormatException($"键谱出现不匹配的括号：{current}");
            }
            else if (current == '-')
            {
                if (nodes.Count == 0)
                {
                    throw new FormatException("键谱延音符号前没有音符");
                }

                nodes[^1].Multiplier++;
                index++;
                continue;
            }
            else
            {
                node = new KeyboardNode('\0', current, []);
                index++;
            }

            while (index < text.Length && text[index] == '-')
            {
                node.Multiplier++;
                index++;
            }

            nodes.Add(node);
        }

        if (closing.HasValue)
        {
            throw new FormatException($"键谱缺少右括号：{closing.Value}");
        }

        return nodes;
    }

    private static void UnfoldKeyboardNode(
        KeyboardNode node,
        double startBeat,
        double durationBeat,
        ICollection<KeyboardNote> output)
    {
        if (node.Value.HasValue)
        {
            var key = char.ToUpperInvariant(node.Value.Value);
            if (key != '0' && SupportedKeys.Contains(key))
            {
                output.Add(new KeyboardNote(key, startBeat, 0, durationBeat));
            }

            return;
        }

        var offset = node.Type == '{' ? 0.001 : 0;
        if (node.Type == '[' && node.Children.Count > 0)
        {
            var unit = durationBeat / node.Children.Count;
            for (var i = 0; i < node.Children.Count; i++)
            {
                UnfoldKeyboardNode(node.Children[i], startBeat + i * unit, unit, output);
            }
        }
        else
        {
            foreach (var child in node.Children)
            {
                UnfoldKeyboardNode(child, startBeat + offset, durationBeat, output);
            }
        }
    }

    private static void AddNote(
        ICollection<PerformanceEvent> events,
        TimeSpan start,
        TimeSpan duration,
        string keys)
    {
        if (keys == "@")
        {
            return;
        }

        foreach (var key in keys.Select(char.ToUpperInvariant).Where(SupportedKeys.Contains).Distinct())
        {
            events.Add(new PerformanceEvent(start, key, PerformanceEventType.KeyDown));
            events.Add(new PerformanceEvent(start + duration, key, PerformanceEventType.KeyUp));
        }
    }

    private static MusicScoreNote CreateScoreNote(
        TimeSpan time,
        TimeSpan duration,
        YuanQinToken token,
        double noteType,
        bool isDotted = false,
        bool isGrace = false,
        bool isTuplet = false,
        bool tupletEnd = false)
    {
        var isRest = token.Keys == "@";
        char[] keys;
        if (isRest)
        {
            keys = [];
        }
        else
        {
            keys = token.Keys
                .Select(char.ToUpperInvariant)
                .Where(SupportedKeys.Contains)
                .Distinct()
                .ToArray();
        }

        return new MusicScoreNote
        {
            Time = time,
            Duration = duration,
            Keys = keys,
            IsRest = isRest,
            NoteType = noteType,
            IsDotted = isDotted,
            IsGrace = isGrace,
            IsTuplet = isTuplet,
            TupletEnd = tupletEnd,
            MeasureIndex = token.MeasureIndex
        };
    }

    private static void AddExplicitEvents(
        ICollection<PerformanceEvent> events,
        TimeSpan time,
        string keys,
        bool isDown)
    {
        foreach (var key in keys.Select(char.ToUpperInvariant).Where(SupportedKeys.Contains).Distinct())
        {
            events.Add(new PerformanceEvent(
                time,
                key,
                isDown ? PerformanceEventType.KeyDown : PerformanceEventType.KeyUp));
        }
    }

    private static IReadOnlyList<PerformanceEvent> ApplyRepeatedKeyGap(List<PerformanceEvent> source)
    {
        var events = source
            .OrderBy(x => x.Time)
            .ThenBy(x => x.Type == PerformanceEventType.KeyUp ? 0 : 1)
            .ToList();
        var previousDown = new Dictionary<char, TimeSpan>();
        var previousUpIndex = new Dictionary<char, int>();

        for (var i = 0; i < events.Count; i++)
        {
            var item = events[i];
            if (item.Type == PerformanceEventType.KeyDown)
            {
                if (previousUpIndex.TryGetValue(item.Key, out var upIndex)
                    && events[upIndex].Time == item.Time
                    && previousDown.TryGetValue(item.Key, out var downTime))
                {
                    var earlyTime = item.Time - TimeSpan.FromMilliseconds(LowestLatencyMilliseconds);
                    if (earlyTime > downTime)
                    {
                        events[upIndex] = events[upIndex] with { Time = earlyTime };
                    }
                }

                previousDown[item.Key] = item.Time;
            }
            else
            {
                previousUpIndex[item.Key] = i;
            }
        }

        return events
            .OrderBy(x => x.Time)
            .ThenBy(x => x.Type == PerformanceEventType.KeyUp ? 0 : 1)
            .ToList();
    }

    private static TimeSpan GetNoteDuration(double bpm, int beatDenominator, double noteDenominator)
    {
        if (bpm <= 0 || noteDenominator <= 0)
        {
            throw new FormatException("BPM 和音符时值必须大于 0");
        }

        return TimeSpan.FromMilliseconds(60000d / bpm * beatDenominator / noteDenominator);
    }

    private static int ParseBeatDenominator(string timeSignature)
    {
        var parts = timeSignature.Split('/');
        return parts.Length == 2 && int.TryParse(parts[1], out var denominator) && denominator > 0
            ? denominator
            : 4;
    }

    private static (int Numerator, int Denominator) ParseTimeSignature(string timeSignature)
    {
        var parts = timeSignature.Split('/');
        if (parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var numerator)
            && numerator > 0
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var denominator)
            && denominator > 0)
        {
            return (numerator, denominator);
        }

        return (4, 4);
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

    private static double GetDouble(JObject json, string propertyName, double fallback)
    {
        var value = GetString(json, propertyName, fallback.ToString(CultureInfo.InvariantCulture));
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result)
               && result > 0
            ? result
            : fallback;
    }

    private static string GetNotesString(JToken notes, MusicScoreFormat format)
    {
        return notes.Type == JTokenType.String
            ? notes.Value<string>() ?? string.Empty
            : throw new FormatException($"{format} 曲谱的 notes 必须是字符串");
    }

    /// <summary>
    /// 为解析失败的曲谱构造占位结果，保证错误只体现在 <see cref="PerformanceScore.Error"/> 上，
    /// 不会因为路径换算再抛出异常（rootFolder 为空或路径不合法时都能安全返回）。
    /// </summary>
    /// <param name="path">曲谱路径</param>
    /// <param name="rootFolder">曲库根目录，可能为空</param>
    /// <param name="error">解析失败原因</param>
    /// <returns>标记为无效的曲谱</returns>
    private static PerformanceScore CreateInvalidScore(string path, string rootFolder, string error)
    {
        return new PerformanceScore
        {
            FullPath = path,
            RelativePath = ToRelativePath(path, rootFolder),
            Name = Path.GetFileNameWithoutExtension(path),
            Format = Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)
                ? MusicScoreFormat.YuanQin
                : MusicScoreFormat.MidiFile,
            Error = error
        };
    }

    /// <summary>
    /// 计算相对曲库根目录的路径，任何不合法输入都退化为文件名。
    /// </summary>
    /// <param name="path">曲谱路径</param>
    /// <param name="rootFolder">曲库根目录，可能为空</param>
    /// <returns>相对路径</returns>
    private static string ToRelativePath(string path, string rootFolder)
    {
        if (string.IsNullOrWhiteSpace(rootFolder))
        {
            return Path.GetFileName(path);
        }

        try
        {
            return Path.GetRelativePath(rootFolder, path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Path.GetFileName(path);
        }
    }

    [GeneratedRegex(@"^(?<status>[DU])(?<keys>[A-Z@]+)(?<ticks>\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex MidiJsonEventRegex();

    [GeneratedRegex(@"^(?<display>\d+)\.(?<end>[36$])$", RegexOptions.CultureInvariant)]
    private static partial Regex TupletSpecialRegex();

    private sealed record YuanQinToken(string Keys, double Denominator, string Special, int MeasureIndex);

    private sealed class KeyboardNode(char type, char? value, List<KeyboardNode> children)
    {
        public char Type { get; } = type;

        public char? Value { get; } = value;

        public List<KeyboardNode> Children { get; } = children;

        public double Multiplier { get; set; } = 1;
    }

    private sealed record KeyboardNote(char Key, double StartBeat, double OffsetBeat, double DurationBeat);
}
