using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.SettingSearch;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Agent.Tools;

/// <summary>打开页面或设置的参数。</summary>
/// <param name="Target">要打开什么。</param>
public sealed record OpenAppRequest(
    [property: Description("页面、设置或快捷键功能在软件中的名称，例如“截图方式”“任务计划”；不知道名称时写用户的说法")] string Target);

/// <summary>打开的结果。</summary>
/// <param name="Opened">打开了什么，从页面到设置逐级列出。</param>
/// <param name="Note">需要告诉用户的情况；没有时为 null。</param>
/// <param name="Others">名称相近的其他内容，打开的不是用户要的时可以改用它们。</param>
public sealed record OpenedAppDto(string Opened, string? Note, IReadOnlyList<string> Others);

/// <summary>在软件窗口中带用户打开页面和设置，只供助手使用。</summary>
/// <param name="navigator">打开页面和设置。</param>
public sealed class AgentAppOperations(IAgentNavigator navigator)
{
    /// <summary>最多查找多少个名称相近的内容。</summary>
    private const int MaxCount = 6;

    /// <summary>打开页面或设置。</summary>
    [ExternalOperation("app.open", ExternalPermission.Read, "在 BetterGI 窗口中打开一个页面，或找到一项设置并高亮，给用户看或让用户自己操作；返回打开了什么，以及名称相近的其他内容")]
    public Task<OpenedAppDto> OpenAsync(OpenAppRequest request) => ExternalDispatch.OnUiAsync(async () =>
    {
        var entries = await navigator.SearchAsync(request.Target, MaxCount);
        if (entries.Count == 0)
        {
            throw new KeyNotFoundException($"没有找到“{request.Target}”，请换一个更短的说法。");
        }

        var note = await navigator.OpenAsync(entries[0]) switch
        {
            SettingNavigationResult.Hidden => "这项设置现在没有显示，已高亮它所在的卡片；要先调整卡片中的其他选项，它才会出现。",
            SettingNavigationResult.NotFound => "页面已打开，但没有定位到这项设置。",
            _ => null
        };
        return new OpenedAppDto(Describe(entries[0]), note, entries.Skip(1).Select(Describe).ToArray());
    }).Unwrap();

    /// <summary>从页面到设置的各级名称。</summary>
    private static string Describe(SettingSearchEntry entry) => string.Join(" › ", entry.Path.Prepend(entry.PageTitle));
}
