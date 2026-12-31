using System.Reflection;
using System.Windows.Media;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Script.Repositories;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.ViewModel.Windows.Pulonia;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>添加 JS 脚本窗口：脚本封面的读取与回退，以及仓库索引中的版本与作者。</summary>
[Collection("GlobalConfig")]
public sealed class PuloniaJavaScriptGalleryTests : IDisposable
{
    /// <summary>本测试独占的临时目录。</summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>测试前的全局配置，结束时还原；仓库选择器读取全局配置中的官方渠道。</summary>
    private readonly AllConfig? _previousConfig = ConfigService.Config;

    /// <summary>设置全局配置。</summary>
    public PuloniaJavaScriptGalleryTests() => SetGlobalConfig(new AllConfig());

    /// <summary>仓库索引提供版本与作者；没有 authors 时使用 author，两者都没有时为空。</summary>
    [Fact]
    public async Task Index_ReadsVersionAndAuthors()
    {
        var directory = Path.Combine(_root, "repos", "source");
        Directory.CreateDirectory(Path.Combine(directory, "repo"));
        await File.WriteAllTextAsync(Path.Combine(directory, "repo.json"), """
            {"indexes":[{"name":"js","type":"directory","children":[
              {"name":"A","type":"directory","version":"1.2","author":"甲","authors":[{"name":"甲"},{"name":"乙","link":"x"},{"link":"y"}]},
              {"name":"B","type":"directory","version":"1","author":"丙"},
              {"name":"C","type":"directory","version":"1"}]}]}
            """);
        var store = new ScriptRepositoryStore(Path.Combine(_root, "resources"), Path.Combine(_root, "repos"));
        var registration = await store.RegisterAsync(directory);
        var index = await new PuloniaTaskResourceCatalog(store).GetIndexAsync(new PuloniaTaskDefinition { TaskType = "javascript" },
            repositoryId: registration.Id);

        var scripts = index.Resources.ToDictionary(resource => resource.DisplayName);
        Assert.Equal("1.2", scripts["A"].Version);
        Assert.Equal(["甲", "乙"], scripts["A"].Authors);
        Assert.Equal(["丙"], scripts["B"].Authors);
        Assert.Empty(scripts["C"].Authors);
        // 提取预览目录后仍保留展示信息
        Assert.Equal(["甲", "乙"], scripts["A"].WithFullPath("x").Authors);
        Assert.Equal("1.2", scripts["A"].WithFullPath("x").Version);
    }

    /// <summary>脚本目录下的 cover.png 会替换自动封面；没有图片或图片损坏时保留自动封面。</summary>
    [Fact]
    public async Task Cover_UsesCoverFileAndFallsBack()
    {
        var directory = Path.Combine(_root, "repos", "source");
        string[] names = ["Custom", "None", "Broken"];
        foreach (var name in names)
            Directory.CreateDirectory(Path.Combine(directory, "repo", "js", name));
        await File.WriteAllBytesAsync(Path.Combine(directory, "repo", "js", "Custom", "cover.png"), Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
        await File.WriteAllTextAsync(Path.Combine(directory, "repo", "js", "Broken", "cover.png"), "不是图片");
        await File.WriteAllTextAsync(Path.Combine(directory, "repo.json"),
            """{"indexes":[{"name":"js","type":"directory","children":["""
            + string.Join(',', names.Select(name => $$"""{"name":"{{name}}","type":"directory","version":"1"}""")) + "]}]}");
        var store = new ScriptRepositoryStore(Path.Combine(_root, "resources"), Path.Combine(_root, "repos"));
        var registration = await store.RegisterAsync(directory);

        // 只返回能够读取的文件，内容是否为图片由界面解码时判断
        var covers = await store.ReadCoversAsync(registration.Id, names.Select(name => "js/" + name).ToArray());
        Assert.Equal(["js/Broken", "js/Custom"], covers.Keys.Order(StringComparer.Ordinal));

        // 弹窗只读取当前选择的仓库
        await store.SelectRepositoryAsync("javascript", registration.Id);
        var dialog = new PuloniaJavaScriptTaskCreationDialogViewModel([new PuloniaTaskDefinition { TaskType = "javascript" }],
            new PuloniaTaskResourceCatalog(store));
        await dialog.InitializeAsync();
        var scripts = dialog.Scripts.ToDictionary(script => script.Name);
        Assert.Equal(names.Length, scripts.Count);
        for (var i = 0; i < 100 && scripts["Custom"].Cover is not ImageBrush; i++)
            await Task.Delay(50);
        Assert.True(Assert.IsType<ImageBrush>(scripts["Custom"].Cover).IsFrozen);
        Assert.All(["None", "Broken"], name => Assert.IsType<DrawingBrush>(scripts[name].Cover));
        dialog.Close();
    }

    /// <summary>替换全局配置；属性的写入方法不公开，只能通过反射设置。</summary>
    private static void SetGlobalConfig(AllConfig? config)
        => typeof(ConfigService).GetProperty(nameof(ConfigService.Config), BindingFlags.Public | BindingFlags.Static)!.SetValue(null, config);

    /// <summary>删除临时目录并还原全局配置。</summary>
    public void Dispose()
    {
        SetGlobalConfig(_previousConfig);
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }
}
