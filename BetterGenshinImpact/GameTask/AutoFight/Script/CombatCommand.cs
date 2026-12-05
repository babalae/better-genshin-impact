using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.GameTask.AutoFight.Model;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.ViewModel.Pages;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using TimeSpan = System.TimeSpan;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.AutoFight.Script;

public class CombatCommand
{
    public string Name { get; set; }

    public Method Method { get; set; }

    public List<string>? Args { get; set; }

    public List<int> ActivatingRound { get; set; }

    public CombatCommand(string name, string command)
    {
        Name = name.Trim();
        command = command.Trim();
        var startIndex = command.IndexOf('(');
        if (startIndex > 0)
        {
            var endIndex = command.IndexOf(')');
            var method = command[..startIndex];
            method = method.Trim();
            Method = Method.GetEnumByCode(method);

            var parameters = command.Substring(startIndex + 1, endIndex - startIndex - 1);
            Args = [..parameters.Split(',', StringSplitOptions.TrimEntries)];
        }
        else
        {
            Method = Method.GetEnumByCode(command);
            Args = [];
        }

        // 校验参数
        if (Method == Method.Walk)
        {
            AssertUtils.IsTrue(Args.Count == 2, "walk方法必须有两个入参，第一个参数是方向，第二个参数是行走时间。例：walk(s, 0.2)");
            var s = ParseSeconds(Args[1]);
            AssertUtils.IsTrue(s > 0, "行走时间必须大于0");
        }
        else if (Method == Method.W || Method == Method.A || Method == Method.S || Method == Method.D)
        {
            AssertUtils.IsTrue(Args.Count == 1, "w/a/s/d方法必须有一个入参，代表行走时间。例：d(0.5)");
        }
        else if (Method == Method.MoveBy)
        {
            AssertUtils.IsTrue(Args.Count == 2, "moveby方法必须有两个入参，分别是x和y。例：moveby(100, 100))");
        }
        else if (Method == Method.KeyDown || Method == Method.KeyUp || Method == Method.KeyPress)
        {
            AssertUtils.IsTrue(Args.Count == 1, $"{Method.Alias[0]}方法必须有一个入参，代表按键");
            try
            {
                User32Helper.ToVk(Args[0]);
            }
            catch
            {
                throw new ArgumentException($"{Method.Alias[0]}方法的入参必须是VirtualKeyCodes枚举中的值，当前入参 {Args[0]} 不合法");
            }
        }
        else if (Method == Method.Scroll)
        {
            AssertUtils.IsTrue(Args.Count == 1, "scroll方法必须有一个入参，代表滚动格数。例：scroll(1) 或 scroll(-1)");
            AssertUtils.IsTrue(int.TryParse(Args[0], out _), "滚动格数必须是整数");
        }
    }
    
    /// <summary>
    /// 解析以秒为单位的参数。策略文本里的小数点固定为 '.'，不能跟随系统区域设置，
    /// 否则在以 ',' 为小数点、'.' 为千分位的区域（如 pt-BR、de-DE）里 "0.85" 会被读成 85。
    /// </summary>
    internal static double ParseSeconds(string value)
    {
        return double.Parse(value, CultureInfo.InvariantCulture);
    }

    public override string ToString()
    {
        return $"<CombatCommand {Name}, {Method}({Args}) (rounds {ActivatingRound})>";
    }

    public void Execute(CombatScenes combatScenes, CombatCommand? lastCommand = null)
        => ExecuteWithSkillAttempt(combatScenes, lastCommand);

    internal ESkillCdTracker.Attempt? ExecuteWithSkillAttempt(CombatScenes combatScenes, CombatCommand? lastCommand = null)
    {
        Avatar? avatar;
        if (Name == CombatScriptParser.CurrentAvatarName)
        {
            var currentName = combatScenes.CurrentAvatar(true);
            avatar = currentName != null ? combatScenes.SelectAvatar(currentName) : combatScenes.SelectAvatar(1);
        }
        else
        {
            // 其余情况要进行角色切换
            avatar = combatScenes.SelectAvatar(Name);
            if (avatar == null)
            {
                return null;
            }

            if (lastCommand != null && lastCommand.Name != Name)
            {
                // 上一个命令和当前命令不是同一个角色，直接切换角色
                avatar.Switch();
            }
            else
            {
                // 非宏类脚本，等待切换角色成功
                if (Method != Method.Wait
                    && Method != Method.MouseDown
                    && Method != Method.MouseUp
                    && Method != Method.Click
                    && Method != Method.MoveBy
                    && Method != Method.KeyDown
                    && Method != Method.KeyUp
                    && Method != Method.KeyPress
                    && Method != Method.Scroll
                    && Method != Method.Ready)
                {
                    avatar.Switch();
                }
            }
        }
        return ExecuteWithSkillAttempt(avatar);
    }

    public void Execute(Avatar avatar)
        => ExecuteWithSkillAttempt(avatar);

    private ESkillCdTracker.Attempt? ExecuteWithSkillAttempt(Avatar avatar)
    {
        if (Method == Method.Skill)
        {
            var hold = Args != null && Args.Contains("hold");
            var wait = Args != null && Args.Contains("wait");
            var fast = Args != null && Args.Contains("fast");
            if (fast)
            {
                // 快速跳过e
                if (!avatar.IsSkillReady(true))
                {
                    return null;
                }
            }
            else if (wait)
            {
                // 等待e结束,同步等待
                avatar.WaitSkillCd().Wait();
            }

            return avatar.UseSkillWithAttempt(hold);
        }
        else if (Method == Method.Burst)
        {
            avatar.UseBurst();
        }
        else if (Method == Method.Attack)
        {
            if (Args is { Count: > 0 })
            {
                var s = ParseSeconds(Args![0]);
                avatar.Attack((int)TimeSpan.FromSeconds(s).TotalMilliseconds);
            }
            else
            {
                avatar.Attack();
            }
        }
        else if (Method == Method.Charge)
        {
            if (Args is { Count: > 0 })
            {
                var s = ParseSeconds(Args![0]);
                avatar.Charge((int)TimeSpan.FromSeconds(s).TotalMilliseconds);
            }
            else
            {
                avatar.Charge();
            }
        }
        else if (Method == Method.Walk)
        {
            var s = ParseSeconds(Args![1]);
            avatar.Walk(Args![0], (int)TimeSpan.FromSeconds(s).TotalMilliseconds);
        }
        else if (Method == Method.W)
        {
            var s = ParseSeconds(Args![0]);
            avatar.Walk("w", (int)TimeSpan.FromSeconds(s).TotalMilliseconds);
        }
        else if (Method == Method.A)
        {
            var s = ParseSeconds(Args![0]);
            avatar.Walk("a", (int)TimeSpan.FromSeconds(s).TotalMilliseconds);
        }
        else if (Method == Method.S)
        {
            var s = ParseSeconds(Args![0]);
            avatar.Walk("s", (int)TimeSpan.FromSeconds(s).TotalMilliseconds);
        }
        else if (Method == Method.D)
        {
            var s = ParseSeconds(Args![0]);
            avatar.Walk("d", (int)TimeSpan.FromSeconds(s).TotalMilliseconds);
        }
        else if (Method == Method.Wait)
        {
            var s = ParseSeconds(Args![0]);
            avatar.Wait((int)TimeSpan.FromSeconds(s).TotalMilliseconds);
        }
        else if (Method == Method.Ready)
        {
            avatar.Ready();
        }
        else if (Method == Method.Check)
        {
            // check动作在AutoFightTask主循环中处理，此处不做任何操作
        }
        else if (Method == Method.Aim)
        {
            throw new NotImplementedException();
        }
        else if (Method == Method.Dash)
        {
            if (Args is { Count: > 0 })
            {
                var s = ParseSeconds(Args![0]);
                avatar.Dash((int)TimeSpan.FromSeconds(s).TotalMilliseconds);
            }
            else
            {
                avatar.Dash();
            }
        }
        else if (Method == Method.Jump)
        {
            avatar.Jump();
        }
        // 宏
        else if (Method == Method.MouseDown)
        {
            if (Args is { Count: > 0 })
            {
                avatar.MouseDown(Args![0]);
            }
            else
            {
                avatar.MouseDown();
            }
        }
        else if (Method == Method.MouseUp)
        {
            if (Args is { Count: > 0 })
            {
                avatar.MouseUp(Args![0]);
            }
            else
            {
                avatar.MouseUp();
            }
        }
        else if (Method == Method.Click)
        {
            if (Args is { Count: > 0 })
            {
                avatar.Click(Args![0]);
            }
            else
            {
                avatar.Click();
            }
        }
        else if (Method == Method.MoveBy)
        {
            if (Args is { Count: 2 })
            {
                var x = int.Parse(Args![0]);
                var y = int.Parse(Args[1]);
                avatar.MoveBy(x, y);
            }
            else
            {
                throw new ArgumentException("moveby方法必须有两个入参，分别是x和y。例：moveby(100, 100)");
            }
        }
        else if (Method == Method.KeyDown)
        {
            if (User32Helper.ToVk(Args![0]) == User32.VK.VK_E)
            {
                avatar.HeldSkillAttempt = ESkillCdTracker.BeginAttempt(avatar.Name);
            }
            avatar.KeyDown(Args![0]);
        }
        else if (Method == Method.KeyUp || Method == Method.KeyPress)
        {
            var key = Args![0];
            ESkillCdTracker.Attempt? skillAttempt = null;
            if (User32Helper.ToVk(key) == User32.VK.VK_E)
            {
                if (Method == Method.KeyUp && avatar.HeldSkillAttempt is { } held &&
                    ESkillCdTracker.IsCurrent(held) && InputHub.Foreground.IsKeyDown(KeyBindingsSettingsPageViewModel.MappingKey(User32.VK.VK_E)))
                {
                    skillAttempt = held;
                }
                skillAttempt ??= ESkillCdTracker.BeginAttempt(avatar.Name);
            }
            if (Method == Method.KeyUp) avatar.KeyUp(key);
            else avatar.KeyPress(key);
            if (skillAttempt != null)
            {
                avatar.HeldSkillAttempt = null;
                TriggerESkillCdCheck(avatar, skillAttempt);
                return skillAttempt;
            }
        }
        else if (Method == Method.Scroll)
        {
            avatar.Scroll(int.Parse(Args![0]));
        }
        else if (Method == Method.Round)
        {
            // 作为回合标记使用，不做任何操作
        }
        else
        {
            throw new NotImplementedException();
        }
        return null;
    }

    /// <summary>
    /// KeyUp/KeyPress 为 E 键时，触发 E 技能 CD 检测（由调度层处理，不入侵按键层）。
    /// 内联实现：最多重试 4 次 OCR 截屏检测，防抖由 ESkillCdTracker.TriggerECheck 处理。
    /// </summary>
    private static void TriggerESkillCdCheck(Avatar avatar, ESkillCdTracker.Attempt skillAttempt)
    {
        var ct = avatar.Ct;
        ESkillCdTracker.TriggerECheck(() =>
        {
            try
            {
                double cd = 0;
                for (var attempt = 0; attempt < 4; attempt++)
                {
                    if (!ESkillCdTracker.IsCurrent(skillAttempt)) return null;
                    ct.ThrowIfCancellationRequested();
                    if (avatar.ManualSkillCd > 0 || skillAttempt.MeasuredUntil > DateTime.UtcNow)
                    {
                        cd = avatar.AfterUseSkill(skillAttempt);
                    }
                    else
                    {
                        var sampledAt = DateTime.UtcNow;
                        using var region = TaskControl.CaptureToRectArea();
                        if (avatar.IndexRect != default && !avatar.IsActive(region)) return null;
                        cd = avatar.AfterUseSkill(skillAttempt, region, frameTime: sampledAt);
                    }
                    if (cd > 0) break;
                    if (attempt < 3) Thread.Sleep(100);
                }
                if (avatar.ManualSkillCd > 0 && cd > 0)
                {
                    ESkillCdTracker.RecordEstimate(skillAttempt, cd);
                }
                return cd;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return 0;
            }
        }, skillAttempt, ct);
    }
}
