using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BetterGenshinImpact.Helpers;

/// <summary>
/// 显示器信息
/// </summary>
/// <param name="Index">从 1 开始的序号，与 Unity 的 -monitor 参数一致</param>
/// <param name="IsPrimary">是否主显示器</param>
/// <param name="Width">当前分辨率（物理像素）</param>
/// <param name="Height">当前分辨率（物理像素）</param>
public sealed record DisplayMonitorInfo(int Index, bool IsPrimary, int Width, int Height);

public static class DisplayMonitorHelper
{
    private const int EnumCurrentSettings = -1;

    /// <summary>
    /// 枚举显示器及其当前分辨率。用 EnumDisplaySettings 读取，不受程序 DPI 缩放影响
    /// </summary>
    public static IReadOnlyList<DisplayMonitorInfo> GetMonitors()
    {
        var result = new List<DisplayMonitorInfo>();
        try
        {
            var screens = Screen.AllScreens;
            for (var i = 0; i < screens.Length; i++)
            {
                var screen = screens[i];
                var mode = new DevMode { dmSize = (short)Marshal.SizeOf<DevMode>() };
                var (width, height) = EnumDisplaySettings(screen.DeviceName, EnumCurrentSettings, ref mode)
                    ? (mode.dmPelsWidth, mode.dmPelsHeight)
                    : (screen.Bounds.Width, screen.Bounds.Height);
                result.Add(new DisplayMonitorInfo(i + 1, screen.Primary, width, height));
            }
        }
        catch (Exception e)
        {
            System.Diagnostics.Debug.WriteLine(e);
        }

        if (result.Count == 0)
        {
            var size = PrimaryScreen.WorkingArea;
            result.Add(new DisplayMonitorInfo(1, true, size.Width, size.Height));
        }

        return result;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DevMode devMode);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;

        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;

        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }
}
