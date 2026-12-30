using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoPathing.Model;
using System.IO;

namespace BetterGenshinImpact.GameTask.AutoBoss;

/// <summary>
/// 自动首领讨伐的资源读取入口，读取 <c>GameTask\AutoBoss\Assets</c> 下的资源文件。
/// </summary>
public static class AutoBossAssets
{
    /// <summary>AutoBoss 资源根目录相对程序启动目录的路径。</summary>
    public const string RootRelativePath = @"GameTask\AutoBoss\Assets";

    /// <summary>
    /// 把资源相对路径解析为随本体分发的绝对路径。
    /// </summary>
    /// <param name="relativePath">相对 AutoBoss 资源根目录的路径，使用正斜杠或反斜杠均可。</param>
    /// <returns>资源文件的绝对路径。</returns>
    public static string ResolvePath(string relativePath)
    {
        return Global.Absolute(Path.Combine(RootRelativePath, Normalize(relativePath)));
    }

    /// <summary>
    /// 判断随本体分发的资源是否存在。
    /// </summary>
    /// <param name="relativePath">相对 AutoBoss 资源根目录的路径。</param>
    /// <returns>资源存在时返回 true。</returns>
    public static bool Exists(string relativePath)
    {
        return File.Exists(ResolvePath(relativePath));
    }

    /// <summary>
    /// 读取文本资源。
    /// </summary>
    /// <param name="relativePath">相对 AutoBoss 资源根目录的路径。</param>
    /// <returns>资源文本内容。</returns>
    public static string ReadText(string relativePath)
    {
        return File.ReadAllText(ResolvePath(relativePath));
    }

    /// <summary>
    /// 读取并解析寻路任务，保留 <see cref="PathingTask.BuildFromFilePath"/> 的 control.json5 合并与版本校验。
    /// </summary>
    /// <param name="relativePath">相对 AutoBoss 资源根目录的路线文件路径。</param>
    /// <returns>解析后的寻路任务；版本不满足时返回 null。</returns>
    public static PathingTask? LoadPathingTask(string relativePath)
    {
        return PathingTask.BuildFromFilePath(ResolvePath(relativePath));
    }

    /// <summary>
    /// 把清单里的正斜杠路径统一成当前平台的路径分隔符。
    /// </summary>
    /// <param name="relativePath">资源相对路径。</param>
    /// <returns>已规范化的相对路径。</returns>
    private static string Normalize(string relativePath)
    {
        return relativePath.Replace('/', Path.DirectorySeparatorChar);
    }
}
