using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;

namespace BetterGenshinImpact.Service.Agent.Source;

/// <summary>一个源码文件。</summary>
/// <param name="path">相对仓库根目录的路径，以 / 分隔。</param>
/// <param name="open">打开文件内容。</param>
public sealed class AgentSourceFile(string path, Func<Stream> open)
{
    /// <summary>相对仓库根目录的路径，以 / 分隔。</summary>
    public string Path { get; } = path;

    /// <summary>逐行读取。</summary>
    public IEnumerable<string> ReadLines()
    {
        using var reader = new StreamReader(open());
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }
}

/// <summary>
/// 当前版本的源码。发布版从程序内嵌的压缩包读取（由项目文件的 EmbedAgentSource 目标打包），Debug 直接读取仓库目录。
/// 每次使用时重新打开，不在内存中保留。
/// </summary>
public sealed class AgentSourceArchive : IDisposable
{
    /// <summary>内嵌压缩包的资源名，与项目文件一致。</summary>
    private const string ResourceName = "BetterGenshinImpact.AgentSource.zip";

    /// <summary>仓库中可以读取的目录，与项目文件打包的范围一致。</summary>
    private static readonly string[] SourceDirectories =
        ["BetterGenshinImpact", "Fischless.GameCapture", "Fischless.HotkeyCapture", "Fischless.WindowsInput"];

    /// <summary>内嵌的压缩包；读取仓库目录时为 null。</summary>
    private readonly ZipArchive? _archive;

    /// <summary>全部源码文件，按路径排序。</summary>
    public IReadOnlyList<AgentSourceFile> Files { get; }

    /// <summary>使用指定的文件。</summary>
    private AgentSourceArchive(ZipArchive? archive, IEnumerable<AgentSourceFile> files)
    {
        _archive = archive;
        Files = files.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>打开当前版本的源码。</summary>
    /// <exception cref="InvalidOperationException">程序没有内嵌源码，也找不到仓库目录。</exception>
    public static AgentSourceArchive Open()
        => typeof(AgentSourceArchive).Assembly.GetManifestResourceStream(ResourceName) is { } stream
            ? OpenZip(stream)
            : FindRepository() is { } repository
                ? OpenDirectory(repository)
                : throw new InvalidOperationException("这个版本没有附带源码。");

    /// <summary>打开源码压缩包。</summary>
    internal static AgentSourceArchive OpenZip(Stream stream)
    {
        var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        return new AgentSourceArchive(archive, archive.Entries.Where(entry => entry.Name.Length > 0)
            .Select(entry => new AgentSourceFile(entry.FullName.Replace('\\', '/'), entry.Open)));
    }

    /// <summary>打开仓库目录。</summary>
    private static AgentSourceArchive OpenDirectory(string root)
        => new(null, from directory in SourceDirectories
            let path = Path.Combine(root, directory)
            where Directory.Exists(path)
            from file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
            where Path.GetExtension(file) is ".cs" or ".xaml"
            let relative = Path.GetRelativePath(root, file).Replace('\\', '/')
            where !relative.Contains("/obj/", StringComparison.OrdinalIgnoreCase) && !relative.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
            select new AgentSourceFile(relative, () => File.OpenRead(file)));

    /// <summary>按编译时本文件的位置找到仓库根目录；程序不在编译它的电脑上运行时为 null。</summary>
    private static string? FindRepository([CallerFilePath] string filePath = "")
    {
        // 本文件位于 BetterGenshinImpact/Service/Agent/Source
        var root = Path.GetFullPath(Path.Combine(filePath, "..", "..", "..", "..", ".."));
        return File.Exists(filePath) && Directory.Exists(Path.Combine(root, SourceDirectories[0])) ? root : null;
    }

    /// <inheritdoc />
    public void Dispose() => _archive?.Dispose();
}
