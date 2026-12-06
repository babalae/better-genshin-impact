using System.Net;
using System.Security.Cryptography;
using System.Text;
using BetterGenshinImpact.Core.Plugins.Hosting;
using BetterGenshinImpact.Core.Plugins.Store;
using BetterGenshinImpact.Infrastructure.Network.Download;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.CoreTests.PluginTests;

/// <summary>
/// 插件商店（Docs/design/plugin-store.md）：索引解析与过滤、NuGet 下载地址、多来源下载回退、离线缓存、版本比较。
/// 网络请求全部由测试内的处理器应答，不访问真实网络。
/// </summary>
public sealed class PluginStoreTests : IDisposable
{
    /// <summary>
    /// 测试用的索引地址，相对地址以它为基准。
    /// </summary>
    private static readonly Uri IndexUrl = new("https://store.example.com/bgi/store.json");

    /// <summary>
    /// 本测试独占的临时目录。
    /// </summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bettergi-plugin-store-test-" + Guid.NewGuid().ToString("N"));

    /// <summary>
    /// 创建临时目录。
    /// </summary>
    public PluginStoreTests() => Directory.CreateDirectory(_root);

    /// <summary>
    /// 相对地址以索引地址为基准换成绝对地址；主页只接受绝对地址；未知分类被去掉。
    /// </summary>
    [Fact]
    public void Parse_ResolvesRelativeUrls()
    {
        var index = PluginStoreIndexParser.Parse("""
            {
              "schema_version": 1,
              "name": "测试商店",
              "categories": [ { "id": "ocr", "name": "OCR" } ],
              "plugins": [ {
                "id": "paddle_ocr",
                "name": " Paddle OCR ",
                "categories": [ "ocr", "unknown" ],
                "homepage": "docs/readme.html",
                "icon": "images/icon.png",
                "cover": "/covers/paddle.png",
                "screenshots": [ "images/1.png", "javascript:alert(1)" ],
                "readme": "https://cdn.example.com/readme.md",
                "versions": [ {
                  "version": "1.0.0",
                  "sdk_version": "0.9.0",
                  "packages": [ { "url": "packages/paddle_ocr-1.0.0.zip", "mirrors": [ "https://mirror.example.com/p.zip" ], "size": 10, "sha256": "abc" } ]
                } ]
              } ]
            }
            """, IndexUrl);

        Assert.Equal("测试商店", index.Name);
        Assert.Equal(PluginStoreIndexParser.DefaultNuGetSource, index.NugetSource);
        var plugin = Assert.Single(index.Plugins);
        Assert.Equal("Paddle OCR", plugin.Name);
        Assert.Equal(["ocr"], plugin.Categories);
        Assert.Equal(string.Empty, plugin.Homepage);
        Assert.Equal("https://store.example.com/bgi/images/icon.png", plugin.Icon);
        Assert.Equal("https://store.example.com/covers/paddle.png", plugin.Cover);
        Assert.Equal(["https://store.example.com/bgi/images/1.png"], plugin.Screenshots);
        var package = Assert.Single(Assert.Single(plugin.Versions).Packages);
        Assert.Equal("https://store.example.com/bgi/packages/paddle_ocr-1.0.0.zip", package.Url);
        Assert.Equal(["https://mirror.example.com/p.zip"], package.Mirrors);
    }

    /// <summary>
    /// 预发布版、无效版本号、重复版本、没有可用来源的版本被忽略，其余按版本从高到低排列；
    /// 没有可用版本的插件、标识不合法或重复的插件被忽略。
    /// </summary>
    [Fact]
    public void Parse_FiltersVersionsAndPlugins()
    {
        var index = PluginStoreIndexParser.Parse("""
            {
              "schema_version": 1,
              "plugins": [
                { "id": "good", "name": "好", "versions": [
                  { "version": "1.2.0", "packages": [ { "url": "a.zip", "size": 1, "sha256": "x" } ] },
                  { "version": "2.0.0-beta.1", "packages": [ { "url": "b.zip", "size": 1, "sha256": "x" } ] },
                  { "version": "1.10.0", "packages": [ { "url": "c.zip", "size": 1, "sha512": "x" } ] },
                  { "version": "1.2", "packages": [ { "url": "d.zip", "size": 1, "sha256": "x" } ] },
                  { "version": "1.2.0", "packages": [ { "url": "e.zip", "size": 1, "sha256": "x" } ] },
                  { "version": "1.3.0", "packages": [
                    { "url": "f.zip", "size": 0, "sha256": "x" },
                    { "url": "g.zip", "size": 1 },
                    { "url": "h.zip", "nuget": { "id": "H" }, "size": 1, "sha256": "x" }
                  ] }
                ] },
                { "id": "good", "name": "重复", "versions": [ { "version": "1.0.0", "packages": [ { "url": "a.zip", "size": 1, "sha256": "x" } ] } ] },
                { "id": "Bad-Id", "name": "标识不合法", "versions": [ { "version": "1.0.0", "packages": [ { "url": "a.zip", "size": 1, "sha256": "x" } ] } ] },
                { "id": "beta_only", "name": "只有预发布", "versions": [ { "version": "1.0.0-rc.1", "packages": [ { "url": "a.zip", "size": 1, "sha256": "x" } ] } ] },
                { "id": "no_name", "versions": [ { "version": "1.0.0", "packages": [ { "url": "a.zip", "size": 1, "sha256": "x" } ] } ] }
              ]
            }
            """, IndexUrl);

        var plugin = Assert.Single(index.Plugins);
        Assert.Equal("好", plugin.Name);
        Assert.Equal(["1.10.0", "1.2.0"], plugin.Versions.Select(v => v.Version));
        Assert.Equal("https://store.example.com/bgi/a.zip", plugin.Versions[1].Packages.Single().Url);
    }

    /// <summary>
    /// NuGet 来源：未指定服务索引时使用索引的 nuget_source，再没有时使用 nuget.org。
    /// </summary>
    [Fact]
    public void Parse_UsesNuGetSourceDefaults()
    {
        var index = PluginStoreIndexParser.Parse("""
            {
              "schema_version": 1,
              "nuget_source": "nuget/index.json",
              "plugins": [ { "id": "ocr", "name": "OCR", "versions": [ { "version": "1.0.0", "packages": [
                { "nuget": { "id": " BetterGI.Plugin.Ocr " }, "size": 5, "sha512": "x" },
                { "nuget": { "id": "BetterGI.Plugin.Ocr", "source": "https://api.nuget.org/v3/index.json" }, "size": 5, "sha512": "x" }
              ] } ] } ]
            }
            """, IndexUrl);

        var packages = index.Plugins.Single().Versions.Single().Packages;
        Assert.Equal("https://store.example.com/bgi/nuget/index.json", index.NugetSource);
        Assert.Equal("BetterGI.Plugin.Ocr", packages[0].Nuget!.Id);
        Assert.Equal(index.NugetSource, packages[0].Nuget!.Source);
        Assert.Equal("https://api.nuget.org/v3/index.json", packages[1].Nuget!.Source);
    }

    /// <summary>
    /// 格式版本更高的索引提示更新 BetterGI；缺少格式版本或 JSON 无效时报错。
    /// </summary>
    [Theory]
    [InlineData("""{ "schema_version": 2, "plugins": [] }""", "更新版本的 BetterGI")]
    [InlineData("""{ "plugins": [] }""", "schema_version")]
    [InlineData("""{ "schema_version": 1, """, "格式错误")]
    public void Parse_RejectsUnsupportedIndex(string json, string expected)
    {
        var e = Assert.Throws<PluginStoreException>(() => PluginStoreIndexParser.Parse(json, IndexUrl));
        Assert.Contains(expected, e.Message);
    }

    /// <summary>
    /// nupkg 地址：包标识和版本小写，版本去掉构建元数据，基址缺少结尾斜杠时补上。
    /// </summary>
    [Theory]
    [InlineData("https://api.nuget.org/v3-flatcontainer/", "BetterGI.Plugin.Ocr", "1.2.0",
        "https://api.nuget.org/v3-flatcontainer/bettergi.plugin.ocr/1.2.0/bettergi.plugin.ocr.1.2.0.nupkg")]
    [InlineData("https://nuget.example.com/flat", "Foo", "2.0.0+abc",
        "https://nuget.example.com/flat/foo/2.0.0/foo.2.0.0.nupkg")]
    public void BuildPackageUrl_FollowsPackageBaseAddressRules(string baseAddress, string id, string version, string expected)
        => Assert.Equal(expected, NuGetPackageResolver.BuildPackageUrl(new Uri(baseAddress), id, version).AbsoluteUri);

    /// <summary>
    /// 从服务索引中取 PackageBaseAddress/3.0.0；同一服务索引只请求一次。
    /// </summary>
    [Fact]
    public async Task Resolve_ReadsServiceIndexOnce()
    {
        var requests = 0;
        using var client = new HttpClient(new Handler(request =>
        {
            requests++;
            Assert.Equal("https://nuget.example.com/v3/index.json", request.RequestUri!.AbsoluteUri);
            return Json("""
                { "version": "3.0.0", "resources": [
                  { "@id": "https://nuget.example.com/search", "@type": "SearchQueryService" },
                  { "@id": "https://nuget.example.com/flat/", "@type": "PackageBaseAddress/3.0.0" }
                ] }
                """);
        }));
        var resolver = new NuGetPackageResolver(client);

        var first = await resolver.ResolveAsync("https://nuget.example.com/v3/index.json", "A", "1.0.0", CancellationToken.None);
        var second = await resolver.ResolveAsync("https://nuget.example.com/v3/index.json", "B", "2.0.0", CancellationToken.None);

        Assert.Equal("https://nuget.example.com/flat/a/1.0.0/a.1.0.0.nupkg", first.AbsoluteUri);
        Assert.Equal("https://nuget.example.com/flat/b/2.0.0/b.2.0.0.nupkg", second.AbsoluteUri);
        Assert.Equal(1, requests);
    }

    /// <summary>
    /// 第一个来源下载失败时换下一个来源；NuGet 来源先解析服务索引，下载内容按哈希校验。
    /// </summary>
    [Fact]
    public async Task Download_FallsBackToNextSource()
    {
        var data = Encoding.UTF8.GetBytes("plugin package");
        var sha512 = Convert.ToHexString(SHA512.HashData(data));
        var requested = new List<string>();
        using var client = new HttpClient(new Handler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            requested.Add(url);
            return url switch
            {
                "https://broken.example.com/p.zip" => new HttpResponseMessage(HttpStatusCode.NotFound),
                "https://nuget.example.com/v3/index.json" => Json("""
                    { "resources": [ { "@id": "https://nuget.example.com/flat/", "@type": "PackageBaseAddress/3.0.0" } ] }
                    """),
                "https://nuget.example.com/flat/bettergi.plugin.demo/1.0.0/bettergi.plugin.demo.1.0.0.nupkg"
                    => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) },
                _ => throw new InvalidOperationException($"意外的请求：{url}"),
            };
        }));
        var downloader = new PluginPackageDownloader(new DownloadService(client, Path.Combine(_root, "Downloads")),
            new NuGetPackageResolver(client), NullLogger.Instance);
        var plugin = new StorePlugin { Id = "demo", Name = "示例" };
        var version = new StorePluginVersion
        {
            Version = "1.0.0",
            Packages =
            [
                new StorePackageSource { Url = "https://broken.example.com/p.zip", Size = data.Length, Sha512 = sha512 },
                new StorePackageSource
                {
                    Nuget = new StoreNuGetPackage { Id = "BetterGI.Plugin.Demo", Source = "https://nuget.example.com/v3/index.json" },
                    Size = data.Length,
                    Sha512 = sha512,
                },
            ],
        };

        var result = await downloader.DownloadAsync(plugin, version, null, CancellationToken.None);

        Assert.Same(version.Packages[1], result.Source);
        Assert.Equal(data, await File.ReadAllBytesAsync(result.FilePath));
        Assert.EndsWith(".nupkg", result.FilePath);
        Assert.Equal("https://broken.example.com/p.zip", requested[0]);
    }

    /// <summary>
    /// 所有来源都失败时，错误信息列出每个来源的原因。
    /// </summary>
    [Fact]
    public async Task Download_ReportsAllSourceErrors()
    {
        using var client = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var downloader = new PluginPackageDownloader(new DownloadService(client, Path.Combine(_root, "Downloads")),
            new NuGetPackageResolver(client), NullLogger.Instance);
        var version = new StorePluginVersion
        {
            Version = "1.0.0",
            Packages =
            [
                new StorePackageSource { Url = "https://a.example.com/p.zip", Size = 1, Sha256 = "00" },
                new StorePackageSource { Url = "https://b.example.com/p.zip", Size = 1, Sha256 = "00" },
            ],
        };

        var e = await Assert.ThrowsAsync<PluginStoreException>(() =>
            downloader.DownloadAsync(new StorePlugin { Id = "demo", Name = "示例" }, version, null, CancellationToken.None));

        Assert.Contains("a.example.com", e.Message);
        Assert.Contains("b.example.com", e.Message);
    }

    /// <summary>
    /// 拉取成功时保存离线缓存；之后拉取失败时返回缓存并标记离线和错误原因。
    /// </summary>
    [Fact]
    public async Task Load_FallsBackToOfflineCache()
    {
        var online = true;
        using var client = new HttpClient(new Handler(_ => online
            ? Json("""{ "schema_version": 1, "plugins": [ { "id": "demo", "name": "示例", "versions": [ { "version": "1.0.0", "packages": [ { "url": "a.zip", "size": 1, "sha256": "x" } ] } ] } ] }""")
            : new HttpResponseMessage(HttpStatusCode.BadGateway)));
        var store = new PluginStoreClient(client, Path.Combine(_root, "Cache"), NullLogger.Instance);
        var source = new PluginStoreSource("custom_test", "测试", IndexUrl, false);

        var fresh = await store.LoadAsync(source, CancellationToken.None);
        Assert.False(fresh.IsOffline);
        Assert.Null(fresh.Error);

        online = false;
        var cached = await store.LoadAsync(source, CancellationToken.None);
        Assert.True(cached.IsOffline);
        Assert.NotNull(cached.Error);
        Assert.Equal("demo", Assert.Single(cached.Index.Plugins).Id);

        store.DeleteCache(source);
        await Assert.ThrowsAsync<PluginStoreException>(() => store.LoadAsync(source, CancellationToken.None));
    }

    /// <summary>
    /// 只有 https 或本机 http 地址可以作为商店源。
    /// </summary>
    [Theory]
    [InlineData("https://example.com/store.json", true)]
    [InlineData("http://localhost:8080/store.json", true)]
    [InlineData("http://127.0.0.1/store.json", true)]
    [InlineData("http://example.com/store.json", false)]
    [InlineData("file:///C:/store.json", false)]
    public void IsAllowedUrl_RequiresHttps(string url, bool expected)
        => Assert.Equal(expected, PluginStoreSource.IsAllowedUrl(new Uri(url)));

    /// <summary>
    /// 版本比较按 Semver 优先级，无效版本号不算更新。
    /// </summary>
    [Theory]
    [InlineData("1.10.0", "1.9.0", true)]
    [InlineData("1.0.0", "1.0.0", false)]
    [InlineData("1.0.0", "1.0.0-beta", true)]
    [InlineData("1.0", "0.9.0", false)]
    public void IsNewer_ComparesSemver(string a, string b, bool expected)
        => Assert.Equal(expected, PluginStoreService.IsNewer(a, b));

    /// <summary>
    /// 宿主版本检查：低于 sdk_version 或高于 max_host_version 时给出原因。
    /// </summary>
    [Theory]
    [InlineData("1.0.0", "", "1.2.0", false)]
    [InlineData("1.3.0", "", "1.2.0", true)]
    [InlineData("1.0.0", "1.1.0", "1.2.0", true)]
    [InlineData("1.0.0", "1.2.0", "1.2.0", false)]
    public void CheckHostVersion_UsesSdkAndMaxVersion(string sdk, string max, string host, bool incompatible)
        => Assert.Equal(incompatible, PluginCompatibility.CheckHostVersion(sdk, max, host) is not null);

    /// <summary>
    /// 删除临时目录。
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    /// <summary>
    /// 返回 JSON 内容的应答。
    /// </summary>
    private static HttpResponseMessage Json(string json)
        => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>
    /// 按委托应答请求的处理器。
    /// </summary>
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(respond(request));
    }
}
