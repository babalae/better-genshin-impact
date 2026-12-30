using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BetterGenshinImpact.GameTask;

/// <summary>
/// HKCU\Software\Microsoft\DirectX\UserGpuPreferences 的公共读写。
/// <para>
/// 系统设置 → 显示 → 图形 里的单应用设置存在这个键下：值名是 exe 的完整路径，
/// 值是 “Key=Value;” 拼接的字符串，例如 “SwapEffectUpgradeEnable=257;AutoHDREnable=6193;GpuPreference=2;”。
/// 单应用设置里没有的字段跟随同一键下 DirectXUserGlobalSettings 的全局默认值。
/// </para>
/// <para>
/// 自动 HDR、窗口化优化等多个功能会改同一个值里的不同字段，都要在 <see cref="SyncRoot"/> 里
/// 按“读出 → 只改自己的字段 → 写回”操作，避免互相覆盖。
/// </para>
/// </summary>
internal static class UserGpuPreferencesRegistry
{
    public const string KeyPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
    public const string GlobalSettingsValueName = "DirectXUserGlobalSettings";

    public const string AutoHdrSettingName = "AutoHDREnable";
    public const string SwapEffectUpgradeSettingName = "SwapEffectUpgradeEnable";

    public static readonly object SyncRoot = new();

    /// <summary>
    /// 按原顺序解析 “Key=Value;” 字符串，保证写回时其他字段不变
    /// </summary>
    public static List<KeyValuePair<string, string>> ParseSettings(string? value)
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

    public static string FormatSettings(IEnumerable<KeyValuePair<string, string>> settings) =>
        string.Concat(settings.Select(s => $"{s.Key}={s.Value};"));

    /// <summary>
    /// 字段的值，没有这个字段时返回 null
    /// </summary>
    public static string? GetSetting(List<KeyValuePair<string, string>> settings, string name) =>
        settings.FirstOrDefault(s => IsSetting(s.Key, name)).Value;

    /// <summary>
    /// 改写字段的值，没有这个字段时追加到末尾
    /// </summary>
    public static void SetSetting(List<KeyValuePair<string, string>> settings, string name, string value)
    {
        var index = settings.FindIndex(s => IsSetting(s.Key, name));
        if (index >= 0)
        {
            settings[index] = new KeyValuePair<string, string>(settings[index].Key, value);
        }
        else
        {
            settings.Add(new KeyValuePair<string, string>(name, value));
        }
    }

    public static void RemoveSetting(List<KeyValuePair<string, string>> settings, string name) =>
        settings.RemoveAll(s => IsSetting(s.Key, name));

    /// <summary>
    /// 这类开关字段的最低位是开关，其他位由系统维护：最低位为 1 表示开
    /// </summary>
    public static bool IsFlagOn(string? token) =>
        int.TryParse(token, out var flags) && (flags & 1) == 1;

    /// <summary>
    /// 规范成系统写入的值名格式：完整的反斜杠路径。注册表值名本身不区分大小写
    /// </summary>
    public static string? NormalizeExePath(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(exePath.Trim().Trim('"'));
        }
        catch
        {
            return null;
        }
    }

    private static bool IsSetting(string key, string name) =>
        string.Equals(key, name, StringComparison.OrdinalIgnoreCase);
}
