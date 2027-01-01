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
    [InlineData(@"config\*\d.json", "config/123/d.json", "config/123/4.json")]
    [InlineData(@"config\data.json", "config/data.json", "config/data.json.old")]
    [InlineData(@"config\work\list.json", "config/work/list.json", "config/work/list.json.old")]
    [InlineData("config/?/a?.txt", "config/甲/a1.txt", "config/甲乙/a1.txt")]
    [InlineData("pathing/0-保留/*/*/*/*.json", "pathing/0-保留/甲/乙/丙/a.json", "pathing/0-保留/甲/乙/a.json")]
    [InlineData("assets/targetItems/保留/*/*/*.png", "assets/targetItems/保留/甲/乙/a.png", "assets/targetItems/保留/甲/乙/丙/a.png")]
    [InlineData("data/*", "data/a.txt", "data/sub/a.txt")]
    [InlineData("data/*.*", "data/notes", "data/sub/notes.txt")]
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
    [InlineData(@"progress_\wbackup.json", "progress_xbackup.json")]
    [InlineData(@"uid*\data.json", "uid1ata.json")]
    public void LegacyRegex_KeepsFileWithEmbeddedCharacter(string pattern, string name)
    {
        CreateScript("a", pattern);
        var keep = Write(Scripts, $"a/{name}", "saved");
        Write(Source, $"js/a/{name}", "default");

        Assert.Equal((1, 0), Update("js/a"));
        Assert.Equal("saved", File.ReadAllText(keep));
    }

    /// <summary>旧正则和 Windows 路径各自命中不同文件时，不猜测用户要保留哪份。</summary>
    [Fact]
    public void ConflictingMatches_StopBeforeDeletion()
    {
        CreateScript("a", @"progress_\dbackup.json");
        var old = Write(Scripts, "a/main.js", "// old");
        var byRegex = Write(Scripts, "a/progress_2backup.json", "regex");
        var byPath = Write(Scripts, "a/progress_/dbackup.json", "path");

        Assert.Equal((0, 1), Update("js/a"));
        Assert.Equal("// old", File.ReadAllText(old));
        Assert.Equal("regex", File.ReadAllText(byRegex));
        Assert.Equal("path", File.ReadAllText(byPath));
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

    /// <summary>仅末级允许普通文件，中间路径必须仍为目录。</summary>
    [Fact]
    public void FileInParentPath_LeavesOriginalIntact()
    {
        var parent = Write(Scripts, "a", "original");
        Write(Source, "js/a/main.js", "// new");

        Assert.Equal((0, 1), Update("js/a/main.js"));
        Assert.Equal("original", File.ReadAllText(parent));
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
    [Fact]
    public void InaccessibleDirectory_StopsBeforeDeletion()
    {
        CreateScript("a", "config/*/records.json");
        var old = Write(Scripts, "a/main.js", "// old");
        var userFile = Write(Scripts, "a/config/1/records.json", "user");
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
