using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Model;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>触发设置界面状态：执行预览、列表状态文字和新增草稿；不启动主程序，不注册热键。</summary>
public sealed class PuloniaPlanTriggersViewModelTests : IDisposable
{
    /// <summary>本测试独占的目录，不接触用户真实数据。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-" + ShortId.Create(null, 8));

    /// <summary>定时预览给出规则、运行位置和接下来五次时间；配置无效时只显示原因并阻止保存。</summary>
    [Fact]
    public void Preview_ShowsNextRunsOrError()
    {
        var editor = new PuloniaTaskTriggerEditorViewModel(new PuloniaTaskTrigger { Cron = "0 4 * * *" }, new PuloniaTaskPlan());
        Assert.Equal(("每天 04:00", "整个计划 · 主实例 · 服务器时间 UTC+8", "", true),
            (editor.PreviewTitle, editor.PreviewDetail, editor.PreviewError, editor.IsValid));
        Assert.Equal(5, editor.NextRuns.Count);
        Assert.All(editor.NextRuns, run => Assert.Equal("04:00", run.Time));
        Assert.Equal([true, false, false, false, false], editor.NextRuns.Select(run => run.IsFirst));

        editor.ServerTimeZone = PuloniaTaskServerTimeZone.America;
        Assert.EndsWith("UTC-5", editor.PreviewDetail);

        editor.WindowMinutes = "0";
        Assert.Equal(("设置还不完整", "", 0, false), (editor.PreviewTitle, editor.PreviewDetail, editor.NextRuns.Count, editor.IsValid));
        Assert.Contains("允许延迟启动", editor.PreviewError);
    }

    /// <summary>快捷键预览显示按键，没有执行时间；切换类型后清空按键，重新设置前不能保存。</summary>
    [Fact]
    public void Preview_HotkeyClearsKeyWhenTypeChanges()
    {
        var editor = new PuloniaTaskTriggerEditorViewModel(new PuloniaTaskTrigger
        { Kind = PuloniaTaskTriggerKind.Hotkey, HotkeyType = HotKeyTypeEnum.KeyboardMonitor, Hotkey = "F8" }, new PuloniaTaskPlan());
        Assert.Equal(("按下 F8", 0, true), (editor.PreviewTitle, editor.NextRuns.Count, editor.IsValid));
        Assert.Contains(editor.HotkeyType, editor.HotkeyTypes.Keys);

        editor.HotkeyType = HotKeyTypeEnum.GlobalRegister;
        Assert.Equal((true, false), (editor.Hotkey.IsEmpty, editor.IsValid));
    }

    /// <summary>Cron 模式下不显示简单设置的日期、星期与间隔；“没有这一天”的提示只在每月时出现。</summary>
    [Fact]
    public void ScheduleEditor_ShowsOnlyFieldsOfCurrentMode()
    {
        var editor = new PuloniaScheduleEditorViewModel("0 4 31 * *");
        Assert.Equal((true, true), (editor.IsMonthly, editor.IsLateMonthDay));

        editor.UseAdvancedCommand.Execute(null);
        Assert.Equal((false, false, ""), (editor.IsMonthly, editor.IsLateMonthDay, editor.CronError));
        editor.Expression = "0 25 * * *";
        Assert.NotEmpty(editor.CronError);

        editor.Expression = "0 4 31 * *";
        editor.UseSimpleCommand.Execute(null);
        editor.Repeat = PuloniaSimpleRepeat.Daily;
        Assert.False(editor.IsLateMonthDay);
    }

    /// <summary>列表状态：正常等待时只显示下次时间，其余状态写明结果和原因；未启用时不显示时间。</summary>
    [Fact]
    public void ItemStatus_IsShortWhenWaiting()
    {
        var trigger = new PuloniaTaskTrigger { Enabled = true, Cron = "0 4 * * *" };
        var item = new PuloniaTaskTriggerItemViewModel(trigger);
        var next = new DateTimeOffset(2026, 12, 23, 20, 0, 0, TimeSpan.Zero);

        item.Update(Status(PuloniaTaskTriggerOutcome.Waiting, "配置已生效。"));
        Assert.StartsWith("下次 12-24 04:00", item.RuntimeText);
        Assert.DoesNotContain("配置已生效", item.RuntimeText);

        item.Update(Status(PuloniaTaskTriggerOutcome.PrepareFailed, "目标不存在"));
        Assert.StartsWith("准备失败 · 目标不存在\n下次 12-24 04:00", item.RuntimeText);

        trigger.Enabled = false;
        var disabled = new PuloniaTaskTriggerItemViewModel(trigger);
        disabled.Update(null);
        Assert.Equal("未启用", disabled.RuntimeText);

        // 与当前配置版本一致的运行反馈
        PuloniaTaskTriggerStatus Status(PuloniaTaskTriggerOutcome outcome, string message) => new()
        {
            PlanId = "plan", TriggerId = trigger.Id, TriggerActivatedAtUtc = trigger.ActivatedAtUtc,
            Outcome = outcome, Message = message, NextOccurrenceUtc = next
        };
    }

    /// <summary>新增时不选中列表项并说明下一步；放弃后回到列表第一项，计划内容不变。</summary>
    [Fact]
    public void CancelNewTrigger_ReturnsToFirstItem()
    {
        using var store = new PuloniaTaskStore(_directory);
        var accounts = new PuloniaAccountService(store, new PuloniaInstanceKeyProvider(PuloniaInstanceKey.Primary));
        var service = new PuloniaTaskService(store, new PuloniaTaskBuilder(store), [],
            new PuloniaGameTaskCoordinator(null!), new TaskStopService(NullLogger<TaskStopService>.Instance), accountService: accounts);
        var session = new PuloniaPlanEditingSession(store, new PuloniaTaskClipboardService(), service, new PuloniaTaskResourceCatalog(), accounts);
        var document = session.CreateOneDragonConfiguration("一条龙");
        document.Plan.Triggers.Add(new PuloniaTaskTrigger());
        using var triggers = new PuloniaPlanTriggersViewModel(session, null) { Document = document };

        triggers.AddHotkeyTriggerCommand.Execute(null);
        Assert.Equal((null, true), (triggers.SelectedTrigger, triggers.TriggerEditor!.IsHotkey));
        Assert.NotEmpty(triggers.Message);

        triggers.CancelTriggerEditCommand.Execute(null);
        Assert.Same(triggers.Triggers[0], triggers.SelectedTrigger);
        Assert.Equal((true, "", 1), (triggers.TriggerEditor!.IsSchedule, triggers.Message, document.Plan.Triggers.Count));
    }

    /// <summary>删除当前测试创建的独占临时目录。</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
