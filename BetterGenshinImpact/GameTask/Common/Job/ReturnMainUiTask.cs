using BetterGenshinImpact.Core.Input;
using Microsoft.Extensions.Logging;
using BetterGenshinImpact.Core.Simulator.Extensions;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.BgiVision;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using Vanara.PInvoke;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.Common.Job;

public class ReturnMainUiTask
{
    public string Name => "返回主界面";

    public async Task Start(CancellationToken ct)
    {
        using var initialCapture = CaptureToRectArea();
        if (Bv.IsInMainUi(initialCapture))
        {
            return;
        }

        // 秘境中按 ESC 打开的是秘境菜单，必须点击退出秘境按钮，不能反复按 ESC 开关菜单
        if (Bv.IsInDomain(initialCapture))
        {
            if (await TryExitDomainAsync(ct))
            {
                return;
            }

            Logger.LogWarning("返回主界面：未能通过退出秘境流程返回主界面，停止继续按 ESC");
            return;
        }

        for (var i = 0; i < 8; i++)
        {
            InputHub.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
            await Delay(900, ct);

            var region = CaptureToRectArea();

            try
            {
                var exitDoor = region.Find(ElementRecognition.Get("BtnExitDoor", region));
                if (exitDoor.IsExist())
                {
                    exitDoor.Click();
                    await Delay(5000, ct);
                    region.Dispose();
                    region = CaptureToRectArea();
                }

                if (Bv.IsInMainUi(region))
                {
                    return;
                }
            }
            finally
            {
                region.Dispose();
            }
        }
        await Delay(500, ct);
        InputHub.Foreground.Keyboard.KeyPress(User32.VK.VK_RETURN);
        await Delay(500, ct);
        InputHub.Foreground.Keyboard.KeyPress(User32.VK.VK_ESCAPE);
    }

    /// <summary>
    /// 处于秘境中时，打开派蒙菜单并点击退出秘境按钮（或菜单中的确认按钮），等待加载回到主界面。
    /// </summary>
    private async Task<bool> TryExitDomainAsync(CancellationToken ct)
    {
        Logger.LogInformation("返回主界面：当前处于秘境中，尝试退出秘境");

        for (var i = 0; i < 6; i++)
        {
            using (var region = CaptureToRectArea())
            {
                if (Bv.IsInMainUi(region))
                {
                    return true;
                }

                using var exitDoor = region.Find(ElementRecognition.Get("BtnExitDoor", region));
                if (exitDoor.IsExist())
                {
                    Logger.LogInformation("返回主界面：点击退出秘境按钮");
                    exitDoor.Click();
                    await Delay(1000, ct);
                    return await WaitForExitDomainAsync(ct);
                }

                if (Bv.ClickBlackConfirmButton(region))
                {
                    Logger.LogInformation("返回主界面：点击退出秘境确认按钮");
                    await Delay(1000, ct);
                    return await WaitForExitDomainAsync(ct);
                }
            }

            // 当前未处于菜单/确认界面时再按一次打开菜单，避免连续按键反复开关菜单
            InputHub.Foreground.SimulateAction(GIActions.OpenPaimonMenu);
            await Delay(900, ct);
        }

        return false;
    }

    /// <summary>
    /// 等待退出秘境加载完成回到主界面；加载期间若出现二次确认按钮则点击。
    /// </summary>
    private async Task<bool> WaitForExitDomainAsync(CancellationToken ct)
    {
        for (var i = 0; i < 20; i++)
        {
            using var capture = CaptureToRectArea();
            if (Bv.IsInMainUi(capture))
            {
                Logger.LogInformation("返回主界面：已退出秘境");
                return true;
            }

            Bv.ClickBlackConfirmButton(capture);
            await Delay(1000, ct);
        }

        return false;
    }
}
