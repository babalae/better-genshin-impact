using System.Collections.Generic;
using BetterGenshinImpact.Infrastructure.Storage;

namespace BetterGenshinImpact.GameTask.MapMask.Track;

/// <summary>
/// 把移动轨迹登记为存储区域。轨迹是用户数据，只在用户确认后清除，不参与一键清理；正在录制的文件被占用，清除时自动跳过
/// </summary>
public sealed class MapTrackStorageAreaProvider : IStorageAreaProvider
{
    /// <inheritdoc />
    public IEnumerable<StorageArea> GetAreas()
    {
        yield return new StorageArea("user:map-track", "移动轨迹", StorageGroup.UserData, [MapTrackRecorder.DefaultDirectory])
        {
            Description = "地图遮罩记录的行走路线和动作",
            CleanupEffect = "删除后无法找回",
            RequiresConfirmation = true,
            IncludedInQuickCleanup = false,
        };
    }
}
