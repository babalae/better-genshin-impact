using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.BgiVision;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Common.Reward;
using BetterGenshinImpact.GameTask.GetGridIcons;
using BetterGenshinImpact.GameTask.I18n;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Model.GameUI;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.VisualBasic.FileIO;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.Common.Job;

/// <summary>
/// 合成指定材料的执行结果。
/// </summary>
public class CraftMaterialResult
{
    /// <summary>
    /// 是否成功完成合成。
    /// </summary>
    public bool Success { get; set; }

    /// <summary>
    /// 目标材料名。
    /// </summary>
    public string MaterialName { get; set; } = string.Empty;

    /// <summary>
    /// 目标合成个数。
    /// </summary>
    public int TargetQuantity { get; set; }

    /// <summary>
    /// 实际设置到界面的合成个数。
    /// </summary>
    public int ActualQuantity { get; set; }

    /// <summary>
    /// 本次使用的材料筛选类型。
    /// </summary>
    public string MaterialType { get; set; } = string.Empty;

    /// <summary>
    /// 本次合成产物汇总。
    /// </summary>
    public List<RewardItem> Rewards { get; set; } = [];

    /// <summary>
    /// 创建成功结果。
    /// </summary>
    /// <param name="materialName">目标材料名。</param>
    /// <param name="targetQuantity">目标合成个数。</param>
    /// <param name="actualQuantity">实际设置个数。</param>
    /// <param name="materialType">材料筛选类型。</param>
    /// <param name="rewards">本次合成产物汇总。</param>
    /// <returns>成功结果。</returns>
    public static CraftMaterialResult CreateSuccess(string materialName, int targetQuantity, int actualQuantity, string materialType,
        List<RewardItem> rewards)
    {
        return new CraftMaterialResult
        {
            Success = true,
            MaterialName = materialName,
            TargetQuantity = targetQuantity,
            ActualQuantity = actualQuantity,
            MaterialType = materialType,
            Rewards = rewards
        };
    }

}

/// <summary>
/// 当前合成界面内按材料名自动合成材料。
/// </summary>
public class CraftMaterialTask
{
    private static readonly Regex PositiveIntRegex = new(@"\d+", RegexOptions.Compiled);
    private static readonly Regex FractionRegex = new(@"(\d+)\s*/\s*(\d+)", RegexOptions.Compiled);
    private static readonly Lazy<Dictionary<string, string>> MaterialTypes = new(LoadMaterialTypes);

    private const string BonusMaterialReturn = "概率返还素材";
    private const string BonusDoubleOutput = "概率额外产出";

    /// <summary>
    /// 存在合成加成角色的材料筛选类型。
    /// </summary>
    private static readonly string[] BonusMaterialTypes = ["角色与武器培养素材", "武器突破素材", "角色天赋素材", "药剂"];

    private readonly ILogger<CraftMaterialTask> _logger = App.GetLogger<CraftMaterialTask>();

    /// <summary>
    /// 本次运行使用的运行环境
    /// </summary>
    private readonly GameRuntime _runtime;
    private IInputChannel _input => InputHub.Foreground;
    private readonly string _materialName;
    private readonly int _targetQuantity;
    private readonly string? _materialType;
    private readonly string? _bonusType;
    private BvPage? _page;
    private CancellationToken _ct;

    /// <summary>
    /// 当前任务使用的 BvPage 实例。
    /// </summary>
    /// <exception cref="InvalidOperationException">任务尚未启动时抛出。</exception>
    private BvPage Page => _page ?? throw new InvalidOperationException("CraftMaterialTask 尚未初始化 BvPage。");

    /// <summary>
    /// 创建当前合成界面自动合成任务。
    /// </summary>
    /// <param name="runtime">本次运行使用的运行环境。</param>
    /// <param name="materialName">目标材料名。</param>
    /// <param name="targetQuantity">目标合成个数。</param>
    /// <param name="materialType">材料筛选类型；为空时从物品 CSV 读取。</param>
    /// <param name="bonusType">合成加成角色类型；为空时不切换加成。</param>
    public CraftMaterialTask(GameRuntime runtime, string materialName, int targetQuantity, string? materialType = null, string? bonusType = null)
    {
        _runtime = runtime;
        _materialName = materialName?.Trim() ?? string.Empty;
        _targetQuantity = targetQuantity;
        _materialType = string.IsNullOrWhiteSpace(materialType) ? null : materialType.Trim();
        _bonusType = string.IsNullOrWhiteSpace(bonusType) ? null : bonusType.Trim();
    }

    /// <summary>
    /// 执行合成任务。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>合成执行结果。</returns>
    /// <exception cref="ArgumentException">材料名为空或合成加成类型非法时抛出。</exception>
    /// <exception cref="ArgumentOutOfRangeException">合成个数小于等于 0 时抛出。</exception>
    /// <exception cref="InvalidOperationException">合成界面、材料筛选、材料搜索或数量设置失败时抛出。</exception>
    public async Task<CraftMaterialResult> Start(CancellationToken ct)
    {
        _ct = ct;
        _page = new BvPage(_runtime, ct);
        ValidateArguments();

        var materialType = ResolveMaterialType();
        await EnsureInCraftingUi();

        _logger.LogInformation("开始合成材料：{MaterialName}，目标个数：{Quantity}，筛选类型：{MaterialType}", _materialName, _targetQuantity, materialType);

        var filterSelection = await SelectMaterialType(materialType);
        await _runtime.Delay(300, _ct);

        if (ConfirmSelectedMaterial())
        {
            _logger.LogInformation("详情区已选中目标材料 {MaterialName}，跳过列表搜索。", _materialName);
        }
        else
        {
            //切换筛选会自动回到列表顶部，如果不需要切换筛选，手动拉到顶部
            if (filterSelection == FilterSelection.AlreadySelected)
            {
                await ResetMaterialListScroll();
            }
            
            await FindAndSelectMaterial();
        }

        await TrySwitchCraftBonus(materialType, _bonusType);

        var adjustedQuantity = await SetCraftQuantity(_targetQuantity);

        var rewards = await SubmitCraftAndClaimResult(adjustedQuantity);

        _logger.LogInformation("材料 {MaterialName} 合成完成，实际设置个数：{Quantity}，产物：{Rewards}",
            _materialName,
            adjustedQuantity,
            FormatRewards(rewards));
        return CraftMaterialResult.CreateSuccess(_materialName, _targetQuantity, adjustedQuantity, materialType, rewards);
    }

    /// <summary>
    /// 校验任务构造参数。
    /// </summary>
    /// <exception cref="ArgumentException">材料名为空或合成加成类型非法时抛出。</exception>
    /// <exception cref="ArgumentOutOfRangeException">合成个数小于等于 0 时抛出。</exception>
    private void ValidateArguments()
    {
        if (string.IsNullOrWhiteSpace(_materialName))
        {
            throw new ArgumentException("材料名不能为空。", nameof(_materialName));
        }

        if (_targetQuantity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(_targetQuantity), _targetQuantity, "合成个数必须大于 0。");
        }

        if (_bonusType is not null && _bonusType != BonusMaterialReturn && _bonusType != BonusDoubleOutput)
        {
            throw new ArgumentException($"合成加成类型只能是“{BonusMaterialReturn}”或“{BonusDoubleOutput}”。", nameof(_bonusType));
        }
    }

    /// <summary>
    /// 解析材料筛选类型，优先使用调用方显式传入的类型。
    /// </summary>
    /// <returns>材料筛选类型。</returns>
    /// <exception cref="InvalidOperationException">未传入材料类型且 CSV 中没有对应材料类型时抛出。</exception>
    private string ResolveMaterialType()
    {
        if (!string.IsNullOrWhiteSpace(_materialType))
        {
            return _materialType;
        }

        if (MaterialTypes.Value.TryGetValue(_materialName, out var materialType) && !string.IsNullOrWhiteSpace(materialType))
        {
            return materialType;
        }

        throw new InvalidOperationException($"未找到材料 {_materialName} 的材料类型，请传入 materialType 或检查物品数据。");
    }

    /// <summary>
    /// 从物品原型 CSV 读取材料类型映射。
    /// </summary>
    /// <returns>材料名到材料类型的映射。</returns>
    private static Dictionary<string, string> LoadMaterialTypes()
    {
        var path = Global.Absolute(@"Assets\Model\ItemV2\item.csv");
        var result = new Dictionary<string, string>();

        using var parser = new TextFieldParser(path, Encoding.UTF8)
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false
        };
        parser.SetDelimiters(",");

        var headers = parser.ReadFields()!;

        int nameIndex = FindHeaderIndex(headers, "item_name");
        int typeIndex = FindHeaderIndex(headers, "material_type");

        while (!parser.EndOfData)
        {
            var columns = parser.ReadFields()!;
            var name = columns[nameIndex].Trim();
            var materialType = columns[typeIndex].Trim();
            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(materialType))
            {
                result[name] = materialType;
            }
        }

        return result;
    }

    /// <summary>
    /// 查找 CSV 表头中第一个匹配的列索引。
    /// </summary>
    /// <param name="headers">CSV 表头。</param>
    /// <param name="candidates">可接受的列名候选。</param>
    /// <returns>匹配到的列索引；未找到时返回 -1。</returns>
    private static int FindHeaderIndex(string[] headers, params string[] candidates)
    {
        for (int i = 0; i < headers.Length; i++)
        {
            var header = headers[i]?.Trim();
            if (candidates.Any(candidate => string.Equals(header, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// 确认当前界面是合成界面，最多重试 5 次、间隔 0.3 秒。
    /// </summary>
    /// <exception cref="InvalidOperationException">当前不在合成界面时抛出。</exception>
    private async Task EnsureInCraftingUi()
    {
        if (await NewRetry.WaitForAction(_runtime, IsInCraftingUi, _ct, 5, 500))
        {
            return;
        }

        throw new InvalidOperationException("请先打开合成界面。");
    }

    /// <summary>
    /// 判断当前是否处于合成界面。
    /// </summary>
    /// <returns>处于合成界面时返回 true。</returns>
    private bool IsInCraftingUi()
    {
        return ContainsText(Rect1080(40, 960, 720, 105), GameTextService.Instance.Get(GameTextKeys.Common.Filter))
               && ContainsText(Rect1080(0, 0, 260, 95), GameTextService.Instance.Get(GameTextKeys.Crafting.Craft));
    }

    /// <summary>
    /// 材料筛选类型的选择结果。
    /// </summary>
    private enum FilterSelection
    {
        /// <summary>
        /// 目标类型已处于选中状态，界面未切换筛选。
        /// </summary>
        AlreadySelected,

        /// <summary>
        /// 本次点击切换了筛选类型。
        /// </summary>
        Switched,

        /// <summary>
        /// 未能选择目标筛选类型。
        /// </summary>
        Failed
    }

    /// <summary>
    /// 选择材料筛选类型，失败时抛出异常。
    /// </summary>
    /// <param name="materialType">材料筛选类型。</param>
    /// <returns>筛选类型的选择结果。</returns>
    /// <exception cref="InvalidOperationException">未找到或无法点击筛选类型时抛出。</exception>
    private async Task<FilterSelection> SelectMaterialType(string materialType)
    {
        var selection = await TrySelectMaterialType(materialType);
        if (selection == FilterSelection.Failed)
        {
            throw new InvalidOperationException($"未能选择材料筛选类型：{materialType}");
        }

        return selection;
    }

    /// <summary>
    /// 在筛选弹窗中选择指定材料类型。
    /// </summary>
    /// <param name="materialType">材料筛选类型。</param>
    /// <returns>筛选类型的选择结果。</returns>
    private async Task<FilterSelection> TrySelectMaterialType(string materialType)
    {
        var localizedMaterialType = LocalizeMaterialType(materialType);
        try
        {
            var confirmation = await Page.GetByText(localizedMaterialType, Rect1080(165, 1000, 279, 34)).TryWaitFor(300);
            if (confirmation.Count > 0)
            {
                return FilterSelection.AlreadySelected;
            }
            await Page.GetByText(GameTextService.Instance.Get(GameTextKeys.Common.Filter), Rect1080(90, 1000, 60, 33)).Click(3000);
            await Page.GetByText(localizedMaterialType, Rect1080(35, 124, 243, 615)).Click(5000);
            return FilterSelection.Switched;
        }
        catch (TimeoutException e)
        {
            _logger.LogWarning("选择材料筛选类型 {MaterialType} 超时：{Message}", materialType, e.Message);
            return FilterSelection.Failed;
        }
    }

    internal static string LocalizeMaterialType(string materialType, string? language = null)
    {
        var key = materialType switch
        {
            "角色与武器培养素材" => GameTextKeys.Crafting.MaterialTypeCharacterAndWeapon,
            "角色天赋素材" => GameTextKeys.Crafting.MaterialTypeCharacterTalent,
            "药剂" => GameTextKeys.Crafting.MaterialTypePotion,
            "鱼饵" => GameTextKeys.Crafting.MaterialTypeBait,
            _ => null
        };
        if (key is null)
        {
            return materialType;
        }

        return language is null ? GameTextService.Instance.Get(key) : GameTextService.Instance.Get(key, language);
    }

    internal static string LocalizeBonusType(string bonusType, string? language = null)
    {
        var key = bonusType switch
        {
            BonusMaterialReturn => GameTextKeys.Crafting.BonusMaterialReturn,
            BonusDoubleOutput => GameTextKeys.Crafting.BonusDoubleOutput,
            _ => null
        };
        if (key is null)
        {
            return bonusType;
        }

        return language is null ? GameTextService.Instance.Get(key) : GameTextService.Instance.Get(key, language);
    }

    /// <summary>
    /// 长按列表区域后向上滚动，把材料列表复位到顶部。
    /// </summary>
    /// <returns>异步任务。</returns>
    private async Task ResetMaterialListScroll()
    {
        _runtime.GameRegion1080PPosMove(763, 195);
        await _runtime.Delay(80, _ct);
        _input.Mouse.LeftButtonDown();
        await _runtime.Delay(1000, _ct);
        _input.Mouse.LeftButtonUp();

        var deadline = DateTime.Now.AddMilliseconds(500);
        while (DateTime.Now < deadline) 
        {
            _input.Mouse.VerticalScroll(2);
            await _runtime.Delay(40, _ct);
        }

        await _runtime.Delay(300, _ct);
    }

    /// <summary>
    /// 查找并选中目标材料，失败时抛出异常。
    /// </summary>
    /// <returns>异步任务。</returns>
    /// <exception cref="InvalidOperationException">未找到目标材料时抛出。</exception>
    private async Task FindAndSelectMaterial()
    {
        if (!await TryFindAndSelectMaterial())
        {
            throw new InvalidOperationException($"未找到材料：{_materialName}");
        }
    }

    /// <summary>
    /// 在合成列表中用图标模型查找并选中目标材料。
    /// </summary>
    /// <returns>找到并选中目标材料时返回 true。</returns>
    private async Task<bool> TryFindAndSelectMaterial()
    {
        using IItemIconRecognizer itemRecognizer = ItemIconRecognizerFactory.CreateConfigured();
        GridScreen gridScreen = new(_runtime, GridParams.Templates[GridScreenName.Crafting], _logger, _ct);
        gridScreen.OnAfterTurnToNewPage += GridScreen.DrawItemsAfterTurnToNewPage;
        gridScreen.OnBeforeScroll += () => _runtime.MaskWindowDrawingBoard.ClearAll();

        try
        {
            await foreach ((ImageRegion pageRegion, Rect itemRect) in gridScreen)
            {
                using ImageRegion itemRegion = pageRegion.DeriveCrop(itemRect);
                using Mat icon = itemRegion.SrcMat.GetGridIcon();
                string? recognizedName = itemRecognizer.Recognize(icon);
                if (recognizedName != _materialName)
                {
                    continue;
                }

                itemRegion.Click();
                await _runtime.Delay(500, _ct);

                if (!ConfirmSelectedMaterial())
                {
                    _logger.LogWarning("模型识别到 {Name}，但详情区图标未确认同名材料，继续搜索。", _materialName);
                    continue;
                }

                return true;
            }
        }
        finally
        {
            _runtime.MaskWindowDrawingBoard.ClearAll();
        }

        return false;
    }

    /// <summary>
    /// 通过右侧详情区图标确认当前选中材料是否为目标材料。
    /// </summary>
    /// <returns>详情区图标识别为目标材料名时返回 true。</returns>
    private bool ConfirmSelectedMaterial()
    {
        using IItemIconRecognizer itemRecognizer = ItemIconRecognizerFactory.CreateConfigured();
        using ImageRegion ra = Page.Screenshot();
        using ImageRegion iconRegion = ra.DeriveCrop(Rect1080(1275, 320, 138, 138));//1080P下右侧目标材料的图标位置，其他分辨率没测
        using Mat icon = iconRegion.SrcMat.Resize(new Size(125, 125));
        return itemRecognizer.Recognize(icon) == _materialName;
    }

    /// <summary>
    /// 按目标加成类型切换合成加成角色，筛选类型不适用或未拥有对应角色时只记日志。
    /// </summary>
    /// <param name="materialType">当前材料筛选类型。</param>
    /// <param name="bonusType">目标合成加成类型；为空时不切换。</param>
    /// <returns>异步任务。</returns>
    /// <exception cref="InvalidOperationException">进入角色选择界面失败或加成未能应用时抛出。</exception>
    private async Task TrySwitchCraftBonus(string materialType, string? bonusType)
    {
        if (bonusType is null)
        {
            return;
        }

        if (!BonusMaterialTypes.Contains(materialType))
        {
            _logger.LogInformation("筛选类型 {MaterialType} 没有合成加成角色，跳过加成切换。", materialType);
            return;
        }

        var localizedBonusType = LocalizeBonusType(bonusType);
        var bonusRect = Rect1080(1710, 744, 151, 41);
        if (ContainsText(bonusRect, localizedBonusType))
        {
            _logger.LogInformation("当前合成加成已经是 {BonusType}，无需切换。", bonusType);
            return;
        }

        _logger.LogInformation("切换合成加成角色为 {BonusType}。", bonusType);
        await Page.Flow()
            .WithDefaultTimeout(5000)
            .WithDefaultRetryInterval(500)
            .Click(1600, 860)
            .UntilText(GameTextService.Instance.Get(GameTextKeys.Common.CharacterSelection), Rect1080(0, 0, 300, 100))
            .Run();
        await _runtime.Delay(300, _ct);

        var effectText = GameTextService.Instance.Get(bonusType == BonusDoubleOutput
            ? GameTextKeys.Crafting.BonusDoubleOutputEffect
            : GameTextKeys.Crafting.BonusMaterialReturnEffect);
        var target = Page.Ocr(Rect1080(0, 0, 960, 1080))
            .FirstOrDefault(region => StringUtils.RemoveAllSpace(region.Text).Contains(effectText));

        if (target is null)
        {
            _logger.LogWarning("未拥有提供 {BonusType} 加成的角色，退出角色选择界面。", bonusType);
            await Page.Flow()
                .Do((Action)(() => Page.Keyboard.KeyPress(Vanara.PInvoke.User32.VK.VK_ESCAPE)))
                .UntilText(GameTextService.Instance.Get(GameTextKeys.Crafting.Craft), Rect1080(0, 0, 300, 100))
                .Run();
            return;
        }

        target.Click();
        await Page.Flow()
            .WithDefaultTimeout(5000)
            .WithDefaultRetryInterval(500)
            .WaitUntilText(localizedBonusType, bonusRect)
            .Run();
    }

    /// <summary>
    /// 设置本次合成个数并校验最终数量。
    /// </summary>
    /// <param name="targetQuantity">目标合成个数。</param>
    /// <returns>最终校验到的合成个数。</returns>
    /// <exception cref="InvalidOperationException">最大可合成个数、当前合成个数读取失败，材料不足或最终数量不匹配时抛出。</exception>
    private async Task<int> SetCraftQuantity(int targetQuantity)
    {
        var addButton = (X: 1614, Y: 672);
        var reduceButton = (X: 1074, Y: 672);

        var maxQuantity = ReadMaxCraftQuantity();
        if (maxQuantity <= 0)
        {
            throw new InvalidOperationException("未能识别最大可合成个数。");
        }

        if (targetQuantity > maxQuantity)
        {
            throw new InvalidOperationException($"材料不足以合成指定个数，目标 {targetQuantity}，当前最多可合成 {maxQuantity}。");
        }

        if (maxQuantity == 1)
        {
            return 1;
        }

        await DragSliderToRatio(0);
        await _runtime.Delay(250, _ct);

        var ratio = Math.Clamp((targetQuantity - 1d) / (maxQuantity - 1d), 0d, 1d);
        await DragSliderToRatio(ratio);
        await _runtime.Delay(350, _ct);

        var actualQuantity = ReadCurrentCraftQuantity();
        if (actualQuantity <= 0)
        {
            throw new InvalidOperationException("未能读取当前合成个数。");
        }

        if (Math.Abs(actualQuantity - targetQuantity) > 30)
        {
            await DragSliderToRatio(ratio);
            await _runtime.Delay(350, _ct);
            actualQuantity = ReadCurrentCraftQuantity();
            if (actualQuantity <= 0 || Math.Abs(actualQuantity - targetQuantity) > 30)
            {
                throw new InvalidOperationException($"滑块调整合成个数后校验失败，目标 {targetQuantity}，当前 {actualQuantity}。");
            }
        }

        while (actualQuantity < targetQuantity)
        {
            _runtime.GameRegion1080PPosClick(addButton.X, addButton.Y);
            await _runtime.Delay(60, _ct);
            actualQuantity++;
        }

        while (actualQuantity > targetQuantity)
        {
            _runtime.GameRegion1080PPosClick(reduceButton.X, reduceButton.Y);
            await _runtime.Delay(60, _ct);
            actualQuantity--;
        }

        await _runtime.Delay(200, _ct);
        var verifiedQuantity = ReadCurrentCraftQuantity();
        if (verifiedQuantity <= 0)
        {
            throw new InvalidOperationException("最终合成个数读取失败。");
        }

        if (verifiedQuantity != targetQuantity)
        {
            throw new InvalidOperationException($"最终合成个数与目标不一致，目标 {targetQuantity}，当前 {verifiedQuantity}。");
        }

        return verifiedQuantity;
    }

    /// <summary>
    /// 读取右侧当前合成个数。
    /// </summary>
    /// <returns>识别到的当前合成个数；失败时返回 0。</returns>
    private int ReadCurrentCraftQuantity()
    {
        var text = StringUtils.ConvertFullWidthNumToHalfWidth(ReadOcrText(Rect1080(1248, 615, 221, 34)));
        return ReadFirstPositiveInt(text);
    }

    /// <summary>
    /// 读取当前材料最大可合成个数。
    /// </summary>
    /// <returns>最大可合成个数；识别失败时返回 0。</returns>
    private int ReadMaxCraftQuantity()
    {
        var maxText = StringUtils.ConvertFullWidthNumToHalfWidth(ReadOcrText(Rect1080(1522, 653, 72, 32)));
        var maxQuantity = ReadFirstPositiveInt(maxText);
        if (maxQuantity > 0)
        {
            return maxQuantity;
        }

        var materialText = StringUtils.ConvertFullWidthNumToHalfWidth(ReadOcrText(Rect1080(933, 912, 561, 33)));
        var counts = FractionRegex.Matches(materialText)
            .Select(match =>
            {
                var owned = StringUtils.TryParseInt(match.Groups[1].Value, 0);
                var required = StringUtils.TryParseInt(match.Groups[2].Value, 0);
                return required > 0 ? owned / required : 0;
            })
            .ToList();

        return counts.Count > 0 ? counts.Min() : 0;
    }

    /// <summary>
    /// 从文本中读取第一个正整数。
    /// </summary>
    /// <param name="text">待解析文本。</param>
    /// <returns>第一个正整数；没有数字时返回 0。</returns>
    private static int ReadFirstPositiveInt(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        var match = PositiveIntRegex.Match(StringUtils.RemoveAllSpace(text));
        return match.Success ? StringUtils.TryParseInt(match.Value, 0) : 0;
    }

    /// <summary>
    /// 将合成数量滑块拖动到指定比例位置。
    /// </summary>
    /// <param name="ratio">滑块比例，0 表示最左侧，1 表示最右侧。</param>
    /// <returns>异步任务。</returns>
    private async Task DragSliderToRatio(double ratio)
    {
        const int sliderStartX = 1173;
        const int sliderEndX = 1521;
        const int sliderY = 672;

        var x = sliderStartX + (sliderEndX - sliderStartX) * Math.Clamp(ratio, 0d, 1d);
        _runtime.GameRegion1080PPosMove(sliderStartX, sliderY);
        await _runtime.Delay(80, _ct);
        _input.Mouse.LeftButtonDown();
        try
        {
            const int steps = 12;
            for (int step = 0; step <= steps; step++)
            {
                var currentX = sliderStartX + (x - sliderStartX) * step / steps;
                _runtime.GameRegion1080PPosMove(currentX, sliderY);
                await _runtime.Delay(25, _ct);
            }
        }
        finally
        {
            _input.Mouse.LeftButtonUp();
        }
    }

    /// <summary>
    /// 提交合成并按顺序确认合成消耗与产物获得弹窗。
    /// </summary>
    /// <param name="actualQuantity">实际合成个数。</param>
    /// <returns>本次合成产物汇总。</returns>
    /// <exception cref="InvalidOperationException">合成提交或任一确认按钮未能识别点击时抛出。</exception>
    private async Task<List<RewardItem>> SubmitCraftAndClaimResult(int actualQuantity)
    {
        try
        {
            var rewards = CreateDefaultCraftRewards(actualQuantity);

            // 分别是右下角合成按钮、弹窗确认合成按钮、弹窗产物确认按钮。
            var craftText = GameTextService.Instance.Get(GameTextKeys.Crafting.Craft);
            var confirmText = GameTextService.Instance.Get(GameTextKeys.Common.Confirm);
            await Page.GetByText(craftText, Rect1080(1588, 967, 332, 113)).Click(5000);
            await Page.GetByText(confirmText, Rect1080(980, 725, 370, 70)).Click(5000);

            var resultConfirmButtons = await Page.GetByText(confirmText, Rect1080(790, 875, 340, 65)).WaitFor(5000);
            rewards = RecognizeCraftRewards(actualQuantity);

            resultConfirmButtons.First().Click();
            return rewards;
        }
        catch (TimeoutException e)
        {
            throw new InvalidOperationException("合成提交与确认流程失败。", e);
        }
    }

    /// <summary>
    /// 识别产物弹窗中的实际合成产物，失败时回退为默认产物。
    /// </summary>
    /// <param name="actualQuantity">实际合成个数。</param>
    /// <returns>识别到的产物汇总。</returns>
    private List<RewardItem> RecognizeCraftRewards(int actualQuantity)
    {
        try
        {
            var rewardSummary = RewardResultRecognizer.Instance.RecognizeMultiPage(_runtime, 1);
            var rewards = rewardSummary
                .Where(pair => pair.Value > 0)
                .Select((pair, index) => new RewardItem(pair.Key, -1, pair.Value, index))
                .ToList();

            if (rewards.Count > 0)
            {
                return rewards;
            }

            _logger.LogWarning("合成产物识别结果为空，已回退为默认产物。");
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "合成产物识别失败，已回退为默认产物。");
        }

        return CreateDefaultCraftRewards(actualQuantity);
    }

    /// <summary>
    /// 创建产物识别失败时的默认合成产物。
    /// </summary>
    /// <param name="actualQuantity">实际合成个数。</param>
    /// <returns>默认合成产物汇总。</returns>
    private List<RewardItem> CreateDefaultCraftRewards(int actualQuantity)
    {
        return [new RewardItem(_materialName, -1, actualQuantity, 0)];
    }

    /// <summary>
    /// 格式化产物汇总日志文本。
    /// </summary>
    /// <param name="rewards">产物汇总。</param>
    /// <returns>用于日志输出的产物文本。</returns>
    private static string FormatRewards(IEnumerable<RewardItem> rewards)
    {
        return string.Join(", ", rewards.Select(reward => reward.ToString()));
    }

    /// <summary>
    /// 读取指定区域内的 OCR 文本。
    /// </summary>
    /// <param name="rect">待识别区域。</param>
    /// <returns>按从上到下、从左到右顺序拼接的 OCR 文本。</returns>
    private string ReadOcrText(Rect rect)
    {
        return string.Concat(Page.Ocr(rect)
            .OrderBy(region => region.Y)
            .ThenBy(region => region.X)
            .Select(region => region.Text));
    }

    /// <summary>
    /// 判断指定区域内是否包含目标文本。
    /// </summary>
    /// <param name="rect">待识别区域。</param>
    /// <param name="text">目标文本。</param>
    /// <returns>包含目标文本时返回 true。</returns>
    private bool ContainsText(Rect rect, string text)
    {
        var normalizedText = StringUtils.RemoveAllSpace(ReadOcrText(rect));
        return normalizedText.Contains(StringUtils.RemoveAllSpace(text), StringComparison.Ordinal);
    }

    /// <summary>
    /// 将 1080P 基准矩形转换为当前截图尺寸矩形。
    /// </summary>
    /// <param name="x">1080P 基准左上角 X。</param>
    /// <param name="y">1080P 基准左上角 Y。</param>
    /// <param name="width">1080P 基准宽度。</param>
    /// <param name="height">1080P 基准高度。</param>
    /// <returns>当前截图尺寸下的矩形。</returns>
    private Rect Rect1080(int x, int y, int width, int height)
    {
        var scale = _runtime.SystemInfo.AssetScale;
        return new Rect(
            (int)Math.Round(x * scale),
            (int)Math.Round(y * scale),
            (int)Math.Round(width * scale),
            (int)Math.Round(height * scale));
    }
}
