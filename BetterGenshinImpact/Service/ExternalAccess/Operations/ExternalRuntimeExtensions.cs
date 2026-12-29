using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Service.ExternalAccess.Core;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>需要截图器的操作共用的检查。</summary>
internal static class ExternalRuntimeExtensions
{
    /// <summary>取得当前运行环境。</summary>
    /// <param name="service">运行环境服务。</param>
    /// <exception cref="ExternalAccessException">游戏没有打开，或正在打开。</exception>
    public static GameRuntime RequireCurrent(this GameRuntimeService service) => service.Current
        ?? throw new ExternalAccessException(ExternalErrorCodes.RuntimeNotRunning, "现在不能截图和操作，游戏没有打开，或正在打开。");
}
