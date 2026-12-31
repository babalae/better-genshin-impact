using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading;
using BetterGenshinImpact.Core.Config;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.GameTask.MapMask.Track;

/// <summary>
/// 记录玩家走过的路线（见 Docs/design/map-track.md）。DI 单例，接收 <see cref="MapMaskTrigger"/> 的定位结果，管理当前文件的开始和结束。
/// 会被定位线程、调度线程和界面线程调用，全部状态由一把锁保护
/// </summary>
public sealed class MapTrackRecorder : IDisposable
{
    /// <summary>
    /// 单个文件最长的录制时间，到时间后换一个文件
    /// </summary>
    private static readonly TimeSpan MaxFileDuration = TimeSpan.FromHours(2);

    /// <summary>
    /// 多久没有新的点就结束当前文件
    /// </summary>
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(30);

    /// <summary>
    /// 检查是否空闲过久的间隔
    /// </summary>
    private static readonly TimeSpan IdleCheckInterval = TimeSpan.FromMinutes(1);

    /// <summary>
    /// 保护下面的全部状态
    /// </summary>
    private readonly object _lock = new();

    /// <summary>
    /// 配置根。每次从这里读取，切换账号后使用新账号的设置
    /// </summary>
    private readonly AllConfig _allConfig;

    /// <summary>
    /// 对记录开关的订阅，随账号切换
    /// </summary>
    private readonly IDisposable _configSubscription;

    /// <summary>
    /// 现在生效的地图遮罩配置，记录开关在其中
    /// </summary>
    private MapMaskConfig _config => _allConfig.MapMaskConfig;

    /// <summary>
    /// 轨迹目录
    /// </summary>
    private readonly string _directory;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger<MapTrackRecorder> _logger;

    /// <summary>
    /// <see cref="Now"/> 的起点
    /// </summary>
    private readonly long _startTimestamp;

    /// <summary>
    /// 当前文件的采样与分段
    /// </summary>
    private MapTrackSampler _sampler = new();

    /// <summary>
    /// 当前文件，还没有确认第一段路线时为 null
    /// </summary>
    private MapTrackWriter? _writer;

    /// <summary>
    /// 当前文件最近一次写入的时间
    /// </summary>
    private TimeSpan _lastWriteTime;

    /// <summary>
    /// 空闲检查，只在有文件时运行
    /// </summary>
    private ITimer? _idleTimer;

    /// <summary>
    /// 写入失败后不再记录，直到重新打开开关或重新启动截图器
    /// </summary>
    private bool _isFailed;

    /// <summary>
    /// 创建记录服务
    /// </summary>
    /// <param name="config">配置根</param>
    /// <param name="directory">轨迹目录</param>
    /// <param name="timeProvider">时钟</param>
    /// <param name="logger">日志</param>
    public MapTrackRecorder(AllConfig config, string directory, TimeProvider timeProvider, ILogger<MapTrackRecorder> logger)
    {
        _allConfig = config;
        _directory = directory;
        _timeProvider = timeProvider;
        _logger = logger;
        _startTimestamp = timeProvider.GetTimestamp();
        _configSubscription = config.ObserveAccount(account => account.MapMaskConfig, OnConfigChanged);
    }

    /// <summary>
    /// 轨迹默认保存的目录。属于用户数据，放在 User 下随用户迁移版本
    /// </summary>
    public static string DefaultDirectory => Global.Absolute(@"User\MapTrack");

    /// <summary>
    /// 用户是否开启了记录。记录是地图遮罩的一部分，遮罩关闭时不记录
    /// </summary>
    public bool IsEnabled => _config.Enabled && _config.PathAutoRecordEnabled;

    /// <summary>
    /// 当前时间，单调递增，不受系统改时间影响
    /// </summary>
    public TimeSpan Now => _timeProvider.GetElapsedTime(_startTimestamp);

    /// <summary>
    /// 报告一次成功的定位
    /// </summary>
    /// <param name="sample">定位结果</param>
    /// <param name="isJumpSupported">当前运行环境能否识别跳跃</param>
    public void Report(MapTrackSample sample, bool isJumpSupported)
    {
        lock (_lock)
        {
            if (!IsEnabled || _isFailed)
            {
                return;
            }

            // 空闲过久或录满时间：结束当前文件，这个样本属于下一个文件
            if (_writer != null && (IsIdle(sample.Time) || sample.Time - _sampler.Origin >= MaxFileDuration))
            {
                CloseFile();
            }

            Write(_sampler.Add(sample), isJumpSupported);
        }
    }

    /// <summary>
    /// 报告处于大地图界面，用来判断传送
    /// </summary>
    public void ReportBigMap()
    {
        lock (_lock)
        {
            _sampler.OnBigMap(Now);
        }
    }

    /// <summary>
    /// 报告按下了跳跃键
    /// </summary>
    public void ReportJumpKey()
    {
        lock (_lock)
        {
            _sampler.OnJumpKey(Now);
        }
    }

    /// <summary>
    /// 结束当前文件。之后还有新的定位结果时开始新文件
    /// </summary>
    public void Stop()
    {
        lock (_lock)
        {
            CloseFile();
            _isFailed = false;
        }
    }

    /// <summary>
    /// 退出程序时结束当前文件
    /// </summary>
    public void Dispose()
    {
        _configSubscription.Dispose();
        Stop();
    }

    /// <summary>
    /// 关闭记录或地图遮罩、换成没有开启记录的账号时结束当前文件
    /// </summary>
    private void OnConfigChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or nameof(MapMaskConfig.Enabled) or nameof(MapMaskConfig.PathAutoRecordEnabled) && !IsEnabled)
        {
            Stop();
        }
    }

    /// <summary>
    /// 定时检查：长时间没有新的点时结束文件，不一直占用它
    /// </summary>
    private void OnIdleCheck(object? state)
    {
        lock (_lock)
        {
            if (_writer != null && IsIdle(Now))
            {
                CloseFile();
            }
        }
    }

    /// <summary>
    /// 到指定时间为止是否空闲过久
    /// </summary>
    private bool IsIdle(TimeSpan time) => time - _lastWriteTime >= IdleTimeout;

    /// <summary>
    /// 写入若干行，第一次写入时创建文件。失败时停止记录
    /// </summary>
    private void Write(List<MapTrackLine> lines, bool isJumpSupported)
    {
        if (lines.Count == 0)
        {
            return;
        }

        try
        {
            _writer ??= OpenFile(isJumpSupported);
            foreach (var line in lines)
            {
                _writer.Write(line);
            }

            _lastWriteTime = Now;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(e, "写入移动轨迹失败，已停止记录。重新打开“记录移动轨迹”后再试");
            _isFailed = true;
            CloseFile();
        }
    }

    /// <summary>
    /// 创建文件
    /// </summary>
    private MapTrackWriter OpenFile(bool isJumpSupported)
    {
        // 第一段路线确认时已经过去了一小段时间，文件的开始时间要对应第一个点
        var start = _timeProvider.GetLocalNow() - (Now - _sampler.Origin!.Value);
        var writer = new MapTrackWriter(_directory, start, Global.Version, isJumpSupported);
        _idleTimer = _timeProvider.CreateTimer(OnIdleCheck, null, IdleCheckInterval, IdleCheckInterval);
        _logger.LogInformation("开始记录移动轨迹：{FileName}", Path.GetFileName(writer.FilePath));
        return writer;
    }

    /// <summary>
    /// 结束当前文件，并为下一个文件重新开始采样
    /// </summary>
    private void CloseFile()
    {
        var writer = _writer;
        _writer = null;
        _idleTimer?.Dispose();
        _idleTimer = null;
        var remaining = _sampler.Finish();
        _sampler = new MapTrackSampler();
        if (writer == null)
        {
            return;
        }

        try
        {
            // 写入失败后关闭时，文件可能停在半行，不再追加
            if (!_isFailed)
            {
                remaining.ForEach(writer.Write);
            }

            writer.Dispose();
            _logger.LogInformation("移动轨迹记录结束：{FileName}", Path.GetFileName(writer.FilePath));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(e, "结束移动轨迹文件失败：{FileName}", Path.GetFileName(writer.FilePath));
        }
    }
}
