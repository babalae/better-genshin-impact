using System;
using System.Diagnostics;
using System.Runtime.Loader;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Layer;
using OpenCvSharp;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>提瓦特 256 底图共用一个预训练的 FLANN 索引。</summary>
internal static class TeyvatFlannIndexCache
{
    private static readonly object StateLock = new();
    private static Index? _ready;
    private static Task? _warmUp;
    private static int _generation;
    private static bool _suspended;
    private static bool _unloaded;

    static TeyvatFlannIndexCache()
    {
        if (AssemblyLoadContext.GetLoadContext(typeof(TeyvatFlannIndexCache).Assembly) is { } context)
        {
            context.Unloading += _ => Clear(suspend: true, unload: true);
        }
    }

    internal static Task WarmUpAsync(SceneBaseMap? teyvat)
    {
        if (teyvat is null || GetReady(teyvat) is not null)
        {
            return Task.CompletedTask;
        }

        lock (StateLock)
        {
            if (_suspended || _unloaded || _ready is not null)
            {
                return Task.CompletedTask;
            }

            int generation = _generation;
            return _warmUp ??= Task.Run(() => Build(teyvat, generation));
        }
    }

    private static void Build(SceneBaseMap teyvat, int generation)
    {
        Mat? ownedDescriptors = null;
        FlannBasedMatcher? matcher = null;
        try
        {
            var layer = BigMapTeyvat256Layer.GetInstance(teyvat);
            var source = layer.TrainDescriptors;
            var points = layer.TrainKeyPoints;
            int rows = source.Rows;
            if (rows < 7 || rows != points.Length)
            {
                return;
            }

            ownedDescriptors = source.Clone();
            if (ownedDescriptors.Rows != rows)
            {
                return;
            }

            matcher = new FlannBasedMatcher();
            matcher.Add([ownedDescriptors]);
            matcher.Train();

            var index = new Index(source, rows, points, ownedDescriptors, matcher);
            var currentLayer = BigMapTeyvat256Layer.GetInstance(teyvat);
            lock (StateLock)
            {
                if (generation == _generation && index.Matches(currentLayer))
                {
                    _ready = index;
                    ownedDescriptors = null;
                    matcher = null;
                }
            }
        }
        catch (Exception ex) when (ex is not AccessViolationException and not OutOfMemoryException)
        {
            Debug.WriteLine($"[GeminiLocate] WarmFull train failed: {ex.Message}");
        }
        finally
        {
            matcher?.Dispose();
            ownedDescriptors?.Dispose();
            lock (StateLock)
            {
                _warmUp = null;
            }
        }
    }

    internal static bool IsReadyFor(SceneBaseMap teyvat) => GetReady(teyvat) is not null;

    private static Index? GetReady(SceneBaseMap teyvat)
    {
        Index? index;
        lock (StateLock)
        {
            index = _ready;
        }

        if (index is null || index.Matches(BigMapTeyvat256Layer.GetInstance(teyvat)))
        {
            return index;
        }

        Index? disposable = null;
        lock (StateLock)
        {
            if (ReferenceEquals(_ready, index))
            {
                disposable = RetireReady();
            }
        }

        disposable?.Dispose();
        return null;
    }

    internal static bool TryMatchKnn(SceneBaseMap teyvat, Mat query, out KeyPoint[] points, out DMatch[][] matches)
    {
        points = [];
        matches = [];
        var index = GetReady(teyvat);
        lock (StateLock)
        {
            if (index is null || !ReferenceEquals(index, _ready))
            {
                return false;
            }

            index.Queries++;
        }

        try
        {
            lock (index.QueryLock)
            {
                matches = index.Matcher.KnnMatch(query, k: 2);
            }

            points = index.Points;
            return true;
        }
        catch (OpenCVException ex)
        {
            Debug.WriteLine($"[GeminiLocate] WarmFull query failed: {ex.Message}");
            return false;
        }
        finally
        {
            bool dispose;
            lock (StateLock)
            {
                dispose = --index.Queries == 0 && !ReferenceEquals(_ready, index);
            }

            if (dispose)
            {
                index.Dispose();
            }
        }
    }

    internal static void Resume()
    {
        lock (StateLock)
        {
            _suspended = false;
        }
    }

    internal static void Suspend() => Clear(suspend: true);

    internal static void ResetForTesting() => Clear(suspend: false);

    private static void Clear(bool suspend, bool unload = false)
    {
        Index? disposable;
        lock (StateLock)
        {
            _suspended = suspend;
            _unloaded |= unload;
            _generation++;
            disposable = RetireReady();
        }

        disposable?.Dispose();
    }

    // StateLock 已持有。正在查询的索引由最后一个查询释放。
    private static Index? RetireReady()
    {
        var index = _ready;
        _ready = null;
        return index is { Queries: 0 } ? index : null;
    }

    private sealed class Index(Mat source, int rows, KeyPoint[] points, Mat ownedDescriptors, FlannBasedMatcher matcher) : IDisposable
    {
        internal readonly object QueryLock = new();
        internal readonly FlannBasedMatcher Matcher = matcher;
        internal readonly KeyPoint[] Points = points;
        internal readonly Mat Descriptors = ownedDescriptors;
        internal int Queries;

        internal bool Matches(BigMapTeyvat256Layer layer)
        {
            if (!ReferenceEquals(source, layer.TrainDescriptors) || Points.Length != layer.TrainKeyPoints.Length)
            {
                return false;
            }

            // 底图释放原 Mat 后，仍可用已训练的独立副本。
            try
            {
                return source.IsDisposed || source.Rows == rows;
            }
            catch (ObjectDisposedException)
            {
                return true;
            }
        }

        public void Dispose()
        {
            Matcher.Dispose();
            Descriptors.Dispose();
        }
    }
}
