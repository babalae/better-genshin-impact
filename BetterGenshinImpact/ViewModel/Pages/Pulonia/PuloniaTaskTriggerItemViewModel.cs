using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using BetterGenshinImpact.Model;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>触发器列表项，将已保存配置与最新调度反馈分开展示。</summary>
public partial class PuloniaTaskTriggerItemViewModel : ObservableObject
{
    /// <summary>配置的独立副本。</summary>
    public PuloniaTaskTrigger Trigger { get; }
    /// <summary>卡片的已保存启用状态；开关通过页面命令独立提交，不双向回写编辑草稿。</summary>
    public bool Enabled => Trigger.Enabled;
    /// <summary>是否为快捷键触发，决定列表图标。</summary>
    public bool IsHotkey => Trigger.Kind == PuloniaTaskTriggerKind.Hotkey;
    /// <summary>名称：定时为时间规则的普通话描述，快捷键为按键与类型。</summary>
    public string Title => IsHotkey ? $"{Trigger.DisplayText}（{Trigger.HotkeyType.ToLocalizedName()}）" : Trigger.DisplayText;
    /// <summary>游标状态和下次执行时间。</summary>
    [ObservableProperty] private string _runtimeText = I18nService.Instance.Translate("正在读取运行状态…");
    /// <summary>为谁运行，例如“大号、小号 · 同时运行”；只有一个账号时为空。</summary>
    [ObservableProperty] private string _accountsText = "";
    /// <summary>建立不影响编辑模型的列表项。</summary>
    /// <param name="trigger">触发器</param>
    /// <param name="accounts">账号列表；还没有读取时为空</param>
    public PuloniaTaskTriggerItemViewModel(PuloniaTaskTrigger trigger, IReadOnlyList<PuloniaGenshinAccountProfile> accounts)
    {
        Trigger = trigger.Clone();
        SetAccounts(accounts);
    }
    /// <summary>账号列表读取完成或变化后更新为谁运行。</summary>
    /// <param name="accounts">账号列表</param>
    public void SetAccounts(IReadOnlyList<PuloniaGenshinAccountProfile> accounts)
    {
        var names = Trigger.Accounts.Select(id => accounts.FirstOrDefault(account => account.Id == id)?.Name).OfType<string>().ToArray();
        AccountsText = accounts.Count < 2 ? ""
            : names.Length == 0 ? IsHotkey ? I18nService.Instance.Translate("眼前的游戏") : accounts[0].Name
            : string.Join("、", names) + (names.Length < 2 ? "" : Trigger.RunMode == PuloniaAccountRunMode.Parallel ? I18nService.Instance.Translate(" · 同时运行") : I18nService.Instance.Translate(" · 依次运行"));
    }
    /// <summary>确认取消或校验失败后让单向绑定恢复真实开关值，不留下误导性的选中外观。</summary>
    public void RefreshEnabledBinding() => OnPropertyChanged(nameof(Enabled));
    /// <summary>只显示与当前配置版本一致的反馈，禁用配置不伪称将执行。</summary>
    /// <param name="status">运行期反馈；还没有时为空</param>
    public void Update(PuloniaTaskTriggerStatus? status)
    {
        if (!Trigger.Enabled) { RuntimeText = I18nService.Instance.Translate("未启用"); return; }
        if (status is null || status.TriggerActivatedAtUtc != Trigger.ActivatedAtUtc) { RuntimeText = I18nService.Instance.Translate("已保存，稍后开始生效。"); return; }
        var parts = new List<string>();
        // 正常等待时只显示下次时间，其余状态写明结果和原因
        if (status.RunStatus is not null || status.Outcome != PuloniaTaskTriggerOutcome.Waiting)
            parts.Add(GetStatusText(status) + (string.IsNullOrEmpty(status.Message) ? "" : " · " + status.Message));
        if (status.NextOccurrenceUtc is { } utc)
            parts.Add(I18nService.Instance.Translate("下次 ") + FormatServerTime(utc));
        if (parts.Count == 0)
            parts.Add(I18nService.Instance.Translate("已启用"));
        RuntimeText = string.Join("\n", parts);
    }

    /// <summary>按触发器的服务器时区显示时间；与本机时区不同时附上时差，避免按本机时钟误判。</summary>
    /// <param name="utc">执行时间</param>
    private string FormatServerTime(DateTimeOffset utc)
    {
        var server = utc.ToOffset(PuloniaTaskSchedule.GetUtcOffset(Trigger.ServerTimeZone));
        return server.ToString(server.Offset == TimeZoneInfo.Local.GetUtcOffset(utc) ? "MM-dd HH:mm" : "MM-dd HH:mm zzz");
    }

    /// <summary>把结果类别或关联运行状态映射为界面文案；文案只用于展示，不参与逻辑判断。</summary>
    private static string GetStatusText(PuloniaTaskTriggerStatus status) => status.RunStatus switch
    {
        PuloniaTaskRunStatus.Queued => I18nService.Instance.Translate("已排队"),
        PuloniaTaskRunStatus.Running => I18nService.Instance.Translate("运行中"),
        PuloniaTaskRunStatus.Cancelling => I18nService.Instance.Translate("停止中"),
        PuloniaTaskRunStatus.Succeeded => I18nService.Instance.Translate("已完成"),
        PuloniaTaskRunStatus.Failed => I18nService.Instance.Translate("已失败"),
        PuloniaTaskRunStatus.Cancelled => I18nService.Instance.Translate("已取消"),
        PuloniaTaskRunStatus.Expired => I18nService.Instance.Translate("已过期"),
        PuloniaTaskRunStatus.Interrupted => I18nService.Instance.Translate("已中断"),
        PuloniaTaskRunStatus.NeedsAttention => I18nService.Instance.Translate("待处理"),
        _ => status.Outcome switch
        {
            PuloniaTaskTriggerOutcome.Waiting => I18nService.Instance.Translate("等待"),
            PuloniaTaskTriggerOutcome.Submitted => I18nService.Instance.Translate("已排队"),
            PuloniaTaskTriggerOutcome.Missed => I18nService.Instance.Translate("已过期"),
            PuloniaTaskTriggerOutcome.Merged => I18nService.Instance.Translate("已合并"),
            _ => I18nService.Instance.Translate("准备失败")
        }
    };
}
