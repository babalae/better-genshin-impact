using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BetterGenshinImpact.Helpers;

namespace BetterGenshinImpact.Service.Instance;

/// <summary>
/// 启动后台进程使用的程序和参数。
/// </summary>
internal static class BackgroundProcessArguments
{
    /// <summary>
    /// 组合启动后台进程的程序路径和参数。
    /// </summary>
    /// <param name="instanceType">后台进程的种类</param>
    /// <param name="accountId">所属账号</param>
    public static (string FileName, IReadOnlyList<string> Arguments) Create(BetterGiInstanceType instanceType, string accountId)
    {
        var fileName = Path.GetFullPath(Environment.ProcessPath ?? throw new InvalidOperationException("无法取得 BetterGI 程序路径。"));
        var arguments = new List<string>();

        // 通过 dotnet BetterGI.dll 运行时，入口改为 dotnet，参数前加入口程序集路径
        if (string.Equals(Path.GetFileNameWithoutExtension(fileName), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var entryAssemblyPath = Assembly.GetEntryAssembly()?.Location;
            if (string.IsNullOrWhiteSpace(entryAssemblyPath))
            {
                throw new InvalidOperationException("无法取得 BetterGI 入口程序集路径。");
            }

            arguments.Add(Path.GetFullPath(entryAssemblyPath));
        }

        arguments.AddRange([
            CommandLineOptions.InstanceArgument, instanceType == BetterGiInstanceType.ChildSession ? "childSession" : "webview",
            CommandLineOptions.InstanceAccountArgument, accountId
        ]);
        // 主程序以安全模式运行时，它启动的后台进程同样不加载补丁插件
        if (CommandLineOptions.Instance.SafeMode)
        {
            arguments.Add(CommandLineOptions.SafeModeArgument);
        }

        return (fileName, arguments);
    }
}
