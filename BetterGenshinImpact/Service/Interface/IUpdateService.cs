using BetterGenshinImpact.Model;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Interface;

public interface IUpdateService
{
    /// <summary>
    /// I will check the update and completed the update if needed
    /// </summary>
    /// <returns></returns>
    public Task CheckUpdateAsync(UpdateOption option);

    /// <summary>
    /// 查询最新的稳定版本，不提示、不更新
    /// </summary>
    /// <returns>版本号；查询失败或当前设备不在灰度范围内时为空字符串</returns>
    public Task<string> GetLatestStableVersionAsync();
}
