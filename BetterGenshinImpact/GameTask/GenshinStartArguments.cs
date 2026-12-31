using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace BetterGenshinImpact.GameTask;

/// <summary>
/// 原神的显示模式启动参数
/// </summary>
public enum GenshinDisplayMode
{
    /// <summary>
    /// 不指定，沿用游戏内设置
    /// </summary>
    Default,

    /// <summary>
    /// 窗口化：-screen-fullscreen 0
    /// </summary>
    Windowed,

    /// <summary>
    /// 无边框窗口：-popupwindow -screen-fullscreen 0。必须同时指定非全屏，否则游戏会沿用上次的全屏设置，无边框不生效
    /// </summary>
    Borderless,

    /// <summary>
    /// 全屏：-screen-fullscreen 1
    /// </summary>
    Fullscreen,

    /// <summary>
    /// 独占全屏：-window-mode exclusive -screen-fullscreen 1
    /// </summary>
    ExclusiveFullscreen
}

/// <summary>
/// 从启动参数字符串里解析出的可视化选项。界面不认识的参数原样留在 <see cref="ExtraArguments"/>
/// </summary>
public sealed record GenshinStartOptions
{
    public GenshinDisplayMode DisplayMode { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    /// <summary>
    /// 显示器序号，从 1 开始
    /// </summary>
    public int? Monitor { get; init; }

    public string ExtraArguments { get; init; } = string.Empty;
}

/// <summary>
/// 原神（Unity 独立播放器）启动参数的解析与拼接
/// </summary>
public static class GenshinStartArguments
{
    public const string PopupWindow = "-popupwindow";
    public const string ScreenFullscreen = "-screen-fullscreen";
    public const string WindowMode = "-window-mode";
    public const string ScreenWidth = "-screen-width";
    public const string ScreenHeight = "-screen-height";
    public const string MonitorArg = "-monitor";

    /// <summary>
    /// 这些参数会让游戏改写注册表里的分辨率、全屏模式、显示器设置
    /// </summary>
    private static readonly string[] DisplayRelatedArguments =
        [PopupWindow, ScreenFullscreen, WindowMode, ScreenWidth, ScreenHeight, MonitorArg];

    public static GenshinStartOptions Parse(string? arguments)
    {
        var tokens = Tokenize(arguments);
        var extras = new List<string>();
        var displayTokens = new List<string>();
        var hasPopup = false;
        string? fullscreen = null;
        string? windowMode = null;
        int? width = null, height = null, monitor = null;

        for (var i = 0; i < tokens.Count; i++)
        {
            var (name, inlineValue) = SplitInlineValue(tokens[i]);
            switch (name.ToLowerInvariant())
            {
                case PopupWindow when inlineValue == null:
                    hasPopup = true;
                    displayTokens.Add(tokens[i]);
                    continue;
                case ScreenFullscreen when TryTakeValue(tokens, ref i, inlineValue, displayTokens, static v => v is "0" or "1", out var v):
                    fullscreen = v;
                    continue;
                case WindowMode when TryTakeValue(tokens, ref i, inlineValue, displayTokens, static _ => true, out var v):
                    windowMode = v;
                    continue;
                case ScreenWidth when TryTakeInt(tokens, ref i, inlineValue, out var v):
                    width = v;
                    continue;
                case ScreenHeight when TryTakeInt(tokens, ref i, inlineValue, out var v):
                    height = v;
                    continue;
                case MonitorArg when TryTakeInt(tokens, ref i, inlineValue, out var v):
                    monitor = v;
                    continue;
                default:
                    extras.Add(tokens[i]);
                    break;
            }
        }

        // 只识别能原样还原的组合，其余组合交给“其他参数”，避免改变用户写的含义
        var displayMode = (hasPopup, fullscreen, windowMode?.ToLowerInvariant()) switch
        {
            (false, null, null) => GenshinDisplayMode.Default,
            // 只写了 -popupwindow 的旧配置也视为无边框窗口，拼接时会补上非全屏参数
            (true, null or "0", null) => GenshinDisplayMode.Borderless,
            (false, "0", null) => GenshinDisplayMode.Windowed,
            (false, "1", null) => GenshinDisplayMode.Fullscreen,
            (false, "1", "exclusive") => GenshinDisplayMode.ExclusiveFullscreen,
            _ => (GenshinDisplayMode?)null
        };

        if (displayMode == null)
        {
            extras.InsertRange(0, displayTokens);
        }

        return new GenshinStartOptions
        {
            DisplayMode = displayMode ?? GenshinDisplayMode.Default,
            Width = width,
            Height = height,
            Monitor = monitor,
            ExtraArguments = string.Join(' ', extras)
        };
    }

    public static string Build(GenshinStartOptions options)
    {
        var parts = new List<string>();
        switch (options.DisplayMode)
        {
            case GenshinDisplayMode.Windowed:
                parts.Add($"{ScreenFullscreen} 0");
                break;
            case GenshinDisplayMode.Borderless:
                parts.Add($"{PopupWindow} {ScreenFullscreen} 0");
                break;
            case GenshinDisplayMode.Fullscreen:
                parts.Add($"{ScreenFullscreen} 1");
                break;
            case GenshinDisplayMode.ExclusiveFullscreen:
                parts.Add($"{WindowMode} exclusive {ScreenFullscreen} 1");
                break;
        }

        if (options.Width is > 0)
        {
            parts.Add($"{ScreenWidth} {options.Width.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        if (options.Height is > 0)
        {
            parts.Add($"{ScreenHeight} {options.Height.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        if (options.Monitor is > 0)
        {
            parts.Add($"{MonitorArg} {options.Monitor.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        var extra = options.ExtraArguments?.Trim();
        if (!string.IsNullOrEmpty(extra))
        {
            parts.Add(extra);
        }

        return string.Join(' ', parts);
    }

    /// <summary>
    /// 无边框窗口缺少非全屏参数时补上（旧配置或手写参数可能只有 -popupwindow），其他参数原样返回
    /// </summary>
    public static string EnsureBorderlessNotFullscreen(string arguments)
    {
        var options = Parse(arguments);
        return options.DisplayMode == GenshinDisplayMode.Borderless ? Build(options) : arguments;
    }

    /// <summary>
    /// 启动参数里是否带有会改写游戏显示设置（分辨率、全屏模式、显示器）的参数
    /// </summary>
    public static bool ContainsDisplayArguments(string? arguments)
    {
        return Tokenize(arguments)
            .Select(t => SplitInlineValue(t).Name)
            .Any(name => DisplayRelatedArguments.Contains(name, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 按空白切分，双引号内的空白不切分；引号保留在结果中，保证拼回去后与原文一致
    /// </summary>
    internal static List<string> Tokenize(string? arguments)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return tokens;
        }

        var current = new StringBuilder();
        var inQuotes = false;
        foreach (var c in arguments)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                current.Append(c);
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    private static (string Name, string? Value) SplitInlineValue(string token)
    {
        if (!token.StartsWith('-'))
        {
            return (token, null);
        }

        var index = token.IndexOf('=');
        return index > 0 ? (token[..index], token[(index + 1)..]) : (token, null);
    }

    /// <summary>
    /// 读取参数值（-name value 或 -name=value），只有值被 accept 接受时才消耗 token
    /// </summary>
    private static bool TryTakeValue(List<string> tokens, ref int i, string? inlineValue, List<string> consumed,
        Func<string, bool> accept, out string value)
    {
        var raw = inlineValue ?? (i + 1 < tokens.Count && !tokens[i + 1].StartsWith('-') ? tokens[i + 1] : null);
        value = raw?.Trim('"') ?? string.Empty;
        if (raw == null || !accept(value))
        {
            return false;
        }

        consumed.Add(tokens[i]);
        if (inlineValue == null)
        {
            consumed.Add(tokens[i + 1]);
            i++;
        }

        return true;
    }

    private static bool TryTakeInt(List<string> tokens, ref int i, string? inlineValue, out int value)
    {
        var raw = inlineValue ?? (i + 1 < tokens.Count ? tokens[i + 1] : null);
        if (raw != null && int.TryParse(raw.Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0)
        {
            if (inlineValue == null)
            {
                i++;
            }

            return true;
        }

        value = 0;
        return false;
    }
}
