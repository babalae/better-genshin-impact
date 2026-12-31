namespace BetterGenshinImpact.Service.ExternalAccess.Core;

/// <summary>以图片本身作为响应内容，HTTP 返回图片文件，MCP 返回图片内容。</summary>
/// <param name="Bytes">图片文件内容。</param>
/// <param name="ContentType">媒体类型。</param>
/// <param name="Description">图片的说明，MCP 和 AI 助手会与图片一起交给模型；HTTP 只返回图片本身。</param>
public sealed record ExternalImage(byte[] Bytes, string ContentType, string? Description = null);
