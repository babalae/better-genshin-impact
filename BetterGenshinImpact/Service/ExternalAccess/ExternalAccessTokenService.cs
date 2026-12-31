using BetterGenshinImpact.Core.Config;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BetterGenshinImpact.Service.ExternalAccess;

/// <summary>
/// 生成、持久化并校验全部对外接口共用的访问令牌。
/// 令牌单独存放并按文件修改时间重新读取，任一实例重新生成后，其他实例的旧令牌立即失效。
/// </summary>
/// <param name="filePath">令牌文件路径。</param>
public sealed class ExternalAccessTokenService(string filePath)
{
    /// <summary>保护缓存的令牌。</summary>
    private readonly object _locker = new();

    /// <summary>最近一次读取的令牌。</summary>
    private string? _token;

    /// <summary>最近一次读取时文件的修改时间。</summary>
    private DateTime _lastWriteTimeUtc;

    /// <summary>使用默认位置的令牌文件。</summary>
    public ExternalAccessTokenService() : this(Global.Absolute(@"User\ExternalAccess\token.json"))
    {
    }

    /// <summary>当前令牌；尚未生成时为 null。</summary>
    public string? Token
    {
        get
        {
            lock (_locker)
            {
                // 文件不存在时返回固定的 1601 年时间，不会抛出异常
                var lastWriteTimeUtc = File.GetLastWriteTimeUtc(filePath);
                if (lastWriteTimeUtc != _lastWriteTimeUtc)
                {
                    _token = ReadFile();
                    _lastWriteTimeUtc = lastWriteTimeUtc;
                }

                return _token;
            }
        }
    }

    /// <summary>
    /// 获取当前令牌；令牌为空时生成并立即持久化。
    /// </summary>
    /// <returns>可用于 Bearer 鉴权的访问令牌。</returns>
    public string EnsureToken() => Token ?? RegenerateToken();

    /// <summary>
    /// 重新生成 256-bit Base64Url 访问令牌并立即持久化。
    /// </summary>
    /// <returns>新生成的访问令牌。</returns>
    public string RegenerateToken()
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        lock (_locker)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            // 先写临时文件再替换，其他实例不会读到写了一半的内容
            var temporaryPath = $"{filePath}.{Environment.ProcessId}.tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(new TokenFile(token), JsonSerializerOptions.Web));
            File.Move(temporaryPath, filePath, overwrite: true);
            _token = token;
            _lastWriteTimeUtc = File.GetLastWriteTimeUtc(filePath);
        }

        return token;
    }

    /// <summary>
    /// 校验 Bearer 请求头。
    /// </summary>
    /// <param name="authorizationHeader">完整的 Authorization 请求头。</param>
    /// <returns>请求头中的令牌是否有效。</returns>
    public bool IsAuthorized(string? authorizationHeader)
    {
        const string bearerPrefix = "Bearer ";
        return authorizationHeader is not null
               && authorizationHeader.StartsWith(bearerPrefix, StringComparison.OrdinalIgnoreCase)
               && IsValid(authorizationHeader[bearerPrefix.Length..].Trim());
    }

    /// <summary>使用固定时间比较校验令牌。</summary>
    /// <param name="suppliedToken">调用方提供的令牌。</param>
    public bool IsValid(string? suppliedToken)
        => Token is { Length: > 0 } expected && !string.IsNullOrEmpty(suppliedToken)
           && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(suppliedToken));

    /// <summary>读取令牌文件；不存在或内容损坏时返回 null，此时所有请求都不会通过校验。</summary>
    private string? ReadFile()
    {
        try
        {
            return File.Exists(filePath)
                ? JsonSerializer.Deserialize<TokenFile>(File.ReadAllText(filePath), JsonSerializerOptions.Web)?.Token
                : null;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>令牌文件的内容。</summary>
    /// <param name="Token">访问令牌。</param>
    private sealed record TokenFile(string? Token);
}
