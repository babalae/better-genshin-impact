using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.MapMask;
using BetterGenshinImpact.GameTask.MapMask.Track;
using BetterGenshinImpact.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;

/// <summary>验证移动轨迹文件的开始、结束、内容和清理。</summary>
public sealed class MapTrackRecorderTests : IDisposable
{
    /// <summary>本用例的轨迹目录。</summary>
    private readonly string _directory = Path.Combine(AppContext.BaseDirectory, $"MapTrackTests-{Guid.NewGuid():N}");

    /// <summary>可控制的时钟。</summary>
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 24, 12, 30, 0, TimeSpan.Zero));

    /// <summary>已开启记录的配置。</summary>
    private readonly MapMaskConfig _config = new() { Enabled = true, PathAutoRecordEnabled = true };

    /// <summary>被测对象。</summary>
    private readonly MapTrackRecorder _recorder;

    /// <summary>当前位置。</summary>
    private double _x = 1234.56;

    public MapTrackRecorderTests()
    {
        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(8), "test", "test"));
        _recorder = new MapTrackRecorder(new AllConfig { MapMaskConfig = _config }, _directory, _time, NullLogger<MapTrackRecorder>.Instance);
    }

    /// <summary>关闭文件并删除目录。</summary>
    public void Dispose()
    {
        _recorder.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }
    }

    /// <summary>录制中即可读到完整的行，内容与约定的格式一致。</summary>
    [Fact]
    public void Report_WritesReadableJsonLines()
    {
        Walk(3);
        _recorder.ReportJumpKey();
        Walk(1);

        var file = Assert.Single(Files());
        Assert.Matches(@"^20261224-203000_[0-9a-f]{8}\.jsonl$", Path.GetFileName(file));
        var text = ReadWhileRecording(file);
        Assert.EndsWith("\n", text);
        Assert.DoesNotContain("\r", text);
        Assert.StartsWith("{\"k\":\"head\",\"v\":1,\"id\":\"", text);
        var lines = text.TrimEnd('\n').Split('\n');
        Assert.Contains("\"start\":\"2026-12-24T20:30:00.250+08:00\"", lines[0]);
        Assert.Contains("\"jump\":true,\"share\":false}", lines[0]);
        Assert.Equal("{\"k\":\"seg\",\"t\":0.0,\"map\":\"Teyvat\",\"why\":\"start\"}", lines[1]);
        Assert.Equal("{\"k\":\"p\",\"t\":0.0,\"x\":1235.6,\"y\":-789.0}", lines[2]);
        Assert.Contains(lines, line => line.EndsWith("\"s\":\"jump\"}"));
        Assert.All(lines, line => JObject.Parse(line));
    }

    /// <summary>开关关闭，或没有确认的路线时不创建文件。</summary>
    [Fact]
    public void Report_DisabledOrUnconfirmed_CreatesNoFile()
    {
        Walk(0.5);
        _recorder.Stop();
        _config.Enabled = false;
        Walk(5);
        Assert.Empty(Files());
    }

    /// <summary>关闭开关时结束文件，重新开启后写入新文件。</summary>
    [Fact]
    public void Config_Toggled_StartsNewFile()
    {
        Walk(3);
        _config.PathAutoRecordEnabled = false;
        AssertClosed(Assert.Single(Files()));
        _config.PathAutoRecordEnabled = true;
        Walk(3);
        Assert.Equal(2, Files().Length);
    }

    /// <summary>自动任务期间没有新的定位，30 分钟内恢复时写在同一个文件，但另起一段。</summary>
    [Fact]
    public void Report_AfterShortPause_ContinuesSameFile()
    {
        Walk(3);
        _time.Advance(TimeSpan.FromMinutes(10));
        Walk(3);
        Assert.Equal(2, ReadWhileRecording(Assert.Single(Files())).Split("\"k\":\"seg\"").Length - 1);
    }

    /// <summary>空闲 30 分钟后自动结束文件，不需要等下一次定位。</summary>
    [Fact]
    public void Idle_ClosesFile()
    {
        Walk(3);
        _time.Advance(TimeSpan.FromMinutes(31));
        AssertClosed(Assert.Single(Files()));
        Walk(3);
        Assert.Equal(2, Files().Length);
    }

    /// <summary>录满 2 小时换一个文件。</summary>
    [Fact]
    public void Report_TwoHours_RollsFile()
    {
        for (var i = 0; i < 2 * 60 * 60 / 5 + 5; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(5));
            Report();
        }

        Assert.Equal(2, Files().Length);
        AssertClosed(Files().Order().First());
    }

    /// <summary>清理存储空间时跳过正在录制的文件，其余删除。</summary>
    [Fact]
    public void StorageClear_SkipsRecordingFile()
    {
        Walk(3);
        _recorder.Stop();
        Walk(3);
        var result = StorageFileOperations.Clear(_directory);
        Assert.Equal(1, result.SkippedFiles);
        Assert.Single(Files());
        Walk(1);
        _recorder.Stop();
        Assert.All(File.ReadAllLines(Files()[0]), line => JObject.Parse(line));
    }

    /// <summary>无法写入时停止记录，不抛出异常；停止后可以重新开始。</summary>
    [Fact]
    public void Report_WriteFails_StopsWithoutThrowing()
    {
        // 用同名文件占住目录，使创建目录失败
        File.WriteAllText(_directory, "");
        Walk(5);
        File.Delete(_directory);
        Walk(5);
        Assert.Empty(Files());
        _recorder.Stop();
        Walk(3);
        Assert.Single(Files());
    }

    /// <summary>每 0.25 秒报告一次，每秒前进 4 个游戏单位。</summary>
    private void Walk(double seconds)
    {
        for (var i = 0; i < seconds * 4; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(0.25));
            _x += 1;
            Report();
        }
    }

    /// <summary>报告当前位置。</summary>
    private void Report() =>
        _recorder.Report(new MapTrackSample(_recorder.Now, MapTypes.Teyvat, _x, -789.01, MapTrackMotion.Normal), true);

    /// <summary>全部轨迹文件。</summary>
    private string[] Files() => Directory.Exists(_directory) ? Directory.GetFiles(_directory) : [];

    /// <summary>读取正在录制的文件。</summary>
    private static string ReadWhileRecording(string file)
    {
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd();
    }

    /// <summary>文件已关闭：能以独占方式打开。</summary>
    private static void AssertClosed(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
    }
}
