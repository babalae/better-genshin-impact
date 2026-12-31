using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.AutoLeyLineOutcrop;
using BetterGenshinImpact.GameTask.AutoStygianOnslaught;
using BetterGenshinImpact.GameTask.ResinPlan;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.View.Pages.SoloTaskSettings;
using BetterGenshinImpact.ViewModel.SoloTaskSettings;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ResinPlanTests;

/// <summary>体力计划设置页：就地选择的保存、字段名与任务参数一致，以及视图实例化与布局；不启动主程序。</summary>
public sealed class ResinPlanSettingsViewModelTests
{
    /// <summary>节点的当前有效参数。</summary>
    private static JObject Parameters() => JObject.Parse("""
        {
          "max_resin": 0, "craft_condensed_first": false, "event_priority": true, "event_strict_resin": false, "craft": { "country": "枫丹" },
          "domain": { "enabled": true, "param": { "combat": { "party_name": "刷本队" }, "domain_name": "旧值", "training_guide_fallback_domain_name": "根据提升指南选择秘境" } },
          "boss": { "enabled": false, "param": { "boss_name": "无相之雷", "resin_usage": { "mode": "RunCount", "run_count": 2 } } },
          "stygian": { "enabled": true, "param": { "boss_num": 2 } },
          "ley_line": { "enabled": true, "param": { "country": "蒙德", "ley_line_outcrop_type": "启示之花" } }
        }
        """);

    /// <summary>附加调试器、模拟到指定时间的时钟。</summary>
    /// <param name="time">模拟的服务器时间。</param>
    private static ResinPlanClock ClockAt(string time)
        => new(new ResinEventCalendarTests.FixedServerTime(), () => true) { SimulatedTime = DateTime.Parse(time) };

    /// <summary>收集相对快照的变化。</summary>
    /// <param name="viewModel">设置页。</param>
    private static JObject Changes(ResinPlanSettingsViewModel viewModel)
    {
        var changes = new JObject();
        viewModel.CollectChanges(changes);
        return changes;
    }

    /// <summary>就地修改写回子任务原有字段，保留其他设置；体力计划的秘境与自动秘境自己的秘境分开保存。</summary>
    [Fact]
    public void Edit_WritesSubTaskFields()
    {
        var viewModel = new ResinPlanSettingsViewModel(Parameters());
        var edits = 0;
        viewModel.Edited += (_, _) => edits++;
        viewModel.DomainSource.IsManualDomain = true;
        Assert.Equal("", viewModel.DomainName);
        viewModel.DomainName = "仲夏庭园";
        viewModel.DomainSunday = "3";
        viewModel.BossRunCount = 4;
        viewModel.LeyLineType = "藏金之花";
        viewModel.MaterialOverflowDomain = "忘却之峡";
        viewModel.LeyLineCountry = null!;

        var changes = Changes(viewModel);
        Assert.True(edits > 0);
        Assert.Equal(["domain_name", "sunday_selected_value", "domain", "boss", "ley_line"], changes.Properties().Select(item => item.Name));
        Assert.Equal(("仲夏庭园", "3"), (changes.Value<string>("domain_name"), changes.Value<string>("sunday_selected_value")));
        Assert.Equal(("旧值", "刷本队", "忘却之峡"), (changes["domain"]!["param"]!.Value<string>("domain_name"),
            changes["domain"]!["param"]!["combat"]!.Value<string>("party_name"), changes["domain"]!["param"]!.Value<string>("material_overflow_domain_name")));
        Assert.Equal(("RunCount", 4), (changes["boss"]!["param"]!["resin_usage"]!.Value<string>("mode"), changes["boss"]!["param"]!["resin_usage"]!.Value<int>("run_count")));
        Assert.Equal(("蒙德", "藏金之花"), (changes["ley_line"]!["param"]!.Value<string>("country"), changes["ley_line"]!["param"]!.Value<string>("ley_line_outcrop_type")));

        // 改回原值后不再有变化
        viewModel.DomainSource.IsTrainingPlan = true;
        viewModel.DomainSunday = "";
        viewModel.LeyLineType = "启示之花";
        Assert.Equal(["domain", "boss"], Changes(viewModel).Properties().Select(item => item.Name));
        viewModel.BossExhaust = true;
        Assert.Null(viewModel.BuildOptions().BossRunLimit);
    }

    /// <summary>设置页直接读写的字段名与任务参数一致；弹窗隐藏的字段也都存在，避免改名后设置失效。</summary>
    [Fact]
    public void FieldNames_MatchParameters()
    {
        (ResinPlanSubTaskSpec Spec, Type Param)[] specs =
        [
            (ResinPlanSubTaskSpec.Domain, typeof(AutoDomainParam)), (ResinPlanSubTaskSpec.Boss, typeof(AutoBossParam)),
            (ResinPlanSubTaskSpec.Stygian, typeof(AutoStygianOnslaughtParam)), (ResinPlanSubTaskSpec.LeyLine, typeof(AutoLeyLineOutcropParam))
        ];
        foreach (var (spec, param) in specs)
        {
            var names = param.GetProperties().Select(property => SoloTaskJson.Options.PropertyNamingPolicy!.ConvertName(property.Name)).ToHashSet();
            Assert.Empty(spec.HiddenFields.Except(names));
            Assert.Contains("combat", names);
        }

        var planNames = typeof(ResinPlanParam).GetProperties().Select(property => SoloTaskJson.Options.PropertyNamingPolicy!.ConvertName(property.Name));
        Assert.Empty(new ResinPlanSettingsViewModel(new JObject()).EditedParameterNames.Except(planNames));
        Assert.True(new ResinPlanSettingsViewModel(new JObject()).BuildOptions().FollowsTrainingPlan);
        Assert.Equal(AutoDomainTask.TrainingGuideOption, new ResinPlanOptions().DomainName);
    }

    /// <summary>视图：在 STA 线程实际实例化并布局，预览、日历与各项选择都能显示；切换秘境来源后只显示对应的选择。</summary>
    [Fact]
    public Task View_InstantiatesAndLaysOut() => RunSta(() =>
    {
        var viewModel = new ResinPlanSettingsViewModel(Parameters(), null, ClockAt("2026-12-08 12:00"));
        viewModel.Preview.Original = 200;
        viewModel.Preview.Condensed = 1;
        var view = new ResinPlanSettingsView { DataContext = viewModel };
        Layout(view);
        var texts = VisibleTexts(view);
        Assert.Contains("本次体力去向", texts);
        Assert.Contains("地脉移涌·地脉花", texts);
        Assert.Contains("2 次，用 80 原粹", string.Join("\n", texts));
        // 体力去向和活动日历在最上方，不需要展开；其后才是各任务的设置
        string[] sections = ["本次体力去向", "活动日历", "用量与合成", "活动双倍", "首领讨伐", "秘境", "幽境危战", "地脉花", "备选秘境"];
        Assert.Equal(sections, texts.Where(sections.Contains));
        Assert.Contains("紊乱爆发期", texts);
        Assert.Contains("使用模拟时间", string.Join("\n", texts));
        Assert.Contains("备选秘境", texts);
        // 关闭的任务只留一句说明，开启后换成预计结果和选择项
        Assert.Contains(viewModel.Boss.Description, texts);
        Assert.DoesNotContain("讨伐次数", texts);
        viewModel.Boss.Enabled = true;
        Layout(view);
        texts = VisibleTexts(view);
        Assert.DoesNotContain(viewModel.Boss.Description, texts);
        Assert.Contains("讨伐次数", texts);

        viewModel.DomainSource.IsManualDomain = true;
        Layout(view);
        texts = VisibleTexts(view);
        Assert.Contains("还没有选择要刷取的秘境。", texts);
        Assert.DoesNotContain("备选秘境", texts);
    });

    /// <summary>按设置区的常见宽度布局，并处理绑定与加载队列。</summary>
    /// <param name="view">视图。</param>
    private static void Layout(FrameworkElement view)
    {
        view.Measure(new Size(760, double.PositiveInfinity));
        view.Arrange(new Rect(view.DesiredSize));
        view.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>可见文本块的文字。</summary>
    /// <param name="root">起点。</param>
    private static string[] VisibleTexts(DependencyObject root)
        => VisualChildren(root).OfType<TextBlock>().Select(block => block.Text).Where(text => text.Length > 0).ToArray();

    /// <summary>遍历实际模板生成的控件，跳过收起的部分。</summary>
    /// <param name="parent">起点。</param>
    private static IEnumerable<DependencyObject> VisualChildren(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is UIElement { Visibility: not Visibility.Visible })
            {
                continue;
            }

            yield return child;
            foreach (var descendant in VisualChildren(child))
            {
                yield return descendant;
            }
        }
    }

    /// <summary>在 STA 线程执行，完成后结束该线程的调度器。</summary>
    /// <param name="action">测试内容。</param>
    private static Task RunSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                action();
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}
