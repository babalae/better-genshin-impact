using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using BetterGenshinImpact.Core.Script;
using BetterGenshinImpact.Infrastructure.Storage;
using LibGit2Sharp;

namespace BetterGenshinImpact.UnitTest.ScriptTests;

/// <summary>在隔离的仓库和用户目录中执行批量更新、订阅导入共用的检出流程。</summary>
public sealed class ScriptRepoUpdaterTests : IDisposable
{
    /// <summary>每个用例独占临时目录，不改动全局路径映射或真实订阅。</summary>
    private readonly string _root = Directory.CreateTempSubdirectory("bgi-update-").FullName;

    /// <summary>模拟中央仓库中的 repo 目录。</summary>
    private string Source => Path.Combine(_root, "source");

    /// <summary>模拟 User/JsScript 目录。</summary>
    private string Scripts => Path.Combine(_root, "scripts");

    /// <summary>脚本更新备份根目录。</summary>
    private string Backups => Path.Combine(_root, "backups");

    /// <summary>写入测试文件，返回绝对路径。</summary>
    private static string Write(string root, string relative, string content)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>准备仓库中的新版脚本及其保存规则。</summary>
    private void CreateScript(string name, params string[] patterns)
    {
        Write(Source, $"js/{name}/main.js", "// new");
        Write(Source, $"js/{name}/manifest.json", JsonSerializer.Serialize(new { saved_files = patterns }));
    }

    /// <summary>以真实文件系统执行备份、删除、检出、恢复及逐项计数。</summary>
    private (int successCount, int failCount) Update(params string[] paths) =>
        new ScriptRepoUpdater().UpdateScriptPaths(paths, Source, new Dictionary<string, string>
        {
            ["js"] = Scripts,
            ["pathing"] = Path.Combine(_root, "pathing")
        }, Backups);

    /// <summary>覆盖 #4122 和两个官方脚本的多层规则，验证通配符不会跨层或多匹配一个字符。</summary>
    [Theory]
    [InlineData("config/*/records.json", "config/123456789/records.json", "config/123/456/records.json")]
    [InlineData("config/uid*/records.*", "config/uid123/records.json", "config/uid123/sub/records.json")]
    [InlineData("config/*/settings.json.bak*", "config/123/settings.json.bak1", "config/settings.json.bak1")]
    [InlineData(@"config\*\data.json", "config/abc/data.json", "config/abc/data.json.old")]
    [InlineData(@"config\.*\data.json", "config/.old/data.json", "config/new/data.json")]
    [InlineData(@"config\.*\work.json", "config/.old/work.json", "config/new/work.json")]
    [InlineData(@"config\.*\state.json", "config/.old/state.json", "config/new/state.json")]
    [InlineData(@"config.*\profile.json", "config.1/profile.json", "config.1/sub/profile.json")]
    [InlineData(@"config.*\list.json", "config.1/list.json", "config.1/sub/list.json")]
    [InlineData(@"config\*\d.json", "config/123/d.json", "config/123/4.json")]
    [InlineData(@"config\data.json", "config/data.json", "config/data.json.old")]
    [InlineData(@"config\d.json", "config/d.json", "config/d.json.old")]
    [InlineData(@"config\w.json", "config/w.json", "config/w.json.old")]
    [InlineData(@"config\d\records.json", "config/d/records.json", "config/d/extra.json")]
    [InlineData(@"config\w\list.json", "config/w/list.json", "config/w/other.json")]
    [InlineData(@"config\d\*.json", "config/d/a.json", "config/d/sub/a.json")]
    [InlineData(@"config\work\list.json", "config/work/list.json", "config/work/list.json.old")]
    [InlineData("config/?/a?.txt", "config/甲/a1.txt", "config/甲乙/a1.txt")]
    [InlineData("pathing/0-保留/*/*/*/*.json", "pathing/0-保留/甲/乙/丙/a.json", "pathing/0-保留/甲/乙/a.json")]
    [InlineData("assets/targetItems/保留/*/*/*.png", "assets/targetItems/保留/甲/乙/a.png", "assets/targetItems/保留/甲/乙/丙/a.png")]
    [InlineData("data/*", "data/a.txt", "data/sub/a.txt")]
    [InlineData("data/*.*", "data/notes", "other/notes.txt")]
    [InlineData("config/user(1)/state.*", "config/user(1)/state.json", "config/other/state.json")]
    [InlineData("data/file.*", "data/file.txt", "data/file2.js")]
    [InlineData("data/file.*", "data/file.txt", "data/file/sub.js")]
    [InlineData("data/rec.*.bak", "data/rec.1.bak", "metadata/rec.2.bak")]
    [InlineData("data/file.*/records.json", "data/file.1/records.json", "data/file.2/sub/records.json")]
    [InlineData(@"data\file.*", "data/file.txt", "data/file2.js")]
    [InlineData("./file.*", "file.json", "archive/file2.js")]
    [InlineData(@".\file.*", "file.json", "sub/file.json")]
    [InlineData("*.txt", "a.txt", "data/a.txt")]
    [InlineData("data/progress?.json", "data/progress.json", "data/progress12.json")]
    public void Wildcards_MatchOnlyDeclaredSegments(string pattern, string saved, string excluded)
    {
        CreateScript("a", pattern);
        var keep = Write(Scripts, $"a/{saved}", "user");
        var drop = Write(Scripts, $"a/{excluded}", "obsolete");
        Write(Source, $"js/a/{saved}", "default");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("user", File.ReadAllText(keep));
        Assert.False(File.Exists(drop));
        Assert.Equal("// new", File.ReadAllText(Path.Combine(Scripts, "a/main.js")));
        Assert.Empty(Directory.GetDirectories(Backups));
    }

    /// <summary>Windows 上 data./ 和 data/ 指向相同目录。显式目录需保留子树，不能覆盖相邻目录。</summary>
    [Theory]
    [InlineData("data/")]
    [InlineData("data./")]
    [InlineData(@"data.\")]
    [InlineData("data.")]
    [InlineData("DATA../")]
    [InlineData("data /")]
    [InlineData("./data./")]
    public void ExplicitDirectory_TrailingDotKeepsUserData(string pattern)
    {
        CreateScript("a", pattern);
        var user = Write(Scripts, "a/data/user.json", "saved");
        var nested = Write(Scripts, "a/data/sub/history.txt", "history");
        var other = Write(Scripts, "a/database/user.json", "obsolete");
        Write(Source, "js/a/data/user.json", "default");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("saved", File.ReadAllText(user));
        Assert.Equal("history", File.ReadAllText(nested));
        Assert.False(File.Exists(other));
        Assert.Equal("// new", File.ReadAllText(Path.Combine(Scripts, "a/main.js")));
        Assert.Empty(Directory.GetDirectories(Backups));
    }

    /// <summary>显式目录可以位于中间层或通配符两侧。只保留命中项，其他同层或更深层的文件仍以新版为准。</summary>
    [Theory]
    [InlineData(@"config.\data.\", "config/data/sub/user.json", "config/other/user.json")]
    [InlineData("data./sub/", "data/sub/user.json", "data/other/user.json")]
    [InlineData("data./sub/user.json", "data/sub/user.json", "data/sub/other.json")]
    [InlineData("data./*.json", "data/user.json", "data/sub/user.json")]
    [InlineData("data./*/records.json", "data/1/records.json", "data/1/2/records.json")]
    [InlineData("accounts/*/data./", "accounts/1/data/user.json", "accounts/1/other/user.json")]
    [InlineData("data./file.*", "data/file.json", "data/other.json")]
    [InlineData(@"config\d./", "config/d/user.json", "config/other/user.json")]
    [InlineData(@"config\\data/", "config/data/user.json", "other/user.json")]
    [InlineData(@"config/\d/", "config/d/records.json", "other/file.txt")]
    // 原先的负例只考虑了正则零命中。旧版会优先保存真实存在的同名目录。
    [InlineData(@"^config\d", "^config/d/records.json", "other/file.txt")]
    [InlineData("^foo/", "^foo/state.json", "other/state.json")]
    public void LiteralDirectorySegments_PreserveOnlyDeclaredFiles(string pattern, string saved, string other)
    {
        CreateScript("a", pattern);
        var keep = Write(Scripts, $"a/{saved}", "saved");
        var drop = Write(Scripts, $"a/{other}", "obsolete");
        Write(Source, $"js/a/{saved}", "default");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("saved", File.ReadAllText(keep));
        Assert.False(File.Exists(drop));
    }

    /// <summary>中间段的多个点或空格、通配符和普通文件名不能按显式目录末段处理。</summary>
    [Theory]
    [InlineData("data../sub/", "data/sub/user.json")]
    [InlineData("data /sub/", "data/sub/user.json")]
    [InlineData("data/*./", "data/1/user.json")]
    [InlineData("data/*.", "data/file.json")]
    [InlineData("data./", "data")]
    [InlineData("data.", "data")]
    [InlineData("profile.json.", "profile.json")]
    [InlineData(@"^data\./user\.json$", "data/user.json")]
    [InlineData("data./.*/file.*", "data/.x/file.json")]
    public void TrailingDots_DoNotBroadenOtherRules(string pattern, string file)
    {
        CreateScript("a", pattern);
        var path = Write(Scripts, $"a/{file}", "obsolete");
        Write(Source, $"js/a/{file}", "new");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("new", File.ReadAllText(path));
        Assert.False(Directory.Exists(Backups));
    }

    /// <summary>明确的正则按原文匹配，正则中的点和空格并非目录别名。</summary>
    [Fact]
    public void Regex_DotsAndSpacesAreNotNormalized()
    {
        CreateScript("a", "^data/. ./file");
        var user = Write(Scripts, "a/data/a b/file.txt", "saved");
        Write(Source, "js/a/data/a b/file.txt", "default");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("saved", File.ReadAllText(user));
    }

    /// <summary>目录名也可能是正则字符类。显式目录需要递归保留，不能用新版默认文件覆盖用户数据。</summary>
    [Theory]
    [InlineData(@"config\d", "d")]
    [InlineData(@"config\w", "w")]
    [InlineData(@"config\d\", "d")]
    [InlineData(@"config\d/", "d")]
    [InlineData(@"config\w2", "w2")]
    public void ExplicitDirectory_KeepsNestedUserFiles(string pattern, string directory)
    {
        CreateScript("a", pattern);
        var saved = Write(Scripts, $"a/config/{directory}/records.json", "user");
        var nested = Write(Scripts, $"a/config/{directory}/sub/extra.json", "nested");
        var other = Write(Scripts, "a/config/other/records.json", "obsolete");
        Write(Source, $"js/a/config/{directory}/records.json", "default");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("user", File.ReadAllText(saved));
        Assert.Equal("nested", File.ReadAllText(nested));
        Assert.False(File.Exists(other));
        Assert.Equal("// new", File.ReadAllText(Path.Combine(Scripts, "a/main.js")));
        Assert.Empty(Directory.GetDirectories(Backups));
    }

    /// <summary>同时保留多个账号，重叠规则不重复复制，显式目录保持递归语义。</summary>
    [Fact]
    public void OverlappingRules_KeepAllAccountsAndDirectories()
    {
        CreateScript("a", "config/*/records.json", "./config/1/records.json", "data", "nested/", @"logs\*\", "other.txt");
        string[] paths = ["config/1/records.json", "config/2/records.json", "data/a/b.txt", "nested/a/b.txt", "logs/a/b/c.txt", "other.txt"];
        foreach (var path in paths)
            Write(Scripts, $"a/{path}", path);

        Assert.Equal((1, 0), Update("js/a"));
        foreach (var path in paths)
            Assert.Equal(path, File.ReadAllText(Path.Combine(Scripts, "a", path)));
    }

    /// <summary>兼容已有反斜杠正则和脚本清单常用的正斜杠正则。</summary>
    [Theory]
    [InlineData(@"^config\\\d+\\records\.json$")]
    [InlineData(@"^config/\d+/records\.json$")]
    [InlineData(@"config/\d+/records.json")]
    [InlineData(@"config/.*/records\.json")]
    [InlineData(@".*?records.json")]
    public void Regex_MatchesRelativePaths(string pattern)
    {
        CreateScript("a", pattern);
        var keep = Write(Scripts, "a/config/123/records.json", "saved");
        var drop = Write(Scripts, "a/config/123/other.json", "obsolete");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("saved", File.ReadAllText(keep));
        Assert.False(File.Exists(drop));
    }

    /// <summary>旧正则的字符类后可直接跟字母，不要求转义点或结束锚点。</summary>
    [Theory]
    [InlineData(@"progress_\d_backup\.json$", "progress_2_backup.json")]
    [InlineData(@"progress_\dbackup.json", "progress_2backup.json")]
    [InlineData(@"progress_\dbackup.json(/\wextra)?", "progress_2backup.json")]
    [InlineData(@"(config/\d+/)?progress_\dbackup.json", "progress_2backup.json")]
    [InlineData(@"progress_\wbackup.json", "progress_xbackup.json")]
    [InlineData(@"config\d", "config2.json")]
    [InlineData(@"uid*\data.json", "uid1ata.json")]
    [InlineData("progress_.*json", "archive/progress_2.json")]
    [InlineData("data.*", "data2.json")]
    [InlineData("file.*", "archive/file.json")]
    [InlineData(@"progress_\d.", "progress_2.json")]
    [InlineData(@"progress_\d\.", "progress_2.json")]
    [InlineData(@"progress_[0-9]*.*json\z", "progress_1.json")]
    [InlineData(@"progress_[0-9]*.*json\Z", "progress_1.json")]
    [InlineData(@"progress_[0-9]*.*\bjson", "progress_1.json")]
    [InlineData(@"progress_[0-9]*.*\sbackup[.]json", "progress_2024 backup.json")]
    [InlineData(@"progress_[0-9]*.*json$", "progress_1.json")]
    [InlineData(@"progress_\d.*json", "progress_1.json")]
    [InlineData(@"progress_.*json\z", "progress_1.json")]
    [InlineData(@"records_.*\sbackup.json", "records_1 backup.json")]
    public void LegacyRegex_KeepsFileWithEmbeddedCharacter(string pattern, string name)
    {
        CreateScript("a", pattern);
        var keep = Write(Scripts, $"a/{name}", "saved");
        Write(Source, $"js/a/{name}", "default");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("saved", File.ReadAllText(keep));
    }

    /// <summary>旧正则和 Windows 路径各自命中不同文件时，不猜测用户要保留哪份。</summary>
    [Theory]
    [InlineData(@"progress_\dbackup.json", "progress_2backup.json", "progress_/dbackup.json")]
    [InlineData(@"config\d", "config2.json", "config/d/records.json")]
    [InlineData(@"config\d", "config/d/config1.json", "config/d/records.json")]
    [InlineData(@"config\w.json", "configX.json", "config/w.json")]
    [InlineData(@"config\d./", "config2x/extra.json", "config/d/records.json")]
    [InlineData("data./file.*", "dataX/file.json", "data/file.json")]
    [InlineData(@"config\\data", "config/database/other.js", "config/data/user.json")]
    [InlineData("^foo/", "foo/other.json", "^foo/records.json")]
    [InlineData("data/*.*", "data/sub/notes.txt", "data/notes")]
    [InlineData("config/user(1)/state.*", "config/user1/state.json", "config/user(1)/state.json")]
    public void ConflictingMatches_StopBeforeDeletion(string pattern, string regexFile, string pathFile)
    {
        CreateScript("a", pattern);
        var old = Write(Scripts, "a/main.js", "// old");
        var byRegex = Write(Scripts, $"a/{regexFile}", "regex");
        var byPath = Write(Scripts, $"a/{pathFile}", "path");

        Assert.Equal((0, 1), Update("js/a"));
        Assert.Equal("// old", File.ReadAllText(old));
        Assert.Equal("regex", File.ReadAllText(byRegex));
        Assert.Equal("path", File.ReadAllText(byPath));
        Assert.False(Directory.Exists(Backups));
    }

    /// <summary>真实空目录与正则命中冲突时，不能把无关的旧脚本文件覆盖到新版中。</summary>
    [Theory]
    [InlineData(@"config\d", "config2.js")]
    [InlineData(@"config\d../", "config2ab/other.js")]
    public void EmptyDirectory_WithUnrelatedRegexMatch_StopsBeforeDeletion(string pattern, string regexFile)
    {
        CreateScript("a", pattern);
        var empty = Directory.CreateDirectory(Path.Combine(Scripts, "a/config/d"));
        var old = Write(Scripts, "a/main.js", "// old");
        var other = Write(Scripts, $"a/{regexFile}", "// unrelated");
        Write(Source, $"js/a/{regexFile}", "// new");

        Assert.Equal((0, 1), Update("js/a"));
        Assert.True(Directory.Exists(empty.FullName));
        Assert.Equal("// old", File.ReadAllText(old));
        Assert.Equal("// unrelated", File.ReadAllText(other));
        Assert.False(Directory.Exists(Backups));
    }

    /// <summary>正则与显式目录命中相同文件时允许更新，且只恢复这份数据。</summary>
    [Fact]
    public void IdenticalMatches_AllowCheckout()
    {
        CreateScript("a", @"config\d");
        var saved = Write(Scripts, "a/config/d/config1.json", "user");
        var drop = Write(Scripts, "a/other.json", "obsolete");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("user", File.ReadAllText(saved));
        Assert.False(File.Exists(drop));
        Assert.Equal("// new", File.ReadAllText(Path.Combine(Scripts, "a/main.js")));
    }

    /// <summary>路径零命中但正则命中时，不能丢弃旧数据，也不能把无关文件覆盖到新版。</summary>
    [Theory]
    [InlineData("data/*.*", "data/sub/progress.json")]
    [InlineData("data/*.*", "metadata.json")]
    [InlineData("config/user(1)/state.*", "config/user1/state.json")]
    [InlineData("config/user[1]/state.*", "config/user1/state.json")]
    [InlineData("config/user(1)/state.*.bak", "config/user1/state.json.bak")]
    [InlineData("data(1)/*.*", "data1/state.json")]
    [InlineData("config/user(1)/state.*/records.json", "config/user1/state.1/records.json")]
    public void AmbiguousGlob_WithOnlyRegexMatch_StopsBeforeDeletion(string pattern, string file)
    {
        CreateScript("a", pattern);
        var old = Write(Scripts, "a/main.js", "// old");
        var saved = Write(Scripts, $"a/{file}", "user");
        Write(Source, $"js/a/{file}", "default");

        Assert.Equal((0, 1), Update("js/a"));
        Assert.Equal("// old", File.ReadAllText(old));
        Assert.Equal("user", File.ReadAllText(saved));
        Assert.False(Directory.Exists(Backups));
    }

    /// <summary>重复导入单个 JS 文件只覆盖该文件，不要求它有目录清单。</summary>
    [Fact]
    public void SingleFile_CanBeImportedTwice()
    {
        const string path = "js/a/main.js";
        Write(Source, path, "// first");
        Assert.Equal((1, 0), Update(path));
        var main = Path.Combine(Scripts, "a/main.js");
        Assert.Equal("// first", File.ReadAllText(main));

        var sibling = Write(Scripts, "a/settings.json", "saved");
        Write(Source, path, "// second");
        Assert.Equal((1, 0), Update(path));
        Assert.Equal("// second", File.ReadAllText(main));
        Assert.Equal("saved", File.ReadAllText(sibling));
        Assert.False(Directory.Exists(Backups));
    }

    /// <summary>单文件更新不会备份同级 packages，补全依赖时必须保留已有文件。</summary>
    [Fact]
    public void SingleFile_PreservesSiblingPackagesAndAddsMissingDependencies()
    {
        const string path = "js/a/main.js";
        Write(Source, path, "import 'packages/tools'; import 'packages/hook';");
        var state = Write(Scripts, "a/packages/state.json", "progress");
        var nested = Write(Scripts, "a/packages/tools/config.json", "settings");
        var hook = Write(Scripts, "a/packages/hook.js", "// user hook");
        Write(_root, "packages/tools/config.json", "default");
        Write(_root, "packages/tools/helper.js", "// dependency");
        Write(_root, "packages/hook.js", "// default");

        Assert.Equal((1, 0), Update(path));
        Assert.Equal("progress", File.ReadAllText(state));
        Assert.Equal("settings", File.ReadAllText(nested));
        Assert.Equal("// user hook", File.ReadAllText(hook));
        Assert.Equal("// dependency", File.ReadAllText(Path.Combine(Scripts, "a/packages/tools/helper.js")));
    }

    /// <summary>仅末级允许普通文件，中间路径必须仍为目录。</summary>
    [Fact]
    public void FileInParentPath_LeavesOriginalIntact()
    {
        var parent = Write(Scripts, "a", "original");
        Write(Source, "js/a/main.js", "// new");

        Assert.Equal((0, 1), Update("js/a/main.js"));
        Assert.Equal("original", File.ReadAllText(parent));
    }

    /// <summary>尚未生成的 Windows 路径可能含有无效正则转义，仍是正常的空匹配。</summary>
    [Theory]
    [InlineData(@"config\w\list.json")]
    [InlineData(@"config\d\")]
    [InlineData(@"config\d\user.json")]
    [InlineData(@"config\w\progress.json")]
    public void MissingWindowsPath_DoesNotBlockCheckout(string pattern)
    {
        CreateScript("a", pattern);
        var main = Write(Scripts, "a/main.js", "// old");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("// new", File.ReadAllText(main));
        Assert.False(Directory.Exists(Backups));
    }

    /// <summary>带正则语法的非法转义不能按缺失目录处理，即使未使用起始锚点。</summary>
    [Theory]
    [InlineData(@"progress_\d+\q\.json$")]
    [InlineData(@"progress_\d+\q.json")]
    [InlineData(@"progress_\d.*\q.json")]
    [InlineData(@"config/\d\d\q.json")]
    [InlineData(@"progress_\d\q\.json$")]
    [InlineData(@"^progress_\d+\q\.json$")]
    [InlineData(@"progress_\dbackup[.json")]
    [InlineData(@"progress_\dbackup+\q.json")]
    public void InvalidRegexEscape_StopsBeforeDeletion(string pattern)
    {
        CreateScript("a", pattern);
        var main = Write(Scripts, "a/main.js", "// old");
        var saved = Write(Scripts, "a/progress_2.json", "saved");
        Write(Source, "js/a/progress_2.json", "default");

        Assert.Equal((0, 1), Update("js/a"));
        Assert.Equal("// old", File.ReadAllText(main));
        Assert.Equal("saved", File.ReadAllText(saved));
        Assert.False(Directory.Exists(Backups));
    }

    /// <summary>只有真实目录才参与旧版的目录优先判断，缺失目录和零命中的正则都不能误还原普通文件。</summary>
    [Theory]
    [InlineData(@"^config\d", "^config/d")]
    [InlineData("data/.", "data")]
    [InlineData(@"data\.", "data")]
    [InlineData("data/*/.", "data/old.json")]
    [InlineData(@"config\d/", "config2/other.js")]
    [InlineData(@"config\w/", "configX/other.js")]
    [InlineData(@"config/\d+/records.json", "config/d+/records.json")]
    [InlineData(@"config/\d\d.json", "config/d/d.json")]
    [InlineData(@"config\\\d\d.json", "config/d/d.json")]
    public void RegexWithoutMatch_DoesNotRestoreUnrelatedFile(string pattern, string file)
    {
        CreateScript("a", pattern);
        var path = Write(Scripts, $"a/{file}", "obsolete");
        Write(Source, $"js/a/{file}", "new");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("new", File.ReadAllText(path));
        Assert.False(Directory.Exists(Backups));
    }

    /// <summary>旧正则可用反斜杠限制层级和排除目录，不能在另一种分隔符下重新纳入排除项。</summary>
    [Theory]
    [InlineData(@"^[^\\]+\.txt$", "root.txt", "sub/file.txt")]
    [InlineData(@"^(?!cache\\).*\.txt$", "user.txt", "cache/internal.txt")]
    [InlineData(@"^config[/\\][^\\]+\.json$", "config/keep.json", "config/sub/other.json")]
    [InlineData(@"^(?!cache\\).*[/\\]log\.json$", "data/log.json", "cache/log.json")]
    [InlineData(@"^config/[^/]+\.json$", "config/keep.json", "config/sub/other.json")]
    [InlineData("progress_[0-9]*.*json", "progress_2.json", "other.json")]
    public void Regex_RespectsOriginalSelection(string pattern, string saved, string excluded)
    {
        CreateScript("a", pattern);
        var keep = Write(Scripts, $"a/{saved}", "user");
        var drop = Write(Scripts, $"a/{excluded}", "obsolete");
        Write(Source, $"js/a/{saved}", "default");
        Write(Source, $"js/a/{excluded}", "new");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("user", File.ReadAllText(keep));
        Assert.Equal("new", File.ReadAllText(drop));
    }

    /// <summary>首次订阅、无匹配或未声明 saved_files 都允许检出，不产生空备份。</summary>
    [Fact]
    public void NoUserFiles_DoesNotBlockCheckout()
    {
        CreateScript("first", "config/*/records.json");
        CreateScript("empty", "data/", "config/*/records.json");
        Write(Scripts, "empty/main.js", "// old");
        Write(Source, "js/plain/manifest.json", "{}");
        Write(Source, "js/plain/main.js", "// new");
        Write(Scripts, "plain/main.js", "// old");

        Assert.Equal((3, 0), Update("js/first", "js/empty", "js/plain"));
        foreach (var name in new[] { "first", "empty", "plain" })
            Assert.Equal("// new", File.ReadAllText(Path.Combine(Scripts, name, "main.js")));
        Assert.False(Directory.Exists(Backups));
    }

    /// <summary>清单读取、解析或规则校验失败必须保留旧目录。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("{")]
    [InlineData("""{"saved_files":null}""")]
    [InlineData("""{"saved_files":["^["]}""")]
    [InlineData("""{"saved_files":["progress_\\d[.json"]}""")]
    [InlineData("""{"saved_files":["../outside.json"]}""")]
    [InlineData("""{"saved_files":["C:/outside.json"]}""")]
    [InlineData("""{"saved_files":["."]}""")]
    [InlineData("""{"saved_files":[". /"]}""")]
    [InlineData("""{"saved_files":["data/. ./"]}""")]
    [InlineData("""{"saved_files":["data/.. /"]}""")]
    [InlineData("""{"main":"../outside.json","saved_files":["*.js"]}""")]
    [InlineData("""{"main":"C:/outside.js"}""")]
    [InlineData("""{"main":".","saved_files":["*.js"]}""")]
    public void InvalidManifest_LeavesOldScriptIntact(string? manifest)
    {
        Write(Source, "js/a/main.js", "// new");
        if (manifest != null)
            Write(Source, "js/a/manifest.json", manifest);
        var old = Write(Scripts, "a/main.js", "// old");
        var outside = Write(Scripts, "outside.json", "other");

        Assert.Equal((0, 1), Update("js/a"));
        Assert.Equal("// old", File.ReadAllText(old));
        Assert.Equal("other", File.ReadAllText(outside));
        Assert.False(Directory.Exists(Backups));
    }

    /// <summary>让临时目录仍可查询属性但不可列举，验证枚举失败不会当成空匹配。</summary>
    [Theory]
    [InlineData("config/*/records.json", "1")]
    [InlineData(@"config\d", "d")]
    [InlineData("config./d./", "d")]
    public void InaccessibleDirectory_StopsBeforeDeletion(string pattern, string name)
    {
        CreateScript("a", pattern);
        var old = Write(Scripts, "a/main.js", "// old");
        var userFile = Write(Scripts, $"a/config/{name}/records.json", "user");
        var directory = new DirectoryInfo(Path.GetDirectoryName(userFile)!);
        var restricted = directory.GetAccessControl();
        using var identity = WindowsIdentity.GetCurrent();
        var denyListing = new FileSystemAccessRule(identity.User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        restricted.AddAccessRule(denyListing);
        try
        {
            directory.SetAccessControl(restricted);
            Assert.Throws<UnauthorizedAccessException>(() => directory.GetFiles());
            Assert.Equal((0, 1), Update("js/a"));
        }
        finally
        {
            restricted.RemoveAccessRuleSpecific(denyListing);
            directory.SetAccessControl(restricted);
        }

        Assert.Equal("// old", File.ReadAllText(old));
        Assert.Equal("user", File.ReadAllText(userFile));
        Assert.False(Directory.Exists(Backups));
    }

    /// <summary>第二个文件允许删除但拒绝复制，不能拿着第一个文件的备份继续；后续脚本仍可更新。</summary>
    [Fact]
    public void PartialBackup_StopsBeforeDeletionAndContinuesBatch()
    {
        CreateScript("a", "first.json", "config/*/records.json");
        CreateScript("b");
        var old = Write(Scripts, "a/main.js", "// old");
        var first = Write(Scripts, "a/first.json", "first");
        var second = Write(Scripts, "a/config/1/records.json", "second");

        using (File.Open(second, FileMode.Open, FileAccess.Read, FileShare.Delete))
            Assert.Equal((1, 1), Update("js/a", "js/b"));

        Assert.Equal("// old", File.ReadAllText(old));
        Assert.Equal("first", File.ReadAllText(first));
        Assert.Equal("second", File.ReadAllText(second));
        Assert.Equal("// new", File.ReadAllText(Path.Combine(Scripts, "b/main.js")));
        Assert.Empty(Directory.GetDirectories(Backups));
    }

    /// <summary>宽泛通配更新时不能退回旧清单和入口，尤其旧版 main 指向已下架文件时。</summary>
    [Theory]
    [InlineData("*.*")]
    [InlineData("*.json")]
    [InlineData("*")]
    public void BroadGlob_KeepsNewManifestAndEntry(string pattern)
    {
        var next = JsonSerializer.Serialize(new { main = "main.js", version = "2", saved_files = new[] { pattern } });
        Write(Source, "js/a/manifest.json", next);
        Write(Source, "js/a/main.js", "// new");
        var manifest = Write(Scripts, "a/manifest.json", """{"main":"lib/old.js","version":"1"}""");
        var old = Write(Scripts, "a/lib/old.js", "// removed");
        var entry = Write(Scripts, "a/main.js", "// old");
        var progress = Write(Scripts, "a/progress.json", "saved");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal(next, File.ReadAllText(manifest));
        Assert.Equal("// new", File.ReadAllText(entry));
        Assert.False(File.Exists(old));
        Assert.Equal("saved", File.ReadAllText(progress));
    }

    /// <summary>指定 runner.js 后，main.js 是普通用户模块，通配或显式声明都应保留。</summary>
    [Theory]
    [InlineData("*.js")]
    [InlineData("*.*")]
    [InlineData("main.js")]
    [InlineData(@"^main\.js$")]
    public void CustomEntry_KeepsUserMainModule(string pattern)
    {
        var next = JsonSerializer.Serialize(new { main = "runner.js", saved_files = new[] { pattern } });
        Write(Source, "js/a/manifest.json", next);
        Write(Source, "js/a/runner.js", "// new entry");
        var manifest = Write(Scripts, "a/manifest.json", """{"main":"runner.js","version":"1"}""");
        var entry = Write(Scripts, "a/runner.js", "// old entry");
        var module = Write(Scripts, "a/main.js", "// user module");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("// user module", File.ReadAllText(module));
        Assert.Equal("// new entry", File.ReadAllText(entry));
        Assert.Equal(next, File.ReadAllText(manifest));
        Assert.Empty(Directory.GetDirectories(Backups));
    }

    /// <summary>缺失或空白的 main 仍使用默认入口，不能由宽泛通配回写旧版本。</summary>
    [Theory]
    [InlineData("""{"saved_files":["*.js"]}""")]
    [InlineData("""{"main":null,"saved_files":["*.js"]}""")]
    [InlineData("""{"main":"  ","saved_files":["*.js"]}""")]
    [InlineData("""{"main":"main.js","saved_files":["*.js"]}""")]
    public void DefaultEntry_KeepsNewMainAndUserModules(string next)
    {
        Write(Source, "js/a/manifest.json", next);
        Write(Source, "js/a/main.js", "// new entry");
        var entry = Write(Scripts, "a/main.js", "// old entry");
        var module = Write(Scripts, "a/user.js", "// user module");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("// new entry", File.ReadAllText(entry));
        Assert.Equal("// user module", File.ReadAllText(module));
    }

    /// <summary>自定义入口相对路径忽略大小写，其他命中文件照常保留。</summary>
    [Fact]
    public void BroadGlob_ProtectsCustomEntryOnly()
    {
        Write(Source, "js/a/manifest.json", """{"main":"./lib/Entry.js","saved_files":["lib/*.js"]}""");
        Write(Source, "js/a/lib/Entry.js", "// new");
        var entry = Write(Scripts, "a/lib/entry.js", "// old");
        var settings = Write(Scripts, "a/lib/settings.js", "// user");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("// new", File.ReadAllText(entry));
        Assert.Equal("// user", File.ReadAllText(settings));
    }

    /// <summary>显式指定清单或入口与更新要求冲突，不能静默删掉旧文件，也不能回写旧版本后报成功。</summary>
    [Theory]
    [InlineData("MANIFEST.json", "lib/start.js")]
    [InlineData("main.js", "main.js")]
    [InlineData(@"^main\.js$", "main.js")]
    [InlineData("main.js", " ")]
    [InlineData("lib/start.js", "lib/start.js")]
    public void ConflictingProjectFile_StopsBeforeDeletion(string pattern, string entry)
    {
        var next = new { main = entry, saved_files = new[] { "*.json", pattern } };
        Write(Source, "js/a/manifest.json", JsonSerializer.Serialize(next));
        Write(Source, "js/a/" + (string.IsNullOrWhiteSpace(entry) ? "main.js" : entry), "// new");
        var manifest = Write(Scripts, "a/manifest.json", "{}");
        var main = Write(Scripts, "a/main.js", "// old");
        var custom = Write(Scripts, "a/lib/start.js", "// user");

        Assert.Equal((0, 1), Update("js/a"));
        Assert.Equal("{}", File.ReadAllText(manifest));
        Assert.Equal("// old", File.ReadAllText(main));
        Assert.Equal("// user", File.ReadAllText(custom));
    }

    /// <summary>无论恢复是否全部成功，都要解析新版和已恢复脚本的依赖，且不清除已恢复的用户数据。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Restore_StillResolvesDependencies(bool conflict)
    {
        CreateScript("a", "config/", "hooks.js", "packages/state.json");
        Write(Source, "js/a/main.js", "import 'packages/x.js';");
        Write(Source, "js/a/packages/unused.js", "// stale");
        Write(_root, "packages/x.js", "// entry dependency");
        Write(_root, "packages/y.js", "// restored dependency");
        Write(Scripts, "a/hooks.js", "import 'packages/y.js';");
        var progress = Write(Scripts, "a/packages/state.json", "saved");
        Write(Scripts, "a/config/user.txt", "settings");
        if (conflict)
            Write(Source, "js/a/config", "conflict");

        Assert.Equal(conflict ? (0, 1) : (1, 0), Update("js/a"));
        Assert.Equal("// entry dependency", File.ReadAllText(Path.Combine(Scripts, "a/packages/x.js")));
        Assert.Equal("// restored dependency", File.ReadAllText(Path.Combine(Scripts, "a/packages/y.js")));
        Assert.Equal("saved", File.ReadAllText(progress));
        Assert.False(File.Exists(Path.Combine(Scripts, "a/packages/unused.js")));
        if (conflict)
        {
            var session = Assert.Single(Directory.GetDirectories(Backups));
            Assert.Equal("settings", File.ReadAllText(Path.Combine(session, "js/a/config/user.txt")));
            Assert.Equal("saved", File.ReadAllText(Path.Combine(session, "js/a/packages/state.json")));
        }
        else
        {
            Assert.Empty(Directory.GetDirectories(Backups));
        }
    }

    /// <summary>补全扩展名或整个依赖目录时，只添加缺少的文件，不覆盖按 saved_files 恢复的内容。</summary>
    [Theory]
    [InlineData("packages/x", "packages/x.js")]
    [InlineData("packages/tools", "packages/tools/sub/state.json")]
    public void Dependencies_KeepRestoredFiles(string import, string saved)
    {
        CreateScript("a", saved);
        Write(Source, "js/a/main.js", $"import '{import}';");
        var user = Write(Scripts, $"a/{saved}", "saved");
        Write(_root, saved, "default");
        if (import == "packages/tools")
            Write(_root, "packages/tools/sub/helper.js", "// helper");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("saved", File.ReadAllText(user));
        if (import == "packages/tools")
            Assert.Equal("// helper", File.ReadAllText(Path.Combine(Scripts, "a/packages/tools/sub/helper.js")));
    }

    /// <summary>新版把目录换成同名文件导致恢复失败，仍应恢复其他文件且保留完整备份。</summary>
    [Fact]
    public void PartialRestore_ReportsFailureAndKeepsFullBackup()
    {
        CreateScript("a", "config/", "progress.txt");
        Write(Source, "js/a/config", "conflict");
        Write(Scripts, "a/config/user.txt", "settings");
        Write(Scripts, "a/progress.txt", "progress");

        Assert.Equal((0, 1), Update("js/a"));
        var session = Assert.Single(Directory.GetDirectories(Backups));
        Assert.Equal("settings", File.ReadAllText(Path.Combine(session, "js/a/config/user.txt")));
        Assert.Equal("progress", File.ReadAllText(Path.Combine(session, "js/a/progress.txt")));
        Assert.Equal("progress", File.ReadAllText(Path.Combine(Scripts, "a/progress.txt")));
    }

    /// <summary>导入链接中的非 JS 路径也可能已下架，不能先删除本地内容再发现来源缺失。</summary>
    [Fact]
    public void MissingSources_LeaveLocalFilesAndDirectoriesIntact()
    {
        var local = Write(_root, "pathing/old/file.json", "local");
        var other = Write(_root, "pathing/other.json", "other");
        Write(Source, "pathing/current.json", "new");

        Assert.Equal((1, 2), Update("pathing/old", "pathing/other.json", "pathing/current.json"));
        Assert.Equal("local", File.ReadAllText(local));
        Assert.Equal("other", File.ReadAllText(other));
        Assert.Equal("new", File.ReadAllText(Path.Combine(_root, "pathing/current.json")));
    }

    /// <summary>展开后仍指向映射根目录的路径不能作为单项检出。</summary>
    [Fact]
    public void MappingRoot_CannotBeReplaced()
    {
        Write(Source, "js/manifest.json", "{}");
        var old = Write(Scripts, "a/main.js", "// old");

        Assert.Equal((0, 2), Update("js/", "js/."));
        Assert.Equal("// old", File.ReadAllText(old));
    }

    /// <summary>空 Git 仓库不能提供清单，不能把读取失败当作无需备份。</summary>
    [Fact]
    public void GitWithoutCommit_LeavesOldScriptIntact()
    {
        Repository.Init(Source);
        var old = Write(Scripts, "a/main.js", "// old");

        Assert.Equal((0, 1), Update("js/a"));
        Assert.Equal("// old", File.ReadAllText(old));
    }

    /// <summary>只清理本测试生成的临时树，包括临时 Git 对象的只读文件。</summary>
    public void Dispose()
    {
        Assert.Equal(0, StorageFileOperations.DeletePath(_root).SkippedFiles);
    }
}
