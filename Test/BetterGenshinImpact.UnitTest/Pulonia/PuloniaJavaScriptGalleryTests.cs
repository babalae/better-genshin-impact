using System.Reflection;
using System.Windows;
using System.Windows.Media;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Script.Repositories;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.ViewModel.Windows.Pulonia;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>添加 JS 脚本窗口：用途分类、卡片信息、自动封面，以及仓库索引中的版本与作者。</summary>
[Collection("GlobalConfig")]
public sealed class PuloniaJavaScriptGalleryTests : IDisposable
{
    /// <summary>本测试独占的临时目录。</summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>测试前的全局配置，结束时还原；仓库选择器读取全局配置中的官方渠道。</summary>
    private readonly AllConfig? _previousConfig = ConfigService.Config;

    /// <summary>设置全局配置。</summary>
    public PuloniaJavaScriptGalleryTests() => SetGlobalConfig(new AllConfig());

    /// <summary>建立一项脚本资源。</summary>
    private static PuloniaTaskResourceDescriptor Script(string directory, string description, string[]? tags = null,
        string version = "", params string[] authors) =>
        new(directory, "official/" + directory, string.Empty, "官方仓库 / " + directory, true, false, 0, new DateTime(2026, 9, 18), 0)
        {
            Description = description, Tags = tags ?? [], Version = version, Authors = authors
        };

    /// <summary>名称优先于标签；先匹配具体用途，再匹配宽泛用途；大小写不影响结果。</summary>
    [Theory]
    [InlineData("AAA狗粮批发", "", JsScriptCategory.Artifact, JsScriptIcon.Gem)]
    [InlineData("圣遗物评分", "", JsScriptCategory.Artifact, JsScriptIcon.Star)]
    [InlineData("锄地一条龙", "", JsScriptCategory.Combat, JsScriptIcon.Sword)]
    [InlineData("自动秘境", "", JsScriptCategory.Combat, JsScriptIcon.Gate)]
    [InlineData("钓鱼", "", JsScriptCategory.Gathering, JsScriptIcon.Fish)]
    [InlineData("全自动周一", "料理", JsScriptCategory.Daily, JsScriptIcon.Calendar)]
    [InlineData("未知脚本", "战斗", JsScriptCategory.Combat, JsScriptIcon.Sword)]
    [InlineData("周本boss", "", JsScriptCategory.Combat, JsScriptIcon.Sword)]
    [InlineData("完全无关的名字", "", JsScriptCategory.Other, JsScriptIcon.Code)]
    public void Classify_PrefersNameThenTags(string name, string tag, JsScriptCategory category, JsScriptIcon icon)
        => Assert.Equal((category, icon), JsScriptClassifier.Classify(name, tag.Length == 0 ? [] : [tag]));

    /// <summary>卡片显示索引中的中文名和第一行简介，隐藏版本要求标签，能按名称、简介、作者、标签和目录名搜索。</summary>
    [Fact]
    public void Card_ParsesIndexFieldsAndSearchesAllText()
    {
        var card = new PuloniaJavaScriptCardViewModel(Script("AAA-Artifacts-Bulk-Supply", "AAA狗粮批发~|~花最少的时间拿最多的狗粮\n第二行",
            ["bgi≥0.61.0", "圣遗物"], "2.6.2", "mno", "汐"));

        Assert.Equal("AAA狗粮批发", card.Name);
        Assert.Equal("花最少的时间拿最多的狗粮", card.Summary);
        Assert.Equal(["圣遗物"], card.Tags);
        Assert.Equal("mno、汐", card.AuthorText);
        Assert.Equal("版本 2.6.2，2026-09-18 更新", card.VersionText);
        Assert.All(["", "狗粮", "第二行", "MNO", "汐", "圣遗物", "bulk-supply"], keyword => Assert.True(card.Matches(keyword), keyword));
        Assert.False(card.Matches("钓鱼"));
    }

    /// <summary>缺少名称、简介、版本或作者时仍可显示；作者过多时只列前三位。</summary>
    [Fact]
    public void Card_HandlesMissingFieldsAndManyAuthors()
    {
        var empty = new PuloniaJavaScriptCardViewModel(Script("Local", ""));
        Assert.Equal("Local", empty.Name);
        Assert.Equal("作者没有填写简介", empty.Summary);
        Assert.Equal("2026-09-18 更新", empty.VersionText);
        Assert.False(empty.HasAuthors);
        Assert.False(empty.HasTags);

        var many = new PuloniaJavaScriptCardViewModel(Script("Many", "多人~|~", null, "1", "甲", "乙", "丙", "丁"));
        Assert.Equal("甲、乙、丙 等 4 人", many.AuthorText);
        Assert.Equal("甲、乙、丙、丁", many.AllAuthorText);
    }

    /// <summary>每个分类与图标都能生成封面，路径数据有效；同一脚本得到相同封面。</summary>
    [Fact]
    public void Cover_IsValidForEveryCategoryAndIcon()
    {
        foreach (var category in Enum.GetValues<JsScriptCategory>())
        {
            Assert.IsType<SolidColorBrush>(JsScriptCover.GetAccent(category));
            foreach (var icon in Enum.GetValues<JsScriptIcon>())
            {
                var brush = Assert.IsType<DrawingBrush>(JsScriptCover.Get(category, icon, "Script"));
                Assert.True(brush.IsFrozen);
                Assert.Equal(new Rect(0, 0, 320, 122), brush.Drawing.Bounds);
                Assert.Same(brush, JsScriptCover.Get(category, icon, "Script"));
            }
        }
    }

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

    /// <summary>清单声明的封面会替换自动封面；没有声明、越出项目、文件缺失或图片损坏时保留自动封面。</summary>
    [Fact]
    public async Task Cover_UsesManifestImageAndFallsBack()
    {
        var directory = Path.Combine(_root, "repos", "source");
        var manifests = new Dictionary<string, string>
        {
            ["Custom"] = ""","cover":"assets/cover.png" """, ["None"] = "", ["Outside"] = ""","cover":"../Custom/assets/cover.png" """,
            ["Missing"] = ""","cover":"missing.png" """, ["Broken"] = ""","cover":"manifest.json" """
        };
        foreach (var (name, cover) in manifests)
        {
            Directory.CreateDirectory(Path.Combine(directory, "repo", "js", name));
            await File.WriteAllTextAsync(Path.Combine(directory, "repo", "js", name, "manifest.json"),
                $$"""{"name":"{{name}}","version":"1","main":"main.js"{{cover}}}""");
        }
        Directory.CreateDirectory(Path.Combine(directory, "repo", "js", "Custom", "assets"));
        await File.WriteAllBytesAsync(Path.Combine(directory, "repo", "js", "Custom", "assets", "cover.png"), Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
        await File.WriteAllTextAsync(Path.Combine(directory, "repo.json"),
            """{"indexes":[{"name":"js","type":"directory","children":["""
            + string.Join(',', manifests.Keys.Select(name => $$"""{"name":"{{name}}","type":"directory","version":"1"}""")) + "]}]}");
        var store = new ScriptRepositoryStore(Path.Combine(_root, "resources"), Path.Combine(_root, "repos"));
        var registration = await store.RegisterAsync(directory);

        // 只返回能够读取的文件，内容是否为图片由界面解码时判断
        var covers = await store.ReadCoversAsync(registration.Id, manifests.Keys.Select(name => "js/" + name).ToArray());
        Assert.Equal(["js/Broken", "js/Custom"], covers.Keys.Order(StringComparer.Ordinal));

        // 弹窗只读取当前选择的仓库
        await store.SelectRepositoryAsync("javascript", registration.Id);
        var dialog = new PuloniaJavaScriptTaskCreationDialogViewModel([new PuloniaTaskDefinition { TaskType = "javascript" }],
            new PuloniaTaskResourceCatalog(store));
        await dialog.InitializeAsync();
        var scripts = dialog.Scripts.ToDictionary(script => script.Name);
        Assert.Equal(manifests.Count, scripts.Count);
        for (var i = 0; i < 100 && scripts["Custom"].Cover is not ImageBrush; i++)
            await Task.Delay(50);
        Assert.True(Assert.IsType<ImageBrush>(scripts["Custom"].Cover).IsFrozen);
        Assert.All(["None", "Outside", "Missing", "Broken"], name => Assert.IsType<DrawingBrush>(scripts[name].Cover));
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
