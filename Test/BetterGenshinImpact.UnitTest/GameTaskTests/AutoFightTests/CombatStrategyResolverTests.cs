using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFight.Factory;
using BetterGenshinImpact.GameTask.AutoFight.Script;
using BetterGenshinImpact.GameTask.AutoFight.Strategy;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.ViewModel.Controls.CombatStrategy;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoFightTests;

/// <summary>验证所有引用写法、规范值、越界处理、内容识别与路由。</summary>
[Collection("CombatStrategyFiles")]
public sealed class CombatStrategyResolverTests : IDisposable
{
    /// <summary>本测试独占的策略文件。</summary>
    private readonly StrategyTestFiles _files = new();

    /// <summary>同名优先 JSON，显式扩展名仍能唯一选择文本。</summary>
    [Fact]
    public void Parse_SameName_PreservesExplicitTextAndJsonPriority()
    {
        var txt = _files.Fight("深渊\\队伍.txt");
        var json = _files.Fight("深渊\\队伍.json", "{}");
        var name = Path.Combine(_files.Prefix, "深渊", "队伍");
        AssertReference(name, CombatStrategyKind.Json, json, name);
        AssertReference(name + ".json", CombatStrategyKind.Json, json, name);
        AssertReference(name + ".txt", CombatStrategyKind.Txt, txt, name + ".txt");
        AssertReference(txt, CombatStrategyKind.Txt, txt, name + ".txt");
    }

    /// <summary>支持单独的文本、JSON、固定项、范围和录制引用。</summary>
    [Fact]
    public void Parse_AllReferenceForms_AreCanonicalAndIdempotent()
    {
        var txt = _files.Fight("仅文本.txt");
        var json = _files.Fight("仅JSON.json", "{}");
        var macro = _files.Macro("AutoFight\\录制.json");
        AssertReference(Path.Combine(_files.Prefix, "仅文本"), CombatStrategyKind.Txt, txt);
        AssertReference(Path.Combine(_files.Prefix, "仅JSON"), CombatStrategyKind.Json, json);
        AssertReference(null, CombatStrategyKind.AutoSelect, Path.GetFullPath(Global.Absolute(@"User\AutoFight")), CombatStrategyResolver.AutoSelectName);
        AssertReference("根据队伍自动选择", CombatStrategyKind.AutoSelect, Path.GetFullPath(Global.Absolute(@"User\AutoFight")));
        AssertReference(AutoFightParam.ComboStrategyName, CombatStrategyKind.Combo, AutoFightParam.ComboStrategyName);
        AssertReference("auto:" + _files.Prefix, CombatStrategyKind.AutoSelect, Path.GetDirectoryName(txt)!);
        var key = "keymouse:" + Path.Combine(_files.Prefix, "AutoFight", "录制");
        AssertReference(key, CombatStrategyKind.KeyMouse, macro, key);
        AssertReference(key + ".json", CombatStrategyKind.KeyMouse, macro, key);
        AssertReference(macro, CombatStrategyKind.KeyMouse, macro, key);
        AssertReference(Path.GetDirectoryName(txt)!, CombatStrategyKind.AutoSelect, Path.GetDirectoryName(txt)!);
    }

    /// <summary>JSON 自动匹配保留独立引用，重复解析不会变成原有文本匹配。</summary>
    [Fact]
    public void Parse_AutoJsonScope_PreservesKindAcrossPathAndValue()
    {
        var json = _files.Fight("JSON子目录\\队伍.json", "{}");
        var reference = CombatStrategyResolver.AutoJsonScopePrefix + Path.Combine(_files.Prefix, "JSON子目录");
        var strategy = CombatStrategyResolver.Parse(reference);
        Assert.True(strategy.Exists);
        Assert.Equal(CombatStrategyKind.AutoSelectJson, strategy.Kind);
        Assert.Equal(strategy, CombatStrategyResolver.Parse(strategy.Path));
        Assert.Equal(strategy, CombatStrategyResolver.Parse(strategy.Value));
        Assert.Equal(Path.GetDirectoryName(json), CombatStrategyResolver.GetAutoJsonDirectory(reference));
        Assert.IsType<JsonCombatTaskFactory>(CombatTaskFactoryProvider.GetFactory(strategy.Kind));
        Assert.Equal((strategy.Path, "json"), AutoFightParam.ResolveStrategyPath(reference));
    }

    /// <summary>仅含 JSON 的目录也能作为 JSON 自动匹配范围，不影响文本范围。</summary>
    [Fact]
    public async Task Catalog_AutoJsonScopes_IncludeJsonOnlyDirectories()
    {
        _files.Fight("仅JSON\\队伍.json", "{}");
        var snapshot = await CombatStrategyCatalog.LoadAsync(CombatStrategyKind.AutoSelectJson, CancellationToken.None);
        var relative = Path.Combine(_files.Prefix, "仅JSON");
        var scope = Assert.Single(snapshot.AutoJsonMatchScopes, s => s.RelativePath == relative);
        Assert.Equal(1, scope.FileCount);
        Assert.Empty(snapshot.AutoMatchScopes);
    }

    /// <summary>从界面选择子目录到解析、路由和匹配，范围外的更优策略不参与。</summary>
    [Fact]
    public async Task Picker_AutoJsonScope_RoutesAndMatchesOnlyWithinSelectedDirectory()
    {
        _files.Fight("范围\\深层\\命中.json",
            "{\"info\":{\"name\":\"范围内\",\"preActions\":[\"A e\"]},\"actions\":[{\"character\":\"A\",\"action\":\"e\"}]}");
        _files.Fight("范围外\\更优.json",
            "{\"info\":{\"name\":\"范围外\"},\"actions\":[{\"character\":\"A\",\"action\":\"e\"},{\"character\":\"B\",\"action\":\"e\"}]}");
        var picker = new CombatStrategyPickerViewModel(
            () => throw new InvalidOperationException(), () => throw new InvalidOperationException());
        picker.SetCurrent(CombatStrategyResolver.AutoSelectName);
        var snapshot = await CombatStrategyCatalog.LoadAsync(CombatStrategyKind.AutoSelect | CombatStrategyKind.AutoSelectJson, CancellationToken.None);
        picker.ApplySnapshot(snapshot);
        var category = Assert.Single(picker.Categories.OfType<AutoMatchCategoryViewModel>(), c => c.Kind == CombatStrategyKind.AutoSelectJson);
        var scope = Assert.Single(category.Scopes, s => s.Node.RelativePath == Path.Combine(_files.Prefix, "范围"));
        string? value = null;
        picker.StrategySelected += selected => value = selected;

        category.SelectCommand.Execute(scope);

        Assert.Equal(CombatStrategyResolver.AutoJsonScopePrefix + Path.Combine(_files.Prefix, "范围"), value);
        var reference = CombatStrategyResolver.Resolve(value);
        Assert.Equal(CombatStrategyKind.AutoSelectJson, reference.Kind);
        Assert.IsType<JsonCombatTaskFactory>(CombatTaskFactoryProvider.GetFactory(reference.Kind));
        Assert.Equal((reference.Path, "json"), AutoFightParam.ResolveStrategyPath(value));
        Assert.True(JsonCombatStrategySelector.TrySelect(CombatStrategyResolver.GetAutoJsonDirectory(reference.Path),
            ["A", "B"], CancellationToken.None, NullLogger.Instance, out var strategy));
        Assert.Equal("范围内", strategy!.Info.Name);
        Assert.Equal(new[] { "A e" }, strategy.Info.PreActions);
    }

    /// <summary>JSON 自动匹配的提示展示可读名称和实际目录，而非重复的内部引用。</summary>
    [Fact]
    public void Picker_AutoJsonTooltip_ShowsNameAndDirectory()
    {
        var json = _files.Fight("JSON子目录\\队伍.json", "{}");
        var picker = new CombatStrategyPickerViewModel(
            () => throw new InvalidOperationException(), () => throw new InvalidOperationException());

        picker.SetCurrent(CombatStrategyResolver.AutoJsonScopePrefix + Path.Combine(_files.Prefix, "JSON子目录"));
        Assert.Equal($"按队伍匹配 · JSON · {_files.Prefix} / JSON子目录\n{Path.GetDirectoryName(json)}", picker.ToolTipText);

        picker.SetCurrent(CombatStrategyResolver.AutoJsonScopePrefix);
        Assert.Equal($"按队伍匹配 · JSON\n{Path.GetFullPath(Global.Absolute(@"User\AutoFight"))}", picker.ToolTipText);
    }

    /// <summary>切换语言时刷新 JSON 显示并保留原始策略引用和浏览范围。</summary>
    [Fact]
    public async Task Picker_AutoJsonLanguageChange_RefreshesDisplayWithoutChangingReference()
    {
        _files.Fight("JSON子目录\\队伍.json", "{}");
        var snapshot = await CombatStrategyCatalog.LoadAsync(CombatStrategyKind.AutoSelectJson, CancellationToken.None);
        var i18n = I18nService.Instance;
        var originalLanguage = i18n.CurrentLanguage;
        try
        {
            i18n.ChangeLanguage(I18nService.DefaultLanguage);
            var picker = new CombatStrategyPickerViewModel(
                () => throw new InvalidOperationException(), () => throw new InvalidOperationException());
            var reference = CombatStrategyResolver.AutoJsonScopePrefix + Path.Combine(_files.Prefix, "JSON子目录");
            picker.SetCurrent(reference);
            picker.ApplySnapshot(snapshot);
            var category = Assert.Single(picker.Categories.OfType<AutoMatchCategoryViewModel>(), c => c.Kind == CombatStrategyKind.AutoSelectJson);
            category.SelectedScope = category.Scopes[0];
            var selectedValue = category.SelectedScope.Value;
            var changed = new List<string?>();
            category.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            i18n.ChangeLanguage("en");

            Assert.Equal("Match party · JSON", category.Title);
            Assert.StartsWith("At the start of combat", category.Description);
            Assert.Equal("All JSON strategies", category.Scopes[0].Name);
            Assert.Equal(selectedValue, category.SelectedScope?.Value);
            Assert.StartsWith("Selected: JSON子目录 · ", Assert.Single(category.Scopes, scope => scope.IsCurrent).Title);
            var textCategory = Assert.Single(picker.Categories.OfType<AutoMatchCategoryViewModel>(), c => c.Kind == CombatStrategyKind.AutoSelect);
            Assert.Contains("text strategy", textCategory.Description);
            Assert.Equal(reference, picker.Current?.Value);
            Assert.Equal($"Match party · JSON · {_files.Prefix} / JSON子目录", picker.TriggerText);
            Assert.StartsWith(picker.TriggerText + "\n", picker.ToolTipText);
            Assert.Contains(nameof(category.Title), changed);
            Assert.Contains(nameof(category.Description), changed);
        }
        finally
        {
            i18n.ChangeLanguage(originalLanguage);
        }
    }

    /// <summary>内置语言包含 JSON 匹配功能新增的界面文案。</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("ru")]
    public void Picker_AutoJsonStrings_AreTranslatedInBuiltinLanguages(string language)
    {
        var i18n = I18nService.Instance;
        var originalLanguage = i18n.CurrentLanguage;
        try
        {
            i18n.ChangeLanguage(language);
            foreach (var key in new[]
            {
                "按队伍匹配 · JSON",
                "全部 JSON 策略",
                "已选：{0} · {1}",
                "开始战斗时识别当前队伍，从下方范围的 JSON 策略中选择匹配角色最多的一个。文本与键鼠录制不参与。",
                "开始战斗时识别当前队伍，从下方范围的文本策略中选择匹配角色最多的一个。JSON 与键鼠录制不参与。",
                "正在检查 JSON 策略…",
                "{0} 个 JSON 策略解析失败，匹配时会被跳过",
                "仅检查当前范围的前 200 个 JSON 策略。",
                "范围内暂无 JSON 策略，可从脚本仓库订阅。",
            })
                Assert.NotEqual(key, i18n.Translate(key));
            Assert.Contains("3", string.Format(i18n.Translate("{0} 个 JSON 策略解析失败，匹配时会被跳过"), 3));
            Assert.Contains("4", string.Format(i18n.Translate("已选：{0} · {1}"), "test", 4));
        }
        finally
        {
            i18n.ChangeLanguage(originalLanguage);
        }
    }

    /// <summary>外部 JSON 仅识别顶层 macroEvents，所属根目录的类型优先于内容。</summary>
    [Fact]
    public void Parse_AbsoluteJson_UsesRootAndTopLevelContent()
    {
        var macro = _files.External("macro.json", "{\"info\":{},\"macroEvents\":[]}");
        var nested = _files.External("nested.json", "{\"info\":{\"macroEvents\":[]}}");
        AssertReference(macro, CombatStrategyKind.KeyMouse, macro);
        AssertReference(nested, CombatStrategyKind.Json, nested);
        Assert.Equal(CombatStrategyKind.Json, CombatStrategyResolver.Parse(_files.Fight("伪装.json", "{\"macroEvents\":[]}")).Kind);
        Assert.Equal(CombatStrategyKind.KeyMouse, CombatStrategyResolver.Parse(_files.Macro("伪装.json", "{}")).Kind);
    }

    /// <summary>越界引用即使指向存在文件也必须拒绝，重复解析不能把它转为外部绝对路径。</summary>
    [Theory]
    [InlineData("auto:..\\AutoFight-other")]
    [InlineData("auto-json:..\\AutoFight-other")]
    [InlineData("keymouse:..\\..\\outside.json")]
    [InlineData("..\\KeyMouseScript\\outside.json")]
    [InlineData("无效\0路径")]
    public void Parse_InvalidOrEscapingReference_RemainsMissing(string value)
    {
        var parsed = CombatStrategyResolver.Parse(value);
        Assert.False(parsed.Exists);
        Assert.False(CombatStrategyResolver.Parse(parsed.Path).Exists);
        Assert.Throws<FileNotFoundException>(() => CombatStrategyResolver.Resolve(value));
    }

    /// <summary>对外保留的 JS 换算函数同步支持 JSON 名称与键鼠前缀。</summary>
    [Fact]
    public void ResolveStrategyPath_DelegatesToUnifiedResolver()
    {
        var json = _files.Fight("仅JSON.json", "{}");
        Assert.Equal((json, "json"), AutoFightParam.ResolveStrategyPath(Path.Combine(_files.Prefix, "仅JSON")));
        var macro = _files.Macro("回放.json");
        Assert.Equal((macro, "keymouse"), AutoFightParam.ResolveStrategyPath("keymouse:" + Path.Combine(_files.Prefix, "回放")));
    }

    /// <summary>前缀的目录/文件类型错误不能在重复解析时变成其他可执行策略。</summary>
    [Fact]
    public void Parse_PrefixWithWrongFileSystemType_RemainsMissing()
    {
        _files.Fight("策略.txt");
        _files.Macro("文件夹.json\\说明.md", "");
        foreach (var value in new[] { "auto:" + Path.Combine(_files.Prefix, "策略.txt"), "keymouse:" + Path.Combine(_files.Prefix, "文件夹.json") })
        {
            var parsed = CombatStrategyResolver.Parse(value);
            Assert.False(parsed.Exists);
            Assert.False(CombatStrategyResolver.Parse(parsed.Path).Exists);
        }
    }

    /// <summary>文件名自身包含策略扩展名时，规范值仍应能还原同一个文件。</summary>
    [Fact]
    public void Parse_FileNameContainingExtension_RoundTrips()
    {
        var txt = _files.Fight("队伍.json.txt");
        var json = _files.Fight("队伍.txt.json", "{}");
        var macro = _files.Macro("录制.json.json");
        AssertReference(txt, CombatStrategyKind.Txt, txt);
        AssertReference(json, CombatStrategyKind.Json, json);
        AssertReference(macro, CombatStrategyKind.KeyMouse, macro);
    }

    /// <summary>统一断言路径、规范值及解析幂等。</summary>
    private static void AssertReference(string? value, CombatStrategyKind kind, string path, string? canonical = null)
    {
        var result = CombatStrategyResolver.Parse(value);
        Assert.True(result.Exists);
        Assert.Equal(kind, result.Kind);
        Assert.Equal(path, result.Path, ignoreCase: true);
        if (canonical != null) Assert.Equal(canonical, result.Value);
        var again = CombatStrategyResolver.Parse(result.Path);
        Assert.Equal(result.Kind, again.Kind);
        Assert.Equal(result.Path, again.Path, ignoreCase: true);
        Assert.Equal(result.Path, CombatStrategyResolver.Parse(result.Value).Path, ignoreCase: true);
    }

    /// <summary>只清理本测试自己的目录。</summary>
    public void Dispose() => _files.Dispose();
}
