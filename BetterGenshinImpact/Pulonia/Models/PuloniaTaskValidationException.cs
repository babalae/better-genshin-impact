using System;

namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 包含原计划或节点位置的校验错误，供界面定位和展示。
/// </summary>
public class PuloniaTaskValidationException : Exception
{
    /// <summary>
    /// 出错的计划、节点或参数路径。
    /// </summary>
    public string Location { get; }

    /// <summary>
    /// 创建可定位的校验错误。
    /// </summary>
    public PuloniaTaskValidationException(string location, string message, Exception? innerException = null)
        : base($"{location}：{message}", innerException)
    {
        Location = location;
    }
}

/// <summary>
/// 保存或删除时修订号已经变化，说明内容被其他窗口、实例或对外接口修改过。
/// </summary>
/// <param name="location">冲突的计划或方案 ID。</param>
/// <param name="message">说明。</param>
public sealed class PuloniaRevisionConflictException(string location, string message)
    : PuloniaTaskValidationException(location, message);
