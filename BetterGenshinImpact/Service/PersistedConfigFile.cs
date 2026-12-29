using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.View.Windows;
using System;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Application = System.Windows.Application;

namespace BetterGenshinImpact.Service;

/// <summary>
/// 一份配置文件：持有内存中的对象，对象变化后自动写回。软件设置和每个账号的设置各有一份。
/// <para>
/// 保存链路（详见 Docs/design/account-first.md 第 4 节）：
/// 1. 任意线程修改配置 → <see cref="RequestSave"/> 只登记改动，500ms 窗口内的多次改动合并为一次写盘；
/// 2. 快照（序列化）在 UI 线程生成，避免与 UI 线程上的集合修改竞争；
/// 3. 写盘在后台线程完成，先写临时文件再原子替换，避免写一半导致配置损坏。
/// </para>
/// </summary>
internal sealed class PersistedConfigFile<T> where T : class
{
    private const string BackupFolderName = "backup";

    /// <summary>
    /// 防抖窗口：窗口内的多次改动合并为一次写盘
    /// </summary>
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 等待 UI 线程生成快照的最长时间，超时后退回当前线程生成
    /// </summary>
    private static readonly TimeSpan UiSnapshotTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// 残留临时文件的清理阈值（避免误删其他实例正在写的临时文件）
    /// </summary>
    private static readonly TimeSpan StaleTempFileAge = TimeSpan.FromMinutes(1);

    private const int MaxSnapshotFailures = 3;
    private const int ReplaceRetryCount = 5;
    private const int ReplaceRetryDelayMs = 50;

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    /// <summary>
    /// 保证快照按顺序生成，使版本号顺序与内容新旧一致
    /// </summary>
    private readonly object _snapshotLocker = new();

    /// <summary>
    /// 只串行化本进程内的文件写入（写与写之间），读取不受影响
    /// </summary>
    private readonly object _fileLocker = new();

    private readonly object _scheduleLocker = new();
    private readonly Timer _saveTimer;
    private bool _saveScheduled;

    /// <summary>
    /// 新内容落盘后的附加回调
    /// </summary>
    private readonly Action? _onSaved;

    /// <summary>
    /// 不再写回：账号已删除，对象已被新的一份替换，或当前是只读取设置的后台进程
    /// </summary>
    private volatile bool _isDiscarded;

    /// <summary>
    /// 每次保存请求 +1
    /// </summary>
    private long _changeSeq;

    /// <summary>
    /// 已落盘快照对应的 <see cref="_changeSeq"/>
    /// </summary>
    private long _persistedSeq;

    private int _snapshotFailures;

    /// <summary>
    /// 变更追踪；持有引用以便与本对象同生命周期
    /// </summary>
    private readonly ConfigChangeTracker _changeTracker;

    /// <summary>
    /// 建立配置文件并开始追踪对象图的变化（含嵌套对象与集合），不会立即写盘。
    /// </summary>
    /// <param name="filePath">文件的完整路径</param>
    /// <param name="value">内存中的对象，由调用方读取或建立</param>
    /// <param name="onChanged">任意配置项变化后的附加回调，在触发变化的线程上执行</param>
    /// <param name="onSaved">新内容落盘后的附加回调，在写盘的线程上执行</param>
    public PersistedConfigFile(string filePath, T value, Action? onChanged = null, Action? onSaved = null)
    {
        FilePath = filePath;
        Value = value;
        _onSaved = onSaved;
        _saveTimer = new Timer(OnSaveTimerElapsed, null, Timeout.Infinite, Timeout.Infinite);
        CleanupStaleTempFiles();
        // 实时触发器每帧读取配置，不需要在这里通知
        _changeTracker = new ConfigChangeTracker(_ =>
        {
            RequestSave();
            onChanged?.Invoke();
        });
        _changeTracker.Track(value);
    }

    /// <summary>
    /// 文件的完整路径
    /// </summary>
    public string FilePath { get; }

    /// <summary>
    /// 内存中的对象，任何线程都可以读写。写入只会登记改动并异步落盘，序列化统一在 UI 线程进行
    /// </summary>
    public T Value { get; }

    private bool HasPendingChanges => !_isDiscarded && Interlocked.Read(ref _changeSeq) != Interlocked.Read(ref _persistedSeq);

    /// <summary>
    /// 立即同步写盘
    /// </summary>
    public void Save()
    {
        // 让本次快照成为最新版本：即使有未通知的改动（如直接修改 List），也不会被更早生成的后台快照覆盖
        Interlocked.Increment(ref _changeSeq);
        SaveNow(showDialogOnError: true);
    }

    /// <summary>
    /// 在当前线程生成快照并写盘，用于刚建立、还没有交给其他线程的对象
    /// </summary>
    /// <returns>是否已经落盘</returns>
    public bool SaveInitial()
    {
        Interlocked.Increment(ref _changeSeq);
        WriteSnapshot(CaptureSnapshot(), showDialogOnError: true);
        return !HasPendingChanges;
    }

    /// <summary>
    /// 有未保存的改动时立即同步写盘
    /// </summary>
    /// <param name="showDialogOnError">失败时是否弹窗；进程即将结束时弹窗没有意义</param>
    public void Flush(bool showDialogOnError = true)
    {
        if (HasPendingChanges)
        {
            SaveNow(showDialogOnError);
        }
    }

    /// <summary>
    /// 登记一次改动并在防抖窗口结束后写盘，任意线程可调用
    /// </summary>
    public void RequestSave()
    {
        Interlocked.Increment(ref _changeSeq);
        ScheduleSave();
    }

    /// <summary>
    /// 不再把这个对象写回文件；账号删除后调用，避免延迟写盘重新建出文件
    /// </summary>
    public void Discard()
    {
        _isDiscarded = true;
    }

    private void OnSaveTimerElapsed(object? state)
    {
        _ = SaveScheduledAsync();
    }

    private void ScheduleSave()
    {
        lock (_scheduleLocker)
        {
            if (_saveScheduled || _isDiscarded)
            {
                return;
            }

            _saveScheduled = true;
            _saveTimer.Change(SaveDelay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// 防抖定时器回调（线程池线程）
    /// </summary>
    private async Task SaveScheduledAsync()
    {
        lock (_scheduleLocker)
        {
            _saveScheduled = false;
        }

        try
        {
            if (!HasPendingChanges)
            {
                return;
            }

            ConfigSnapshot snapshot;
            try
            {
                snapshot = await CaptureSnapshotOnUiThreadAsync().ConfigureAwait(false);
                Interlocked.Exchange(ref _snapshotFailures, 0);
            }
            catch (Exception e)
            {
                // 多半是其他线程正在修改集合，稍后重试
                var failures = Interlocked.Increment(ref _snapshotFailures);
                Serilog.Log.Warning(e, "配置序列化失败（第 {Count} 次）", failures);
                if (failures < MaxSnapshotFailures)
                {
                    ScheduleSave();
                }
                else
                {
                    // 停止自动重试，等待下一次改动或退出时再尝试
                    Interlocked.Exchange(ref _snapshotFailures, 0);
                    ShowConfigExceptionDialog("序列化", e);
                }

                return;
            }

            WriteSnapshot(snapshot, showDialogOnError: true);
        }
        catch (Exception e)
        {
            // 定时器回调中的异常不能抛出
            Serilog.Log.Error(e, "配置保存失败");
        }
    }

    private void SaveNow(bool showDialogOnError)
    {
        ConfigSnapshot snapshot;
        try
        {
            snapshot = CaptureSnapshotOnUiThread();
        }
        catch (Exception)
        {
            try
            {
                // 可能与其他线程的集合修改冲突，在当前线程重试一次
                snapshot = CaptureSnapshot();
            }
            catch (Exception e)
            {
                Console.WriteLine(e.Message);
                Console.WriteLine(e.StackTrace);
                if (showDialogOnError)
                {
                    ShowConfigExceptionDialog("序列化", e);
                }

                return;
            }
        }

        WriteSnapshot(snapshot, showDialogOnError);
    }

    private ConfigSnapshot CaptureSnapshot()
    {
        lock (_snapshotLocker)
        {
            // 版本号必须在序列化之前读取：序列化期间发生的改动会使版本号更大，从而继续被视为未保存
            var seq = Interlocked.Read(ref _changeSeq);
            var json = JsonSerializer.Serialize(Value, ConfigService.JsonOptions);
            return new ConfigSnapshot(seq, json);
        }
    }

    /// <summary>
    /// 在 UI 线程上执行时使用：异常以返回值带回调用方，避免进入 Dispatcher 的未处理异常流程
    /// </summary>
    private SnapshotResult TryCaptureSnapshot()
    {
        try
        {
            return new SnapshotResult(CaptureSnapshot(), null);
        }
        catch (Exception e)
        {
            return new SnapshotResult(null, e);
        }
    }

    private static ConfigSnapshot Unwrap(SnapshotResult result)
    {
        if (result.Error != null)
        {
            ExceptionDispatchInfo.Capture(result.Error).Throw();
        }

        return result.Snapshot!;
    }

    private static bool CanCaptureOnCurrentThread(out Dispatcher? dispatcher)
    {
        dispatcher = Application.Current?.Dispatcher;
        return dispatcher == null || dispatcher.CheckAccess() || dispatcher.HasShutdownStarted;
    }

    private ConfigSnapshot CaptureSnapshotOnUiThread()
    {
        if (CanCaptureOnCurrentThread(out var dispatcher))
        {
            return CaptureSnapshot();
        }

        SnapshotResult? result = null;
        try
        {
            result = dispatcher!.Invoke(TryCaptureSnapshot, DispatcherPriority.Send, CancellationToken.None, UiSnapshotTimeout);
        }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException)
        {
            // Dispatcher 关闭或 UI 线程繁忙
        }

        // 超时未执行时 Invoke 返回 null，退回当前线程生成
        return result == null ? CaptureSnapshot() : Unwrap(result);
    }

    private async Task<ConfigSnapshot> CaptureSnapshotOnUiThreadAsync()
    {
        if (CanCaptureOnCurrentThread(out var dispatcher))
        {
            return CaptureSnapshot();
        }

        var operation = dispatcher!.InvokeAsync(TryCaptureSnapshot, DispatcherPriority.Background);
        try
        {
            return Unwrap(await operation.Task.WaitAsync(UiSnapshotTimeout).ConfigureAwait(false));
        }
        catch (TimeoutException)
        {
            // UI 线程长时间繁忙：未开始执行则取消并在当前线程生成，已开始则等它完成
            if (operation.Abort())
            {
                return CaptureSnapshot();
            }

            return Unwrap(await operation.Task.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // Dispatcher 已关闭
            return CaptureSnapshot();
        }
    }

    private void WriteSnapshot(ConfigSnapshot snapshot, bool showDialogOnError)
    {
        lock (_fileLocker)
        {
            if (_isDiscarded || snapshot.Seq <= Interlocked.Read(ref _persistedSeq))
            {
                // 已不再使用，或更新的快照已经落盘
                return;
            }

            try
            {
                WriteJsonAtomically(snapshot.Json);
                Interlocked.Exchange(ref _persistedSeq, snapshot.Seq);
                _onSaved?.Invoke();
            }
            catch (Exception e)
            {
                // 未更新 _persistedSeq，下次改动或退出时会再次尝试
                Console.WriteLine(e.Message);
                Console.WriteLine(e.StackTrace);
                Serilog.Log.Error(e, "配置写入失败");
                if (showDialogOnError)
                {
                    ShowConfigExceptionDialog("写入", e);
                }
            }
        }
    }

    /// <summary>
    /// 先写临时文件再原子替换，读取方只会看到完整的旧文件或新文件
    /// </summary>
    private void WriteJsonAtomically(string json)
    {
        var directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);

        // 带上进程号和 GUID，避免主实例与桌面分身等多个实例互相踩到同一个临时文件
        var tempFile = Path.Combine(directory, $"{Path.GetFileName(FilePath)}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(tempFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var bytes = Utf8NoBom.GetBytes(json);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            ReplaceWithRetry(tempFile, FilePath);
        }
        finally
        {
            TryDeleteFile(tempFile);
        }
    }

    private static void ReplaceWithRetry(string source, string destination)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // 同卷 rename，替换是原子的
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (Exception e) when (attempt < ReplaceRetryCount && e is IOException or UnauthorizedAccessException)
            {
                // 目标文件可能正被其他进程读取（未开放删除共享），稍后重试
                Thread.Sleep(ReplaceRetryDelayMs);
            }
        }
    }

    private void CleanupStaleTempFiles()
    {
        try
        {
            var directory = Path.GetDirectoryName(FilePath)!;
            if (!Directory.Exists(directory))
            {
                return;
            }

            var threshold = DateTime.UtcNow - StaleTempFileAge;
            foreach (var tempFile in Directory.EnumerateFiles(directory, $"{Path.GetFileName(FilePath)}.*.tmp"))
            {
                if (File.GetLastWriteTimeUtc(tempFile) < threshold)
                {
                    TryDeleteFile(tempFile);
                }
            }
        }
        catch (Exception e)
        {
            Console.WriteLine(e.Message);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 清理失败不影响主流程
        }
    }

    /// <summary>
    /// 把现在的文件另存到同目录的 backup 下；文件不存在或复制失败时不影响主流程
    /// </summary>
    /// <param name="reason">写进文件名的原因，例如 <c>before_copy</c>；为空时只有时间</param>
    public void Backup(string? reason = null)
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return;
            }

            var backupDirectory = Path.Combine(Path.GetDirectoryName(FilePath)!, BackupFolderName);
            Directory.CreateDirectory(backupDirectory);
            var name = Path.GetFileNameWithoutExtension(FilePath) + (reason is null ? string.Empty : "_" + reason);
            File.Copy(FilePath, Path.Combine(backupDirectory, $"{name}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.json.bak"), false);
        }
        catch (Exception ex)
        {
            Console.WriteLine(ex.Message);
            Console.WriteLine(ex.StackTrace);
        }
    }

    internal static void ShowConfigExceptionDialog(string operation, Exception exception)
    {
        var current = Application.Current;
        if (current?.Dispatcher == null)
        {
            return;
        }

        var coreException = exception.GetBaseException();
        var coreStack = string.IsNullOrWhiteSpace(coreException.StackTrace) ? "无可用堆栈信息" : coreException.StackTrace;
        var message = $"配置文件{operation}失败\n错误：{coreException.Message}\n堆栈：\n{coreStack}";
        _ = ThemedMessageBox.ErrorAsync(message, "配置文件异常");
    }

    /// <param name="Seq">生成快照时的改动版本号</param>
    /// <param name="Json">序列化后的配置内容</param>
    private sealed record ConfigSnapshot(long Seq, string Json);

    private sealed record SnapshotResult(ConfigSnapshot? Snapshot, Exception? Error);
}
