using BetterGenshinImpact.GameTask.Music.Model;
using BetterGenshinImpact.GameTask.Music.Pitch;
using BetterGenshinImpact.GameTask.Music.Service;
using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Collections.ObjectModel;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MusicTests;

public sealed class MusicPitchEngineTests
{
    private static PerformanceScore ScoreFor(NoteDocument document, MusicScoreFormat format, string instrument = "风物之诗琴")
    {
        return new PerformanceScore
        {
            Format = format,
            PitchDocument = document,
            Instrument = instrument
        };
    }

    private static CompiledScore Compile(NoteDocument document, MusicScoreFormat format, string instrument, int transpose = 0)
    {
        return new MusicScoreCompiler().Compile(ScoreFor(document, format, instrument), BuiltInInstruments.Create(instrument), transpose);
    }

    [Fact]
    public void Staff_ParsesPitchesAndCompilesToKeys()
    {
        var lines = new[]
        {
            "X:1", "T:测试", "M:4/4", "L:1/4", "Q:1/4=120", "K:C", "V:1", "C D E F | G A B c"
        };
        var document = PitchScoreParser.Parse("staff", lines, 120, "4/4", 480);
        Assert.Equal(new[] { 60, 62, 64, 65, 67, 69, 71, 72 }, document.Notes.Select(note => note.Pitch).ToArray());
        var compiled = Compile(document, MusicScoreFormat.Staff, "风物之诗琴");
        Assert.NotEmpty(compiled.Timeline.Events);
        Assert.Equal(8, compiled.Timeline.Events.Count(item => item.Type == PerformanceEventType.KeyDown));
    }

    [Fact]
    public void Jianpu_AndNewMidi_ParseAndCompile()
    {
        var jianpu = PitchScoreParser.Parse("jianpu", new[] { "@key=C @octave=4 @bpm=120", "1 2 3 4 5 6 7 1'" }, 120, "4/4", 480);
        Assert.Equal(new[] { 60, 62, 64, 65, 67, 69, 71, 72 }, jianpu.Notes.Select(note => note.Pitch).ToArray());
        Assert.Equal(120, jianpu.Bpm);

        var midi = PitchScoreParser.Parse("midi", new[] { "1|0|480|60", "1|480|480|64" }, 120, "4/4", 480);
        Assert.Equal(new[] { 60, 64 }, midi.Notes.Select(note => note.Pitch).ToArray());
        Assert.All(midi.Notes, note => Assert.Equal(new PitchFraction(1), note.Duration));
        var compiled = Compile(midi, MusicScoreFormat.PitchMidi, "晚风圆号");
        Assert.Equal(2, compiled.Timeline.Events.Count(item => item.Type == PerformanceEventType.KeyDown));
        Assert.Equal(TimeSpan.FromMilliseconds(1000), compiled.Timeline.Duration);
    }

    [Fact]
    public void ChordInstrument_FitsTriadToSingleChordKey()
    {
        var midi = PitchScoreParser.Parse("midi", new[] { "1|0|480|60", "1|0|480|64", "1|0|480|67" }, 120, "4/4", 480);
        var fit = PitchFitter.FitNotes(midi.Notes, BuiltInInstruments.Create("余音"));
        Assert.Equal(3, fit.Notes.Count);
        Assert.All(fit.Notes, note => Assert.Equal('Q', note.Key));

        var compiled = Compile(midi, MusicScoreFormat.PitchMidi, "余音");
        var downs = compiled.Timeline.Events.Where(item => item.Type == PerformanceEventType.KeyDown).ToList();
        Assert.Single(downs);
        Assert.Equal('Q', downs[0].Key);
        Assert.Equal(TimeSpan.Zero, downs[0].Time);
        var up = Assert.Single(compiled.Timeline.Events, item => item.Type == PerformanceEventType.KeyUp);
        Assert.Equal(TimeSpan.FromMilliseconds(500), up.Time);
    }

    [Fact]
    public void Compiler_RefitsPitchScoreForOutputInstrument_WithoutShowingMisleadingRatio()
    {
        var document = PitchScoreParser.Parse("midi", new[] { "1|0|480|60", "1|0|480|64", "1|0|480|67" }, 120, "4/4", 480);
        var score = ScoreFor(document, MusicScoreFormat.PitchMidi);
        var compiler = new MusicScoreCompiler();

        var chordCompiled = compiler.Compile(score, BuiltInInstruments.Create("余音"), 0);
        Assert.Contains(chordCompiled.Timeline.Events, item => item.Type == PerformanceEventType.KeyDown && item.Key == 'Q');
        var chordPress = Assert.Single(chordCompiled.Chart.Presses);
        Assert.Equal(new[] { 'Q' }, chordPress.Keys);
        // 编译只产出结果，不把拟合结果写回源数据模型。
        Assert.Equal(0, score.MappedNoteCount);

        var naturalCompiled = compiler.Compile(score, BuiltInInstruments.Create("风物之诗琴"), 0);
        Assert.Equal(3, naturalCompiled.Timeline.Events.Count(item => item.Type == PerformanceEventType.KeyDown));
        var naturalPress = Assert.Single(naturalCompiled.Chart.Presses);
        Assert.Equal(new[] { 'A', 'D', 'G' }, naturalPress.Keys);

        score.MappedNoteCount = naturalCompiled.MappedNoteCount;
        score.Diagnostics = naturalCompiled.Diagnostics;
        score.RefreshPlayableRatio();
        Assert.Equal(3, score.NoteCount);
        Assert.Equal(3, score.ActiveNoteCount);
        Assert.False(score.ShowPlayableRatio);
        Assert.Equal(0d, score.PlayableRatio);
    }

    [Fact]
    public void Jianpu_KeyAndOctaveMetadata_FlowIntoGuidedNotationWithRests()
    {
        var document = PitchScoreParser.Parse(
            "jianpu",
            new[] { "@key=D @octave=4 @bpm=120", "1 0 1' @octave=3 1" },
            120,
            "4/4",
            480);
        Assert.Equal(new[] { 62, 74, 50 }, document.Notes.Select(note => note.Pitch).ToArray());
        Assert.Equal(new PitchNotationInfo(2, 4), document.Notes[0].Notation);
        Assert.Equal(new PitchNotationInfo(2, 4), document.Notes[1].Notation);
        Assert.Equal(new PitchNotationInfo(2, 3), document.Notes[2].Notation);
        Assert.Single(document.Rests);
        Assert.Equal((1, false), PitchNumberedNotation.ToNumbered(62, 2));
        Assert.Equal(0, PitchNumberedNotation.OctaveOffset(62, 2, 4));
        Assert.Equal(1, PitchNumberedNotation.OctaveOffset(74, 2, 4));
        Assert.Equal(0, PitchNumberedNotation.OctaveOffset(50, 2, 3));

        var compiled = Compile(document, MusicScoreFormat.Jianpu, "风物之诗琴");
        var chart = compiled.Chart;
        Assert.Equal(3, chart.Presses.Count);
        var pitchedNotes = chart.NotationNotes.Where(note => !note.IsRest).ToList();
        Assert.Equal(3, pitchedNotes.Count);
        Assert.Equal(new[] { 62 }, pitchedNotes[0].Pitches);
        Assert.Equal(2, pitchedNotes[0].KeyTonic);
        Assert.Equal(4, pitchedNotes[0].KeyOctave);
        Assert.Equal(3, pitchedNotes[2].KeyOctave);
        Assert.Contains(chart.NotationNotes, note => note.IsRest);
        Assert.Equal(chart.Presses.Count + 1, chart.NotationNotes.Count);
        Assert.All(chart.NotationNotes, note => Assert.True(note.MeasureIndex >= 0));
    }

    [Fact]
    public void GuidedNotation_UsesOriginalPitchAndNotationInsteadOfFittedTarget()
    {
        // D 调简谱 3 是 F#4(66)；风物之诗琴拟合到 F 键(65)，但记谱必须仍显示原谱的 3、调号 D、音高 66。
        var jianpu = PitchScoreParser.Parse("jianpu", new[] { "@key=D @octave=4 @bpm=120", "3" }, 120, "4/4", 480);
        var jianpuProfile = BuiltInInstruments.Create("风物之诗琴");
        var fit = PitchFitter.FitNotes(jianpu.Notes, jianpuProfile);
        Assert.Equal(66, jianpu.Notes[0].Pitch);
        Assert.Equal(65, fit.Notes[0].TargetPitch);
        Assert.Equal('F', fit.Notes[0].Key);

        var jianpuCompiled = Compile(jianpu, MusicScoreFormat.Jianpu, "风物之诗琴");
        var notation = Assert.Single(jianpuCompiled.Chart.NotationNotes);
        Assert.Equal(new[] { 66 }, notation.Pitches);
        Assert.Equal(2, notation.KeyTonic);
        Assert.Equal(4, notation.KeyOctave);
        Assert.Equal((3, false), PitchNumberedNotation.ToNumbered(notation.Pitches[0], notation.KeyTonic!.Value));
        Assert.Equal(new[] { 'F' }, notation.Keys);

        // 余音把 60/64/67 折叠到和弦键 Q，但记谱仍保留原谱的三个音高。
        var midi = PitchScoreParser.Parse("midi", new[] { "1|0|480|60", "1|0|480|64", "1|0|480|67" }, 120, "4/4", 480);
        var chordCompiled = Compile(midi, MusicScoreFormat.PitchMidi, "余音");
        var press = Assert.Single(chordCompiled.Chart.Presses);
        Assert.Equal(new[] { 'Q' }, press.Keys);
        var chordNotation = Assert.Single(chordCompiled.Chart.NotationNotes);
        Assert.Equal(new[] { 60, 64, 67 }, chordNotation.Pitches);
        Assert.Equal(new[] { 'Q' }, chordNotation.Keys);
        Assert.Equal(new PitchFraction(1), chordNotation.Duration);
    }

    [Fact]
    public void GuidedRhythm_IsDerivedFromExactDuration()
    {
        var document = PitchScoreParser.Parse("jianpu", new[] { "@key=C @octave=4 @bpm=120", "{1 2 3} 1" }, 120, "4/4", 480);
        Assert.Equal(new PitchFraction(2, 3), document.Notes[0].Duration);
        var compiled = Compile(document, MusicScoreFormat.Jianpu, "风物之诗琴");
        var first = compiled.Chart.NotationNotes[0];
        Assert.Equal(new PitchFraction(2, 3), first.Duration);
        Assert.Equal(4d, first.NoteType);
        Assert.False(first.IsDotted);
        Assert.True(first.IsTuplet);
        Assert.Equal(4, compiled.Chart.Presses.Count);
    }

    [Fact]
    public void GuidedTupletGroups_KeepAdjacentGroupsSeparate()
    {
        var staffDocument = PitchScoreParser.Parse(
            "staff",
            new[] { "X:1", "M:4/4", "L:1/8", "K:C", "(3 C D E (3 F G A" },
            120,
            "4/4",
            480);
        var staffNotes = Compile(staffDocument, MusicScoreFormat.Staff, "风物之诗琴").Chart.NotationNotes;
        Assert.Equal(6, staffNotes.Count);
        var staffFirst = staffNotes.Take(3).ToList();
        var staffSecond = staffNotes.Skip(3).ToList();
        Assert.All(staffFirst, note =>
        {
            Assert.True(note.IsTuplet);
            Assert.Equal(3, note.TupletSize);
            Assert.Equal(staffFirst[0].TupletGroupId, note.TupletGroupId);
            Assert.Equal(8d, note.NoteType);
        });
        Assert.All(staffSecond, note =>
        {
            Assert.True(note.IsTuplet);
            Assert.Equal(3, note.TupletSize);
            Assert.Equal(staffSecond[0].TupletGroupId, note.TupletGroupId);
            Assert.Equal(8d, note.NoteType);
        });
        Assert.NotNull(staffFirst[0].TupletGroupId);
        Assert.NotEqual(staffFirst[0].TupletGroupId, staffSecond[0].TupletGroupId);

        var jianpuDocument = PitchScoreParser.Parse(
            "jianpu",
            new[] { "@key=C @octave=4 @bpm=120", "{1 2 3} {4 5 6}" },
            120,
            "4/4",
            480);
        var jianpuNotes = Compile(jianpuDocument, MusicScoreFormat.Jianpu, "风物之诗琴").Chart.NotationNotes;
        Assert.Equal(6, jianpuNotes.Count);
        var jianpuFirst = jianpuNotes.Take(3).ToList();
        var jianpuSecond = jianpuNotes.Skip(3).ToList();
        Assert.All(jianpuFirst, note =>
        {
            Assert.True(note.IsTuplet);
            Assert.Equal(3, note.TupletSize);
            Assert.Equal(jianpuFirst[0].TupletGroupId, note.TupletGroupId);
            Assert.Equal(4d, note.NoteType);
        });
        Assert.All(jianpuSecond, note =>
        {
            Assert.True(note.IsTuplet);
            Assert.Equal(3, note.TupletSize);
            Assert.Equal(jianpuSecond[0].TupletGroupId, note.TupletGroupId);
            Assert.Equal(4d, note.NoteType);
        });
        Assert.NotNull(jianpuFirst[0].TupletGroupId);
        Assert.NotEqual(jianpuFirst[0].TupletGroupId, jianpuSecond[0].TupletGroupId);
    }

    [Fact]
    public void PitchScoreDuration_IncludesTrailingRests()
    {
        var document = PitchScoreParser.Parse(
            "jianpu",
            new[] { "@key=C @octave=4 @bpm=120", "1 0 0 0" },
            120,
            "4/4",
            480);
        Assert.Equal(2000d, PitchScheduler.DocumentDurationMs(document));
        var score = ScoreFor(document, MusicScoreFormat.Jianpu);
        Assert.Equal(TimeSpan.FromMilliseconds(2000), score.Duration);
        var compiled = Compile(document, MusicScoreFormat.Jianpu, "风物之诗琴");
        Assert.Equal(TimeSpan.FromMilliseconds(2000), compiled.Timeline.Duration);
        var keyUp = Assert.Single(compiled.Timeline.Events, item => item.Type == PerformanceEventType.KeyUp);
        Assert.Equal(TimeSpan.FromMilliseconds(500), keyUp.Time);

        var restOnly = new NoteDocument
        {
            Bpm = 120,
            Rests = [new PitchRest("1", new ScorePosition(1, new PitchFraction(1)), new PitchFraction(4), new PitchFraction(0))]
        };
        Assert.Equal(2000d, PitchScheduler.DocumentDurationMs(restOnly));
    }

    [Fact]
    public void Staff_MeterChanges_KeepMeasureNumbersForNotesAndRests()
    {
        var lines = new[]
        {
            "X:1", "M:4/4", "L:1/4", "K:C", "C D E F | G A B c |", "M:3/4", "C D z F |"
        };
        var document = PitchScoreParser.Parse("staff", lines, 120, "4/4", 480);
        Assert.Equal(11, document.Notes.Count);
        var lastNote = document.Notes[^1];
        Assert.Equal(new PitchFraction(11), lastNote.AbsoluteBeat);
        Assert.Equal(4, lastNote.Start.Bar);

        var rest = Assert.Single(document.Rests);
        Assert.Equal(new PitchFraction(10), rest.AbsoluteBeat);
        Assert.Equal(3, rest.Start.Bar);
        Assert.Equal(3, rest.Start.Beat);

        var compiled = Compile(document, MusicScoreFormat.Staff, "风物之诗琴");
        Assert.Equal(11, compiled.Chart.Presses.Count);
        var lastNotation = compiled.Chart.NotationNotes.Last(note => !note.IsRest);
        Assert.Equal(3, lastNotation.MeasureIndex);
        var restNotation = Assert.Single(compiled.Chart.NotationNotes, note => note.IsRest);
        Assert.Equal(2, restNotation.MeasureIndex);
        Assert.Equal(new PitchFraction(1), restNotation.Duration);
    }

    [Fact]
    public void GuidedRests_AttachToFollowingPress_AndMidiHasNoNotation()
    {
        var document = PitchScoreParser.Parse("jianpu", new[] { "@key=C @octave=4 @bpm=120", "1 0 1" }, 120, "4/4", 480);
        var compiled = Compile(document, MusicScoreFormat.Jianpu, "风物之诗琴");
        Assert.Equal(2, compiled.Chart.Presses.Count);
        Assert.Equal(3, compiled.Chart.NotationNotes.Count);
        var rest = compiled.Chart.NotationNotes[1];
        Assert.True(rest.IsRest);
        Assert.Empty(rest.Keys);
        Assert.Empty(rest.Pitches);
        Assert.Equal(1, rest.PressIndex);
        Assert.Equal(0, compiled.Chart.NotationNotes[0].PressIndex);
        Assert.Equal(1, compiled.Chart.NotationNotes[2].PressIndex);

        var midiScore = new PerformanceScore
        {
            Format = MusicScoreFormat.MidiFile,
            MidiNotes =
            [
                new MidiNoteData(0, 60, TimeSpan.Zero, TimeSpan.FromMilliseconds(500)),
                new MidiNoteData(0, 64, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1000))
            ],
            Tracks = [new MusicTrackInfo { Index = 0, NoteCount = 2 }]
        };
        var midiCompiled = new MusicScoreCompiler().Compile(midiScore, BuiltInInstruments.Create("聚聚鼓"), 0);
        Assert.Equal(2, midiCompiled.Chart.Presses.Count);
        Assert.Empty(midiCompiled.Chart.NotationNotes);
    }

    [Fact]
    public void PitchScore_WithPercussionProfile_ReturnsEmptyAndReportsDiagnostic()
    {
        var document = PitchScoreParser.Parse("midi", new[] { "1|0|480|60" }, 120, "4/4", 480);
        var score = ScoreFor(document, MusicScoreFormat.PitchMidi);
        var drum = BuiltInInstruments.Create("聚聚鼓");
        Assert.False(drum.IsPitched);
        Assert.Equal(21, drum.Mappings.Count);
        Assert.Throws<FormatException>(() => PitchFitter.FitNotes(document.Notes, drum));

        var compiled = new MusicScoreCompiler().Compile(score, drum, 0);
        Assert.Empty(compiled.Timeline.Events);
        Assert.Contains(compiled.Diagnostics, diagnostic => diagnostic.Code == "instrument-not-pitched");
        Assert.Empty(compiled.Chart.Presses);
    }

    [Fact]
    public void Compiler_ProducesDiagnosticsForNearestPitch()
    {
        var document = PitchScoreParser.Parse("midi", new[] { "1|0|480|60", "1|0|480|61", "1|0|480|62" }, 120, "4/4", 480);
        var compiled = Compile(document, MusicScoreFormat.PitchMidi, "风物之诗琴");
        Assert.Contains(compiled.Diagnostics, diagnostic => diagnostic.Code == "nearest-pitch");

        var score = ScoreFor(document, MusicScoreFormat.PitchMidi);
        score.Diagnostics = compiled.Diagnostics;
        score.RefreshPlayableRatio();
        Assert.True(score.HasDiagnostics);
        Assert.NotEmpty(score.DiagnosticsText);
        Assert.Contains(score.Diagnostics, diagnostic => diagnostic.Code == "nearest-pitch");
    }

    [Fact]
    public void StandardMidiScore_CanStillUsePercussionProfileKeyboardMapping()
    {
        var drum = BuiltInInstruments.Create("聚聚鼓");
        var score = new PerformanceScore
        {
            Format = MusicScoreFormat.MidiFile,
            MidiNotes =
            [
                new MidiNoteData(0, 72, TimeSpan.Zero, TimeSpan.FromMilliseconds(500)),
                new MidiNoteData(0, 60, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1000)),
                new MidiNoteData(0, 200, TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(1500))
            ],
            Tracks = [new MusicTrackInfo { Index = 0, NoteCount = 3 }]
        };
        Assert.False(drum.IsPitched);
        var compiled = new MusicScoreCompiler().Compile(score, drum, 0);
        Assert.Equal(2, compiled.Timeline.Events.Count(item => item.Type == PerformanceEventType.KeyDown));
        Assert.Equal(2, compiled.MappedNoteCount);
        Assert.Equal(2, compiled.TrackMappedNoteCounts[0]);
        Assert.Empty(compiled.Diagnostics);

        score.MappedNoteCount = compiled.MappedNoteCount;
        score.Diagnostics = compiled.Diagnostics;
        score.RefreshPlayableRatio();
        Assert.Equal(3, score.ActiveNoteCount);
        Assert.True(score.ShowPlayableRatio);
        Assert.Equal(2d / 3d, score.PlayableRatio);
    }

    [Fact]
    public void Scheduler_SharedIntervalCore_AppliesMergeAndRetriggerPolicies()
    {
        KeyInterval[] intervals =
        [
            new('Q', 0, 500),
            new('Q', 400, 900)
        ];

        var (merged, mergeDiagnostics) = PitchScheduler.Schedule(intervals, KeyOverlapPolicy.Merge);
        Assert.Contains(mergeDiagnostics, diagnostic => diagnostic.Code == "key-overlap");
        Assert.Equal(2, merged.Events.Count);
        Assert.Equal(PerformanceEventType.KeyDown, merged.Events[0].Type);
        Assert.Equal(TimeSpan.Zero, merged.Events[0].Time);
        Assert.Equal(PerformanceEventType.KeyUp, merged.Events[1].Type);
        Assert.Equal(TimeSpan.FromMilliseconds(900), merged.Events[1].Time);

        var (retriggered, retriggerDiagnostics) = PitchScheduler.Schedule(intervals, KeyOverlapPolicy.Retrigger, totalDurationMs: 900);
        Assert.Empty(retriggerDiagnostics);
        Assert.Equal(
            new[]
            {
                (PerformanceEventType.KeyDown, 0d),
                (PerformanceEventType.KeyUp, 370d),
                (PerformanceEventType.KeyDown, 400d),
                (PerformanceEventType.KeyUp, 900d)
            },
            retriggered.Events.Select(item => (item.Type, item.Time.TotalMilliseconds)).ToArray());
    }

    [Fact]
    public void InstrumentKeyMapping_Serialization_PreservesChordPitches()
    {
        var mapping = new InstrumentKeyMapping('Q', [48, 52, 55]);
        var json = JsonConvert.SerializeObject(mapping);
        var reloaded = JsonConvert.DeserializeObject<InstrumentKeyMapping>(json)!;
        Assert.Equal(new[] { 48, 52, 55 }, reloaded.Pitches);
        Assert.Equal(48, reloaded.MidiNote);
        Assert.True(reloaded.IsChord);
        Assert.Equal("48/52/55", reloaded.PitchListText);

        var profile = new InstrumentProfile { Name = "余音", Kind = "pitched", Mappings = [new InstrumentKeyMapping('Q', [48, 52, 55])] };
        var reloadedProfile = JsonConvert.DeserializeObject<InstrumentProfile>(JsonConvert.SerializeObject(profile))!;
        var reloadedChord = Assert.Single(reloadedProfile.Mappings);
        Assert.Equal(new[] { 48, 52, 55 }, reloadedChord.Pitches);
        Assert.Equal("48/52/55", reloadedChord.PitchListText);
        Assert.True(reloadedChord.IsChord);

        reloaded.MidiNote = 50;
        Assert.Equal(new[] { 50 }, reloaded.Pitches);
        Assert.False(reloaded.IsChord);
        Assert.Equal("50", reloaded.PitchListText);
    }

    [Fact]
    public void TryGetKey_OctaveFoldFindsNearestSamePitchClass_AndExactDoesNotFold()
    {
        var vintage = BuiltInInstruments.Create("老旧的诗琴");
        Assert.True(vintage.TryGetKey(49, out var folded));
        Assert.Equal('W', folded);
        Assert.True(vintage.TryGetKey(73, out var exact));
        Assert.Equal('W', exact);

        var drum = BuiltInInstruments.Create("聚聚鼓");
        Assert.False(drum.TryGetKey(12, out _));
        Assert.False(drum.TryGetKey(84, out _));

        var custom = new InstrumentProfile
        {
            MappingMode = InstrumentMappingMode.Exact,
            Mappings = [new InstrumentKeyMapping('A', 60), new InstrumentKeyMapping { Key = "Z" }]
        };
        Assert.False(custom.TryGetKey(0, out _));
        Assert.True(custom.TryGetKey(60, out var exactKey));
        Assert.Equal('A', exactKey);
    }

    [Theory]
    [InlineData("yuanqin", "\"Q[4]E[4]\"")]
    [InlineData("keyboard", "\"QW\"")]
    [InlineData("midi", "\"DQ480\"")]
    public async Task LegacyAutoYuanQinFormats_AreRejectedAndNotRewritten(string type, string notes)
    {
        var directory = Path.Combine(Path.GetTempPath(), "bgi-music-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "song.json");
        try
        {
            var raw = new JObject
            {
                ["name"] = "旧谱合成",
                ["author"] = "测试",
                ["instrument"] = "风物之诗琴",
                ["description"] = "合成旧谱",
                ["type"] = type,
                ["bpm"] = 120,
                ["time_signature"] = "4/4",
                ["ticks"] = 480,
                ["notes"] = notes
            };
            var original = raw.ToString();
            File.WriteAllText(path, original);

            var parser = new MusicScoreParser();
            var score = await parser.ParseAsync(path, directory, CancellationToken.None);
            Assert.False(score.IsValid);
            Assert.False(string.IsNullOrWhiteSpace(score.Error));
            Assert.Equal(original, File.ReadAllText(path));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    [Fact]
    public async Task StandardMidiFile_ParsesMusicalTime_AndBuildsGuidedNotationForPitchedProfile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bgi-music-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "song.mid");
        try
        {
            var chunk = new TrackChunk(
                new NoteOnEvent((SevenBitNumber)60, (SevenBitNumber)90) { DeltaTime = 0 },
                new NoteOffEvent((SevenBitNumber)60, (SevenBitNumber)0) { DeltaTime = 480 },
                new NoteOnEvent((SevenBitNumber)64, (SevenBitNumber)90) { DeltaTime = 1440 },
                new NoteOffEvent((SevenBitNumber)64, (SevenBitNumber)0) { DeltaTime = 240 });
            new MidiFile(chunk) { TimeDivision = new TicksPerQuarterNoteTimeDivision(480) }.Write(path, true);

            var score = await new MusicScoreParser().ParseAsync(path, directory, CancellationToken.None);
            Assert.True(score.IsValid);
            Assert.Equal(480, score.TicksPerQuarterNote);
            Assert.Equal(2, score.MidiNotes.Count);
            Assert.Equal(480, score.MidiNotes[0].LengthTicks);
            Assert.Equal(0, score.MidiNotes[0].MeasureIndex);
            Assert.Equal(240, score.MidiNotes[1].LengthTicks);
            Assert.Equal(1, score.MidiNotes[1].MeasureIndex);

            var compiled = new MusicScoreCompiler().Compile(score, BuiltInInstruments.Create("风物之诗琴"), 0);
            Assert.Equal(2, compiled.Chart.Presses.Count);
            Assert.Equal(2, compiled.Chart.NotationNotes.Count);
            var first = compiled.Chart.NotationNotes[0];
            Assert.Equal(0, first.PressIndex);
            Assert.Equal(new[] { 'A' }, first.Keys);
            Assert.Equal(new[] { 60 }, first.Pitches);
            Assert.Equal(new PitchFraction(1), first.Duration);
            Assert.Equal(0, first.MeasureIndex);
            Assert.False(first.IsRest);
            var second = compiled.Chart.NotationNotes[1];
            Assert.Equal(1, second.PressIndex);
            Assert.Equal(new[] { 'D' }, second.Keys);
            Assert.Equal(new[] { 64 }, second.Pitches);
            Assert.Equal(new PitchFraction(1, 2), second.Duration);
            Assert.Equal(1, second.MeasureIndex);

            // 鼓类没有音高，仍可按 21 键映射演奏，但不生成记谱。
            var drumCompiled = new MusicScoreCompiler().Compile(score, BuiltInInstruments.Create("聚聚鼓"), 0);
            Assert.Equal(2, drumCompiled.Chart.Presses.Count);
            Assert.Empty(drumCompiled.Chart.NotationNotes);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    [Fact]
    public async Task StandardMidiFile_WithSmpteTimeDivision_IsRejectedWithReadableError()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bgi-music-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "smpte.mid");
        try
        {
            var chunk = new TrackChunk(
                new NoteOnEvent((SevenBitNumber)60, (SevenBitNumber)90) { DeltaTime = 0 },
                new NoteOffEvent((SevenBitNumber)60, (SevenBitNumber)0) { DeltaTime = 1000 });
            new MidiFile(chunk) { TimeDivision = new SmpteTimeDivision(SmpteFormat.TwentyFive, 40) }.Write(path, true);

            var score = await new MusicScoreParser().ParseAsync(path, directory, CancellationToken.None);
            Assert.False(score.IsValid);
            Assert.Contains("不支持 SMPTE", score.Error ?? string.Empty);
            Assert.Empty(score.MidiNotes);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    [Fact]
    public void StandardMidi_WithChordInstrument_MapsSingleNotesOnlyAndKeepsSourcePitchesInNotation()
    {
        var score = new PerformanceScore
        {
            Format = MusicScoreFormat.MidiFile,
            TicksPerQuarterNote = 480,
            MidiNotes =
            [
                new MidiNoteData(0, 72, TimeSpan.Zero, TimeSpan.FromMilliseconds(500), 480, 0),
                new MidiNoteData(0, 48, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1000), 480, 0),
                new MidiNoteData(0, 50, TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(1500), 480, 0),
                new MidiNoteData(0, 52, TimeSpan.FromMilliseconds(1500), TimeSpan.FromMilliseconds(2000), 480, 0)
            ],
            Tracks = [new MusicTrackInfo { Index = 0, NoteCount = 4 }]
        };

        var compiled = new MusicScoreCompiler().Compile(score, BuiltInInstruments.Create("余音"), 0);
        var downs = compiled.Timeline.Events
            .Where(item => item.Type == PerformanceEventType.KeyDown)
            .Select(item => item.Key)
            .ToArray();
        Assert.Equal(new[] { 'A', 'Z', 'X', 'C' }, downs);
        Assert.Equal(4, compiled.MappedNoteCount);
        var notation = compiled.Chart.NotationNotes;
        Assert.Equal(4, notation.Count);
        Assert.Equal(new[] { 'A', 'Z', 'X', 'C' }, notation.Select(note => note.Keys.Single()).ToArray());
        Assert.Equal(new[] { 72, 48, 50, 52 }, notation.Select(note => note.Pitches.Single()).ToArray());
        Assert.All(notation, note => Assert.Equal(new PitchFraction(1), note.Duration));
    }

    [Fact]
    public void BuiltInProfileSync_RefreshesUntouchedLegacySeeds_AndKeepsCustomMappings()
    {
        var standardKeys = BuiltInInstruments.Create("风物之诗琴").Mappings;
        InstrumentProfile Legacy(string name)
        {
            var profile = new InstrumentProfile { Name = name, Kind = "pitched", MappingMode = InstrumentMappingMode.MelodicOctaveFold };
            foreach (var mapping in standardKeys)
            {
                profile.Mappings.Add(new InstrumentKeyMapping(mapping.Key[0], mapping.MidiNote));
            }
            return profile;
        }

        var chordLyre = Legacy("余音");
        chordLyre.MappingMode = InstrumentMappingMode.Exact;
        var vintageLyre = Legacy("老旧的诗琴");
        var drum = Legacy("荒泷·盛世豪鼓");
        var customHorn = new InstrumentProfile
        {
            Name = "晚风圆号",
            Kind = "pitched",
            MappingMode = InstrumentMappingMode.MelodicOctaveFold,
            Mappings = new ObservableCollection<InstrumentKeyMapping> { new('Q', 60) }
        };
        var profiles = new ObservableCollection<InstrumentProfile> { chordLyre, vintageLyre, drum, customHorn };

        Assert.True(BuiltInInstruments.SyncProfiles(profiles));
        Assert.Equal(11, profiles.Count);
        Assert.Equal(21, chordLyre.Mappings.Count);
        Assert.Equal(new[] { 48, 52, 55 }, chordLyre.Mappings.Single(mapping => mapping.Key == "Q").Pitches);
        Assert.Equal(InstrumentMappingMode.Exact, chordLyre.MappingMode);
        Assert.Equal(21, vintageLyre.Mappings.Count);
        Assert.Equal(72, vintageLyre.Mappings.Single(mapping => mapping.Key == "Q").MidiNote);
        Assert.Equal(InstrumentMappingMode.MelodicOctaveFold, vintageLyre.MappingMode);
        Assert.Equal("percussion", drum.Kind);
        Assert.Equal(InstrumentMappingMode.Exact, drum.MappingMode);
        Assert.Equal(21, drum.Mappings.Count);
        Assert.Equal(60, Assert.Single(customHorn.Mappings).MidiNote);
        Assert.Equal(InstrumentMappingMode.MelodicOctaveFold, customHorn.MappingMode);
        Assert.False(BuiltInInstruments.SyncProfiles(profiles));
    }
}
