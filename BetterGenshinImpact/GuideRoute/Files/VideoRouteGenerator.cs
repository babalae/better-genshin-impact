using System;
using System.Linq;
using BetterGenshinImpact.GuideRoute.Capture;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.GuideRoute.Files;

/// <summary>
/// 离线生成全程路线：让页面送来整个视频的画面，等识别线程处理完后保存（见 Docs/design/guide-route.md 第 18 节）。
/// 识别由 <see cref="VideoRouteRecognizer"/> 完成，与实时跟跑共用结果。只在界面线程使用
/// </summary>
/// <param name="recognizer">识别线程</param>
/// <param name="store">路线文件</param>
/// <param name="logger">日志</param>
public sealed class VideoRouteGenerator(VideoRouteRecognizer recognizer, VideoRouteFileStore store, ILogger<VideoRouteGenerator> logger)
{
    /// <summary>
    /// 正在进行的一次生成
    /// </summary>
    /// <param name="Source">画面来源</param>
    /// <param name="Video">视频</param>
    private sealed record Job(IGuideFrameSource Source, GuideVideoInfo Video)
    {
        /// <summary>执行自动化任务时暂停</summary>
        public bool IsPaused { get; set; }

        /// <summary>是否已经提示过画质低</summary>
        public bool HasWarnedQuality { get; set; }
    }

    /// <summary>当前的生成，没有时为 null</summary>
    private Job? _job;

    /// <summary>
    /// 是否正在生成，包括暂停
    /// </summary>
    public bool IsRunning => _job != null;

    /// <summary>
    /// 是否暂停
    /// </summary>
    public bool IsPaused => _job is { IsPaused: true };

    /// <summary>
    /// 完成的百分比
    /// </summary>
    public int Percent { get; private set; }

    /// <summary>
    /// 状态或进度变化
    /// </summary>
    public event Action? Changed;

    /// <summary>
    /// 需要在小窗上短暂提示的文字
    /// </summary>
    public event Action<string>? NoticeRaised;

    /// <summary>
    /// 路线文件已经保存
    /// </summary>
    public event Action? Saved;

    /// <summary>
    /// 开始生成，替换正在进行的生成
    /// </summary>
    /// <param name="source">画面来源</param>
    /// <param name="video">当前视频</param>
    /// <param name="isPaused">是否先暂停，等 <see cref="SetPaused"/> 后再开始</param>
    public void Start(IGuideFrameSource source, GuideVideoInfo video, bool isPaused)
    {
        Cancel();
        _job = new Job(source, video) { IsPaused = isPaused };
        Percent = 0;
        source.GenerateProgressed += OnProgressed;
        logger.LogInformation("视频跟跑：开始生成全程路线：{Title}（{Bvid} P{Page}）", video.Title, video.Bvid, video.Page);
        if (!isPaused)
        {
            source.StartGenerating(video.VideoId);
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// 取消生成，不保存文件。已经识别的画面保留，再次生成时接着处理
    /// </summary>
    public void Cancel()
    {
        if (_job is { } job)
        {
            Finish(job);
            job.Source.StopGenerating();
        }
    }

    /// <summary>
    /// 暂停或继续
    /// </summary>
    public void SetPaused(bool isPaused)
    {
        if (_job is not { } job || job.IsPaused == isPaused)
        {
            return;
        }

        job.IsPaused = isPaused;
        if (isPaused)
        {
            job.Source.StopGenerating();
        }
        else
        {
            job.Source.StartGenerating(job.Video.VideoId);
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// 收到页面的进度
    /// </summary>
    private void OnProgressed(GuideGenerateProgress progress)
    {
        if (_job is not { } job || progress.VideoId != job.Video.VideoId)
        {
            return;
        }

        switch (progress.State)
        {
            case GuideGenerateState.Failed:
                Finish(job);
                logger.LogWarning("视频跟跑：生成全程路线失败，{Reason}", progress.Reason);
                NoticeRaised?.Invoke("生成全程路线失败，请稍后重试");
                break;
            case GuideGenerateState.Completed:
                Save(job, progress.Height);
                break;
            default:
                Percent = progress.Percent;
                if (progress.IsLowQuality && !job.HasWarnedQuality)
                {
                    job.HasWarnedQuality = true;
                    NoticeRaised?.Invoke("画质低于 1080P，识别效果较差。登录 B 站后通常可用 1080P");
                }

                Changed?.Invoke();
                break;
        }
    }

    /// <summary>
    /// 等识别线程处理完所有画面后保存。等待期间可能被取消
    /// </summary>
    private async void Save(Job job, int height)
    {
        try
        {
            var route = await recognizer.FlushAsync();
            if (_job != job)
            {
                return;
            }

            if (route.VideoId != job.Video.VideoId || route.Segments.Count == 0)
            {
                Finish(job);
                NoticeRaised?.Invoke("没有识别到路线，未保存");
                return;
            }

            store.Save(job.Video, route, height);
            Finish(job);
            var percent = 100 * route.Samples.Count(sample => sample.Position != null) / route.Samples.Count;
            logger.LogInformation("视频跟跑：全程路线已保存，{Percent}% 的画面定位成功：{Path}", percent, store.GetPath(job.Video));
            NoticeRaised?.Invoke($"全程路线已保存，{percent}% 的画面定位成功");
            Saved?.Invoke();
        }
        catch (Exception e)
        {
            Finish(job);
            logger.LogError(e, "视频跟跑：保存全程路线失败");
            NoticeRaised?.Invoke("保存全程路线失败");
        }
    }

    /// <summary>
    /// 结束一次生成
    /// </summary>
    private void Finish(Job job)
    {
        if (_job != job)
        {
            return;
        }

        _job = null;
        job.Source.GenerateProgressed -= OnProgressed;
        Changed?.Invoke();
    }
}
