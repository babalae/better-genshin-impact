using BetterGenshinImpact.ViewModel.Pages;

namespace BetterGenshinImpact.ViewModel.Message;

/// <summary>
/// 请求设置页展开并定位到遮罩样式中的指定分组（如从触发器设置页跳转到剧情简介样式）
/// </summary>
/// <param name="Kind">目标分组</param>
public sealed record OverlaySettingsFocusMessage(OverlayStyleSettingGroupKind Kind);
