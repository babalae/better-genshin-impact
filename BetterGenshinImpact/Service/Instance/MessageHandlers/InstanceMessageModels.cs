namespace BetterGenshinImpact.Service.Instance.MessageHandlers;

/// <summary>
/// 连接主程序后的第一条消息：后台进程说明自己的身份；再次双击程序时转交命令行。
/// </summary>
internal sealed class HelloRequest
{
    /// <summary>
    /// 进程角色；<see cref="BetterGiInstanceType.Primary"/> 表示再次双击程序，只转交命令行。
    /// </summary>
    public BetterGiInstanceType InstanceType { get; init; }

    /// <summary>
    /// 后台进程所属的账号 ID。
    /// </summary>
    public string? AccountId { get; init; }

    /// <summary>
    /// 再次双击程序时的命令行，由主程序处理。
    /// </summary>
    public string[] Arguments { get; init; } = [];
}

/// <summary>
/// 主程序对 <see cref="HelloRequest"/> 的答复。
/// </summary>
internal sealed class HelloResponse
{
    /// <summary>
    /// 是否接受为后台进程；为 false 时命令行已经转交，发起方应退出。
    /// </summary>
    public bool IsAccepted { get; init; }

    /// <summary>
    /// 主程序的进程标识。
    /// </summary>
    public int RootProcessId { get; init; }

    /// <summary>
    /// 主程序所在的 Windows 会话。
    /// </summary>
    public int RootSessionId { get; init; }
}

/// <summary>
/// 在后台进程中执行一个操作。
/// </summary>
internal sealed class InvokeRequest
{
    /// <summary>
    /// 操作 ID，与对外接口相同。
    /// </summary>
    public string Operation { get; init; } = string.Empty;

    /// <summary>
    /// 参数对象的 JSON 文本；操作使用 System.Text.Json，与通信使用的 Newtonsoft.Json 分开。
    /// </summary>
    public string Arguments { get; init; } = "{}";
}

/// <summary>
/// 操作的结果。
/// </summary>
internal sealed class InvokeResponse
{
    /// <summary>
    /// 响应对象的 JSON 文本；操作没有返回数据，或返回图片时为 null。
    /// </summary>
    public string? Result { get; init; }

    /// <summary>
    /// 操作返回的图片；不是图片时为 null。
    /// </summary>
    public byte[]? Image { get; init; }

    /// <summary>
    /// 图片的媒体类型。
    /// </summary>
    public string? ImageType { get; init; }

    /// <summary>
    /// 图片的说明。
    /// </summary>
    public string? ImageDescription { get; init; }
}

/// <summary>
/// 显示或收起游戏画面窗口。
/// </summary>
internal sealed class WindowRequest
{
    /// <summary>
    /// 是否显示。
    /// </summary>
    public bool IsVisible { get; init; }
}

/// <summary>
/// 桌面分身里按快捷键切换了一项设置，由主程序保存。
/// </summary>
internal sealed class HotkeyRequest
{
    /// <summary>
    /// 快捷键设置的属性名，与 <c>HotKeyConfig</c> 中的一致。
    /// </summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>
    /// 切换后的值。
    /// </summary>
    public bool IsEnabled { get; init; }
}

/// <summary>
/// 相对鼠标转发订阅操作的响应状态。
/// </summary>
internal sealed class RelativeMouseState
{
    /// <summary>
    /// 是否正在接收。
    /// </summary>
    public bool IsSubscribed { get; init; }
}
