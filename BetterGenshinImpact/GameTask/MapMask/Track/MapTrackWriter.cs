using System;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace BetterGenshinImpact.GameTask.MapMask.Track;

/// <summary>
/// 写一个轨迹文件（JSONL）。每写一行立即交给系统，程序崩溃时最多丢最后一行
/// </summary>
internal sealed class MapTrackWriter : IDisposable
{
    /// <summary>
    /// 文件写入器
    /// </summary>
    private readonly StreamWriter _writer;

    /// <summary>
    /// 创建文件并写入文件头
    /// </summary>
    /// <param name="directory">轨迹目录，不存在时创建</param>
    /// <param name="start">开始时间</param>
    /// <param name="appVersion">BetterGI 版本</param>
    /// <param name="isJumpSupported">能否识别跳跃</param>
    public MapTrackWriter(string directory, DateTimeOffset start, string? appVersion, bool isJumpSupported)
    {
        var id = Guid.NewGuid();
        Directory.CreateDirectory(directory);
        FilePath = Path.Combine(directory, $"{start.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}_{id.ToString("N")[..8]}.jsonl");

        // 不共享删除和写入：在存储空间中清除时，正在录制的文件会被跳过
        var stream = new FileStream(FilePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        try
        {
            Write(new MapTrackHeadLine
            {
                Id = id.ToString(),
                Start = start.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
                AppVersion = appVersion,
                IsJumpSupported = isJumpSupported,
            });
        }
        catch
        {
            // 构造失败时调用方拿不到实例，需要在这里关闭文件
            stream.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 文件的完整路径
    /// </summary>
    public string FilePath { get; }

    /// <summary>
    /// 写入一行
    /// </summary>
    public void Write(MapTrackLine line) => _writer.WriteLine(JsonConvert.SerializeObject(line, Formatting.None));

    /// <summary>
    /// 关闭文件
    /// </summary>
    public void Dispose() => _writer.Dispose();
}
