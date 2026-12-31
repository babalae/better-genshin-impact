using System;
using System.Globalization;
using System.Text.Json.Serialization;

namespace BetterGenshinImpact.Service.Agent.Model;

/// <summary>发给模型的一张图片：助手截取的画面，或用户发送的图片。图片是对话目录中的文件，对话内容里只记文件名。</summary>
/// <param name="Name">文件名，由保存时间和图片格式组成。</param>
public sealed record AgentImage(string Name)
{
    /// <summary>文件名中保存时间的格式。</summary>
    public const string TimeFormat = "yyyyMMdd-HHmmss-fff";

    /// <summary>完整路径。软件目录可能移动，所以不保存，打开对话时重新生成。</summary>
    [JsonIgnore]
    public string Path { get; init; } = string.Empty;

    /// <summary>媒体类型。</summary>
    [JsonIgnore]
    public string ContentType => "image/" + System.IO.Path.GetExtension(Name).TrimStart('.');

    /// <summary>保存时间。</summary>
    [JsonIgnore]
    public DateTime Time => DateTime.ParseExact(System.IO.Path.GetFileNameWithoutExtension(Name), TimeFormat, CultureInfo.InvariantCulture);
}
