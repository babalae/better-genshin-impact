using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Service.AccountRecords;
using BetterGenshinImpact.Service.AccountRecords.Model;
using Microsoft.ClearScript;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Core.Script.Dependence;

/// <summary>
/// 脚本宿主对象 <c>inventory</c>：把脚本识别到的物品数量写入本次运行账户的库存。
/// 只接收当前总数，不接收增减；目标账户由任务计划的运行账户决定，脚本不能指定其他账户。
/// </summary>
public class Inventory
{
    /// <summary>背包物品计数用 -2 表示找到了物品但没有识别出数量（见 CountInventoryItem）。</summary>
    private const long UnrecognizedQuantity = -2;

    /// <summary>库存存储。</summary>
    private readonly InventoryStore _store;

    /// <summary>本次运行的账户 ID；不在任务计划中运行时为空。</summary>
    private readonly string? _accountId;

    /// <summary>写入记录的来源，即当前脚本。</summary>
    private readonly AccountRecordSource _source;

    /// <summary>记录未写入的物品。</summary>
    private readonly ILogger? _logger;

    /// <summary>为一次脚本运行创建库存宿主。</summary>
    /// <param name="store">库存存储</param>
    /// <param name="accountId">本次运行的账户 ID；没有运行账户时为空</param>
    /// <param name="scriptName">脚本清单中的名称，作为记录来源</param>
    /// <param name="logger">日志</param>
    public Inventory(InventoryStore store, string? accountId, string scriptName, ILogger? logger = null)
    {
        _store = store;
        _accountId = accountId;
        _source = new AccountRecordSource { Reference = "JsScript/" + scriptName, DisplayName = scriptName };
        _logger = logger;
    }

    /// <summary>
    /// 写入物品的当前总数，例如 <c>await inventory.report({ "摩拉": 120000, "地脉的新芽": 35 })</c>。
    /// 也可以直接传入背包物品计数任务（CountInventoryItem）的返回值。没有列出的物品保持原样。
    /// </summary>
    /// <param name="items">物品名称到当前总数；名称须为物品的标准中文名称，数量须为整数</param>
    /// <returns>成功写入的物品数量；未写入的物品记入日志，并在库存中显示为异常</returns>
    /// <exception cref="InvalidOperationException">脚本不是由任务计划运行，没有可写入的账户</exception>
    /// <exception cref="ArgumentException">参数不是“名称: 数量”对象，或数量不是整数</exception>
    public async Task<int> Report(object items)
    {
        using var scriptOperation = ScriptHostOperations.Enter();
        if (_accountId is not { } accountId)
            throw new InvalidOperationException("没有可写入库存的账户：请把脚本加入任务计划运行，库存会记到该次运行的账户。");
        var quantities = ReadQuantities(items);
        var now = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        // 1. 没有识别出数量的物品只记录失败，保留原有库存
        foreach (var (name, _) in quantities.Where(item => item.Quantity == UnrecognizedQuantity))
        {
            await _store.ReportFailureAsync(accountId, _source, name, "没有识别出数量");
            _logger?.LogWarning("库存未写入 {Name}：没有识别出数量", name);
        }

        // 2. 其余物品一次写入；名称未收录等问题由库存逐项拒绝并保留异常
        var reports = quantities.Where(item => item.Quantity != UnrecognizedQuantity)
            .Select(item => new InventoryReport { Name = item.Name, Quantity = item.Quantity, RecordedAt = now }).ToArray();
        if (reports.Length == 0)
            return 0;
        var result = await _store.ReportAsync(accountId, _source, reports);
        foreach (var (name, reason) in result.Rejected)
            _logger?.LogWarning("库存未写入 {Name}：{Reason}", name, reason);
        _logger?.LogInformation("已写入 {Count} 项库存", result.Accepted.Count);
        return result.Accepted.Count;
    }

    /// <summary>读取脚本对象，或宿主任务返回的字典。</summary>
    /// <param name="items">脚本传入的参数</param>
    private static List<(string Name, long Quantity)> ReadQuantities(object? items) => items switch
    {
        IDictionary<string, object> dictionary => dictionary.Select(item => (item.Key, ToQuantity(item.Key, item.Value))).ToList(),
        ScriptObject script => script.PropertyNames.Select(name => (name, ToQuantity(name, script.GetProperty(name)))).ToList(),
        _ => throw new ArgumentException("库存参数须为“物品名称: 当前总数”的对象，例如 { \"摩拉\": 120000 }。")
    };

    /// <summary>脚本中的数字可能以 int、long 或 double 传入，只接受能准确表示的整数。</summary>
    /// <param name="name">物品名称，用于错误说明</param>
    /// <param name="value">脚本传入的数量</param>
    private static long ToQuantity(string name, object? value) => value switch
    {
        int number => number,
        long number => number,
        double number when Math.Truncate(number) == number && Math.Abs(number) <= 9007199254740991 => (long)number,
        _ => throw new ArgumentException($"物品“{name}”的数量须为整数。")
    };
}
