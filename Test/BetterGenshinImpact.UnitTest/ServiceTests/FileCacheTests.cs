using BetterGenshinImpact.Infrastructure.Cache;
using BetterGenshinImpact.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.UnitTest.ServiceTests;

/// <summary>验证文件缓存通过多个单例注册解析后的释放行为。</summary>
public sealed class FileCacheTests
{
    /// <summary>容器重复释放同一个缓存时仍应继续释放先创建的服务。</summary>
    [Fact]
    public void Dispose_MultipleSingletonRegistrations_ContinuesDisposingServices()
    {
        var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"FileCacheTests-{Guid.NewGuid():N}"));
        try
        {
            using var provider = new ServiceCollection()
                .AddSingleton(_ => new CancellationTokenSource())
                .AddSingleton(TimeProvider.System)
                .AddLogging()
                .AddSingleton(sp => new FileCache(root.FullName, sp.GetRequiredService<TimeProvider>(),
                    sp.GetRequiredService<ILogger<FileCache>>()))
                .AddSingleton<IFileCache>(sp => sp.GetRequiredService<FileCache>())
                .AddSingleton<IStorageAreaProvider>(sp => sp.GetRequiredService<FileCache>())
                .BuildServiceProvider();

            // 容器按创建顺序的反序释放，先解析的服务会在缓存之后释放。
            var earlierService = provider.GetRequiredService<CancellationTokenSource>();
            var cache = provider.GetRequiredService<FileCache>();
            Assert.Same(cache, provider.GetRequiredService<IFileCache>());
            Assert.Same(cache, provider.GetRequiredService<IStorageAreaProvider>());

            Assert.Null(Record.Exception(provider.Dispose));
            Assert.Throws<ObjectDisposedException>(() => earlierService.Token);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
