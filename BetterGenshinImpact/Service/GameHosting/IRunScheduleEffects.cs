using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 运行调度对用户和电脑的影响。单元测试替换它，避免发送通知或关机。
/// </summary>
public interface IRunScheduleEffects
{
    /// <summary>通知用户有账号需要处理，例如需要登录或已经跳过。</summary>
    /// <param name="message">完整说明</param>
    void NotifyAttention(string message);

    /// <summary>全部账号做完后关机或关闭软件；关闭游戏由运行调度自己处理。</summary>
    /// <param name="action">要执行的操作，可以包含多项</param>
    Task FinishAsync(PuloniaCompletionAction action);
}
