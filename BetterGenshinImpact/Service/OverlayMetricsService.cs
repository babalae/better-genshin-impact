using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Platform.Wine;
using BetterGenshinImpact.Service.Interface;
using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using BetterGenshinImpact.Service.Model;
using BetterGenshinImpact.Service.Model.OverlayMetric;

namespace BetterGenshinImpact.Service;

public sealed class OverlayMetricsService : IDisposable
{
    // 调度器可能按几十毫秒上报一次，遮罩文本和硬件传感器分别节流，避免 UI 与 LibreHardwareMonitor 高频刷新。
    private static readonly TimeSpan PublishInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan HardwareRefreshInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan GpuQueryResetInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PeakProcessingCostWindow = TimeSpan.FromSeconds(5);

    private readonly ILogger<OverlayMetricsService> _logger = App.GetLogger<OverlayMetricsService>();
    private readonly IConfigService? _configService = App.GetService<IConfigService>();
    private readonly object _locker = new();
    private readonly object _hardwareLocker = new();
    private readonly MaskWindowConfig? _maskWindowConfig;

    private Computer? _computer;
    private bool _hardwareInitialized;
    private bool _hardwareWarningLogged;
    private GameGpuUsageProvider? _gameGpuUsageProvider;
    private bool _gpuMetricsUnavailable;
    private bool _gpuWarningLogged;

    private double? _gameFps;
    private double? _processingCostMs;
    private double? _peakProcessingCostMs;
    private double? _captureCostMs;
    private double? _triggerCostMs;
    private double? _cpuUsage;
    private double? _gpuUsage;
    private double? _memoryUsage;
    private double? _bgiCpuPercent;
    private TimeSpan _lastBgiCpuTime;
    private DateTime _lastBgiCpuSampleTime = DateTime.MinValue;

    /// <summary>
    /// 当前运行环境的游戏窗口，由调度器上报；截图器未启动时为 null
    /// </summary>
    private IGameWindow? _gameWindow;

    private long _skippedTicks;
    private long _lastPublishedSkippedTicks;
    private readonly Queue<(DateTime Time, double Value)> _processingCostSamples = new();
    private DateTime _lastPublishTime = DateTime.MinValue;
    private DateTime _lastHardwareRefreshTime = DateTime.MinValue;

    // 数值占位用的数字空格（U+2007），宽度与一个数字相同，补齐后各指标的数值宽度保持一致。
    private const char FigureSpace = '\u2007';

    /// <summary>
    /// 各指标数值出现过的最大字符数。数值文本按此左补齐，使指标栏被撑宽后不再随数值变短而缩回；
    /// 切换指标栏或勾选项时清空重新计算。
    /// </summary>
    private readonly Dictionary<OverlayMetricItem, int> _maxValueLengths = new();

    public event EventHandler<OverlayMetricsSnapshot>? MetricsUpdated;

    public OverlayMetricsSnapshot CurrentSnapshot { get; private set; } = OverlayMetricsSnapshot.Empty;

    /// <summary>
    /// 性能指标遮罩开关的缓存，所有采样入口的统一门控：
    /// 未勾选时不加锁、不读配置、不发布；开关变化经 PropertyChanged 同步到本属性。
    /// </summary>
    public bool IsEnabled { get; private set; }

    public OverlayMetricsService()
    {
        _maskWindowConfig = _configService?.Get().MaskWindowConfig;
        _maskWindowConfig?.EnsureOverlayMetricItems();
        IsEnabled = _maskWindowConfig?.ShowOverlayMetrics == true;
        if (_maskWindowConfig != null)
        {
            _maskWindowConfig.PropertyChanged += MaskWindowConfigOnPropertyChanged;
        }
    }

    public void UpdateGameFps(double fps)
    {
        if (!IsEnabled)
        {
            return;
        }

        lock (_locker)
        {
            _gameFps = fps;
        }

        TryPublish();
    }

    public void RecordSkippedTick()
    {
        if (!IsEnabled)
        {
            return;
        }

        lock (_locker)
        {
            _skippedTicks++;
        }

        TryPublish();
    }

    public void RecordDispatcherTick(double processingCostMs, double captureCostMs, double triggerCostMs)
    {
        if (!IsEnabled)
        {
            return;
        }

        lock (_locker)
        {
            RecordPeakProcessingCost(processingCostMs, DateTime.UtcNow);
            _processingCostMs = Smooth(_processingCostMs, processingCostMs);
            _captureCostMs = Smooth(_captureCostMs, captureCostMs);
            _triggerCostMs = Smooth(_triggerCostMs, triggerCostMs);
        }

        TryPublish();
    }

    public void Refresh()
    {
        TryPublish(force: true);
    }

    private void MaskWindowConfigOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MaskWindowConfig.ShowOverlayMetrics)
            or nameof(MaskWindowConfig.OverlayMetricItems))
        {
            SyncEnabledState();
            lock (_locker)
            {
                _maxValueLengths.Clear();
            }

            TryPublish(force: true, refreshHardware: false);
        }
    }

    private void SyncEnabledState()
    {
        var enabled = _maskWindowConfig?.ShowOverlayMetrics == true;
        if (IsEnabled == enabled)
        {
            return;
        }

        IsEnabled = enabled;
        if (!enabled)
        {
            // 关闭时清空瞬态采样值，重新打开后由新采样自然回填，避免短暂展示关闭前的旧数据。
            lock (_locker)
            {
                _processingCostSamples.Clear();
                _gameFps = null;
                _processingCostMs = null;
                _peakProcessingCostMs = null;
                _captureCostMs = null;
                _triggerCostMs = null;
                _skippedTicks = 0;
                _lastPublishedSkippedTicks = 0;
            }
        }
    }

    private void TryPublish(bool force = false, bool refreshHardware = true)
    {
        var allConfig = _configService?.Get();
        var config = allConfig?.MaskWindowConfig;
        if (allConfig == null || config == null)
        {
            return;
        }

        config.EnsureOverlayMetricItems();
        MaintainGpuMetricsLifecycle(config);
        var now = DateTime.UtcNow;
        // 即使实时触发器高频运行，遮罩只需要半秒级更新；手动刷新和配置变更用 force 立即同步。
        if (!force && now - _lastPublishTime < PublishInterval)
        {
            return;
        }

        // 硬件采样相对更重，只有用户开启对应指标时才按秒级刷新。
        if (refreshHardware && ShouldRefreshHardware(config, now))
        {
            RefreshHardwareMetrics(config, now);
        }

        OverlayMetricsSnapshot snapshot;
        lock (_locker)
        {
            var elapsedSeconds = _lastPublishTime == DateTime.MinValue
                ? PublishInterval.TotalSeconds
                : Math.Max(0.001, (now - _lastPublishTime).TotalSeconds);
            var skippedDelta = _skippedTicks - _lastPublishedSkippedTicks;
            var skippedPerSecond = skippedDelta / elapsedSeconds;

            snapshot = BuildSnapshot(config, skippedPerSecond);
            CurrentSnapshot = snapshot;
            _lastPublishedSkippedTicks = _skippedTicks;
            _lastPublishTime = now;
        }

        MetricsUpdated?.Invoke(this, snapshot);
    }

    private bool ShouldRefreshHardware(MaskWindowConfig config, DateTime now)
    {
        if (!config.ShowOverlayMetrics || !HardwareMetricsEnabled(config))
        {
            return false;
        }

        return now - _lastHardwareRefreshTime >= HardwareRefreshInterval;
    }

    private static bool HardwareMetricsEnabled(MaskWindowConfig config)
    {
        return config.IsOverlayMetricEnabled(OverlayMetricItem.CpuUsage)
               || config.IsOverlayMetricEnabled(OverlayMetricItem.GpuUsage)
               || config.IsOverlayMetricEnabled(OverlayMetricItem.MemoryUsage);
    }

    private void MaintainGpuMetricsLifecycle(MaskWindowConfig config)
    {
        if (config.ShowOverlayMetrics && config.IsOverlayMetricEnabled(OverlayMetricItem.GpuUsage))
        {
            return;
        }

        if (_gameGpuUsageProvider == null && !_gpuMetricsUnavailable)
        {
            return;
        }

        lock (_hardwareLocker)
        {
            ReleaseGpuUsageProvider(resetAvailability: true);
        }
    }

    private OverlayMetricsSnapshot BuildSnapshot(MaskWindowConfig config, double skippedPerSecond)
    {
        if (!config.ShowOverlayMetrics)
        {
            return OverlayMetricsSnapshot.Empty;
        }

        var triggerIntervalMs = _configService?.Get().TriggerInterval ?? 0;
        var items = new List<(OverlayMetricItem Item, OverlayMetricDisplayItem Display)>();
        AddMetric(items, config, triggerIntervalMs, OverlayMetricItem.GameFps, _gameFps, value => $"{value:0}");
        AddMetric(items, config, triggerIntervalMs, OverlayMetricItem.ProcessingCost, _processingCostMs, value => $"{value:0}ms");
        AddMetric(items, config, triggerIntervalMs, OverlayMetricItem.PeakProcessingCost, _peakProcessingCostMs, value => $"{value:0}ms");
        AddMetric(items, config, triggerIntervalMs, OverlayMetricItem.CaptureCost, _captureCostMs, value => $"{value:0}ms");
        AddMetric(items, config, triggerIntervalMs, OverlayMetricItem.TriggerCost, _triggerCostMs, value => $"{value:0}ms");
        AddMetric(items, config, triggerIntervalMs, OverlayMetricItem.SkippedTicks, skippedPerSecond, value => $"{value:0}次/秒");
        AddMetric(items, config, triggerIntervalMs, OverlayMetricItem.GpuUsage, _gpuUsage, value => $"{value:0}%");
        AddMetric(items, config, triggerIntervalMs, OverlayMetricItem.CpuUsage, _cpuUsage, value => $"{value:0}%");
        AddMetric(items, config, triggerIntervalMs, OverlayMetricItem.MemoryUsage, _memoryUsage, value => $"{value:0}%");
        AddMetric(items, config, triggerIntervalMs, OverlayMetricItem.BgiMemoryUsage, GetBgiMemoryMb(), value => FormatMemory(value));
        AddMetric(items, config, triggerIntervalMs, OverlayMetricItem.BgiCpuUsage, GetBgiCpuPercent(), value => $"{value:F1}%");

        if (items.Count == 0)
        {
            return OverlayMetricsSnapshot.Empty;
        }

        // 按分组聚合（GroupBy 保留首次出现的顺序），第一组之后的每组前面显示分隔线。
        var groups = items
            .GroupBy(entry => OverlayMetricItemDefaults.GetGroup(entry.Item))
            .Select((group, index) => new OverlayMetricDisplayGroup(
                OverlayMetricItemDefaults.GetGroupName(group.Key),
                group.Select(entry => entry.Display).ToList(),
                index > 0))
            .ToList();
        return new OverlayMetricsSnapshot(groups);
    }

    private void AddMetric(List<(OverlayMetricItem Item, OverlayMetricDisplayItem Display)> items, MaskWindowConfig config,
        int triggerIntervalMs, OverlayMetricItem item, double? value, Func<double, string> formatter)
    {
        // 传感器不可用或数值未产生时直接跳过，遮罩不要显示 N/A 或空占位。
        if (!config.IsOverlayMetricEnabled(item) || value == null || double.IsNaN(value.Value) || double.IsInfinity(value.Value))
        {
            return;
        }

        // 无法预知数值上限，只能记住出现过的最长文本并左补齐：指标栏只会被撑宽，不会缩回，数值也保持右对齐。
        var text = formatter(value.Value);
        var maxLength = Math.Max(text.Length, _maxValueLengths.GetValueOrDefault(item));
        _maxValueLengths[item] = maxLength;

        var display = new OverlayMetricDisplayItem(OverlayMetricItemDefaults.GetOverlayName(item), text.PadLeft(maxLength, FigureSpace),
            GetLevel(item, value.Value, triggerIntervalMs));
        items.Add((item, display));
    }

    /// <summary>
    /// 计算指标的告警级别。只对有明确判断标准的指标着色，帧率和 BGI 自身占用因用户设置差异大，始终视为正常。
    /// </summary>
    private static OverlayMetricLevel GetLevel(OverlayMetricItem item, double value, int triggerIntervalMs)
    {
        switch (item)
        {
            // 耗时指标以触发间隔为基准：超过一个间隔会导致下一轮被跳过，超过两个间隔视为异常。
            case OverlayMetricItem.ProcessingCost:
            case OverlayMetricItem.PeakProcessingCost:
            case OverlayMetricItem.CaptureCost:
            case OverlayMetricItem.TriggerCost:
                if (triggerIntervalMs <= 0)
                {
                    return OverlayMetricLevel.Normal;
                }

                return value >= triggerIntervalMs * 2 ? OverlayMetricLevel.Critical
                    : value >= triggerIntervalMs ? OverlayMetricLevel.Warning
                    : OverlayMetricLevel.Normal;

            // 出现跳过即提示，每秒跳过 5 次及以上视为异常。
            case OverlayMetricItem.SkippedTicks:
                return value >= 5 ? OverlayMetricLevel.Critical
                    : value >= 1 ? OverlayMetricLevel.Warning
                    : OverlayMetricLevel.Normal;

            // 系统硬件占用接近满载时提示。
            case OverlayMetricItem.CpuUsage:
            case OverlayMetricItem.GpuUsage:
            case OverlayMetricItem.MemoryUsage:
                return value >= 95 ? OverlayMetricLevel.Critical
                    : value >= 85 ? OverlayMetricLevel.Warning
                    : OverlayMetricLevel.Normal;

            default:
                return OverlayMetricLevel.Normal;
        }
    }

    private void RecordPeakProcessingCost(double processingCostMs, DateTime now)
    {
        _processingCostSamples.Enqueue((now, processingCostMs));

        var cutoff = now - PeakProcessingCostWindow;
        while (_processingCostSamples.Count > 0 && _processingCostSamples.Peek().Time < cutoff)
        {
            _processingCostSamples.Dequeue();
        }

        _peakProcessingCostMs = _processingCostSamples.Count == 0
            ? null
            : _processingCostSamples.Max(sample => sample.Value);
    }

    private void RefreshHardwareMetrics(MaskWindowConfig config, DateTime now)
    {
        // 多个 TP Worker 会并发进入本方法（Timer 触发器线程 + 脚本线程）。
        // LibreHardwareMonitor 传感器采样较慢，用 TryEnter 避免排队等锁；
        // 抢不到说明上一轮采样还没结束，直接跳过本轮（秒级节流，跳过无影响）。
        if (!Monitor.TryEnter(_hardwareLocker, 0))
        {
            return;
        }

        try
        {
            var previousRefreshTime = _lastHardwareRefreshTime;
            _lastHardwareRefreshTime = now;
            if (previousRefreshTime != DateTime.MinValue && now - previousRefreshTime > GpuQueryResetInterval)
            {
                // 休眠或长时间暂停后重新建立 PDH 基线，避免展示跨越长时间窗口的平均值。
                ReleaseGpuUsageProvider(resetAvailability: true);
            }

            var cpuEnabled = config.IsOverlayMetricEnabled(OverlayMetricItem.CpuUsage);
            var gpuEnabled = config.IsOverlayMetricEnabled(OverlayMetricItem.GpuUsage);
            var memoryEnabled = config.IsOverlayMetricEnabled(OverlayMetricItem.MemoryUsage);

            double? cpuUsage = null;
            double? memoryUsage = null;
            if (cpuEnabled || memoryEnabled)
            {
                (cpuUsage, memoryUsage) = ReadSystemHardwareMetrics(cpuEnabled, memoryEnabled);
            }

            var gpuUsage = gpuEnabled ? ReadGameGpuUsage() : null;

            lock (_locker)
            {
                _cpuUsage = cpuEnabled ? cpuUsage : null;
                _gpuUsage = gpuEnabled ? gpuUsage : null;
                _memoryUsage = memoryEnabled ? memoryUsage : null;
            }
        }
        finally
        {
            Monitor.Exit(_hardwareLocker);
        }
    }

    private (double? CpuUsage, double? MemoryUsage) ReadSystemHardwareMetrics(bool cpuEnabled, bool memoryEnabled)
    {
        // LibreHardwareMonitor 仅保留系统 CPU/内存采样；GPU 由按游戏进程归因的 PDH 数据提供。
        if (!EnsureHardwareInitialized())
        {
            return (null, null);
        }

        try
        {
            double? cpuUsage = null;
            double? memoryUsage = null;
            foreach (var hardware in _computer!.Hardware)
            {
                hardware.Update();
                foreach (var subHardware in hardware.SubHardware)
                {
                    subHardware.Update();
                }

                if (cpuEnabled && hardware.HardwareType == HardwareType.Cpu)
                {
                    cpuUsage = TryGetLoad(hardware, "CPU Total") ?? TryGetFirstSensorValue(hardware, SensorType.Load);
                }
                else if (memoryEnabled && hardware.HardwareType == HardwareType.Memory)
                {
                    memoryUsage = TryGetLoad(hardware, "Memory") ?? TryGetFirstSensorValue(hardware, SensorType.Load);
                }
            }

            return (cpuUsage, memoryUsage);
        }
        catch (Exception ex)
        {
            LogHardwareWarning(ex);
            return (null, null);
        }
    }

    private double? ReadGameGpuUsage()
    {
        if (WinePlatformAddon.IsRunningOnWine || _gpuMetricsUnavailable)
        {
            return null;
        }

        var gameProcessId = TryGetGameProcessId();
        if (gameProcessId == null)
        {
            ReleaseGpuUsageProvider(resetAvailability: true);
            return null;
        }

        try
        {
            _gameGpuUsageProvider ??= new GameGpuUsageProvider();
            return _gameGpuUsageProvider.Sample(gameProcessId.Value);
        }
        catch (Exception ex)
        {
            ReleaseGpuUsageProvider(resetAvailability: false);
            _gpuMetricsUnavailable = true;
            LogGpuWarning(ex);
            return null;
        }
    }

    /// <summary>
    /// 上报当前运行环境的游戏窗口，由调度器在开始与停止调度时调用；截图器停止时传 null。
    /// 本服务不能注入 GameRuntimeService：它是调度器的构造参数，反向依赖会形成 DI 环
    /// </summary>
    /// <param name="window">游戏窗口，截图器停止时为 null</param>
    public void SetGameWindow(IGameWindow? window)
    {
        Volatile.Write(ref _gameWindow, window);
    }

    private int? TryGetGameProcessId()
    {
        try
        {
            var window = Volatile.Read(ref _gameWindow);
            if (window is not { IsAlive: true })
            {
                return null;
            }

            return window.ProcessId;
        }
        catch
        {
            return null;
        }
    }

    private bool EnsureHardwareInitialized()
    {
        // 硬件指标是可选能力，初始化失败只隐藏硬件项并记录一次警告，不影响 BetterGI 自身指标。
        if (_hardwareInitialized)
        {
            return _computer != null;
        }

        _hardwareInitialized = true;
        try
        {
            _computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = false,
                IsMemoryEnabled = true
            };
            _computer.Open();
            return true;
        }
        catch (Exception ex)
        {
            _computer?.Close();
            _computer = null;
            LogHardwareWarning(ex);
            return false;
        }
    }

    private void LogHardwareWarning(Exception ex)
    {
        if (_hardwareWarningLogged)
        {
            return;
        }

        _hardwareWarningLogged = true;
        _logger.LogWarning(ex, "遮罩 CPU/内存指标初始化或读取失败，将自动隐藏不可用指标");
    }

    private void LogGpuWarning(Exception ex)
    {
        if (_gpuWarningLogged)
        {
            return;
        }

        _gpuWarningLogged = true;
        _logger.LogWarning(ex, "遮罩原神显卡占用率初始化或读取失败，将自动隐藏该指标");
    }

    private void ReleaseGpuUsageProvider(bool resetAvailability)
    {
        _gameGpuUsageProvider?.Dispose();
        _gameGpuUsageProvider = null;
        if (resetAvailability)
        {
            _gpuMetricsUnavailable = false;
        }

        lock (_locker)
        {
            _gpuUsage = null;
        }
    }

    private static double? TryGetLoad(IHardware hardware, string preferredName)
    {
        return hardware.Sensors
            .Where(sensor => sensor.SensorType == SensorType.Load && sensor.Value != null)
            .OrderByDescending(sensor => sensor.Name.Contains(preferredName, StringComparison.OrdinalIgnoreCase))
            .Select(sensor => (double?)sensor.Value!.Value)
            .FirstOrDefault();
    }

    private static double? TryGetFirstSensorValue(IHardware hardware, SensorType sensorType)
    {
        return hardware.Sensors
            .Where(sensor => sensor.SensorType == sensorType && sensor.Value != null)
            .Select(sensor => (double?)sensor.Value!.Value)
            .FirstOrDefault();
    }

    private static double Smooth(double? currentValue, double newValue)
    {
        // 简单平滑可减少单帧截图或触发器尖峰导致的遮罩数值跳动。
        return currentValue == null ? newValue : currentValue.Value * 0.7 + newValue * 0.3;
    }

    private static double? GetBgiMemoryMb()
    {
        try
        {
            // PrivateMemorySize64 反映进程实际私有内存，比 WorkingSet 更接近真实占用。
            using var process = Process.GetCurrentProcess();
            return process.PrivateMemorySize64 / 1024.0 / 1024.0;
        }
        catch
        {
            return null;
        }
    }

    private static string FormatMemory(double mb)
    {
        return $"{mb:F0}MB";
    }

    private double? GetBgiCpuPercent()
    {
        try
        {
            var now = DateTime.UtcNow;
            using var process = Process.GetCurrentProcess();
            var currentCpuTime = process.TotalProcessorTime;

            if (_lastBgiCpuSampleTime == DateTime.MinValue)
            {
                _lastBgiCpuTime = currentCpuTime;
                _lastBgiCpuSampleTime = now;
                return null;
            }

            var cpuDelta = (currentCpuTime - _lastBgiCpuTime).TotalSeconds;
            var timeDelta = (now - _lastBgiCpuSampleTime).TotalSeconds;

            _lastBgiCpuTime = currentCpuTime;
            _lastBgiCpuSampleTime = now;

            if (timeDelta <= 0) return null;

            // TotalProcessorTime 是所有核心累计时间，除以核心数得实际占用率。
            var raw = cpuDelta / timeDelta / Environment.ProcessorCount * 100;
            _bgiCpuPercent = Smooth(_bgiCpuPercent, raw);
            return Math.Round(_bgiCpuPercent.Value, 1);
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_maskWindowConfig != null)
        {
            _maskWindowConfig.PropertyChanged -= MaskWindowConfigOnPropertyChanged;
        }

        lock (_hardwareLocker)
        {
            _gameGpuUsageProvider?.Dispose();
            _gameGpuUsageProvider = null;
            _computer?.Close();
            _computer = null;
        }
    }
}
