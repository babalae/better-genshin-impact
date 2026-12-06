using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Helpers;
using Fischless.GameCapture;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BetterGenshinImpact.GameTask;

/// <summary>
/// Windows 11 的“窗口化游戏优化”（系统设置 → 显示 → 图形）。开启后 BitBlt 截图不可用。
/// <para>
/// 设置存放在 <see cref="UserGpuPreferencesRegistry"/> 说明的注册表值里，字段名 SwapEffectUpgradeEnable：
/// 单应用设置是 257/256，全局默认值是 1/0，最低位是开关，其他位由系统维护，修改时保留。
/// </para>
/// <para>
/// 只改原神（国服 YuanShen.exe、国际服 GenshinImpact.exe）自己的单应用设置，并且永久关闭、不还原；
/// 不再改全局默认值，以前写进全局的值也不动。
/// 单应用设置优先于全局默认值，所以 exe 已有 257 时只改全局是无效的。
/// </para>
/// <para>
/// 系统只在游戏启动时读取这个设置，修改后要重启游戏才生效。
/// 另外，开启自动 HDR 时系统可能仍会对游戏启用窗口化优化，这里不处理自动 HDR。
/// </para>
/// </summary>
public static class WindowedOptimizationRegistryHelper
{
    private const string SettingName = UserGpuPreferencesRegistry.SwapEffectUpgradeSettingName;

    /// <summary>
    /// 单应用窗口化优化处于“关”时系统写入的值
    /// </summary>
    private const int DisabledValue = 256;

    private static readonly string[] GameExeNames = ["YuanShen.exe", "GenshinImpact.exe"];

    /// <summary>
    /// 开关开着、Win11 且截图方式是 BitBlt 时才需要关闭窗口化优化
    /// </summary>
    public static bool IsEnabled(AllConfig config) =>
        OsVersionHelper.IsWindows11_OrGreater
        && config.AutoFixWin11BitBlt
        && config.CaptureMode == nameof(CaptureModes.BitBlt);

    /// <summary>
    /// 满足 <see cref="IsEnabled"/> 时关闭原神 exe 的窗口化优化，并记录日志。不会抛异常
    /// </summary>
    /// <param name="config">配置</param>
    /// <param name="logger">日志</param>
    /// <param name="exePaths">额外要处理的 exe 路径（安装路径、运行中的游戏进程路径），不是原神 exe 的会被忽略。
    /// 注册表里已有单应用设置的原神 exe 总会被处理</param>
    /// <returns>本次实际修改了的 exe 路径</returns>
    public static IReadOnlyList<string> DisableIfEnabled(AllConfig config, ILogger logger, params string?[] exePaths)
    {
        if (!IsEnabled(config))
        {
            return [];
        }

        try
        {
            var changed = new List<string>();
            foreach (var result in Disable(exePaths))
            {
                if (result.AutoHdrEnabled)
                {
                    logger.LogDebug("原神已开启 Windows 自动 HDR，系统可能仍会启用窗口化优化导致 BitBlt 截图异常：{Path}", result.ExePath);
                }

                if (result.OriginalToken != result.NewToken)
                {
                    logger.LogInformation("已关闭原神的 Windows 窗口化优化以支持 BitBlt（{Setting}: {Original} -> {New}）：{Path}",
                        SettingName, result.OriginalToken ?? "跟随全局", result.NewToken, result.ExePath);
                    changed.Add(result.ExePath);
                }
            }

            return changed;
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "关闭 Windows 窗口化优化失败");
            return [];
        }
    }

    private static List<ExeResult> Disable(IEnumerable<string?> exePaths)
    {
        lock (UserGpuPreferencesRegistry.SyncRoot)
        {
            using var key = Registry.CurrentUser.CreateSubKey(UserGpuPreferencesRegistry.KeyPath, writable: true);
            var globalSettings = UserGpuPreferencesRegistry.ParseSettings(
                key.GetValue(UserGpuPreferencesRegistry.GlobalSettingsValueName) as string);
            var globalSwapEffectToken = UserGpuPreferencesRegistry.GetSetting(globalSettings, SettingName);
            // 全局默认值没有明确关闭时（包括没有这个字段，较新的 Win11 可能默认开启）都按开启处理
            var globalSwapEffectOn = !int.TryParse(globalSwapEffectToken, out var globalFlags) || (globalFlags & 1) == 1;
            var globalAutoHdrOn = UserGpuPreferencesRegistry.IsFlagOn(
                UserGpuPreferencesRegistry.GetSetting(globalSettings, UserGpuPreferencesRegistry.AutoHdrSettingName));

            // 先放注册表里已有的值名，同一路径大小写不同时沿用系统写入的值名
            var valueNames = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in key.GetValueNames().Concat(exePaths.Select(UserGpuPreferencesRegistry.NormalizeExePath)))
            {
                if (name != null && IsGameExe(name) && seen.Add(name))
                {
                    valueNames.Add(name);
                }
            }

            var results = new List<ExeResult>();
            foreach (var valueName in valueNames)
            {
                var rawValue = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (rawValue is not null and not string)
                {
                    continue;
                }

                var settings = UserGpuPreferencesRegistry.ParseSettings(rawValue as string);
                var originalToken = UserGpuPreferencesRegistry.GetSetting(settings, SettingName);
                var autoHdrToken = UserGpuPreferencesRegistry.GetSetting(settings, UserGpuPreferencesRegistry.AutoHdrSettingName);
                var autoHdrOn = autoHdrToken != null ? UserGpuPreferencesRegistry.IsFlagOn(autoHdrToken) : globalAutoHdrOn;

                string? newToken = null;
                if (originalToken != null)
                {
                    // 单应用设置里有这个字段：最低位为 1 才清掉；不是数字的不认识，不动
                    if (int.TryParse(originalToken, out var flags) && (flags & 1) == 1)
                    {
                        newToken = (flags & ~1).ToString();
                    }
                }
                else if (globalSwapEffectOn)
                {
                    // 没有这个字段时跟随全局默认值，全局没明确关闭就补一个单应用的“关”
                    newToken = DisabledValue.ToString();
                }

                if (newToken != null)
                {
                    UserGpuPreferencesRegistry.SetSetting(settings, SettingName, newToken);
                    var valueKind = rawValue is string ? key.GetValueKind(valueName) : RegistryValueKind.String;
                    key.SetValue(valueName, UserGpuPreferencesRegistry.FormatSettings(settings), valueKind);
                }

                results.Add(new ExeResult(valueName, originalToken, newToken ?? originalToken, autoHdrOn));
            }

            return results;
        }
    }

    private static bool IsGameExe(string path)
    {
        var fileName = Path.GetFileName(path);
        return GameExeNames.Any(n => string.Equals(fileName, n, StringComparison.OrdinalIgnoreCase));
    }

    private sealed record ExeResult(string ExePath, string? OriginalToken, string? NewToken, bool AutoHdrEnabled);
}
