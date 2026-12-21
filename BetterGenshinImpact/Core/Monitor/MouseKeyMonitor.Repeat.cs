using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Recorder;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Runtime;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Vanara.PInvoke;

namespace BetterGenshinImpact.Core.Monitor;

public partial class MouseKeyMonitor
{
    /// 在钩子消息线程分开处理按下和抬起，避免阻塞输入。
    private readonly Timer _repeatTimer = new() { Interval = 25 };

    /// 只释放由本轮连发按下的按键，不占用 UI 线程等待。
    private readonly Dictionary<Keys, long> _releaseAt = new();

    /// 键盘通道会自动将鼠标虚拟键映射到相应的鼠标按钮。
    private void ReleasePulse(Keys key)
    {
        if (_releaseAt.Remove(key) && InputHub.Backend.Kind == InputBackendKind.Win32)
            InputHub.Background.Keyboard.KeyUp((User32.VK)key);
    }

    /// 松手及停止监听时确保配对抬起。
    private void EndRepeat(Keys key, HoldRepeat state)
    {
        ReleasePulse(key);
        state.Release();
    }

    /// 每个键单独计时，物理按键不被拦截。
    private readonly Dictionary<Keys, HoldRepeat> _repeatKeys = new()
    {
        [Keys.LButton] = new(), [Keys.RButton] = new(),
        [Keys.LShiftKey] = new(), [Keys.RShiftKey] = new()
    };

    /// 实时读取开关，保持左右键互不影响。
    private static bool RepeatEnabled(Keys key) => key switch
    {
        Keys.LButton => Config.MacroConfig.LeftMouseRepeatEnabled,
        Keys.RButton => Config.MacroConfig.RightMouseRepeatEnabled,
        _ => Config.MacroConfig.ShiftRepeatEnabled
    };

    /// 聊天、录制、菜单和非游戏窗口不触发连点；仅使用 Win32 后台通道。
    private static bool CanRepeat()
    {
        if (Config.DisableInputMonitor || InputHub.Backend.Kind != InputBackendKind.Win32
            || GlobalKeyMouseRecord.Instance.Status != KeyMouseRecorderStatus.Stop
            || ChatUiHotkeyGuard.ShouldBlockHotkey(null)
            || App.GetService<GameRuntimeService>()?.Current?.Window.IsForeground != true)
            return false;

        var info = new User32.CURSORINFO { cbSize = (uint)Marshal.SizeOf<User32.CURSORINFO>() };
        return User32.GetCursorInfo(ref info) && !info.flags.HasFlag(User32.CursorState.CURSOR_SHOWING);
    }

    /// 仅实际按下时启动计时，松开立即撤销。
    private void SetRepeatKey(Keys key, bool down)
    {
        var state = _repeatKeys[key];
        if (!down)
        {
            EndRepeat(key, state);
            return;
        }
        if (state.Active || !_isSubscribed || !RepeatEnabled(key) || !CanRepeat()) return;
        state.Press(Environment.TickCount64);
        _repeatTimer.Start();
    }

    /// 每次发送前复查物理键态，避免丢失抬起事件导致持续输入。
    private void RepeatTick(object? sender, EventArgs args)
    {
        if (!_isSubscribed || !CanRepeat())
        {
            ClearRepeats();
            return;
        }

        bool active = false;
        foreach (var (key, state) in _repeatKeys)
        {
            if (!state.Active) continue;
            if (!RepeatEnabled(key) || (User32.GetAsyncKeyState((int)key) & 0x8000) == 0)
            {
                EndRepeat(key, state);
                continue;
            }
            active = true;
            var now = Environment.TickCount64;
            if (_releaseAt.TryGetValue(key, out var due))
            {
                if (now >= due) ReleasePulse(key);
                continue;
            }
            if (!state.Poll(now)) continue;
            InputHub.Background.Keyboard.KeyDown((User32.VK)key);
            _releaseAt[key] = now + 40;
        }
        if (!active) _repeatTimer.Stop();
    }

    /// 切出游戏或取消订阅时清空全部待执行输入。
    private void ClearRepeats()
    {
        _repeatTimer.Stop();
        foreach (var (key, state) in _repeatKeys) EndRepeat(key, state);
    }
}
