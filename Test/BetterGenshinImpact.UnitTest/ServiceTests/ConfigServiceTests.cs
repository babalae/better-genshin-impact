using System.Text.Json.Nodes;
using BetterGenshinImpact.GameTask.AutoPick;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;

namespace BetterGenshinImpact.UnitTest.ServiceTests;

/// <summary>
/// 设置按账号存放：旧文件升级、切换账号、运行期间固定账号和复制账号；全部在独占的临时目录中进行。
/// </summary>
public sealed class ConfigServiceTests : IDisposable
{
    /// <summary>本测试独占的 User 目录。</summary>
    private readonly string _user = Path.Combine(Path.GetTempPath(), "bgi-config-" + ShortId.Create(null, 8));

    /// <summary>账号目录的存储。</summary>
    private readonly PuloniaTaskStore _store;

    /// <summary>软件设置文件。</summary>
    private string ConfigFile => Path.Combine(_user, "config.json");

    /// <summary>建立临时目录。</summary>
    public ConfigServiceTests()
    {
        Directory.CreateDirectory(_user);
        _store = new PuloniaTaskStore(Path.Combine(_user, "Pulonia"));
    }

    /// <summary>旧 config.json 中属于账号的部分、服务器时区和拾取名单移到第一个账号，软件设置留在原处，原文件有备份。</summary>
    [Fact]
    public async Task LegacyConfigIsSplit()
    {
        File.WriteAllText(ConfigFile, """
            {
              "triggerInterval": 77,
              "autoFightConfig": { "strategyName": "旧策略" },
              "selectedOneDragonFlowConfigName": "旧一条龙",
              "otherConfig": { "serverTimeZoneOffset": "01:00:00", "miyousheConfig": { "cookie": "abc" } }
            }
            """);
        File.WriteAllText(Path.Combine(_user, "pick_black_lists.txt"), "苹果");

        var service = new ConfigService(_store, ConfigFile);
        var config = service.Get();
        Assert.Equal((77, "旧策略", "旧一条龙"), (config.TriggerInterval, config.AutoFightConfig.StrategyName, config.SelectedOneDragonFlowConfigName));
        Assert.Equal("abc", config.AccountGeneralConfig.MiyousheConfig.Cookie);
        Assert.Equal(TimeSpan.FromHours(1), config.Account.ServerTimeZoneOffset);
        Assert.Equal("苹果", File.ReadAllText(config.Account.GetListPath("pick_black_lists.txt")));
        Assert.False(File.Exists(Path.Combine(_user, "pick_black_lists.txt")));

        // 软件设置文件只剩软件部分，账号部分已写入唯一的账号
        var software = JsonNode.Parse(File.ReadAllText(ConfigFile))!.AsObject();
        Assert.False(software.ContainsKey("autoFightConfig"));
        Assert.Equal(77, (int)software["triggerInterval"]!);
        var account = Assert.Single((await _store.LoadAccountSettingsAsync()).Accounts);
        Assert.Equal(account.Id, (string?)software["currentAccountId"]);
        Assert.Equal("旧策略", (string?)JsonNode.Parse(File.ReadAllText(SettingsFile(account.Id)))!["autoFightConfig"]!["strategyName"]);
        Assert.Contains(Directory.GetFiles(Path.Combine(_user, "backup")), file => File.ReadAllText(file).Contains("旧策略"));

        // 再次启动读到相同内容
        Assert.Equal("旧策略", new ConfigService(_store, ConfigFile).Get().AutoFightConfig.StrategyName);
    }

    /// <summary>切换账号后界面使用新账号的设置；运行中的任务继续使用自己账号的设置，结束后才跟随当前账号。</summary>
    [Fact]
    public async Task RunKeepsItsAccountWhileCurrentAccountChanges()
    {
        var (first, second) = await CreateAccountsAsync();
        var service = new ConfigService(_store, ConfigFile);
        var config = service.Get();
        config.AutoFightConfig.StrategyName = "大号策略";
        var changes = 0;
        service.CurrentAccountChanged += () => changes++;

        // 新账号从当前账号复制，之后各改各的
        using (service.UseForRun(first))
        {
            service.SelectAccount(second);
            Assert.Same(config, service.Get());
            Assert.Equal((second, 1), (service.CurrentAccountId, changes));
            Assert.Equal("大号策略", config.AutoFightConfig.StrategyName);
            config.AutoFightConfig.StrategyName = "小号策略";
            Assert.Equal("大号策略", service.Runtime.AutoFightConfig.StrategyName);
        }
        Assert.Equal("小号策略", service.Runtime.AutoFightConfig.StrategyName);

        // 为别的账号运行时，界面不变
        using (service.UseForRun(first))
            Assert.Equal(("小号策略", "大号策略"), (config.AutoFightConfig.StrategyName, service.Runtime.AutoFightConfig.StrategyName));

        // 本机开着大号时，窗口在看小号也不影响触发器；关闭后跟随窗口
        service.SetGameAccount(first);
        Assert.Equal(("小号策略", "大号策略"), (config.AutoFightConfig.StrategyName, service.Runtime.AutoFightConfig.StrategyName));
        using (service.UseForRun(second))
            Assert.Equal("小号策略", service.Runtime.AutoFightConfig.StrategyName);
        Assert.Equal("大号策略", service.Runtime.AutoFightConfig.StrategyName);
        service.SetGameAccount(null);
        Assert.Equal("小号策略", service.Runtime.AutoFightConfig.StrategyName);

        service.Flush();
        var reopened = new ConfigService(_store, ConfigFile);
        Assert.Equal((second, "小号策略"), (reopened.CurrentAccountId, reopened.Get().AutoFightConfig.StrategyName));
    }

    /// <summary>复制覆盖目标账号的设置和名单并留下备份；目标是当前账号时，界面立即换到新内容。</summary>
    [Fact]
    public async Task CopyReplacesTargetAndKeepsBackup()
    {
        var (first, second) = await CreateAccountsAsync();
        var service = new ConfigService(_store, ConfigFile);
        var config = service.Get();
        service.SelectAccount(second);
        config.AutoPickConfig.Mode = AutoPickMode.Blacklist;
        config.AutoFightConfig.StrategyName = "小号策略";
        WriteList(config.Account.GetListPath("pick_white_lists.txt"), "小号名单");
        service.SelectAccount(first);
        config.AutoFightConfig.StrategyName = "大号策略";
        WriteList(config.Account.GetListPath("pick_black_lists.txt"), "大号名单");
        service.SelectAccount(second);

        service.CopyAccount(first, second);
        Assert.Equal(("大号策略", AutoPickMode.Whitelist), (config.AutoFightConfig.StrategyName, config.AutoPickConfig.Mode));
        Assert.Equal("大号名单", File.ReadAllText(config.Account.GetListPath("pick_black_lists.txt")));
        Assert.False(File.Exists(config.Account.GetListPath("pick_white_lists.txt")));
        var backup = Path.Combine(_store.GetAccountDirectory(second), "backup");
        var backups = Directory.GetFiles(backup, "*", SearchOption.AllDirectories).Select(File.ReadAllText).ToArray();
        Assert.Contains(backups, text => text.Contains("小号策略"));
        Assert.Contains("小号名单", backups);

        // 复制后两个账号互不影响，改动写进目标账号
        config.AutoFightConfig.StrategyName = "复制后修改";
        service.Flush();
        Assert.Contains("复制后修改", File.ReadAllText(SettingsFile(second)));
        Assert.Contains("大号策略", File.ReadAllText(SettingsFile(first)));
    }

    /// <summary>按账号取得的设置始终属于这个账号：窗口换成别的账号后不变；设置被整份替换后读写的是新内容。</summary>
    [Fact]
    public async Task GetFor_StaysWithAccount()
    {
        var (first, second) = await CreateAccountsAsync();
        var service = new ConfigService(_store, ConfigFile);
        service.SelectAccount(first);
        var (firstView, secondView) = (service.GetFor(first), service.GetFor(second));
        firstView.AutoFightConfig.StrategyName = "大号策略";
        secondView.AutoFightConfig.StrategyName = "小号策略";

        // 窗口换到小号
        service.SelectAccount(second);
        Assert.Equal(("大号策略", "小号策略"), (firstView.AutoFightConfig.StrategyName, service.Get().AutoFightConfig.StrategyName));

        // 大号覆盖小号
        service.CopyAccount(first, second);
        Assert.Equal("大号策略", secondView.AutoFightConfig.StrategyName);
        secondView.AutoFightConfig.StrategyName = "复制后修改";
        service.Flush();
        Assert.Contains("复制后修改", File.ReadAllText(SettingsFile(second)));
        Assert.Equal("复制后修改", service.Get().AutoFightConfig.StrategyName);
    }

    /// <summary>建立两个账号，返回它们的 ID。</summary>
    private async Task<(string First, string Second)> CreateAccountsAsync()
    {
        var settings = await _store.LoadAccountSettingsAsync();
        settings.Accounts[0].Uid = "100000001";
        settings.Accounts.Add(new PuloniaGenshinAccountProfile { Name = "小号", Uid = "100000002" });
        await new PuloniaAccountService(_store, new PuloniaInstanceKeyProvider(PuloniaInstanceKey.Primary))
            .SaveAccountsAsync(settings, new Dictionary<string, (string, string)>());
        return (settings.Accounts[0].Id, settings.Accounts[1].Id);
    }

    /// <summary>写入一份名单。</summary>
    private static void WriteList(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>账号设置文件的路径。</summary>
    private string SettingsFile(string accountId) => Path.Combine(_store.GetAccountDirectory(accountId), "settings.json");

    /// <summary>删除临时目录。</summary>
    public void Dispose()
    {
        _store.Dispose();
        if (Directory.Exists(_user))
            Directory.Delete(_user, true);
    }
}
