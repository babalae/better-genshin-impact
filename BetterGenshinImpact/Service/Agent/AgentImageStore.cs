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
/// 助手截取的画面，保存在对话目录中。工具结果只能是文字，所以里面写文件名，发给模型和显示到界面时再按文件名找到图片。
/// </summary>
public sealed partial class AgentImageStore
{
    /// <summary>当前对话保存图片的目录。</summary>
    private string _directory = string.Empty;

    /// <summary>模型可能同时截取多张。</summary>
    private readonly Lock _lock = new();

    /// <summary>换成另一个对话的目录。一次只处理一个对话，每次回复前调用。</summary>
    /// <param name="directory">保存图片的目录，第一次截取时才建立。</param>
    public void Open(string directory) => _directory = directory;

    /// <summary>保存一张图片。</summary>
    /// <param name="image">图片。</param>
    /// <returns>作为工具结果写进对话记录的说明，开头是文件名。</returns>
    public string Add(ExternalImage image)
    {
        lock (_lock)
        {
            var extension = image.ContentType[(image.ContentType.IndexOf('/') + 1)..];
            var time = DateTime.Now;
            string name;
            // 同一毫秒内截取的也要分开
            while (File.Exists(Path.Combine(_directory, name = $"{time.ToString(AgentImage.TimeFormat, CultureInfo.InvariantCulture)}.{extension}")))
            {
                time = time.AddMilliseconds(1);
            }

            AtomicFile.WriteAllBytes(Path.Combine(_directory, name), image.Bytes);
            return $"画面 {name}，截取于 {time:yyyy-MM-dd HH:mm:ss}，图片附在后面。{image.Description}看不到图片说明它已不再附上，需要时重新截取。";
        }
    }

    /// <summary>按工具结果查找图片；不是图片的说明，或文件已经删除时为 null。</summary>
    /// <param name="text">工具结果的文字。</param>
    public AgentImage? Find(string? text)
    {
        var name = ImageNameRegex().Match(text ?? string.Empty).Groups[1].Value;
        var path = Path.Combine(_directory, name);
        return name.Length > 0 && File.Exists(path) ? new AgentImage(name) { Path = path } : null;
    }

    /// <summary>说明开头的文件名；格式固定，不会指向其他目录。</summary>
    [GeneratedRegex(@"^画面 (\d{8}-\d{6}-\d{3}\.\w+)，")]
    private static partial Regex ImageNameRegex();
}
