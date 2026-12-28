using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.KeyMacro.Script;
using System;
using System.ComponentModel;
using Vanara.PInvoke;

namespace BetterGenshinImpact.GameTask.Operator;

/// <summary>
/// 键鼠动作
/// </summary>
public enum GameInputStepType
{
    /// <summary>
    /// 按一下按键，可以按住一段时间
    /// </summary>
    KeyPress,

    /// <summary>
    /// 按下按键不松开
    /// </summary>
    KeyDown,

    /// <summary>
    /// 松开按键
    /// </summary>
    KeyUp,

    /// <summary>
    /// 点击鼠标，可以按住一段时间
    /// </summary>
    Click,

    /// <summary>
    /// 按下鼠标键不松开
    /// </summary>
    MouseDown,

    /// <summary>
    /// 松开鼠标键
    /// </summary>
    MouseUp,

    /// <summary>
    /// 把鼠标移到画面中的位置
    /// </summary>
    MoveTo,

    /// <summary>
    /// 相对移动鼠标，用来转动视角
    /// </summary>
    MoveBy,

    /// <summary>
    /// 滚动滚轮
    /// </summary>
    Scroll,

    /// <summary>
    /// 等待
    /// </summary>
    Wait,

    /// <summary>
    /// 输入文字
    /// </summary>
    Text
}

/// <summary>
/// 一个键鼠动作。只使用与 <paramref name="Type"/> 对应的参数，其余忽略
/// </summary>
/// <param name="Type">动作</param>
/// <param name="Key">按键名</param>
/// <param name="Action">游戏动作</param>
/// <param name="Button">鼠标键</param>
/// <param name="X">横坐标，或横向移动距离</param>
/// <param name="Y">纵坐标，或纵向移动距离</param>
/// <param name="Amount">滚动格数</param>
/// <param name="DurationMs">持续时间</param>
/// <param name="Text">文字</param>
public sealed record GameInputStep(
    [property: Description("动作：keyPress 按一下键，keyDown 按下不松开，keyUp 松开，click 点击鼠标，mouseDown 按下鼠标键不松开，mouseUp 松开鼠标键，"
        + "moveTo 移到画面中的位置，moveBy 相对移动（在大世界中转动视角），scroll 滚轮，wait 等待，text 输入文字")]
    GameInputStepType Type,
    [property: Description("键盘动作的按键名，例如 f、1、space、esc、enter、lshift、f1、up；与 action 二选一")]
    string? Key = null,
    [property: Description("键盘动作对应的游戏动作，按用户在游戏中的键位换成按键，代替 key")]
    GIActions? Action = null,
    [property: Description("鼠标动作的鼠标键，默认左键")]
    KeyMacroMouseButton Button = KeyMacroMouseButton.Left,
    [property: Description("横坐标，moveTo 必填；click、mouseDown、mouseUp 填写时先移到这里，不填则在当前位置。moveBy 是横向移动距离，正数向右")]
    int? X = null,
    [property: Description("纵坐标，规则与 x 相同；moveBy 时正数向下")]
    int? Y = null,
    [property: Description("scroll 滚动的格数，正数向上，负数向下")]
    int? Amount = null,
    [property: Description("持续时间（毫秒）：wait 等待多久；keyPress 和 click 按住多久，默认 50；moveTo 和 moveBy 用多久移动过去，默认立即到达，拖动时填 300 以上")]
    int? DurationMs = null,
    [property: Description("text 要输入的文字，先点击输入框再输入；会覆盖用户的剪贴板")]
    string? Text = null)
{
    /// <summary>
    /// 单次最长持续时间
    /// </summary>
    private const int MaxDurationMs = 60_000;

    /// <summary>
    /// 一次最多滚动的格数
    /// </summary>
    private const int MaxScrollAmount = 50;

    /// <summary>
    /// 一次最多输入的字数
    /// </summary>
    private const int MaxTextLength = 500;

    /// <summary>
    /// 是否为键盘动作
    /// </summary>
    internal bool IsKeyboard => Type is GameInputStepType.KeyPress or GameInputStepType.KeyDown or GameInputStepType.KeyUp;

    /// <summary>
    /// 是否为鼠标按键动作
    /// </summary>
    internal bool IsMouseButton => Type is GameInputStepType.Click or GameInputStepType.MouseDown or GameInputStepType.MouseUp;

    /// <summary>
    /// 键盘动作的按键；游戏动作按用户的键位设置换算，可能是鼠标键
    /// </summary>
    /// <exception cref="ArgumentException">没有填写、不认识或没有设置</exception>
    internal User32.VK ResolveKey()
    {
        if (Action is null == Key is null)
        {
            throw new ArgumentException("key 和 action 要填写其中一个。");
        }

        if (Action is { } action)
        {
            var binding = action.ToActionKey();
            return binding is KeyId.None or KeyId.Unknown
                ? throw new ArgumentException($"BetterGI 的键位设置中没有设置 {action} 的按键。")
                : binding.ToVK();
        }

        if (!KeyMacroKeys.TryParseKey(Key!, out var key))
        {
            throw new ArgumentException($"没有名为“{Key}”的按键；鼠标键请用 click。");
        }

        // Windows 键会打开开始菜单，离开游戏
        return key is User32.VK.VK_LWIN or User32.VK.VK_RWIN ? throw new ArgumentException("不能使用 Windows 键。") : key;
    }

    /// <summary>
    /// 检查参数是否完整、能否执行
    /// </summary>
    /// <param name="width">画面宽度（坐标）</param>
    /// <param name="height">画面高度（坐标）</param>
    /// <param name="isBackground">是否为后台操作</param>
    /// <exception cref="ArgumentException">不能执行，说明写明原因</exception>
    internal void Validate(int width, int height, bool isBackground)
    {
        if (DurationMs is < 0 or > MaxDurationMs)
        {
            throw new ArgumentException($"durationMs 要在 0～{MaxDurationMs} 之间。");
        }

        // 1. 后台通道只能发送按键和左右键
        if (isBackground && !(IsKeyboard || Type == GameInputStepType.Wait
            || Type == GameInputStepType.Click && Button is KeyMacroMouseButton.Left or KeyMacroMouseButton.Right))
        {
            throw new ArgumentException("后台操作只支持按键、左右键点击和等待，其他动作请在前台进行。");
        }

        // 2. 坐标必须在画面内，不能点到其他窗口
        if (Type == GameInputStepType.MoveTo || IsMouseButton && (X is not null || Y is not null))
        {
            if (X is not { } x || Y is not { } y || x < 0 || y < 0 || x > width || y > height)
            {
                throw new ArgumentException($"x 和 y 要一起填写，并在 {width}×{height} 的画面内。");
            }
        }

        // 3. 各动作自己的参数
        if (IsKeyboard)
        {
            ResolveKey();
        }

        var error = Type switch
        {
            GameInputStepType.MoveBy when X is null && Y is null => "moveBy 要填写 x 或 y。",
            GameInputStepType.Scroll when Amount is null or 0 or < -MaxScrollAmount or > MaxScrollAmount => $"amount 要在 -{MaxScrollAmount}～{MaxScrollAmount} 之间，且不能为 0。",
            GameInputStepType.Wait when DurationMs is null => "wait 要填写 durationMs。",
            GameInputStepType.Text when string.IsNullOrEmpty(Text) || Text.Length > MaxTextLength => $"text 要填写 1～{MaxTextLength} 个字。",
            _ => null
        };
        if (error is not null)
        {
            throw new ArgumentException(error);
        }
    }

    /// <summary>
    /// 用文字说明要做什么，给用户确认时显示
    /// </summary>
    /// <returns>动作，以及位置、时间等内容</returns>
    public (string Name, string Detail) Describe()
    {
        var key = Action?.ToActionKey().ToName() ?? (KeyMacroKeys.TryParseKey(Key ?? string.Empty, out var vk) ? KeyMacroKeys.GetDisplayName(vk) : Key);
        var button = KeyMacroKeys.GetButtonDisplayName(Button);
        var position = X is null && Y is null ? "当前位置" : $"({X}, {Y})";
        var duration = DurationMs is { } milliseconds ? $"{milliseconds} 毫秒" : string.Empty;
        return Type switch
        {
            GameInputStepType.KeyPress => ("按 " + key, duration.Length == 0 ? "一下" : "按住 " + duration),
            GameInputStepType.KeyDown => ("按下 " + key, "不松开"),
            GameInputStepType.KeyUp => ("松开 " + key, string.Empty),
            GameInputStepType.Click => ("点击" + button, duration.Length == 0 ? position : $"{position}，按住 {duration}"),
            GameInputStepType.MouseDown => ("按下" + button, position),
            GameInputStepType.MouseUp => ("松开" + button, position),
            GameInputStepType.MoveTo => ("移动鼠标到", position),
            GameInputStepType.MoveBy => ("相对移动鼠标", $"({X ?? 0}, {Y ?? 0})"),
            GameInputStepType.Scroll => (Amount > 0 ? "滚轮向上" : "滚轮向下", $"{Math.Abs((long)(Amount ?? 0))} 格"),
            GameInputStepType.Wait => ("等待", duration),
            _ => ("输入文字", Text ?? string.Empty)
        };
    }
}
