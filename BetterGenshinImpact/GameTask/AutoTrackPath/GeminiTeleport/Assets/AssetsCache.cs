using BetterGenshinImpact.GameTask.Model.Area;
using OpenCvSharp;
using System;
using System.Collections.Concurrent;
using System.Threading;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 捕获区尺寸，附带 1080p 换算比例（主程序同名类型是 internal，插件内独立维护）。
/// </summary>
internal readonly record struct CaptureSize
{
    public int Width { get; }
    public int Height { get; }

    /// <summary>相对 1920 宽的缩放比例，最大为 1（只缩不放）。</summary>
    public double AssetScale => Math.Min(Width / 1920d, 1d);

    public Rect CaptureRect => new(0, 0, Width, Height);

    public CaptureSize(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        Width = width;
        Height = height;
    }

    public static CaptureSize From(Region region)
    {
        ArgumentNullException.ThrowIfNull(region);
        return new CaptureSize(region.Width, region.Height);
    }
}

/// <summary>
/// 按键缓存的资产表（创建失败时不缓存异常状态）。
/// </summary>
internal sealed class AssetsCache<TKey, TAssets>
    where TKey : notnull
    where TAssets : class
{
    private readonly ConcurrentDictionary<TKey, Lazy<TAssets>> _cache = new();
    private readonly Func<TKey, TAssets> _factory;

    public AssetsCache(Func<TKey, TAssets> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    public TAssets Get(TKey key)
    {
        var lazy = _cache.GetOrAdd(
            key,
            cacheKey => new Lazy<TAssets>(
                () => _factory(cacheKey),
                LazyThreadSafetyMode.ExecutionAndPublication));

        try
        {
            return lazy.Value;
        }
        catch
        {
            if (_cache.TryGetValue(key, out var cachedLazy) && ReferenceEquals(cachedLazy, lazy))
            {
                _cache.TryRemove(key, out _);
            }

            throw;
        }
    }
}
