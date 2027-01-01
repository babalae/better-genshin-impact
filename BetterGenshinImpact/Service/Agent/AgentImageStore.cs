using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Service.Agent.Model;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>
/// 助手截取的画面和用户发送的图片，保存在对话目录中。对话记录里只写带文件名的说明，发给模型和显示到界面时再按文件名找到图片。
/// </summary>
public sealed partial class AgentImageStore
{
    /// <summary>当前对话保存图片的目录。</summary>
    private string _directory = string.Empty;

    /// <summary>模型可能同时截取多张。</summary>
    private readonly Lock _lock = new();

    /// <summary>换成另一个对话的目录。一次只处理一个对话，保存图片和回复前调用。</summary>
    /// <param name="directory">保存图片的目录，第一次保存时才建立。</param>
    public void Open(string directory) => _directory = directory;

    /// <summary>保存助手截取的一张画面。</summary>
    /// <param name="image">图片。</param>
    /// <returns>作为工具结果写进对话记录的说明。</returns>
    public string Add(ExternalImage image)
    {
        var saved = Save(image);
        return $"画面 {saved.Name}，截取于 {saved.Time:yyyy-MM-dd HH:mm:ss}，图片附在后面。{image.Description}看不到图片说明它已不再附上，需要时重新截取。";
    }

    /// <summary>用户发送的图片写进对话记录的说明。</summary>
    /// <param name="image">已经保存的图片。</param>
    public static string Describe(AgentImage image) => $"图片 {image.Name}，由用户发送，附在后面。看不到图片说明当前模型不能看图，或图片已经删除。";

    /// <summary>保存一张图片。</summary>
    /// <param name="image">图片。</param>
    public AgentImage Save(ExternalImage image)
    {
        lock (_lock)
        {
            var extension = image.ContentType[(image.ContentType.IndexOf('/') + 1)..];
            var time = DateTime.Now;
            string name, path;
            // 同一毫秒内保存的也要分开
            while (File.Exists(path = Path.Combine(_directory, name = $"{time.ToString(AgentImage.TimeFormat, CultureInfo.InvariantCulture)}.{extension}")))
            {
                time = time.AddMilliseconds(1);
            }

            AtomicFile.WriteAllBytes(path, image.Bytes);
            return new AgentImage(name) { Path = path };
        }
    }

    /// <summary>按说明查找图片；不是图片的说明，或文件已经删除时为 null。</summary>
    /// <param name="text">对话记录中的文字。</param>
    public AgentImage? Find(string? text)
    {
        var name = ImageNameRegex().Match(text ?? string.Empty).Groups[1].Value;
        var path = Path.Combine(_directory, name);
        return name.Length > 0 && File.Exists(path) ? new AgentImage(name) { Path = path } : null;
    }

    /// <summary>说明开头的文件名；格式固定，不会指向其他目录。</summary>
    [GeneratedRegex(@"^(?:画面|图片) (\d{8}-\d{6}-\d{3}\.\w+)，")]
    private static partial Regex ImageNameRegex();
}
