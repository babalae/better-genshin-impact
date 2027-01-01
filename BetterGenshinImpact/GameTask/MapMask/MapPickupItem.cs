using System;
using System.Linq;
using BetterGenshinImpact.GameTask.I18n;
using BetterGenshinImpact.Model.MaskMap;

namespace BetterGenshinImpact.GameTask.MapMask;

/// <summary>游戏内名称与地图标签的对应关系。米游社和 HoYoLAB 共用标签编号。</summary>
/// <param name="Key">游戏文本键。</param>
/// <param name="LabelId">官方地图的标签编号。</param>
/// <param name="IsChest">是否为宝箱。</param>
internal sealed record MapPickupItem(string Key, string LabelId, bool IsChest)
{
    /// <summary>只匹配明确的神瞳种类与宝箱品质，排除任务和解谜标签。</summary>
    private static readonly MapPickupItem[] Items =
    [
        new(GameTextKeys.MapPickup.Anemoculus, "5", false),
        new(GameTextKeys.MapPickup.Geoculus, "6", false),
        new(GameTextKeys.MapPickup.Electroculus, "194", false),
        new(GameTextKeys.MapPickup.Dendroculus, "403", false),
        new(GameTextKeys.MapPickup.Hydroculus, "508", false),
        new(GameTextKeys.MapPickup.Pyroculus, "626", false),
        new(GameTextKeys.MapPickup.Lunoculus, "694", false),
        new(GameTextKeys.MapPickup.Cryoculus, "833", false),
        new(GameTextKeys.MapPickup.CommonChest, "17", true),
        new(GameTextKeys.MapPickup.ExquisiteChest, "44", true),
        new(GameTextKeys.MapPickup.PreciousChest, "45", true),
        new(GameTextKeys.MapPickup.LuxuriousChest, "46", true),
        new(GameTextKeys.MapPickup.RemarkableChest, "269", true),
        new(GameTextKeys.MapPickup.LightChest, "879", true),
    ];

    /// <summary>记录使用固定名称，与游戏和地图语言无关。</summary>
    public string Name => GameTextService.Instance.Get(Key, GameTextService.BaseLanguage);

    /// <summary>自动拾取可能返回宝箱名称本身，也可能带开启动作。</summary>
    public static MapPickupItem? FromInteraction(string text, string language)
    {
        var gameText = GameTextService.Instance;
        var name = text.Trim();
        foreach (var prefix in new[] { GameTextKeys.MapPickup.OpenPrefix, GameTextKeys.MapPickup.OpenAltPrefix })
        {
            var action = gameText.Get(prefix, language);
            if (name.StartsWith(action, StringComparison.Ordinal))
            {
                name = name[action.Length..].Trim();
                break;
            }
        }

        return Items.FirstOrDefault(item => item.IsChest && name == gameText.Get(item.Key, language));
    }

    /// <summary>只从获得列表的物品行识别神瞳。忽略空格、数量和可选的“散失的”前缀。</summary>
    public static MapPickupItem? FromReward(string text, string language)
    {
        var gameText = GameTextService.Instance;
        var name = text.Replace(" ", string.Empty);
        var prefix = gameText.Get(GameTextKeys.MapPickup.LostPrefix, language);
        if (name.StartsWith(prefix, StringComparison.Ordinal))
        {
            name = name[prefix.Length..];
        }

        // OCR 有时会漏掉乘号。只去除数量字符再精确匹配，避免将神瞳共鸣石识别为神瞳。
        name = name.TrimEnd('×', 'x', 'X', '*', '1');
        return Items.FirstOrDefault(item => !item.IsChest && name == gameText.Get(item.Key, language));
    }

    /// <summary>地图标签对应的物品，不是神瞳或宝箱时返回 null。</summary>
    public static MapPickupItem? FromLabel(MaskMapPointLabel label, MapPointApiProvider provider) =>
        Items.FirstOrDefault(item => item.Matches(label, provider));

    /// <summary>官方地图按标签编号匹配；酒馆各地区的编号不同，按中文名匹配。</summary>
    private bool Matches(MaskMapPointLabel label, MapPointApiProvider provider)
    {
        if (provider != MapPointApiProvider.KongyingTavern)
        {
            return label.LabelId == LabelId;
        }

        var name = label.Name.Trim();
        return name == Name || name == Name.Replace("的", string.Empty)
            || (!IsChest && name == GameTextService.Instance.Get(GameTextKeys.MapPickup.LostPrefix, GameTextService.BaseLanguage) + Name);
    }
}
