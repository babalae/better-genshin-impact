using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BetterGenshinImpact.Service.Model.OverlayMetric;

/// <summary>
/// 读取当前进程的专用工作集（Private Working Set），与任务管理器默认“内存”列的口径一致。
/// </summary>
internal static class ProcessPrivateWorkingSetReader
{
    /// <summary>
    /// PROCESSINFOCLASS.ProcessVmCounters。
    /// </summary>
    private const int ProcessVmCounters = 3;

    /// <summary>
    /// GetCurrentProcess 返回的伪句柄，无需关闭。
    /// </summary>
    private static readonly IntPtr CurrentProcessHandle = new(-1);

    /// <summary>
    /// 读取当前进程的专用工作集字节数。
    /// </summary>
    /// <returns>专用工作集字节数；系统不支持（如旧版 Windows、Wine）时回退为工作集字节数。</returns>
    public static long GetCurrentProcessBytes()
    {
        // 1. 优先通过 VM_COUNTERS_EX2 直接取 PrivateWorkingSetSize，开销与读取普通进程计数器相同。
        var size = Marshal.SizeOf<VmCountersEx2>();
        var status = NtQueryInformationProcess(CurrentProcessHandle, ProcessVmCounters, out var counters, size, out _);
        if (status == 0 && counters.PrivateWorkingSetSize != UIntPtr.Zero)
        {
            return (long)counters.PrivateWorkingSetSize;
        }

        // 2. 不支持 EX2 结构时回退到工作集；它包含共享页，会比任务管理器略大，但量级一致。
        using var process = Process.GetCurrentProcess();
        return process.WorkingSet64;
    }

    /// <summary>
    /// VM_COUNTERS_EX2 结构，Windows 10 起支持；字段顺序必须与 ntdll 定义一致。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct VmCountersEx2
    {
        // 以下字段为 VM_COUNTERS_EX 部分，仅用于保证后续字段偏移正确。
        public UIntPtr PeakVirtualSize;
        public UIntPtr VirtualSize;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
        public UIntPtr PrivateUsage;

        /// <summary>
        /// 专用工作集字节数。
        /// </summary>
        public UIntPtr PrivateWorkingSetSize;

        /// <summary>
        /// 共享提交量，未使用，仅用于保证结构大小正确。
        /// </summary>
        public ulong SharedCommitUsage;
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle,
        int processInformationClass,
        out VmCountersEx2 processInformation,
        int processInformationLength,
        out int returnLength);
}
