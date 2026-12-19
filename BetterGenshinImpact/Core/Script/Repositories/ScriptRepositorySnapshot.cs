using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using LibGit2Sharp;

namespace BetterGenshinImpact.Core.Script.Repositories;

/// <summary>
/// 一次本机仓库当前内容的读取会话；Git 仓库读取当前提交的内容树，文件式仓库直接读取磁盘，两者提供相同的路径语义。
/// 会话期间持有来源锁，用完应立即释放，不能在任务执行期间长期持有。
/// </summary>
public sealed class ScriptRepositorySnapshot : IDisposable
{
    /// <summary>当前 Git 来源，随读取会话释放。</summary>
    private readonly Repository? _repository;
    /// <summary>打开会话时的 Git 内容树。</summary>
    private readonly Tree? _tree;
    /// <summary>Git 资源展示提交时间，避免用纪元时间误导用户。</summary>
    private readonly DateTime _commitTime;
    /// <summary>文件式来源的根目录，直接读取磁盘；Git 来源为空。</summary>
    private readonly string? _directory;
    /// <summary>当前来源会话持有更新锁，避免读取时被重置或重新克隆。</summary>
    private readonly IDisposable? _sourceAccess;
    /// <summary>列表中缺少时间时使用的来源提交或索引文件时间。</summary>
    public DateTime LastWriteTime => _commitTime;
    /// <summary>来源仓库注册。</summary>
    public ScriptRepositoryRegistration Registration { get; }
    /// <summary>本次读取的来源修订：Git 为提交哈希，文件式为 repo.json 的内容哈希；只用于判断资源索引缓存是否过期。</summary>
    public string Revision { get; }

    /// <summary>打开 Git 来源的一个提交；来源锁由读取会话接管，不复制 Git 对象。</summary>
    internal ScriptRepositorySnapshot(ScriptRepositoryRegistration registration, Repository repository, Commit commit, IDisposable sourceAccess)
    {
        Registration = registration;
        Revision = commit.Sha;
        _repository = repository;
        _tree = commit.Tree;
        _commitTime = commit.Committer.When.UtcDateTime;
        _sourceAccess = sourceAccess;
    }

    /// <summary>打开文件式来源；来源锁由读取会话接管，正文在读取时直接访问磁盘。</summary>
    internal ScriptRepositorySnapshot(ScriptRepositoryRegistration registration, string revision, IDisposable sourceAccess)
    {
        Registration = registration;
        Revision = revision;
        _directory = registration.Directory;
        _commitTime = File.GetLastWriteTimeUtc(Path.Combine(_directory, "repo.json"));
        _sourceAccess = sourceAccess;
    }

    /// <summary>统一仓库相对路径并拒绝 Windows 特殊路径、父级跳转和链接逃逸。</summary>
    public static string NormalizePath(string path)
    {
        if (path is null || path.Length > 2000 || Path.IsPathRooted(path))
            throw new ArgumentException("仓库路径必须是相对路径。");
        path = path.Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        if (path is "" or ".") return string.Empty;
        var segments = path.Split('/');
        if (segments.Any(part => part is "" or "." or ".." || part.EndsWith('.') || part.EndsWith(' ')
            || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || System.Text.RegularExpressions.Regex.IsMatch(part, "^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\\.|$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
            throw new ArgumentException("仓库路径包含不安全或无法提取的名称。");
        return string.Join('/', segments);
    }

    /// <summary>查找 Git 内容树中的路径，不允许通过符号链接读取内容。</summary>
    private TreeEntry? GetGitEntry(string path)
    {
        var entry = _tree?[path];
        if (entry?.Mode == Mode.SymbolicLink || entry?.Mode == Mode.GitLink)
            throw new IOException("仓库资源不能是符号链接或子模块。");
        return entry;
    }

    /// <summary>定位文件式来源中的路径；路径中任何一级是链接时拒绝访问，避免读到仓库目录以外。</summary>
    private string ResolveSourcePath(string path)
    {
        var current = _directory!;
        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (Path.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("仓库不能包含重解析点。");
        }
        return current;
    }

    /// <summary>检查普通文件是否存在。</summary>
    public bool FileExists(string path)
    {
        path = NormalizePath(path);
        return _directory is not null ? File.Exists(ResolveSourcePath(path))
            : GetGitEntry(path)?.TargetType == TreeEntryTargetType.Blob;
    }

    /// <summary>检查资源目录是否存在。</summary>
    public bool DirectoryExists(string path)
    {
        path = NormalizePath(path);
        if (path.Length == 0) return true;
        return _directory is not null ? Directory.Exists(ResolveSourcePath(path))
            : GetGitEntry(path)?.TargetType == TreeEntryTargetType.Tree;
    }

    /// <summary>读取原始文件字节；缺失文件必须明确失败。</summary>
    public byte[] ReadBytes(string path)
    {
        using var stream = OpenRead(path);
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>打开文件流，提取过程直接流式复制，避免整份资源驻留内存；缺失时明确失败。</summary>
    internal Stream OpenRead(string path)
    {
        path = NormalizePath(path);
        if (!FileExists(path))
            throw new FileNotFoundException($"本机仓库“{Registration.Name}”中不存在资源：{path}，可能已在同步时被移除。");
        return _directory is not null ? File.OpenRead(ResolveSourcePath(path))
            : ((Blob)GetGitEntry(path)!.Target).GetContentStream();
    }

    /// <summary>按 BOM 自动识别文本，与现有脚本文件读取语义一致。</summary>
    public string ReadText(string path)
    {
        using var stream = new MemoryStream(ReadBytes(path));
        using var reader = new StreamReader(stream, Encoding.UTF8, true);
        return reader.ReadToEnd();
    }

    /// <summary>有限枚举目录下的普通文件，不读取正文；目录缺失、过深或超出上限时抛出异常，不返回部分结果。</summary>
    public IReadOnlyList<ScriptRepositoryEntry> EnumerateFiles(string path)
    {
        path = NormalizePath(path);
        if (!DirectoryExists(path))
            throw new DirectoryNotFoundException($"本机仓库“{Registration.Name}”中不存在目录：{path}，可能已在同步时被移除。");
        var result = new List<ScriptRepositoryEntry>();
        if (_directory is not null)
        {
            foreach (var file in ScriptRepositoryStore.EnumerateSourceFiles(ResolveSourcePath(path), CancellationToken.None))
            {
                var info = new FileInfo(file);
                result.Add(new ScriptRepositoryEntry(Path.GetRelativePath(_directory, file).Replace('\\', '/'),
                    info.Length, info.LastWriteTimeUtc));
            }
        }
        else Visit(path.Length == 0 ? _tree! : (Tree)GetGitEntry(path)!.Target, path, 0);
        return result.OrderBy(e => e.Path, StringComparer.Ordinal).ToArray();

        // Git 对象仅在会话内使用，返回 DTO 不能携带已经释放的原生对象。
        void Visit(Tree tree, string prefix, int depth)
        {
            if (depth > 64) throw new IOException("仓库目录层级超过安全上限。");
            foreach (var entry in tree)
            {
                var name = NormalizePath((prefix.Length == 0 ? "" : prefix + "/") + entry.Name);
                if (entry.Mode is Mode.SymbolicLink or Mode.GitLink) continue;
                if (entry.Target is Tree child) Visit(child, name, depth + 1);
                else if (entry.Target is Blob blob)
                {
                    if (result.Count >= ScriptRepositoryStore.MaxSourceFileCount) throw new IOException("仓库文件数量超过安全上限。");
                    result.Add(new ScriptRepositoryEntry(name, blob.Size, _commitTime));
                }
            }
        }
    }

    /// <summary>释放读取会话拥有的 Git 对象和来源锁。</summary>
    public void Dispose()
    {
        _repository?.Dispose();
        _sourceAccess?.Dispose();
    }
}
