using System;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 无法识别大地图中心或视野范围时抛出的异常。
/// </summary>
public class MapPositionNotRecognizedException : Exception
{
    public MapPositionNotRecognizedException(string message) : base(message)
    {
    }

    public MapPositionNotRecognizedException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// 传送加载过渡页观察超时或检测到复苏弹窗时抛出的可重试异常。
/// </summary>
public class TeleportLoadingTimeoutException : Exception
{
    public TeleportLoadingTimeoutException(string message) : base(message)
    {
    }

    public TeleportLoadingTimeoutException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
