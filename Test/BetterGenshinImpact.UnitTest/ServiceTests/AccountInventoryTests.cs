using System.Globalization;
using BetterGenshinImpact.Core.Script.Dependence;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.AccountRecords;
using BetterGenshinImpact.Service.AccountRecords.Model;
using BetterGenshinImpact.ViewModel.Controls;
using Microsoft.ClearScript.V8;

namespace BetterGenshinImpact.UnitTest.ServiceTests;

/// <summary>
/// 库存以 Pulonia 账户为主体：在临时目录用真实的库存存储与账户服务验证修改 UID 后库存仍属于该账户、
/// 删除账户时一并删除，以及 JSON 文件与脚本两种写入方式。与其他人工操作测试共用门禁，串行执行。
/// </summary>
[Collection("AccountRecordsManualOperations")]
public sealed class AccountInventoryTests : IDisposable
{
    /// <summary>每个测试独立的 Pulonia 数据根。</summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "BetterGI.AccountInventoryTests", Guid.NewGuid().ToString("N"));

    /// <summary>Pulonia 存储，保存账户目录。</summary>
    private readonly PuloniaTaskStore _puloniaStore;

    /// <summary>账户服务。</summary>
    private readonly PuloniaAccountService _accounts;

    /// <summary>与账户服务共用数据根的库存存储。</summary>
    private readonly InventoryStore _store;

    /// <summary>建立测试字典、库存存储与账户服务，不依赖资源包或用户目录。</summary>
    public AccountInventoryTests()
    {
        Directory.CreateDirectory(_root);
        var csv = Path.Combine(_root, "items.csv");
        File.WriteAllText(csv, "item_name,material_type\n摩拉,货币\n甜甜花,材料\n");
        _puloniaStore = new PuloniaTaskStore(_root);
        _accounts = new PuloniaAccountService(_puloniaStore, new PuloniaInstanceKeyProvider(PuloniaInstanceKey.Primary));
        _store = new InventoryStore(new InventoryCatalog(csv), _puloniaStore);
    }

    /// <summary>修改或清空 UID 后库存仍属于该账户；删除账户时库存一并删除，其他账户不受影响。</summary>
    [Fact]
    public async Task Inventory_FollowsAccountNotUid()
    {
        var settings = await AddAccountsAsync("100000002", "100000003");
        var (first, second) = (settings.Accounts[1], settings.Accounts[2]);
        await ReportAsync(first.Id, 8);
        await ReportAsync(second.Id, 9);

        // 1. 两个账户互换 UID，再清空其中一个：库存都留在原账户
        (first.Uid, second.Uid) = (second.Uid, first.Uid);
        settings = await SaveAsync(settings);
        // 目录中最多一个账户可以不填 UID，先给“我的账户”填写
        (settings.Accounts[0].Uid, settings.Accounts[2].Uid) = ("100000001", null);
        settings = await SaveAsync(settings);
        Assert.Equal(8, await ReadAsync(first.Id));
        Assert.Equal(9, await ReadAsync(second.Id));

        // 2. 删除账户：影响说明列出库存，保存后它的库存目录不再存在
        Assert.Contains("库存记录", (await _accounts.DescribeAccountRemovalAsync(first.Id)).Describe());
        Assert.False((await _accounts.DescribeAccountRemovalAsync(settings.Accounts[0].Id)).HasInventory);
        settings.Accounts.RemoveAt(1);
        await SaveAsync(settings);
        Assert.False(Directory.Exists(PuloniaTaskStore.GetInventoryDirectory(_root, first.Id)));
        Assert.Equal(9, await ReadAsync(second.Id));
    }

    /// <summary>导入窗口把文件写入所选账户；文件 UID 与账户不同时不能导入，账户没有填写 UID 时可以导入。</summary>
    [Fact]
    public async Task Import_ChecksFileUidAgainstSelectedAccount()
    {
        var settings = await AddAccountsAsync("100000002", "100000003");
        var (first, second) = (settings.Accounts[1], settings.Accounts[2]);
        await ReportAsync(first.Id, 8);
        var path = Path.Combine(_root, "exchange.json");
        await File.WriteAllTextAsync(path, (await _store.ExportInventoryAsync(first.Id, first.Uid!)).ToString());

        // 1. 文件属于另一个 UID：说明原因，执行导入也不写入
        var mismatch = new AccountRecordsImportViewModel(_store, second);
        await mismatch.LoadFileAsync(path);
        Assert.False(mismatch.HasPackage);
        Assert.Contains("文件属于 UID 100000002", mismatch.Message);
        await mismatch.ImportCommand.ExecuteAsync(null);
        Assert.False(mismatch.HasWritten);
        Assert.Null(await ReadAsync(second.Id));

        // 2. 没有填写 UID 的账户：可以导入，写入后通知库存页签刷新
        var my = settings.Accounts[0];
        var import = new AccountRecordsImportViewModel(_store, my);
        await import.LoadFileAsync(path);
        Assert.True(import.HasPackage);
        await import.ImportCommand.ExecuteAsync(null);
        Assert.True(import.HasWritten);
        Assert.False(import.HasImportErrors);
        Assert.Equal(8, await ReadAsync(my.Id));
    }

    /// <summary>脚本把当前总数写入本次运行的账户，来源显示为脚本名称；未收录的名称与未识别的数量不写入，也不改变原有库存。</summary>
    [Fact]
    public async Task ScriptReport_WritesToRunAccount()
    {
        var account = (await _accounts.LoadAccountsAsync()).Accounts[0];
        await ReportAsync(account.Id, 8);
        using var engine = CreateEngine(account.Id);

        Assert.Equal(1, await EvaluateAsync(engine, "inventory.report({ '摩拉': 120000, '不存在的物品': 3, '甜甜花': -2 })"));
        var workspace = await _store.ReadAsync(account.Id);
        Assert.Equal(120000, workspace.Inventory.Items["摩拉"][0].Quantity);
        Assert.Equal("识别脚本", workspace.Sources[workspace.Inventory.Items["摩拉"][0].Source].DisplayName);
        Assert.Equal("UnknownName", workspace.Inventory.Errors["不存在的物品"].Code);
        Assert.Equal("ReadFailed", workspace.Inventory.Errors["甜甜花"].Code);
        Assert.False(workspace.Inventory.Items.ContainsKey("甜甜花"));

        // 背包物品计数返回的宿主字典可以直接传入
        engine.AddHostObject("counted", (IDictionary<string, object>)new System.Dynamic.ExpandoObject());
        engine.Execute("counted['甜甜花'] = 35");
        Assert.Equal(1, await EvaluateAsync(engine, "inventory.report(counted)"));
        Assert.Equal(35, (await _store.ReadAsync(account.Id)).Inventory.Items["甜甜花"][0].Quantity);
    }

    /// <summary>没有运行账户、参数不是对象或数量不是整数时抛出错误，不写入任何内容。</summary>
    [Fact]
    public async Task ScriptReport_RejectsMissingAccountAndInvalidQuantity()
    {
        var account = (await _accounts.LoadAccountsAsync()).Accounts[0];
        using var detached = CreateEngine(null);
        Assert.Contains("任务计划", await FailAsync(detached, "inventory.report({ '摩拉': 1 })"));
        using var engine = CreateEngine(account.Id);
        Assert.Contains("须为整数", await FailAsync(engine, "inventory.report({ '摩拉': 1.5 })"));
        Assert.Contains("须为整数", await FailAsync(engine, "inventory.report({ '摩拉': '12' })"));
        Assert.Contains("物品名称: 当前总数", await FailAsync(engine, "inventory.report('摩拉')"));
        Assert.False(_puloniaStore.HasInventory(account.Id));
    }

    /// <summary>仅删除本测试创建的目录。</summary>
    public void Dispose()
    {
        _puloniaStore.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    /// <summary>建立与脚本项目使用相同标志的引擎，只注册库存宿主。</summary>
    /// <param name="accountId">运行账户；为空表示脚本不由任务计划运行</param>
    private V8ScriptEngine CreateEngine(string? accountId)
    {
        var engine = new V8ScriptEngine(V8ScriptEngineFlags.UseCaseInsensitiveMemberBinding | V8ScriptEngineFlags.EnableTaskPromiseConversion);
        engine.AddHostObject("inventory", new Inventory(_store, accountId, "识别脚本"));
        return engine;
    }

    /// <summary>执行返回 Promise 的表达式并取得数值结果。</summary>
    private static async Task<int> EvaluateAsync(V8ScriptEngine engine, string code) =>
        Convert.ToInt32(await (Task<object>)engine.Evaluate(code), CultureInfo.InvariantCulture);

    /// <summary>执行预期失败的表达式，返回错误说明（含内部异常）。</summary>
    private static async Task<string> FailAsync(V8ScriptEngine engine, string code)
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => EvaluateAsync(engine, code));
        return error.ToString();
    }

    /// <summary>在“我的账户”之后加入给定 UID 的账户并保存。</summary>
    private async Task<PuloniaGenshinAccountSettings> AddAccountsAsync(params string[] uids)
    {
        var settings = await _accounts.LoadAccountsAsync();
        foreach (var uid in uids)
            settings.Accounts.Add(new PuloniaGenshinAccountProfile { Name = "账户 " + uid, Uid = uid });
        return await SaveAsync(settings);
    }

    /// <summary>保存账户目录并返回新修订。</summary>
    private async Task<PuloniaGenshinAccountSettings> SaveAsync(PuloniaGenshinAccountSettings settings) =>
        (await _accounts.SaveAccountsAsync(settings, new Dictionary<string, (string, string)>())).Settings;

    /// <summary>为账户写入一条摩拉库存。</summary>
    private Task ReportAsync(string accountId, long quantity) => _store.ReportAsync(accountId,
        new AccountRecordSource { Reference = "scan", DisplayName = "scan" },
        [new InventoryReport { Name = "摩拉", Quantity = quantity, RecordedAt = DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O", CultureInfo.InvariantCulture) }]);

    /// <summary>读取账户当前的摩拉数量；没有记录时为空。</summary>
    private async Task<long?> ReadAsync(string accountId) =>
        (await _store.ReadAsync(accountId)).Inventory.Items.TryGetValue("摩拉", out var records) ? records[0].Quantity : null;
}
