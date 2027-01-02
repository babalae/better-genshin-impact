using System;
using System.ComponentModel;
using OpenCvSharp;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Runtime.WebPage;

/// <summary>
/// 主程序中的网页版云原神画面，用于启动页的预览。直接读取页面写入的视频流内存，不经过后台进程的截图和命名管道；
/// 画面不遮盖 UID，只用于显示，不能发到外部
/// </summary>
public sealed class WebPageVideoView : IDisposable
{
    /// <summary>读取和释放不能同时进行</summary>
    private readonly object _lock = new();

    /// <summary>后台进程交来的共享内存</summary>
    private readonly Kernel32.SafeHSECTION _section;

    /// <summary>共享内存在本进程中的地址，释放后为 0</summary>
    private nint _memory;

    /// <summary>共享内存中的画面</summary>
    private readonly WebPageVideoFrames _frames = new();

    /// <summary>原始大小的画面，重复使用，避免每帧重新分配</summary>
    private readonly Mat _frame = new();

    /// <summary>上次读到的画面序号</summary>
    private int _sequence;

    /// <summary>
    /// 打开后台进程交来的共享内存
    /// </summary>
    /// <param name="section">在本进程中有效的句柄，由 <see cref="WebPageVideoBridge.ShareWith"/> 得到，所有权交给本对象</param>
    /// <exception cref="Win32Exception">无法打开</exception>
    public WebPageVideoView(nint section)
    {
        _section = new Kernel32.SafeHSECTION(section, true);
        _memory = Kernel32.MapViewOfFile(_section, Kernel32.FILE_MAP.FILE_MAP_READ | Kernel32.FILE_MAP.FILE_MAP_WRITE,
            0, 0, WebPageVideoFrames.TotalBytes);
        if (_memory == 0)
        {
            var error = new Win32Exception();
            _section.Dispose();
            throw error;
        }

        _frames.Join(_memory);
    }

    /// <summary>
    /// 读取上次之后的新画面，可在任意线程调用
    /// </summary>
    /// <param name="image">写入 BGR 画面：显示得小时长宽各缩小一半，否则为原始大小</param>
    /// <param name="displayWidth">显示的宽度，单位为屏幕像素</param>
    /// <returns>没有新画面时为 false，<paramref name="image"/> 不变</returns>
    public bool Read(Mat image, int displayWidth)
    {
        lock (_lock)
        {
            if (_memory == 0 || !_frames.ReadNext(_frame, ref _sequence))
            {
                return false;
            }

            // 只用这两种大小：正好缩小一半不到 1 ms，其他比例慢得多，交给显示时缩放
            if (displayWidth > _frame.Width / 2)
            {
                _frame.CopyTo(image);
            }
            else
            {
                Cv2.Resize(_frame, image, new Size(_frame.Width / 2, _frame.Height / 2), 0, 0, InterpolationFlags.Area);
            }

            return true;
        }
    }

    /// <summary>
    /// 停止读取。后台进程和页面的使用不受影响
    /// </summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_memory == 0)
            {
                return;
            }

            _frames.Detach();
            Kernel32.UnmapViewOfFile(_memory);
            _memory = 0;
            _section.Dispose();
            _frame.Dispose();
        }
    }
}
