using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoMusicGame;
using BetterGenshinImpact.GameTask.AutoPick;
using BetterGenshinImpact.GameTask.AutoSkip;
using BetterGenshinImpact.GameTask.AutoSkip.Assets;
using BetterGenshinImpact.GameTask.QuickClaimReward;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.Core.Config;

/// <summary>一个可选内容。</summary>
/// <param name="Value">保存到配置中的值。</param>
/// <param name="Label">展示文字。</param>
public sealed record SettingChoice(string Value, string Label);

/// <summary>以文字保存、但只能取固定内容的设置有哪些可选内容，由设置页和对外接口共用。</summary>
public static class SettingChoices
{
    /// <summary>选择对话选项的优先级。</summary>
    public static IReadOnlyList<string> ClickChatOptions { get; } = ["优先选择第一个选项", "随机选择选项", "优先选择最后一个选项", "不选择选项"];

    /// <summary>拾取按键；也可以使用其他大写字母。</summary>
    public static IReadOnlyList<string> PickKeys { get; } = ["F", "E", "G"];

    /// <summary>画中画的画面来源。</summary>
    public static IReadOnlyDictionary<string, string> PictureInPictureSourceTypes { get; } = new Dictionary<string, string>
    {
        { nameof(PictureSourceType.CaptureLoop), "60帧模式" },
        { nameof(PictureSourceType.TriggerDispatcher), "截图器供图" }
    };

    /// <summary>剧情简介的性能层级。</summary>
    public static IReadOnlyList<string> SynopsisPerformances { get; } = ["低", "中", "高"];

    /// <summary>剧情简介的风格。</summary>
    public static IReadOnlyDictionary<string, string> SynopsisStyles { get; } = new Dictionary<string, string>
    {
        { nameof(SynopsisStyleType.Normal), "正常风格" },
        { nameof(SynopsisStyleType.Simple), "简洁风格" },
        { nameof(SynopsisStyleType.Funny), "搞笑风格" },
        { nameof(SynopsisStyleType.Custom), "自定义风格" }
    };

    /// <summary>角色在队伍中的位置，空表示不指定。</summary>
    public static IReadOnlyList<string> AvatarIndexes { get; } = ["", "1", "2", "3", "4"];

    /// <summary>自动千音雅集的目标难度。</summary>
    public static IReadOnlyList<string> MusicLevels { get; } = ["传说", "大师", "困难", "普通", "所有"];

    /// <summary>一键战斗宏的快捷键触发方式。</summary>
    public static IReadOnlyList<string> CombatMacroHotkeyModes { get; } =
        [OneKeyFightTask.HoldOnMode, OneKeyFightTask.HoldFinishMode, OneKeyFightTask.TickMode];

    /// <summary>一键领取奖励的快捷键触发方式。</summary>
    public static IReadOnlyList<string> ClaimRewardHotkeyModes { get; } = [OneKeyClaimRewardTask.ClickOnceMode, OneKeyClaimRewardTask.HoldMode];

    /// <summary>取得一项设置的可选内容；没有固定内容时为 null。</summary>
    /// <param name="propertyName">配置类中的属性名。</param>
    public static IReadOnlyList<SettingChoice>? Find(string propertyName) => propertyName switch
    {
        nameof(AutoSkipConfig.ClickChatOption) => ToChoices(ClickChatOptions),
        nameof(AutoPickConfig.PickKey) => ToChoices(PickKeys),
        nameof(AutoSkipConfig.PictureInPictureSourceType) => ToChoices(PictureInPictureSourceTypes),
        nameof(AutoSkipConfig.SynopsisPerformance) => ToChoices(SynopsisPerformances),
        nameof(AutoSkipConfig.SynopsisStyle) => ToChoices(SynopsisStyles),
        nameof(AutoSkipConfig.AutoHangoutCharacterChoose) => ToChoices(["", .. HangoutConfig.Instance.HangoutCharacters]),
        // 分支必须属于所选的角色，因此在展示文字中写明角色
        nameof(AutoSkipConfig.AutoHangoutEndChoose) => HangoutConfig.Instance.HangoutEndings
            .SelectMany(pair => pair.Value.Select(ending => new SettingChoice(ending, $"{pair.Key} · {ending}"))).ToArray(),
        nameof(AutoFightConfig.GuardianAvatar) => ToChoices(AvatarIndexes),
        nameof(AutoMusicGameConfig.MusicLevel) => ToChoices(MusicLevels),
        nameof(MacroConfig.CombatMacroHotkeyMode) => ToChoices(CombatMacroHotkeyModes),
        nameof(MacroConfig.OneKeyClaimRewardHotkeyMode) => ToChoices(ClaimRewardHotkeyModes),
        _ => null
    };

    /// <summary>展示文字与保存的值相同的可选内容。</summary>
    private static SettingChoice[] ToChoices(IEnumerable<string> values) => values.Select(value => new SettingChoice(value, value)).ToArray();

    /// <summary>另有展示文字的可选内容。</summary>
    private static SettingChoice[] ToChoices(IReadOnlyDictionary<string, string> values)
        => values.Select(pair => new SettingChoice(pair.Key, pair.Value)).ToArray();
}
