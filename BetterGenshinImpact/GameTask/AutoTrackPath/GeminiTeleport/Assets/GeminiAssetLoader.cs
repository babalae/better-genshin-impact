using System;
using System.IO;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using OpenCvSharp;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 基米传送识别素材加载器（从主程序目录读取 1080p 模板并在宽度 &lt; 1920 时等比缩小）。
/// </summary>
internal static class GeminiAssetLoader
{
    private const int BaseWidth = 1920;

    /// <summary>
    /// 从主程序目录加载 1080p 基准素材；当捕获宽度小于 1920 时等比缩小（只缩不放）。
    /// </summary>
    public static Mat LoadAssetImage(string pluginDirectory, string featName, string fileName, int width, int height)
    {
        _ = height;
        var filePath = Path.Combine(pluginDirectory, "GameTask", featName, "Assets", "1920x1080", fileName);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"未找到 {featName} 中的 {fileName} 文件", filePath);
        }

        Mat mat;
        using (var stream = File.OpenRead(filePath))
        {
            mat = Mat.FromStream(stream, ImreadModes.Color);
        }

        if (width < BaseWidth)
        {
            var scale = width / (double)BaseWidth;
            var resized = ResizeHelper.Resize(mat, scale);
            if (!ReferenceEquals(resized, mat))
            {
                mat.Dispose();
                mat = resized;
            }
        }

        return mat;
    }
}
