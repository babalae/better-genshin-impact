using BetterGenshinImpact.Core.Config;
using System;
using System.ComponentModel;
using BetterGenshinImpact.GameTask.Common.Resin;

namespace BetterGenshinImpact.ViewModel.Resin;

/// <summary>单例页面入口与配置对象之间的同步，只整体替换值，以结构相等比较阻止通知回环。</summary>
public static class ResinUsageConfigBinding
{
    /// <summary>
    /// 创建入口并订阅同生命周期的配置；多个入口可以绑定同一配置，任何一处修改都会刷新其他入口。
    /// 切换账号后自动改为新账号的设置。
    /// </summary>
    /// <param name="taskName">任务名。</param>
    /// <param name="capability">任务能力。</param>
    /// <param name="config">配置根。</param>
    /// <param name="section">取得发出 ResinUsage 属性通知的一段设置。</param>
    /// <param name="readSection">读取并确保迁移后的设置。</param>
    /// <param name="writeSection">整体替换配置属性，不原地修改嵌套值。</param>
    /// <param name="dialogs">弹窗服务。</param>
    public static ResinUsageEntryViewModel Create<T>(string taskName, ResinUsageCapability capability,
        AllConfig config, Func<AccountConfig, T> section, Func<T, ResinUsage> readSection, Action<T, ResinUsage> writeSection,
        IResinSettingsDialogs? dialogs) where T : class, INotifyPropertyChanged
    {
        ResinUsage read() => readSection(section(config.Account));
        var entry = new ResinUsageEntryViewModel(taskName, capability, read(), dialogs);
        entry.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(entry.Value) && read() != entry.Value)
                writeSection(section(config.Account), entry.Value);
        };
        config.ObserveAccount(section, (_, e) =>
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == "ResinUsage")
                entry.Reset(read());
        });
        return entry;
    }
}
