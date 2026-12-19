using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Media;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.Instance;
using CommunityToolkit.Mvvm.ComponentModel;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.ViewModel;

/// <summary>
/// 标题栏胶囊中一个实例正在做什么，本窗口与各在线子实例共用：正在运行时显示账户头像和任务名，否则显示实例图标。
/// 账户只在运行期间和实例有关系；账户目录只有一个账户时不显示账户。
/// </summary>
/// <param name="instanceName">实例显示名</param>
/// <param name="instanceType">实例类型，决定图标</param>
public sealed partial class InstanceActivity(string instanceName, BetterGiInstanceType instanceType) : ObservableObject
{
    /// <summary>账户头像底色，按账户在目录中的顺序取用，账户较多时循环。</summary>
    private static readonly Brush[] AvatarBrushes =
        new[] { 0xDDB25A, 0x6FC7AE, 0xB39AE6, 0xE58C6E, 0x7FB2E5, 0xE58CB0 }.Select(CreateBrush).ToArray();

    /// <summary>实例显示名，如“云原神 · A”。</summary>
    public string InstanceName { get; } = instanceName;

    /// <summary>实例类型对应的图标。</summary>
    public SymbolRegular Icon { get; } = instanceType switch
    {
        BetterGiInstanceType.ChildSession => SymbolRegular.DesktopCursor24,
        BetterGiInstanceType.WebView => SymbolRegular.Globe24,
        _ => SymbolRegular.Desktop24
    };

    /// <summary>正在运行的 Pulonia 计划名；没有在运行的任务时为 null。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(ShortText))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string? _planName;

    /// <summary>本次运行的账户名称；没有运行、尚未确定账户或账户目录只有一个账户时为 null。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAccount))]
    [NotifyPropertyChangedFor(nameof(AvatarText))]
    [NotifyPropertyChangedFor(nameof(ShortText))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string? _accountName;

    /// <summary>账户头像底色。</summary>
    [ObservableProperty] private Brush _avatarBrush = AvatarBrushes[0];

    /// <summary>是否正在运行任务。</summary>
    public bool IsRunning => PlanName is not null;

    /// <summary>是否显示账户头像；不显示时用实例图标代替。</summary>
    public bool HasAccount => AccountName is not null;

    /// <summary>账户头像中的文字：名称的第一个字。</summary>
    public string AvatarText => AccountName is { } name ? StringInfo.GetNextTextElement(name) : "";

    /// <summary>胶囊收起时的文字：账户名，不显示账户时为任务名；没有运行时为实例名。</summary>
    public string ShortText => AccountName ?? PlanName ?? InstanceName;

    /// <summary>完整说明，如“小号 正在做 矿石采集”。只包含 Pulonia 的运行，因此不写“空闲”。</summary>
    public string StatusText => (PlanName, AccountName) switch
    {
        (null, _) => "没有在运行的任务",
        ({ } plan, null) => $"正在做 {plan}",
        ({ } plan, { } account) => $"{account} 正在做 {plan}"
    };

    /// <summary>
    /// 按最近读取的运行状态更新。
    /// </summary>
    /// <param name="planName">正在运行的计划名；没有运行时为 null</param>
    /// <param name="accountId">本次运行的账户 ID；没有确定时为 null</param>
    /// <param name="accounts">账户目录</param>
    internal void Update(string? planName, string? accountId, IReadOnlyList<PuloniaGenshinAccountProfile> accounts)
    {
        // 只有一个账户时不显示账户名和头像，不打扰只有一个账户的用户
        var account = planName is null || accounts.Count <= 1 ? null : accounts.FirstOrDefault(item => item.Id == accountId);
        if (account is not null)
            AvatarBrush = AvatarBrushes[accounts.TakeWhile(item => item.Id != account.Id).Count() % AvatarBrushes.Length];
        AccountName = account?.Name;
        PlanName = planName;
    }

    /// <summary>由 RGB 值建立冻结的画刷。</summary>
    /// <param name="rgb">颜色，如 0xDDB25A</param>
    private static Brush CreateBrush(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }
}
