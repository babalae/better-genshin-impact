using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace BetterGenshinImpact.GameTask;

/// <summary>
/// 原神分辨率注册表读写。
/// <para>
/// 原神把窗口分辨率存在 <c>HKCU\Software\miHoYo\原神</c> 的 Unity Screenmanager 三项里：
/// <c>Screenmanager Resolution Width_h…</c>、<c>Screenmanager Resolution Height_h…</c>、
/// <c>Screenmanager Is Fullscreen mode_h…</c>。值名后缀的哈希会随游戏版本变化，所以按前缀模糊匹配。
/// </para>
/// <para>
/// 游戏只在启动时读取这些值，运行中修改无效，因此只应在“BGI 拉起游戏之前”调用。
/// 写入前把原值备份到 <c>User/resolution_backup.json</c>，游戏退出后还原，
/// 保证从米哈游启动器手动启动游戏时看到的仍是你自己的设置。
/// </para>
/// <para>
/// 必须同时把 <c>Is Fullscreen mode</c> 写成 0（窗口化）。实测：只写宽高而保持全屏/无边框时，
/// 游戏不会创建目标尺寸的窗口，而是在内部按目标分辨率渲染，再把画面等比放大填满显示器的 16:9 区域
/// （2560x1600 的屏幕上永远是 2560x1440 画面 + 上下各 80px 黑边），看起来就像“分辨率没变、
/// 永远变成 2560x1440”。改成窗口化后客户区才精确等于目标分辨率。
/// </para>
/// </summary>
public static class GenshinResolutionRegistryHelper
{
    private const string CnRegistryPath = @"Software\miHoYo\原神";
    private const string GlobalRegistryPath = @"Software\miHoYo\Genshin Impact";

    private const string WidthPrefix = "Screenmanager Resolution Width";
    private const string HeightPrefix = "Screenmanager Resolution Height";
    private const string FullscreenPrefix = "Screenmanager Is Fullscreen mode";

    private const string BackupFileName = "resolution_backup.json";

    private static readonly object SyncRoot = new();
    private static readonly string[] RegistryPaths = [CnRegistryPath, GlobalRegistryPath];

    private sealed class BackupModel
    {
        public string RegistryPath { get; set; } = "";
        public string WidthName { get; set; } = "";
        public int Width { get; set; }
        public string HeightName { get; set; } = "";
        public int Height { get; set; }

        /// <summary>
        /// <c>Is Fullscreen mode</c> 的值名，可能为 null（旧版或云端版本没有这一项）
        /// </summary>
        public string? FullscreenName { get; set; }

        /// <summary>
        /// 原来的 Is Fullscreen mode 值；-1 表示原来没有这一项，还原时不动它
        /// </summary>
        public int Fullscreen { get; set; } = -1;
    }

    private static string BackupFilePath => Path.Combine(AppContext.BaseDirectory, "User", BackupFileName);

    /// <summary>
    /// 是否还有未还原的备份
    /// </summary>
    public static bool HasPendingBackup => File.Exists(BackupFilePath);

    /// <summary>
    /// 备份当前分辨率并把注册表宽高改成目标值。只在游戏未运行时调用。
    /// </summary>
    /// <param name="width">目标宽度</param>
    /// <param name="height">目标高度</param>
    /// <param name="message">失败原因或提示</param>
    public static bool TryApply(int width, int height, out string message)
    {
        lock (SyncRoot)
        {
            message = string.Empty;

            if (width <= 0 || height <= 0)
            {
                message = $"分辨率 {width}x{height} 无效";
                return false;
            }

            var target = FindRegistryKey();
            if (target == null)
            {
                message = "未找到原神分辨率注册表配置，请先启动一次原神再试";
                return false;
            }

            var registryPath = target.Value.Path;
            var widthName = target.Value.WidthName;
            var heightName = target.Value.HeightName;
            var currentWidth = target.Value.Width;
            var currentHeight = target.Value.Height;
            var fullscreenName = target.Value.FullscreenName;
            var fullscreen = target.Value.Fullscreen;

            // 已经有未还原的备份时不覆盖，避免把“临时分辨率”当成用户原设置
            if (!HasPendingBackup)
            {
                try
                {
                    var dir = Path.GetDirectoryName(BackupFilePath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    var backup = new BackupModel
                    {
                        RegistryPath = registryPath,
                        WidthName = widthName,
                        Width = currentWidth,
                        HeightName = heightName,
                        Height = currentHeight,
                        FullscreenName = fullscreenName,
                        Fullscreen = fullscreen,
                    };
                    File.WriteAllText(BackupFilePath, JsonSerializer.Serialize(backup));
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex);
                    message = $"备份原分辨率失败：{ex.Message}";
                    return false;
                }
            }

            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(registryPath, writable: true);
                if (key == null)
                {
                    message = "无法打开原神注册表配置，写入被拒绝";
                    return false;
                }

                key.SetValue(widthName, width, RegistryValueKind.DWord);
                key.SetValue(heightName, height, RegistryValueKind.DWord);

                // 必须同时切到窗口化：全屏/无边框模式下游戏不建目标尺寸的窗口，
                // 只在内部按目标分辨率渲染再等比放大填满显示器，看起来就是“怎么改都是 2560x1440”。
                if (fullscreenName != null)
                {
                    key.SetValue(fullscreenName, 0, RegistryValueKind.DWord);
                }

                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                message = $"写入注册表失败：{ex.Message}";
                return false;
            }
        }
    }

    /// <summary>
    /// 按备份还原分辨率。没有备份时什么都不做。
    /// </summary>
    /// <param name="message">结果说明</param>
    public static bool Restore(out string message)
    {
        lock (SyncRoot)
        {
            message = string.Empty;

            if (!HasPendingBackup)
            {
                return false;
            }

            BackupModel? backup;
            try
            {
                backup = JsonSerializer.Deserialize<BackupModel>(File.ReadAllText(BackupFilePath));
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                message = $"读取分辨率备份失败：{ex.Message}";
                return false;
            }

            if (backup == null)
            {
                message = "分辨率备份内容为空";
                return false;
            }

            if (!string.IsNullOrEmpty(backup.RegistryPath) && !string.IsNullOrEmpty(backup.WidthName))
            {
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey(backup.RegistryPath, writable: true);
                    if (key != null)
                    {
                        key.SetValue(backup.WidthName, backup.Width, RegistryValueKind.DWord);
                        if (!string.IsNullOrEmpty(backup.HeightName))
                        {
                            key.SetValue(backup.HeightName, backup.Height, RegistryValueKind.DWord);
                        }

                        // 还原窗口/全屏模式。旧版备份没有 FullscreenName 字段，此时不动它
                        if (!string.IsNullOrEmpty(backup.FullscreenName) && backup.Fullscreen >= 0)
                        {
                            key.SetValue(backup.FullscreenName, backup.Fullscreen, RegistryValueKind.DWord);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex);
                    message = $"还原分辨率失败：{ex.Message}";
                    return false;
                }
            }

            try
            {
                File.Delete(BackupFilePath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }

            message = $"已还原为 {backup.Width}x{backup.Height}";
            return true;
        }
    }

    /// <summary>
    /// 读取当前分辨率，读不到返回 null
    /// </summary>
    public static (int Width, int Height)? TryRead()
    {
        var target = FindRegistryKey();
        if (target == null)
        {
            return null;
        }

        return (target.Value.Width, target.Value.Height);
    }

    private static (string Path, string WidthName, string HeightName, int Width, int Height, string? FullscreenName, int Fullscreen)? FindRegistryKey()
    {
        foreach (var path in RegistryPaths)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(path, writable: true);
                if (key == null)
                {
                    continue;
                }

                string? widthName = null;
                string? heightName = null;
                string? fullscreenName = null;
                foreach (var name in key.GetValueNames())
                {
                    if (widthName == null && name.StartsWith(WidthPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        widthName = name;
                    }
                    else if (heightName == null && name.StartsWith(HeightPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        heightName = name;
                    }
                    else if (fullscreenName == null && name.StartsWith(FullscreenPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        fullscreenName = name;
                    }
                }

                if (widthName == null || heightName == null)
                {
                    continue;
                }

                var width = ToInt(key.GetValue(widthName));
                var height = ToInt(key.GetValue(heightName));
                if (width <= 0 || height <= 0)
                {
                    continue;
                }

                var fullscreen = fullscreenName == null ? -1 : ToInt(key.GetValue(fullscreenName));
                return (path, widthName, heightName, width, height, fullscreenName, fullscreen);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }

        return null;
    }

    private static int ToInt(object? value)
    {
        try
        {
            return value == null ? 0 : Convert.ToInt32(value);
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// 目标分辨率字符串（如 1920x1080）解析
    /// </summary>
    public static bool TryParseResolution(string? text, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Split('x', 'X', '*');
        return parts.Length == 2
               && int.TryParse(parts[0].Trim(), out width)
               && int.TryParse(parts[1].Trim(), out height)
               && width > 0
               && height > 0;
    }

    /// <summary>
    /// 等游戏进程退出后还原分辨率（原神退出时自己还会回写一次注册表，所以稍等再还原）
    /// </summary>
    public static void WatchGameProcessAndRestore(Process? process)
    {
        if (process == null)
        {
            return;
        }

        var pid = process.Id;
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                p.WaitForExit();
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }

            System.Threading.Thread.Sleep(1500);
            Restore(out _);
        });
    }
}
