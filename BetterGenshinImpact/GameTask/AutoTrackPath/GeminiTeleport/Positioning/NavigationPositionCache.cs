using BetterGenshinImpact.GameTask.AutoPathing;
using BetterGenshinImpact.Helpers.Extensions;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using OpenCvSharp;
using System;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 订阅宿主 <c>NavigationInstance</c> 广播的 <c>SendCurrentPosition</c>，供 L1 和 L2 局部定位使用。
/// </summary>
internal static class NavigationPositionCache
{
    private static readonly object NavLock = new();
    private static readonly object MessengerRecipient = new();

    private static Point2f _navImagePos;
    private static string? _navMapName;
    private static DateTime _navTimestampUtc = DateTime.MinValue;
    private static WeakReference<object>? _lastRuntime;

    static NavigationPositionCache()
    {
        WeakReferenceMessenger.Default.Register<PropertyChangedMessage<object>>(MessengerRecipient, static (_, msg) =>
        {
            if (msg is NavigationPositionMessage { NewValue: Point2f p } position
                && !string.IsNullOrWhiteSpace(position.MapName)
                && !p.IsEmpty()
                && float.IsFinite(p.X)
                && float.IsFinite(p.Y)
                && p.X > 0
                && p.Y > 0)
            {
                lock (NavLock)
                {
                    // 定位可能并发完成，迟到的旧帧不能覆盖新地图的先验。
                    if (position.CapturedAt < _navTimestampUtc)
                    {
                        return;
                    }

                    _navImagePos = p;
                    _navMapName = position.MapName;
                    _navTimestampUtc = position.CapturedAt;
                }
            }
        });
    }

    public static void Invalidate()
    {
        lock (NavLock)
        {
            _navImagePos = default;
            _navMapName = null;
            _navTimestampUtc = DateTime.MinValue;
        }
    }

    public static bool InvalidateIfRuntimeChanged(object? runtimeToken)
    {
        if (runtimeToken is null)
        {
            return false;
        }

        lock (NavLock)
        {
            if (_lastRuntime is null)
            {
                _lastRuntime = new WeakReference<object>(runtimeToken);
                return false;
            }

            if (_lastRuntime.TryGetTarget(out var lastRuntime) && ReferenceEquals(lastRuntime, runtimeToken))
            {
                return false;
            }

            _navImagePos = default;
            _navMapName = null;
            _navTimestampUtc = DateTime.MinValue;
            _lastRuntime.SetTarget(runtimeToken);
            return true;
        }
    }

    /// <summary>
    /// 读取新鲜的导航小地图图像坐标先验（来自 <c>NavigationInstance</c> 广播）。
    /// </summary>
    public static bool TryGetNavImagePrior(string mapName, double maxAgeMs, out Point2f imagePos, out double ageMs)
    {
        lock (NavLock)
        {
            if (string.Equals(mapName, _navMapName, StringComparison.Ordinal)
                && _navTimestampUtc != DateTime.MinValue && _navImagePos.X > 0 && _navImagePos.Y > 0)
            {
                ageMs = (DateTime.UtcNow - _navTimestampUtc).TotalMilliseconds;
                if (ageMs >= 0 && ageMs <= maxAgeMs)
                {
                    imagePos = _navImagePos;
                    return true;
                }
            }
        }

        imagePos = default;
        ageMs = double.PositiveInfinity;
        return false;
    }
}
