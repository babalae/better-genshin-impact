using BetterGenshinImpact.Core.Config;
using Microsoft.Win32;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace BetterGenshinImpact.GameTask;

/// <summary>
/// Windows 的“自动 HDR”（系统设置 → 显示 → 图形 → 应用的自动 HDR）。
/// <para>
/// 设置存放在 HKCU\Software\Microsoft\DirectX\UserGpuPreferences 下：值名是 exe 的完整路径，
/// 值是 “Key=Value;” 拼接的字符串，例如 “SwapEffectUpgradeEnable=257;AutoHDREnable=6193;GpuPreference=2;”。
/// AutoHDREnable 的最低位是开关（2097/2096、6193/6192、4147/4146 …），其他位由系统维护，修改时保留。
/// 全局默认值在同一键下的 DirectXUserGlobalSettings 里。
/// </para>
/// <para>
/// 系统只在游戏启动时读取这个设置，所以只在 BetterGI 启动游戏前临时关闭，游戏退出后再写回原值。
/// 为了在 BetterGI 异常退出后也能写回，原值会落盘，下次启动游戏前先恢复。
/// </para>
/// </summary>
public static class WindowsAutoHdrRegistryHelper
{
    private const string UserGpuPreferencesKeyPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private const string GlobalSettingsValueName = "DirectXUserGlobalSettings";
    private const string AutoHdrSettingName = "AutoHDREnable";

    /// <summary>
    /// 单应用自动 HDR 处于“关”时系统写入的值
    /// </summary>
    private const int DisabledAutoHdrValue = 2096;

    private static readonly object SyncRoot = new();
    private static readonly string BackupFilePath = Global.Absolute(@"User\windows_auto_hdr_backup.json");

    private static AutoHdrBackup? _pendingBackup;

    /// <summary>
    /// 启动游戏前调用：若 Windows 会对该 exe 应用自动 HDR，就临时关闭并记录原值
    /// </summary>
    /// <param name="exePath">游戏 exe 路径</param>
    /// <param name="message">实际修改时的说明，未修改时为 null</param>
    /// <returns>是否修改了注册表</returns>
    public static bool TryDisableForLaunch(string exePath, out string? message)
    {
        message = null;
        lock (SyncRoot)
        {
            // 走到这里说明游戏没在运行，上一次的备份已经可以写回了
            RestoreCore();

            var valueName = NormalizeExePath(exePath);
            if (valueName == null)
            {
                return false;
            }

            using var key = Registry.CurrentUser.CreateSubKey(UserGpuPreferencesKeyPath, writable: true);
            var originalValue = key.GetValue(valueName) as string;
            var settings = ParseSettings(originalValue);
            var originalToken = settings.FirstOrDefault(s => IsAutoHdrSetting(s.Key)).Value;

            if (originalToken != null)
            {
                // 单应用设置里有自动 HDR：最低位为 0 就是关
                if (!int.TryParse(originalToken, out var flags) || (flags & 1) == 0)
                {
                    return false;
                }

                SetSetting(settings, (flags & ~1).ToString());
            }
            else
            {
                // 没有单应用设置时跟随全局默认值
                if (!IsGlobalAutoHdrEnabled(key))
                {
                    return false;
                }

                SetSetting(settings, DisabledAutoHdrValue.ToString());
            }

            var backup = new AutoHdrBackup
            {
                ValueName = valueName,
                OriginalValue = originalValue,
                OriginalAutoHdrToken = originalToken,
            };
            // 先落盘再写注册表，避免写完注册表后崩溃导致原值丢失
            SaveBackupFile(backup);
            key.SetValue(valueName, FormatSettings(settings), RegistryValueKind.String);
            _pendingBackup = backup;

            message = $"{AutoHdrSettingName}: {originalToken ?? "跟随全局"} -> {settings.First(s => IsAutoHdrSetting(s.Key)).Value}";
            return true;
        }
    }

    /// <summary>
    /// 写回启动前记录的自动 HDR 设置；没有待恢复的记录时什么都不做
    /// </summary>
    public static bool Restore()
    {
        lock (SyncRoot)
        {
            return RestoreCore();
        }
    }

    private static bool RestoreCore()
    {
        var backup = _pendingBackup ?? LoadBackupFile();
        if (backup == null || string.IsNullOrEmpty(backup.ValueName))
        {
            DeleteBackupFile();
            return false;
        }

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(UserGpuPreferencesKeyPath, writable: true);
            // 游戏运行期间系统可能改写了同一个值的其他字段，只把 AutoHDREnable 还原
            var settings = ParseSettings(key.GetValue(backup.ValueName) as string);
            if (backup.OriginalAutoHdrToken != null)
            {
                SetSetting(settings, backup.OriginalAutoHdrToken);
            }
            else
            {
                settings.RemoveAll(s => IsAutoHdrSetting(s.Key));
            }

            if (backup.OriginalValue == null && settings.Count == 0)
            {
                key.DeleteValue(backup.ValueName, throwOnMissingValue: false);
            }
            else
            {
                key.SetValue(backup.ValueName, FormatSettings(settings), RegistryValueKind.String);
            }

            return true;
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
            return false;
        }
        finally
        {
            _pendingBackup = null;
            DeleteBackupFile();
        }
    }

    private static string? NormalizeExePath(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return null;
        }

        try
        {
            // 系统写入的值名是完整的反斜杠路径；注册表值名本身不区分大小写
            return Path.GetFullPath(exePath.Trim().Trim('"'));
        }
        catch
        {
            return null;
        }
    }

    private static bool IsGlobalAutoHdrEnabled(RegistryKey key)
    {
        var token = ParseSettings(key.GetValue(GlobalSettingsValueName) as string)
            .FirstOrDefault(s => IsAutoHdrSetting(s.Key)).Value;
        return int.TryParse(token, out var flags) && (flags & 1) == 1;
    }

    private static bool IsAutoHdrSetting(string name) =>
        string.Equals(name, AutoHdrSettingName, StringComparison.OrdinalIgnoreCase);

    private static void SetSetting(List<KeyValuePair<string, string>> settings, string value)
    {
        var index = settings.FindIndex(s => IsAutoHdrSetting(s.Key));
        if (index >= 0)
        {
            settings[index] = new KeyValuePair<string, string>(settings[index].Key, value);
        }
        else
        {
            settings.Add(new KeyValuePair<string, string>(AutoHdrSettingName, value));
        }
    }

    /// <summary>
    /// 按原顺序解析 “Key=Value;” 字符串，保证写回时其他字段不变
    /// </summary>
    internal static List<KeyValuePair<string, string>> ParseSettings(string? value)
    {
        var result = new List<KeyValuePair<string, string>>();
        if (string.IsNullOrEmpty(value))
        {
            return result;
        }

        foreach (var item in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = item.IndexOf('=');
            result.Add(separator < 0
                ? new KeyValuePair<string, string>(item, string.Empty)
                : new KeyValuePair<string, string>(item[..separator], item[(separator + 1)..]));
        }

        return result;
    }

    internal static string FormatSettings(IEnumerable<KeyValuePair<string, string>> settings) =>
        string.Concat(settings.Select(s => $"{s.Key}={s.Value};"));

    private static AutoHdrBackup? LoadBackupFile()
    {
        try
        {
            return File.Exists(BackupFilePath)
                ? JsonConvert.DeserializeObject<AutoHdrBackup>(File.ReadAllText(BackupFilePath))
                : null;
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
            return null;
        }
    }

    private static void SaveBackupFile(AutoHdrBackup backup)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(BackupFilePath)!);
        File.WriteAllText(BackupFilePath, JsonConvert.SerializeObject(backup, Formatting.Indented));
    }

    private static void DeleteBackupFile()
    {
        try
        {
            File.Delete(BackupFilePath);
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }
    }

    private sealed class AutoHdrBackup
    {
        /// <summary>
        /// UserGpuPreferences 下的值名，即游戏 exe 完整路径
        /// </summary>
        public string ValueName { get; set; } = string.Empty;

        /// <summary>
        /// 修改前的整个值，null 表示原本没有这个值
        /// </summary>
        public string? OriginalValue { get; set; }

        /// <summary>
        /// 修改前的 AutoHDREnable，null 表示原本没有这个字段（跟随全局）
        /// </summary>
        public string? OriginalAutoHdrToken { get; set; }
    }
}
