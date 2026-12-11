using System.Threading.Tasks;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel.Pages.QuestVoiceSettings;

namespace BetterGenshinImpact.ViewModel.Pages;

/// <summary>宿主正常关闭前提交延迟绑定及有效路由草稿，失败保持窗口可编辑。</summary>
internal static class QuestVoiceSettingsExitGuard
{
    /// <summary>等待文本绑定防抖完成；不强制结束输入法组合，不在成功时弹窗。</summary>
    public static async Task<bool> PrepareAsync()
    {
        // 页面文本最多 600ms 延迟，关闭前留出一次 Dispatcher 提交机会。
        await Task.Delay(700);
        var owner = App.GetService<QuestVoiceSettingsViewModel>();
        if (owner is null || await owner.FlushSettingsAsync()) return true;
        await ThemedMessageBox.WarningAsync("自动配音的角色与声线还有未保存的修改。请打开自动配音设置按提示修正，或在「高级」页导出后重新加载，再退出。", "设置尚未保存");
        return false;
    }
}
