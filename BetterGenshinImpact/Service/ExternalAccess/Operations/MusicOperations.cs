using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Music.Model;
using BetterGenshinImpact.GameTask.Music.Service;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>一首曲谱。</summary>
/// <param name="Path">相对曲库目录的路径，用于播放。</param>
/// <param name="Name">曲名。</param>
/// <param name="Author">制谱者。</param>
/// <param name="Instrument">乐器。</param>
/// <param name="Error">不能播放的原因；可以播放时为 null。</param>
public sealed record MusicScoreDto(string Path, string Name, string Author, string Instrument, string? Error);

/// <summary>播放的参数。</summary>
/// <param name="Path">曲谱路径。</param>
/// <param name="Mode">播放方式。</param>
public sealed record PlayMusicRequest([property: Description("曲谱路径，取自 music.listScores")] string Path,
    [property: Description("播放方式：sequential 顺序、singleLoop 单曲循环、shuffle 随机；不填则使用软件设置")] MusicPlaybackMode? Mode = null);

/// <summary>演奏状态。</summary>
/// <param name="State">状态。</param>
/// <param name="TrackName">曲名。</param>
/// <param name="PositionSeconds">当前位置。</param>
/// <param name="DurationSeconds">总时长。</param>
/// <param name="Speed">速度倍率。</param>
public sealed record MusicPlaybackDto(MusicPlaybackState State, string TrackName, double PositionSeconds, double DurationSeconds, double Speed);

/// <summary>自动演奏：曲库、播放和切歌。</summary>
public sealed class MusicOperations(
    AllConfig config,
    IMusicLibraryService library,
    IInstrumentProfileService instruments,
    IMusicPlaybackService playback,
    ActivityReader activityReader,
    ILogger<MusicOperations> logger) : IExternalOperations
{
    /// <summary>列出曲库。</summary>
    [ExternalOperation("music.listScores", ExternalAccessLevel.Read, "列出曲库目录中的曲谱", Exposure = ExternalExposure.FirstParty)]
    public async Task<IReadOnlyList<MusicScoreDto>> ListAsync(CancellationToken ct) => (await ScanAsync(ct).ConfigureAwait(false))
        .Select(score => new MusicScoreDto(score.RelativePath, score.Name, score.Author, score.Instrument, score.Error)).ToArray();

    /// <summary>取得演奏状态。</summary>
    [ExternalOperation("music.getPlayback", ExternalAccessLevel.Read, "取得正在演奏的曲目和进度", Exposure = ExternalExposure.FirstParty, RunsInGame = true)]
    public MusicPlaybackDto GetPlayback()
    {
        var snapshot = playback.Snapshot;
        return new MusicPlaybackDto(snapshot.State, snapshot.TrackName, snapshot.Position.TotalSeconds, snapshot.Duration.TotalSeconds, snapshot.Speed);
    }

    /// <summary>从一首曲谱开始演奏。</summary>
    [ExternalOperation("music.play", ExternalAccessLevel.Control, "从一首曲谱开始演奏，之后按播放方式继续演奏曲库中的其他曲谱；需要先在游戏中打开乐器",
        Exposure = ExternalExposure.FirstParty, StartsBackgroundWork = true, RunsInGame = true)]
    public async Task PlayAsync(PlayMusicRequest request, CancellationToken ct)
    {
        await activityReader.RequireIdleAsync(ct).ConfigureAwait(false);
        var queue = (await ScanAsync(ct).ConfigureAwait(false)).Where(score => score.IsValid).ToList();
        var startIndex = queue.FindIndex(score => string.Equals(score.RelativePath, request.Path, StringComparison.OrdinalIgnoreCase));
        if (startIndex < 0)
        {
            throw new KeyNotFoundException($"没有可以播放的曲谱 {request.Path}。");
        }

        var options = CreateOptions(request.Mode);
        ExternalDispatch.RunInBackground(logger, "自动演奏", () => new TaskRunner().RunThreadAsync(
            (_, token) => playback.RunPlaylistAsync(queue, startIndex, options, token)));
    }

    /// <summary>暂停演奏。</summary>
    [ExternalOperation("music.pause", ExternalAccessLevel.Control, "暂停演奏", Exposure = ExternalExposure.FirstParty, RunsInGame = true)]
    public void Pause() => Control(playback.Pause);

    /// <summary>继续演奏。</summary>
    [ExternalOperation("music.resume", ExternalAccessLevel.Control, "继续演奏", Exposure = ExternalExposure.FirstParty, RunsInGame = true)]
    public void Resume() => Control(playback.Resume);

    /// <summary>下一首。</summary>
    [ExternalOperation("music.next", ExternalAccessLevel.Control, "切换到下一首", Exposure = ExternalExposure.FirstParty, RunsInGame = true)]
    public void Next() => Control(playback.Next);

    /// <summary>上一首。</summary>
    [ExternalOperation("music.previous", ExternalAccessLevel.Control, "切换到上一首", Exposure = ExternalExposure.FirstParty, RunsInGame = true)]
    public void Previous() => Control(playback.Previous);

    /// <summary>停止演奏。</summary>
    [ExternalOperation("music.stop", ExternalAccessLevel.Control, "停止演奏", Exposure = ExternalExposure.FirstParty, RunsInGame = true)]
    public void Stop() => Control(playback.Stop);

    /// <summary>控制正在进行的演奏。</summary>
    private void Control(Action action)
    {
        if (playback.Snapshot.State == MusicPlaybackState.Stopped)
        {
            throw new InvalidOperationException("没有正在演奏的曲谱。");
        }

        action();
    }

    /// <summary>扫描曲库，并为没有指定输出乐器的曲谱选择默认乐器。</summary>
    private async Task<IReadOnlyList<PerformanceScore>> ScanAsync(CancellationToken ct)
    {
        var scores = await library.ScanAsync(config.MusicConfig.MusicFolder, ct).ConfigureAwait(false);
        foreach (var score in scores.Where(score => string.IsNullOrWhiteSpace(score.OutputProfileName)))
        {
            score.OutputProfileName = instruments.Find(score.Instrument).Name;
        }

        return scores;
    }

    /// <summary>按软件设置生成演奏选项。</summary>
    private MusicPlaybackOptions CreateOptions(MusicPlaybackMode? mode)
    {
        var settings = config.MusicConfig;
        return new MusicPlaybackOptions
        {
            InputMode = Enum.TryParse<MusicInputMode>(settings.InputMode, out var inputMode) ? inputMode : MusicInputMode.BackgroundPostMessage,
            PlaybackMode = mode ?? (Enum.TryParse<MusicPlaybackMode>(settings.PlaybackMode, out var saved) ? saved : MusicPlaybackMode.Sequential),
            Speed = settings.Speed,
            CustomBpm = settings.UseCustomBpm ? Math.Clamp(settings.CustomBpm, 1, 1000) : null,
            AutoSwitchInstrument = settings.AutoSwitchInstrument
        };
    }
}
