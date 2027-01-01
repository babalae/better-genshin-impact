using System.Runtime.InteropServices;
using BetterGenshinImpact.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.CoreTests;

/// <summary>
/// 覆盖升级后清理根目录残留的 .NET 运行库（Docs/design/patch-plugin.md 第 4 节）。
/// </summary>
public sealed class LegacyDataCleanerTests : IDisposable
{
    /// <summary>
    /// 残留的运行库之一。
    /// </summary>
    private const string LegacyFile = "wpfgfx_cor3.dll";

    /// <summary>
    /// 本测试独占的程序目录。
    /// </summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bettergi-legacy-cleaner-test-" + Guid.NewGuid().ToString("N"));

    /// <summary>
    /// 创建程序目录。
    /// </summary>
    public LegacyDataCleanerTests() => Directory.CreateDirectory(_root);

    /// <summary>
    /// 临时目录，与正式路径一样在程序目录内。
    /// </summary>
    private string TempDirectory => Path.Combine(_root, "Data", "Temp");

    /// <summary>
    /// 删除程序目录。
    /// </summary>
    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>
    /// 自带 dotnet 目录时移走残留的运行库，包括已被进程加载、不能直接删除的文件；其他文件不动。
    /// </summary>
    [Fact]
    public void MoveLegacyRuntimeFiles_MovesLoadedLibrary()
    {
        Directory.CreateDirectory(Path.Combine(_root, "dotnet"));
        File.WriteAllText(Path.Combine(_root, "onnxruntime.dll"), "保留");
        var path = Path.Combine(_root, LegacyFile);
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), path);
        var library = NativeLibrary.Load(path);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => File.Delete(path));

            Assert.True(LegacyDataCleaner.MoveLegacyRuntimeFiles(_root, TempDirectory, NullLogger.Instance));

            Assert.False(File.Exists(path));
            Assert.Equal(LegacyFile, Path.GetFileName(Assert.Single(Directory.GetFiles(TempDirectory, "*", SearchOption.AllDirectories))));
            Assert.True(File.Exists(Path.Combine(_root, "onnxruntime.dll")));
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    /// <summary>
    /// 没有 dotnet 目录时（自包含版本），根目录的运行库仍在使用，不能移走。
    /// </summary>
    [Fact]
    public void MoveLegacyRuntimeFiles_KeepsFilesOfSelfContainedBuild()
    {
        File.WriteAllText(Path.Combine(_root, LegacyFile), "使用中");

        Assert.True(LegacyDataCleaner.MoveLegacyRuntimeFiles(_root, TempDirectory, NullLogger.Instance));

        Assert.True(File.Exists(Path.Combine(_root, LegacyFile)));
    }
}
