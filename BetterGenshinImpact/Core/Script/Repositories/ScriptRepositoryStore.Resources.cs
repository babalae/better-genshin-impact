using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Script.Project;
using BetterGenshinImpact.Core.Script.Settings;
using BetterGenshinImpact.Helpers;

namespace BetterGenshinImpact.Core.Script.Repositories;

/// <summary>
/// 列出目录资源、准备 JS 可写工作目录和一次性预览目录。
/// 路线和键鼠由执行器打开 <see cref="OpenCurrentAsync"/> 会话直接读取正文，不生成提取缓存。
/// </summary>
public sealed partial class ScriptRepositoryStore
{
    /// <summary>脚本自定义封面的固定文件名，放在 JS 项目根目录。</summary>
    private const string CoverFileName = "cover.png";

    /// <summary>脚本封面图片的大小上限，超过时不使用。</summary>
    private const int MaxCoverBytes = 2 * 1024 * 1024;

    /// <summary>
    /// 列出仓库目录引用中的 JSON 资源，返回相对该目录、使用正斜杠的路径，按忽略大小写的序号排序。
    /// 运行准备和创建任务共用这一份清单与顺序。
    /// </summary>
    /// <param name="snapshot">仓库读取会话</param>
    /// <param name="relativePath">相对仓库 repo/ 内容目录的目录路径</param>
    /// <param name="recursive">是否包含子目录</param>
    public static IReadOnlyList<string> ListDirectoryResources(ScriptRepositorySnapshot snapshot, string relativePath,
        bool recursive)
    {
        var root = "repo/" + ScriptRepositorySnapshot.NormalizePath(relativePath);
        return snapshot.EnumerateFiles(root).Where(e => e.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Path[(root.Length + 1)..]).Where(p => recursive || !p.Contains('/'))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// 把仓库中某个范围的文件写入目标目录，返回写入的文件数。
    /// keepPrefix 为 false 时去掉范围前缀，为 true 时保留完整的仓库相对路径。
    /// </summary>
    private static int ExtractFiles(ScriptRepositorySnapshot snapshot, string sourceRoot, string targetRoot,
        bool keepPrefix, CancellationToken ct)
    {
        var count = 0;
        foreach (var entry in snapshot.EnumerateFiles(sourceRoot))
        {
            ct.ThrowIfCancellationRequested();
            var path = SafeCombine(targetRoot, keepPrefix ? entry.Path : entry.Path[(sourceRoot.Length + 1)..]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var input = snapshot.OpenRead(entry.Path))
            using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                input.CopyTo(output);
            count++;
        }
        return count;
    }

    /// <summary>校验已解压的 JS 项目：清单、入口、library 与 saved_files，以及声明的设置文件。</summary>
    /// <param name="content">项目根目录</param>
    /// <returns>解析后的项目清单</returns>
    private static Manifest ValidateJavaScriptProject(string content)
    {
        try
        {
            var manifest = Manifest.FromJson(File.ReadAllText(Path.Combine(content, "manifest.json")));
            SafeCombine(content, manifest.Main);
            manifest.Validate(content);
            if (manifest.Library is null || manifest.SavedFiles is null)
                throw new IOException("library 和 saved_files 不能为 null。");
            // 设置定义与完整代码一起校验。
            if (!string.IsNullOrWhiteSpace(manifest.SettingsUi)
                && !File.Exists(SafeCombine(content, manifest.SettingsUi)))
                throw new FileNotFoundException("manifest 指定的设置文件不存在。");
            manifest.LoadSettingItems(content);
            // HTML 设置页同样校验入口和目录上限，与打开设置时的规则一致。
            if (!string.IsNullOrWhiteSpace(manifest.SettingsHtml))
            {
                var page = ScriptSettingsHtmlPage.Resolve(content, manifest);
                ScriptSettingsHtmlPage.CheckLimits(Directory
                    .EnumerateFiles(page.PageDirectory, "*", SearchOption.AllDirectories)
                    .Select(file => new FileInfo(file).Length).ToArray());
            }
            return manifest;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { throw new IOException("JS 项目校验失败：" + ex.Message, ex); }
    }

    /// <summary>
    /// 在受控根目录内定位文件：规范化外部给出的相对路径（仓库路径、manifest 声明、saved_files），拒绝越出根目录。
    /// 根目录都是程序自建的临时、预览或工作目录，不会出现链接，因此不再逐级检查重解析点。
    /// </summary>
    internal static string SafeCombine(string root, string relative)
    {
        relative = ScriptRepositorySnapshot.NormalizePath(relative);
        var path = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!IsWithin(root, path)) throw new IOException("资源路径逃逸到根目录外。");
        return path;
    }

    /// <summary>
    /// 删除资源区中的程序临时目录；只保留“位于资源区内”的边界检查，不再预先枚举全部文件。
    /// 递归删除遇到目录链接时只删除链接本身，不会进入链接目标。
    /// </summary>
    private void DeleteOwnedDirectory(string path)
    {
        path = Path.GetFullPath(path);
        if (!IsWithin(RootDirectory, path) || path.Equals(RootDirectory, StringComparison.OrdinalIgnoreCase))
            throw new IOException("拒绝删除资源区以外的目录。");
        Directory.Delete(path, true);
    }

    /// <summary>尽力删除资源区内的临时目录；目录不存在或删除失败时保留残留，不覆盖原始异常。</summary>
    private void TryDeleteOwnedDirectory(string path)
    {
        try { if (Directory.Exists(path)) DeleteOwnedDirectory(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// JS 工作目录镜像仓库相对路径：<c>Workspaces\&lt;账号ID&gt;\&lt;仓库ID&gt;\&lt;资源相对路径&gt;</c>，
    /// 用户可以直接找到脚本的 saved_files 数据。每个账号一份，因为脚本常在其中记录进度，几个账号也会同时运行同一个脚本。
    /// 删除账号后保留其中的数据，暂不清理。
    /// 暂不支持：仓库中嵌套的 JS 项目，或只差大小写的两个项目路径，它们会落到同一目录。
    /// </summary>
    private string GetWorkspaceDirectory(ScriptResourceReference reference, string? accountId)
        => SafeCombine(Path.Combine(RootDirectory, "Workspaces", accountId ?? SharedWorkspaceName, reference.RepositoryId), reference.RelativePath);

    /// <summary>运行没有确定账号时使用的工作目录名称。</summary>
    private const string SharedWorkspaceName = "shared";

    /// <summary>
    /// 取得一个账号运行脚本使用的工作目录，直到执行退出都保持跨进程独占。
    /// 工作目录锁是同级的 <c>&lt;目录名&gt;.lock</c>，替换目录时不受影响，用完保留供下次复用。
    /// 这个账号的另一个运行正在使用同一脚本时，等待 <see cref="WorkspaceLockTimeout"/> 后明确报错。
    /// </summary>
    /// <param name="reference">脚本</param>
    /// <param name="accountId">为哪个账号运行；没有确定账号时为 null</param>
    /// <param name="ct">取消令牌</param>
    public async Task<ScriptWorkspaceLease> AcquireWorkspaceAsync(ScriptResourceReference reference, string? accountId = null,
        CancellationToken ct = default)
    {
        reference.Validate();
        var directory = GetWorkspaceDirectory(reference, accountId);
        Directory.CreateDirectory(Path.GetDirectoryName(directory)!);
        var gate = await AcquireFileLockAsync(directory + ".lock", ct, WorkspaceLockTimeout,
            $"另一个运行正在使用脚本“{reference.RelativePath}”的工作目录，"
            + $"等待 {WorkspaceLockTimeout.TotalSeconds:0} 秒后仍未释放。请等待其结束后再运行。").ConfigureAwait(false);
        try
        {
            // 提取本机仓库的当前内容；提取完成即释放来源锁，脚本执行期间可以同步仓库
            using var snapshot = await OpenCurrentAsync(reference.RepositoryId, ct).ConfigureAwait(false);
            await Task.Run(() => PrepareWorkspace(directory, snapshot, reference.RelativePath, ct), ct).ConfigureAwait(false);
            return new ScriptWorkspaceLease(directory, gate);
        }
        catch { gate.Dispose(); throw; }
    }

    /// <summary>
    /// 从仓库提取可写副本并恢复声明的用户数据；仓库内容不被脚本修改。
    /// 临时目录和旧目录备份放在同级，名称与项目名无关，比正式目录更短。
    /// </summary>
    private void PrepareWorkspace(string directory, ScriptRepositorySnapshot snapshot, string relativePath, CancellationToken ct)
    {
        var parent = Path.GetDirectoryName(directory)!;
        var temporary = Path.Combine(parent, ShortId.NewTemporaryName());
        var backup = Path.Combine(parent, ShortId.NewTemporaryName(".old"));
        try
        {
            Directory.CreateDirectory(temporary);
            // 项目文件去掉 repo/<相对路径> 前缀；同一提交的公共包保留 packages/ 前缀，动态导入不能读取更新后的包。
            if (ExtractFiles(snapshot, "repo/" + relativePath, temporary, false, ct) == 0)
                throw new IOException("资源目录为空，不能准备空项目。");
            if (snapshot.DirectoryExists("packages"))
                ExtractFiles(snapshot, "packages", temporary, true, ct);
            var manifest = ValidateJavaScriptProject(temporary);
            if (Directory.Exists(directory))
            {
                // 按旧、新清单的并集保存进度，版本切换时不丢失旧版本声明的数据。
                var previous = Manifest.FromJson(File.ReadAllText(Path.Combine(directory, "manifest.json")));
                var patterns = previous.SavedFiles.Concat(manifest.SavedFiles).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                foreach (var source in EnumerateSourceFiles(directory, ct))
                {
                    var relative = Path.GetRelativePath(directory, source).Replace('\\', '/');
                    if (relative is "manifest.json" or "main.js" || !patterns.Any(pattern => MatchesSavedFile(pattern, relative))) continue;
                    var target = SafeCombine(temporary, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(source, target, true);
                }
            }
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(directory)) Directory.Move(directory, backup);
            try { Directory.Move(temporary, directory); }
            catch { if (Directory.Exists(backup)) Directory.Move(backup, directory); throw; }
            if (Directory.Exists(backup)) DeleteOwnedDirectory(backup);
        }
        finally { if (Directory.Exists(temporary)) DeleteOwnedDirectory(temporary); }
    }

    /// <summary>沿用 saved_files 的目录与通配符语义，禁止保存路径跳出项目。</summary>
    private static bool MatchesSavedFile(string pattern, string relative)
    {
        pattern = pattern.Replace('\\', '/');
        while (pattern.StartsWith("./", StringComparison.Ordinal)) pattern = pattern[2..];
        if (pattern.StartsWith('/') || pattern.Contains(':') || pattern.Split('/').Any(p => p == ".."))
            throw new IOException("saved_files 包含不安全的路径。");
        return relative.StartsWith(pattern.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase)
               || FileSystemName.MatchesSimpleExpression(pattern, relative, true);
    }

    /// <summary>
    /// 读取 JS 项目根目录下的封面图片 cover.png，不写入磁盘。
    /// 没有封面、图片无法读取或过大的项目不在结果中，由界面使用自动封面。
    /// </summary>
    /// <param name="repositoryId">仓库 ID</param>
    /// <param name="projectPaths">JS 项目相对仓库 repo/ 内容目录的路径</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>以项目路径为键的图片原始内容</returns>
    public async Task<IReadOnlyDictionary<string, byte[]>> ReadCoversAsync(string repositoryId,
        IReadOnlyList<string> projectPaths, CancellationToken ct = default)
    {
        using var snapshot = await OpenCurrentAsync(repositoryId, ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var covers = new Dictionary<string, byte[]>();
            foreach (var projectPath in projectPaths)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var path = "repo/" + projectPath + "/" + CoverFileName;
                    if (!snapshot.FileExists(path)) continue;
                    var bytes = snapshot.ReadBytes(path);
                    if (bytes.Length <= MaxCoverBytes) covers[projectPath] = bytes;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // 封面只用于展示，单个项目读取失败不影响其他项目
                }
            }
            return covers;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 预览仅提取清单、设置和 README 到一次性目录 <c>Previews\pv_xxxxxxxx</c>，不提取完整项目。
    /// 打开 HTML 设置页时再提取整个设置页目录，并检查文件数与大小上限。
    /// 调用方持有返回的租约，直到界面不再读取 README 或设置页；进程崩溃残留的预览目录暂不清理。
    /// </summary>
    public async Task<ScriptPreviewLease> PreparePreviewAsync(ScriptResourceReference reference, CancellationToken ct = default,
        bool includeSettingsPage = false)
    {
        reference.Validate();
        using var snapshot = await OpenCurrentAsync(reference.RepositoryId, ct).ConfigureAwait(false);
        var root = "repo/" + reference.RelativePath;
        // 每次预览使用独立目录，切换选择时旧租约单独释放，不需要预览锁。
        var directory = Path.Combine(RootDirectory, "Previews", ShortId.Create("pv", 8));
        return await Task.Run(() =>
        {
            try
            {
                Directory.CreateDirectory(directory);
                WritePreview("manifest.json");
                var manifest = Manifest.FromJson(File.ReadAllText(Path.Combine(directory, "manifest.json")));
                if (!string.IsNullOrWhiteSpace(manifest.SettingsUi)) WritePreview(manifest.SettingsUi);
                if (snapshot.FileExists(root + "/README.md")) WritePreview("README.md");
                if (includeSettingsPage && !string.IsNullOrWhiteSpace(manifest.SettingsHtml))
                {
                    var entry = ScriptSettingsHtmlPage.NormalizeEntry(manifest.SettingsHtml);
                    var slash = entry.LastIndexOf('/');
                    var files = snapshot.EnumerateFiles(slash < 0 ? root : root + "/" + entry[..slash]);
                    ScriptSettingsHtmlPage.CheckLimits(files.Select(file => file.Length).ToArray());
                    foreach (var file in files) WritePreview(file.Path[(root.Length + 1)..]);
                }
                ct.ThrowIfCancellationRequested();
                return new ScriptPreviewLease(directory, () => TryDeleteOwnedDirectory(directory));
            }
            catch
            {
                TryDeleteOwnedDirectory(directory);
                throw;
            }

            // 只写本次表单需要的文件，入口、模块和图片留到运行时准备工作目录再提取。
            void WritePreview(string relative)
            {
                ct.ThrowIfCancellationRequested();
                var path = SafeCombine(directory, relative);
                var bytes = snapshot.ReadBytes(root + "/" + ScriptRepositorySnapshot.NormalizePath(relative));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, bytes);
            }
        }, ct).ConfigureAwait(false);
    }
}
