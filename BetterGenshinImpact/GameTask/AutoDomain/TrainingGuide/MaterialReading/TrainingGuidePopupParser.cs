using System;
using System.Text.RegularExpressions;
using BetterGenshinImpact.GameTask.I18n;

namespace BetterGenshinImpact.GameTask.AutoDomain.TrainingGuide;

public sealed record TrainingGuideMaterialReading(
    TrainingGuideMaterial Material, int Stock, int Required, bool IsTarget);

/// <summary>只解析局部 OCR 的库存和培养目标。缺失数字不等于零。</summary>
public static class TrainingGuidePopupParser
{
    /// <summary>材料身份由图标确认；只接受明确的库存/培养标签，不依赖描述、来源或可合成数量。</summary>
    public static TrainingGuideMaterialReading? ParseQuantities(TrainingGuideMaterial material, string footer)
    {
        var localizedDemand = GameTextService.Instance.Get(GameTextKeys.TrainingGuide.DemandLabel);
        var localizedInventory = GameTextService.Instance.Get(GameTextKeys.TrainingGuide.InventoryLabel);
        var demandLabels = localizedDemand == "培养需求" ? new[] { "培养需求" } : new[] { localizedDemand, "培养需求" };
        var inventoryLabels = localizedInventory == "当前拥有" ? new[] { "当前拥有" } : new[] { localizedInventory, "当前拥有" };
        var demandRegex = new Regex($"^(?:{string.Join('|', Array.ConvertAll(demandLabels, Regex.Escape))})[:：]?([0-9]+)/([0-9]+)$");
        var inventoryRegex = new Regex($"^(?:{string.Join('|', Array.ConvertAll(inventoryLabels, Regex.Escape))})[:：]?([0-9]+)$");

        var lines = footer.Replace('／', '/').Split('\n');
        TrainingGuideMaterialReading? result = null;
        foreach (var raw in lines)
        {
            var line = Regex.Replace(raw, @"\s+", "");
            var demand = demandRegex.Match(line);
            var inventory = inventoryRegex.Match(line);
            if (!demand.Success && !inventory.Success)
            {
                if (Array.Exists(demandLabels, label => line.Contains(label, StringComparison.Ordinal))
                    || Array.Exists(inventoryLabels, label => line.Contains(label, StringComparison.Ordinal)))
                {
                    return null;
                }
                continue;
            }
            if (result != null) return null;
            if (!int.TryParse((demand.Success ? demand : inventory).Groups[1].Value, out var stock)) return null;
            var required = 0;
            if (demand.Success && (!int.TryParse(demand.Groups[2].Value, out required) || required <= 0)) return null;
            result = new(material, stock, required, demand.Success);
        }
        return result;
    }
}
