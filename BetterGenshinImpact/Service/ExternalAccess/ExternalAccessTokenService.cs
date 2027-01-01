using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BetterGenshinImpact.Service.ExternalAccess;

/// <summary>访问令牌的种类。</summary>
public enum ExternalAccessTokenKind
{
    /// <summary>完全访问：拥有全部权限，网页版使用。</summary>
    Full,

    /// <summary>受限：总是可以查看基本信息，其他权限由用户在设置中选择，发给机器人等程序。</summary>
    Limited
}

/// <summary>
/// 生成、持久化并校验全部对外接口共用的访问令牌。
/// 令牌单独存放并按文件修改时间重新读取，任一实例重新生成后，其他实例的旧令牌立即失效。
/// </summary>
/// <param name="filePath">令牌文件路径。</param>
/// <param name="config">受限令牌的权限，修改后立即生效。</param>
public sealed class ExternalAccessTokenService(string filePath, ExternalAccessConfig config)
{
    /// <summary>保护缓存的令牌。</summary>
    private readonly object _locker = new();

    /// <summary>最近一次读取的令牌。</summary>
    private TokenFile _tokens = new(null, null);

    /// <summary>最近一次读取时文件的修改时间。</summary>
    private DateTime _lastWriteTimeUtc;

    /// <summary>使用默认位置的令牌文件。</summary>
    /// <param name="config">受限令牌的权限。</param>
    public ExternalAccessTokenService(ExternalAccessConfig config) : this(Global.Absolute(@"User\ExternalAccess\token.json"), config)
    {
    }

    /// <summary>取得当前令牌；尚未生成时为 null。</summary>
    /// <param name="kind">令牌种类。</param>
    public string? GetToken(ExternalAccessTokenKind kind)
        => kind == ExternalAccessTokenKind.Full ? ReadTokens().Token : ReadTokens().LimitedToken;

    /// <summary>生成还没有的令牌并立即持久化，已有的不变。</summary>
    public void EnsureTokens()
    {
        foreach (var kind in Enum.GetValues<ExternalAccessTokenKind>())
        {
            if (string.IsNullOrEmpty(GetToken(kind)))
            {
                RegenerateToken(kind);
            }
        }
    }

    /// <summary>
    /// 重新生成一种 256-bit Base64Url 访问令牌并立即持久化，另一种不受影响。
    /// </summary>
    /// <param name="kind">令牌种类。</param>
    public void RegenerateToken(ExternalAccessTokenKind kind)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        lock (_locker)
        {
            var current = ReadTokens();
            var tokens = kind == ExternalAccessTokenKind.Full ? current with { Token = token } : current with { LimitedToken = token };
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            // 先写临时文件再替换，其他实例不会读到写了一半的内容
            var temporaryPath = $"{filePath}.{Environment.ProcessId}.tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(tokens, JsonSerializerOptions.Web));
            File.Move(temporaryPath, filePath, overwrite: true);
            _tokens = tokens;
            _lastWriteTimeUtc = File.GetLastWriteTimeUtc(filePath);
        }
    }

    /// <summary>
    /// 校验 Bearer 请求头。
    /// </summary>
    /// <param name="authorizationHeader">完整的 Authorization 请求头。</param>
    /// <returns>令牌拥有的权限；令牌缺失或无效时为 null。</returns>
    public ExternalPermission? AuthorizeHeader(string? authorizationHeader)
    {
        const string bearerPrefix = "Bearer ";
        return authorizationHeader is not null && authorizationHeader.StartsWith(bearerPrefix, StringComparison.OrdinalIgnoreCase)
            ? Authorize(authorizationHeader[bearerPrefix.Length..].Trim())
            : null;
    }

    /// <summary>校验令牌。</summary>
    /// <param name="suppliedToken">调用方提供的令牌。</param>
    /// <returns>令牌拥有的权限；令牌缺失或无效时为 null。</returns>
    public ExternalPermission? Authorize(string? suppliedToken)
    {
        var tokens = ReadTokens();
        return IsMatch(tokens.Token, suppliedToken) ? ExternalPermission.All
            : IsMatch(tokens.LimitedToken, suppliedToken) ? GetLimitedPermissions()
            : null;
    }

    /// <summary>受限令牌现在拥有的权限；总是可以查看基本信息。</summary>
    private ExternalPermission GetLimitedPermissions()
        => ExternalPermission.Basic
           | (config.LimitedTokenCanRunTasks ? ExternalPermission.Tasks : 0)
           | (config.LimitedTokenCanOperateGame ? ExternalPermission.Game : 0)
           | (config.LimitedTokenCanEditPlans ? ExternalPermission.Plans : 0)
           | (config.LimitedTokenCanChangeSettings ? ExternalPermission.Settings : 0)
           | (config.LimitedTokenCanManageSoftware ? ExternalPermission.Software : 0)
           | (config.LimitedTokenCanShutdown ? ExternalPermission.Shutdown : 0);

    /// <summary>使用固定时间比较令牌；还没有生成的令牌不与任何内容相等。</summary>
    private static bool IsMatch(string? expected, string? supplied)
        => !string.IsNullOrEmpty(expected) && !string.IsNullOrEmpty(supplied)
           && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(supplied));

    /// <summary>取得当前的全部令牌，文件有变化时重新读取。</summary>
    private TokenFile ReadTokens()
    {
        lock (_locker)
        {
            // 文件不存在时返回固定的 1601 年时间，不会抛出异常
            var lastWriteTimeUtc = File.GetLastWriteTimeUtc(filePath);
            if (lastWriteTimeUtc != _lastWriteTimeUtc)
            {
                _tokens = ReadFile() ?? new TokenFile(null, null);
                _lastWriteTimeUtc = lastWriteTimeUtc;
            }

            return _tokens;
        }
    }

    /// <summary>读取令牌文件；不存在或内容损坏时返回 null，此时所有请求都不会通过校验。</summary>
    private TokenFile? ReadFile()
    {
        try
        {
            return File.Exists(filePath)
                ? JsonSerializer.Deserialize<TokenFile>(File.ReadAllText(filePath), JsonSerializerOptions.Web)
                : null;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>令牌文件的内容。</summary>
    /// <param name="Token">完全访问令牌。</param>
    /// <param name="LimitedToken">受限令牌。</param>
    private sealed record TokenFile(string? Token, string? LimitedToken);
}
