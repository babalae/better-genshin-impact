using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition;
using Newtonsoft.Json.Linq;
using OpenCvSharp;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BetterGenshinImpact.GameTask.Operator;

/// <summary>
/// 找图使用的模板：各功能自带的，以及使用中保存的。保存的只在内存中，退出软件后清除
/// </summary>
public sealed class GameScreenTemplates
{
    /// <summary>
    /// 最多保存的数量
    /// </summary>
    private const int MaxSavedCount = 100;

    /// <summary>
    /// 模板的最小边长，再小就没有特征
    /// </summary>
    private const int MinSize = 6;

    /// <summary>
    /// 明暗变化小于它时视为纯色，用来找图时到处都会相似
    /// </summary>
    private const double MinContrast = 3;

    /// <summary>
    /// 识别配置相对功能目录的位置
    /// </summary>
    private const string RecognitionFile = @"Assets\Recognition.json";

    /// <summary>
    /// 自带的模板名称，格式为“功能目录/名称”
    /// </summary>
    private readonly Lazy<string[]> _builtInNames = new(ReadBuiltInNames);

    /// <summary>
    /// 保存的模板。被替换的不主动释放，可能还有查找在使用
    /// </summary>
    private readonly ConcurrentDictionary<string, RecognitionObject> _saved = new();

    /// <summary>
    /// 自带的模板名称，格式为“功能目录/名称”，例如 Common/Element/PaimonMenu
    /// </summary>
    public IReadOnlyList<string> BuiltInNames => _builtInNames.Value;

    /// <summary>
    /// 保存的模板名称
    /// </summary>
    public IReadOnlyList<string> SavedNames => _saved.Keys.Order(StringComparer.Ordinal).ToArray();

    /// <summary>
    /// 保存模板，同名的替换
    /// </summary>
    /// <param name="name">名称</param>
    /// <param name="image">与识别画面相同比例的图片，所有权交给本对象</param>
    /// <exception cref="ArgumentException">名称或图片不能用</exception>
    public void Save(string name, Mat image)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('/'))
        {
            throw new ArgumentException("模板名称不能为空，也不能包含 /。");
        }

        if (image.Width < MinSize || image.Height < MinSize)
        {
            throw new ArgumentException("模板太小，请选大一点的区域。");
        }

        var template = RecognitionObject.TemplateMatch(image);
        Cv2.MeanStdDev(template.TemplateImageGreyMat!, out _, out var deviation);
        if (deviation.Val0 < MinContrast)
        {
            throw new ArgumentException("这块区域几乎是纯色，不能用作模板；可以改用查找颜色。");
        }

        if (_saved.Count >= MaxSavedCount && !_saved.ContainsKey(name))
        {
            throw new InvalidOperationException($"最多保存 {MaxSavedCount} 个模板，请用已有的名称替换。");
        }

        _saved[name] = template;
    }

    /// <summary>
    /// 取得模板。保存的模板按保存时的画面大小使用，之后改变游戏分辨率要重新保存
    /// </summary>
    /// <param name="name">名称</param>
    /// <param name="frameWidth">识别画面的宽度</param>
    /// <param name="frameHeight">识别画面的高度</param>
    /// <exception cref="KeyNotFoundException">没有这个模板</exception>
    public RecognitionObject Get(string name, int frameWidth, int frameHeight)
    {
        if (_saved.TryGetValue(name, out var saved))
        {
            return saved;
        }

        // 先检查名称，避免把任意路径交给素材读取
        if (!BuiltInNames.Contains(name))
        {
            throw new KeyNotFoundException($"没有名为“{name}”的模板。");
        }

        var separator = name.LastIndexOf('/');
        return RecognitionAssets.Get(name[..separator].Replace('/', '\\'), name[(separator + 1)..], frameWidth, frameHeight);
    }

    /// <summary>
    /// 从各功能的识别配置中列出模板
    /// </summary>
    private static string[] ReadBuiltInNames()
    {
        var root = Global.Absolute("GameTask");
        return !Directory.Exists(root) ? [] : Directory.EnumerateFiles(root, Path.GetFileName(RecognitionFile), SearchOption.AllDirectories)
            .Where(path => path.EndsWith(RecognitionFile, StringComparison.OrdinalIgnoreCase))
            .SelectMany(path =>
            {
                var folder = Path.GetRelativePath(root, path)[..^(RecognitionFile.Length + 1)].Replace('\\', '/');
                return ((JObject?)JObject.Parse(File.ReadAllText(path))["objects"])?.Properties()
                    .Where(item => (string?)item.Value["type"] == nameof(RecognitionTypes.TemplateMatch))
                    .Select(item => $"{folder}/{item.Name}") ?? [];
            })
            .Order(StringComparer.Ordinal).ToArray();
    }
}
