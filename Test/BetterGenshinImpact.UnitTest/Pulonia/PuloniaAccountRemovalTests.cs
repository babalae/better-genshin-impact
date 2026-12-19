using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.AccountRecords;
using BetterGenshinImpact.Service.AccountRecords.Model;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>删除账户前列出的影响说明，使用临时目录与内存凭据库。</summary>
public sealed class PuloniaAccountRemovalTests : IDisposable
{
    /// <summary>本测试独占的目录，不接触用户真实账户与凭据。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>
    /// 删除前列出实际会删除的数据（统筹设计 4.1）：凭据、不再被引用的图片（含被替换的旧图片）、完成记录、
    /// 有次数的首领领奖条目与库存记录；没有数据的项不列出，不在目录中的账户没有任何影响。
    /// </summary>
    [Fact] public async Task RemovalImpactListsActualData()
    {
        using var store = new PuloniaTaskStore(_directory) { CredentialVault = new MemoryCredentialVault() };
        var accounts = new PuloniaAccountService(store, new PuloniaInstanceKeyProvider(PuloniaInstanceKey.Primary));
        var settings = await accounts.LoadAccountsAsync();
        var my = settings.Accounts[0];
        var target = new PuloniaGenshinAccountProfile { Name = "乙", Uid = "100000002" };
        await store.CreateAccountImageAsync(target.Id, [1, 2, 3]);
        target.ImagePath = await store.CreateAccountImageAsync(target.Id, [4, 5, 6]);
        settings.Accounts.Add(target);
        await accounts.SaveAccountsAsync(settings, new Dictionary<string, (string, string)> { [target.Id] = ("user", "secret") });

        // 1. 刚建立的账户：只有凭据和两张图片
        var fresh = await accounts.DescribeAccountRemovalAsync(target.Id);
        Assert.Equal((0, 0, true, 2), (fresh.RouteCompletionCount, fresh.BossRewardEntryCount, fresh.HasCredential, fresh.ImageCount));
        Assert.Equal(["保存的登录凭据（账号密码）", "账户图片 2 张"], fresh.Describe());

        // 2. 写入两条完成记录、两个节点的首领领奖次数和一条库存
        Assert.True(await accounts.RecordRouteCompletionAsync(target.Id, Completion("A")));
        Assert.True(await accounts.RecordRouteCompletionAsync(target.Id, Completion("B")));
        await accounts.IncrementBossRewardCountAsync(target.Id, "plan", "task-1", "");
        await accounts.IncrementBossRewardCountAsync(target.Id, "plan", "task-1", "");
        await accounts.IncrementBossRewardCountAsync(target.Id, "plan", "task-2", "");
        await new InventoryStore(new InventoryCatalog(), _directory).ReportFailureAsync(target.Id,
            new AccountRecordSource { Reference = "scan", DisplayName = "scan" }, "摩拉", "测试");
        var impact = await accounts.DescribeAccountRemovalAsync(target.Id);
        Assert.Equal((2, 2), (impact.RouteCompletionCount, impact.BossRewardEntryCount));
        Assert.Equal(["保存的登录凭据（账号密码）", "账户图片 2 张", "路线 CD 完成记录 2 条", "首领领奖次数 2 项", "库存记录"],
            impact.Describe());

        // 3. 没有任何数据的“我的账户”与不在目录中的账户：列表为空
        Assert.Empty((await accounts.DescribeAccountRemovalAsync(my.Id)).Describe());
        Assert.Empty((await accounts.DescribeAccountRemovalAsync("acc_missing")).Describe());
    }

    /// <summary>建立一条路线的完成记录，路线文件不需要存在。</summary>
    /// <param name="routeName">路线文件名（不含扩展名）</param>
    private PuloniaRouteCompletion Completion(string routeName)
    {
        var rule = PuloniaRouteCooldown.Resolve(Path.Combine(_directory, "落落莓", routeName + ".json"), null, new JObject());
        return new PuloniaRouteCompletion
        {
            Route = rule.FileIdentity, CompletedAt = DateTimeOffset.UtcNow, RunId = PuloniaId.NewRunId(DateTimeOffset.Now),
            TaskAddress = "plan/" + routeName, Attempt = 1, Instance = PuloniaInstanceKey.Primary, Rule = PuloniaRouteCompletionRule.From(rule)
        };
    }

    /// <summary>仅清理本测试创建的独占目录。</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    /// <summary>内存凭据库，测试不接触用户真实的 Windows 凭据。</summary>
    private sealed class MemoryCredentialVault : IPuloniaCredentialVault
    {
        /// <summary>当前保存的凭据，键为目标名。</summary>
        private readonly Dictionary<string, (string UserName, string Password)> _items = new(StringComparer.Ordinal);

        /// <inheritdoc />
        public void Write(string target, string userName, string password) => _items[target] = (userName, password);

        /// <inheritdoc />
        public void Delete(string target) => _items.Remove(target);
    }
}
