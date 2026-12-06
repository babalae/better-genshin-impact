using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask;

/// <summary>
/// 用启动参数指定分辨率、全屏模式、显示器后，游戏会把这些值写进自己的注册表，下次不带参数启动也会沿用。
/// <para>
/// 这里在启动前备份将要启动的那个游戏的显示设置，游戏窗口出现后再写回，不改动用户自己在游戏里的设置。
/// 国服、国际服的注册表位置不同，电脑上可能两个都装了，所以注册表位置由 exe 决定，并在启动后用游戏进程的 exe 再确认一次。
/// </para>
/// </summary>
public sealed class GenshinDisplayRegistryGuard
{
    /// <summary>
    /// Unity 的显示设置值名前缀（后面带哈希后缀），例如 Screenmanager Resolution Width_h182942802
    /// </summary>
    private static readonly string[] TrackedValuePrefixes = ["Screenmanager", "UnitySelectMonitor"];

    /// <summary>
    /// 窗口出现后检查注册表的间隔
    /// </summary>
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(3);

    /// <summary>
    /// 窗口出现后最多检查的次数（3 秒一次，约 1 分钟）
    /// </summary>
    private const int MaxCheckCount = 20;

    /// <summary>
    /// 写回后连续多少次检查都没被游戏改回去，就认为还原完成
    /// </summary>
    private const int StableCheckCount = 3;

    private readonly string _exePath;
    private readonly string _registryKeyPath;
    private readonly Dictionary<string, RegistryEntry> _backup;
    private readonly ILogger _logger;

    private GenshinDisplayRegistryGuard(string exePath, string registryKeyPath, Dictionary<string, RegistryEntry> backup, ILogger logger)
    {
        _exePath = exePath;
        _registryKeyPath = registryKeyPath;
        _backup = backup;
        _logger = logger;
    }

    /// <summary>
    /// 启动游戏前调用：启动参数会改写显示设置时，备份 exe 对应的注册表显示设置
    /// </summary>
    /// <returns>不需要还原时返回 null</returns>
    public static GenshinDisplayRegistryGuard? TryBackup(string exePath, string arguments, ILogger logger)
    {
        if (!GenshinStartArguments.ContainsDisplayArguments(arguments))
        {
            return null;
        }

        var keyPath = ResolveRegistryKeyPath(exePath);
        if (keyPath == null)
        {
            logger.LogWarning("无法确定 {Path} 对应的游戏注册表位置，启动后不会还原分辨率设置", exePath);
            return null;
        }

        try
        {
            var backup = ReadTrackedValues(keyPath);
            if (backup.Count == 0)
            {
                // 游戏还没保存过显示设置，没有可以还原的原值
                logger.LogDebug("HKCU\\{Key} 中没有显示设置，启动后不还原", keyPath);
                return null;
            }

            logger.LogDebug("已备份 HKCU\\{Key} 中的 {Count} 项显示设置", keyPath, backup.Count);
            return new GenshinDisplayRegistryGuard(exePath, keyPath, backup, logger);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "备份游戏分辨率注册表设置失败");
            return null;
        }
    }

    /// <summary>
    /// 游戏窗口出现后调用：确认窗口所属进程就是备份的那个游戏，然后在后台把显示设置写回
    /// </summary>
    public void RestoreAfterLaunch(nint hWnd)
    {
        var process = hWnd == IntPtr.Zero ? null : SystemControl.GetProcessByHandle(hWnd);
        if (process == null)
        {
            _logger.LogWarning("未找到启动后的游戏进程，不还原分辨率设置");
            return;
        }

        var processExePath = SystemControl.GetProcessImagePath(process.Id);
        var processKeyPath = processExePath == null ? null : ResolveRegistryKeyPath(processExePath);
        if (!string.Equals(processKeyPath, _registryKeyPath, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("游戏进程 {ProcessPath} 与启动的 {ExePath} 不对应，不还原分辨率设置",
                processExePath ?? process.ProcessName, _exePath);
            process.Dispose();
            return;
        }

        _ = Task.Run(async () =>
        {
            using (process)
            {
                try
                {
                    await RestoreLoopAsync(process);
                }
                catch (Exception e)
                {
                    _logger.LogWarning(e, "还原游戏分辨率注册表设置失败");
                }
            }
        });
    }

    private async Task RestoreLoopAsync(Process process)
    {
        // 游戏写入的值（即启动参数生效后的值），用于游戏退出时判断
        Dictionary<string, RegistryEntry>? launchValues = null;
        var restored = false;
        var stable = 0;

        for (var i = 0; i < MaxCheckCount && !(restored && stable >= StableCheckCount); i++)
        {
            await Task.Delay(CheckInterval);
            if (process.HasExited)
            {
                break;
            }

            var current = ReadTrackedValues(_registryKeyPath);
            if (SameValues(current, _backup))
            {
                stable++;
                continue;
            }

            // 注册表还是启动参数的值（游戏刚写入，或者写回后又被游戏改回去了），写回原值后稍后再检查
            stable = 0;
            launchValues = current;
            WriteBackup();
            if (!restored)
            {
                _logger.LogDebug("游戏已按启动参数修改分辨率设置，已还原为原来的游戏设置");
            }

            restored = true;
        }

        if (launchValues == null)
        {
            return;
        }

        // 游戏退出时可能再写一次启动参数的值；如果是用户在游戏里改的，就保留用户的改动
        await process.WaitForExitAsync();
        var final = ReadTrackedValues(_registryKeyPath);
        if (SameValues(final, launchValues))
        {
            WriteBackup();
            _logger.LogDebug("游戏退出后再次还原了原来的分辨率设置");
        }
    }

    private void WriteBackup()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_registryKeyPath, writable: true);
        if (key == null)
        {
            return;
        }

        foreach (var name in key.GetValueNames().Where(IsTrackedValueName))
        {
            if (!_backup.ContainsKey(name))
            {
                // 启动前没有的值是启动参数带来的，删掉后游戏会回到原来的默认行为
                key.DeleteValue(name, throwOnMissingValue: false);
            }
        }

        foreach (var (name, entry) in _backup)
        {
            key.SetValue(name, entry.Value, entry.Kind);
        }
    }

    /// <summary>
    /// Unity 游戏的注册表位置是 HKCU\Software\{公司名}\{产品名}，两者写在 {exe 名}_Data\app.info 的前两行。
    /// 读不到时按 exe 名推断国服 / 国际服
    /// </summary>
    internal static string? ResolveRegistryKeyPath(string exePath)
    {
        try
        {
            var exeName = Path.GetFileNameWithoutExtension(exePath);
            var appInfoPath = Path.Combine(Path.GetDirectoryName(exePath) ?? string.Empty, $"{exeName}_Data", "app.info");
            if (File.Exists(appInfoPath))
            {
                var lines = File.ReadAllLines(appInfoPath, Encoding.UTF8);
                if (lines.Length >= 2 && !string.IsNullOrWhiteSpace(lines[0]) && !string.IsNullOrWhiteSpace(lines[1]))
                {
                    return $@"Software\{lines[0].Trim()}\{lines[1].Trim()}";
                }
            }

            if (exeName.Equals("YuanShen", StringComparison.OrdinalIgnoreCase))
            {
                return GenshinHdrRegistryHelper.CnHdrRegistryParentKeyPath;
            }

            if (exeName.Equals("GenshinImpact", StringComparison.OrdinalIgnoreCase))
            {
                return GenshinHdrRegistryHelper.GlobalHdrRegistryParentKeyPath;
            }
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }

        return null;
    }

    private static bool IsTrackedValueName(string name)
    {
        return TrackedValuePrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }

    private static Dictionary<string, RegistryEntry> ReadTrackedValues(string keyPath)
    {
        var result = new Dictionary<string, RegistryEntry>(StringComparer.OrdinalIgnoreCase);
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        if (key == null)
        {
            return result;
        }

        foreach (var name in key.GetValueNames().Where(IsTrackedValueName))
        {
            var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value != null)
            {
                result[name] = new RegistryEntry(value, key.GetValueKind(name));
            }
        }

        return result;
    }

    private static bool SameValues(Dictionary<string, RegistryEntry> a, Dictionary<string, RegistryEntry> b)
    {
        return a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var other) && pair.Value.Equals(other));
    }

    private sealed record RegistryEntry(object Value, RegistryValueKind Kind)
    {
        public bool Equals(RegistryEntry? other)
        {
            if (other is null || Kind != other.Kind)
            {
                return false;
            }

            return (Value, other.Value) switch
            {
                (byte[] x, byte[] y) => x.AsSpan().SequenceEqual(y),
                (string[] x, string[] y) => x.SequenceEqual(y),
                _ => object.Equals(Value, other.Value)
            };
        }

        public override int GetHashCode() => Kind.GetHashCode();
    }
}
