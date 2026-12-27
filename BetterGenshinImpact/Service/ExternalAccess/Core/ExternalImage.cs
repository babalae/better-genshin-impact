namespace BetterGenshinImpact.Service.ExternalAccess.Core;

/// <summary>以图片本身作为响应内容，HTTP 返回图片文件，MCP 返回图片内容。</summary>
/// <param name="Bytes">图片文件内容。</param>
/// <param name="ContentType">媒体类型。</param>
public sealed record ExternalImage(byte[] Bytes, string ContentType);
