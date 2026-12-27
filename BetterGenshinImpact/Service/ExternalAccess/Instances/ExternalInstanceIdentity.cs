using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.Instance;
using System;
using System.Security.Cryptography;
using System.Text;

namespace BetterGenshinImpact.Service.ExternalAccess.Instances;

/// <summary>实例的对外身份。ID 只含 ASCII 字符，同一个实例重启后不变。</summary>
/// <param name="Id">对外实例 ID，用于接口地址。</param>
/// <param name="Key">软件内部的实例键，与任务计划使用的一致。</param>
/// <param name="Name">展示名称。</param>
/// <param name="Type">实例类型。</param>
public sealed record ExternalInstanceIdentity(string Id, string Key, string Name, BetterGiInstanceType Type)
{
    /// <summary>主实例。</summary>
    public static ExternalInstanceIdentity Primary { get; } =
        new(PuloniaInstanceKey.Primary, PuloniaInstanceKey.Primary, "主实例", BetterGiInstanceType.Primary);

    /// <summary>桌面分身。</summary>
    public static ExternalInstanceIdentity ChildSession { get; } =
        new(PuloniaInstanceKey.ChildSession, PuloniaInstanceKey.ChildSession, "桌面分身", BetterGiInstanceType.ChildSession);

    /// <summary>地址前缀：主实例没有前缀，子实例带自己的 ID，避免用旧地址操作了占用同一端口的另一个实例。</summary>
    public string PathPrefix => Type == BetterGiInstanceType.Primary ? string.Empty : $"/i/{Id}";

    /// <summary>云原神实例，ID 取小写实例名的哈希前 8 位。</summary>
    /// <param name="name">实例名。</param>
    public static ExternalInstanceIdentity ForWebView(string name)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(name.Trim().ToLowerInvariant()));
        return new ExternalInstanceIdentity($"webview-{Convert.ToHexString(hash, 0, 4).ToLowerInvariant()}",
            PuloniaInstanceKey.ForWebView(name), name, BetterGiInstanceType.WebView);
    }

    /// <summary>当前进程的身份。</summary>
    /// <param name="context">当前实例上下文。</param>
    public static ExternalInstanceIdentity From(InstanceContext context) => From(context.InstanceType, context.InstanceName);

    /// <summary>已连接实例的身份。</summary>
    /// <param name="endpoint">已连接的实例。</param>
    public static ExternalInstanceIdentity From(InstanceEndpoint endpoint) => From(endpoint.InstanceType, endpoint.InstanceName);

    /// <summary>按实例类型和名称取得身份。</summary>
    private static ExternalInstanceIdentity From(BetterGiInstanceType type, string? name) => type switch
    {
        BetterGiInstanceType.Primary => Primary,
        BetterGiInstanceType.ChildSession => ChildSession,
        _ => ForWebView(name ?? throw new InvalidOperationException("云原神实例没有实例名。"))
    };

    /// <summary>接口的完整地址。</summary>
    /// <param name="port">监听端口。</param>
    public string GetBaseUrl(int port) => $"http://127.0.0.1:{port}{PathPrefix}/api/v1";
}
