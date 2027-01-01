using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.Service.Notification;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Tasks;
using Application = System.Windows.Application;

namespace BetterGenshinImpact.Service;

/// <summary>
/// 配置服务：持有软件设置和各账号的设置，见 Docs/design/account-first.md 第 4 节。
/// <para>
/// 对外提供两份组合好的 <see cref="AllConfig"/>：<see cref="Get"/> 跟随当前账号，供界面使用；
/// <see cref="Runtime"/> 供触发器和任务使用，没有任务时使用本机的游戏所属的账号（没有打开时为当前账号），任务运行期间固定为任务所属的账号，
/// 因此运行中切换当前账号不影响任务。
/// </para>
/// 每份文件的保存方式见 <see cref="PersistedConfigFile{T}"/>。
/// </summary>
public class ConfigService : IConfigService, IAccountConfigService
{
    /// <summary>
    /// 软件设置文件相对程序目录的路径。启动最早期的补丁插件加载也从这里读取启用列表
    /// </summary>
    internal const string ConfigRelativePath = @"User/config.json";

    /// <summary>
    /// 账号设置的文件名，位于账号目录
    /// </summary>
    internal const string AccountConfigFileName = "settings.json";

    /// <summary>
    /// 账号的名单文件目录名，位于账号目录
    /// </summary>
    internal const string ListDirectoryName = "lists";

    /// <summary>
    /// 随账号保存的名单文件；升级前位于 User 目录
    /// </summary>
    internal static readonly string[] ListFileNames =
    [
        "pick_black_lists.txt", "pick_fuzzy_black_lists.txt", "pick_white_lists.txt",
        "pick_whitelist_mode_pick_lists.txt", "pick_whitelist_mode_do_not_pick_lists.txt"
    ];

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters =
        {
            new OpenCvPointJsonConverter(),
            new OpenCvRectJsonConverter(),
        },
        WriteIndented = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        // 明确指定，否则在第一次读写配置之前不能查询类型信息（对外接口修改设置时使用）
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    /// <summary>
    /// 账号目录的存储：提供账号列表和每个账号的数据目录
    /// </summary>
    private readonly PuloniaTaskStore _accountStore;

    /// <summary>
    /// 软件设置文件的完整路径
    /// </summary>
    private readonly string _filePath;

    /// <summary>
    /// 后台进程所属的账号：始终使用它的设置，并且只读取、不写回。主程序为 null
    /// </summary>
    private readonly string? _backgroundAccountId;

    /// <summary>
    /// 保护首次加载、账号设置的字典和运行占用计数；可重入
    /// </summary>
    private readonly object _gate = new();

    /// <summary>
    /// 软件设置文件，首次 <see cref="Get"/> 时读取
    /// </summary>
    private PersistedConfigFile<SoftwareConfig>? _software;

    /// <summary>
    /// 已读取的账号设置，以账号 ID 索引
    /// </summary>
    private readonly Dictionary<string, PersistedConfigFile<AccountConfig>> _accounts = new(StringComparer.Ordinal);

    /// <summary>
    /// 由 <see cref="GetFor"/> 建立的视图，以账号 ID 索引
    /// </summary>
    private readonly Dictionary<string, AllConfig> _views = new(StringComparer.Ordinal);

    /// <summary>
    /// 各账号的服务器时区；来自账号资料，不随设置保存
    /// </summary>
    private readonly Dictionary<string, TimeSpan> _serverOffsets = new(StringComparer.Ordinal);

    /// <summary>
    /// 界面用的配置，跟随当前账号
    /// </summary>
    private AllConfig? _current;

    /// <summary>
    /// 触发器和任务用的配置
    /// </summary>
    private AllConfig? _runtime;

    /// <summary>
    /// 当前账号的设置，<see cref="_current"/> 应该使用它
    /// </summary>
    private AccountConfig? _currentAccount;

    /// <summary>
    /// 运行中的账号的设置，<see cref="_runtime"/> 应该使用它
    /// </summary>
    private AccountConfig? _runtimeAccount;

    /// <summary>
    /// 本机打开着的游戏所属账号的设置；没有打开时为 null
    /// </summary>
    private AccountConfig? _gameAccount;

    /// <summary>
    /// 正在运行的任务数；为 0 时运行用的配置跟随本机的游戏，没有打开时跟随当前账号
    /// </summary>
    private int _runCount;

    /// <summary>
    /// 运行用的配置，与 <see cref="Runtime"/> 是同一个实例，供任务参数等没有注入入口的代码读取。
    /// 任何线程都可以读写，写入只会登记改动并异步落盘。
    /// </summary>
    public static AllConfig? Config { get; private set; }

    /// <summary>
    /// 使用程序目录下的软件设置文件。
    /// </summary>
    /// <param name="accountStore">账号目录的存储</param>
    /// <param name="context">当前进程的角色；后台进程固定使用所属账号的设置</param>
    public ConfigService(PuloniaTaskStore accountStore, InstanceContext context)
        : this(accountStore, Global.Absolute(ConfigRelativePath), context.AccountId)
    {
    }

    /// <summary>
    /// 使用指定的软件设置文件，供单元测试在临时目录中验证升级。
    /// </summary>
    internal ConfigService(PuloniaTaskStore accountStore, string filePath, string? backgroundAccountId = null)
    {
        _accountStore = accountStore;
        _filePath = filePath;
        _backgroundAccountId = backgroundAccountId;
    }

    /// <inheritdoc />
    public event Action? Changed;

    /// <inheritdoc />
    public event Action? CurrentAccountChanged;

    /// <inheritdoc />
    public event Action? Saved;

    /// <inheritdoc />
    public AllConfig Runtime
    {
        get
        {
            Get();
            return _runtime!;
        }
    }

    /// <inheritdoc />
    public string CurrentAccountId => Get().Software.CurrentAccountId;

    /// <inheritdoc />
    public AllConfig Get()
    {
        lock (_gate)
        {
            return _current ??= Load();
        }
    }

    /// <summary>
    /// 立即同步写盘
    /// </summary>
    public void Save()
    {
        var (software, accounts) = GetFiles();
        software?.Save();
        foreach (var account in accounts)
        {
            account.Save();
        }
    }

    /// <summary>
    /// 有未保存的改动时立即同步写盘
    /// </summary>
    public void Flush() => Flush(showDialogOnError: true);

    /// <summary>
    /// 从磁盘重新读取一份独立的配置，用于取得主程序刚保存的内容；修改它不会保存
    /// </summary>
    private AllConfig Read()
    {
        var software = ReadSoftware(out var json);
        var accountId = software.CurrentAccountId = _backgroundAccountId ?? software.CurrentAccountId;
        var accountFile = accountId.Length == 0 ? null : GetAccountFilePath(accountId);
        var account = accountFile is not null && File.Exists(accountFile)
            ? ReadAccount(accountFile)
            : ExtractLegacyAccount(json) ?? new AccountConfig();
        if (accountId.Length > 0 && GetLoadedAccount(accountId) is { } loaded)
        {
            CopyAccountIdentity(loaded, account);
        }

        return new AllConfig(software, account);
    }

    /// <inheritdoc />
    public AllConfig GetFor(string accountId)
    {
        var current = Get();
        if (accountId.Length == 0)
        {
            // 账号列表读不出时没有账号，只有内存中的这一份
            return current;
        }

        lock (_gate)
        {
            // 窗口当前的账号也不返回界面用的那一份：它会随窗口换成别的账号，而调用方要的始终是这个账号
            if (!_views.TryGetValue(accountId, out var view))
            {
                _views[accountId] = view = new AllConfig(current.Software, GetOrCreateAccount(accountId, _currentAccount));
            }

            return view;
        }
    }

    /// <inheritdoc />
    public async Task ReloadAsync()
    {
        var current = Get();
        var latest = await Task.Run(Read).ConfigureAwait(false);
        // 界面绑定着其中的列表，必须在 UI 线程上修改；没有界面时（单元测试）直接执行
        if (Application.Current?.Dispatcher is { } dispatcher)
        {
            await dispatcher.InvokeAsync(() => ApplyLatest(current, latest));
        }
        else
        {
            ApplyLatest(current, latest);
        }
    }

    /// <summary>
    /// 把重新读取的内容写进正在使用的设置对象。
    /// </summary>
    private static void ApplyLatest(AllConfig current, AllConfig latest)
    {
        ConfigObjectCopier.Copy(latest.Software, current.Software);
        ConfigObjectCopier.Copy(latest.Account, current.Account);
    }

    /// <inheritdoc />
    public void SelectAccount(string accountId)
    {
        ArgumentException.ThrowIfNullOrEmpty(accountId);
        var config = Get();
        lock (_gate)
        {
            _currentAccount = GetOrCreateAccount(accountId, _currentAccount);
            _accountStore.CurrentAccountId = accountId;
            if (_runCount == 0)
            {
                _runtimeAccount = _gameAccount ?? _currentAccount;
            }
        }

        config.Software.CurrentAccountId = accountId;
        ApplyAccounts();
    }

    /// <inheritdoc />
    public void SetGameAccount(string? accountId)
    {
        Get();
        lock (_gate)
        {
            var account = accountId is null ? null : GetOrCreateAccount(accountId, _currentAccount);
            if (ReferenceEquals(account, _gameAccount))
            {
                return;
            }

            _gameAccount = account;
            if (_runCount == 0)
            {
                _runtimeAccount = _gameAccount ?? _currentAccount;
            }
        }

        ApplyAccounts();
    }

    /// <inheritdoc />
    public void EnsureAccount(string accountId)
    {
        Get();
        lock (_gate)
        {
            GetOrCreateAccount(accountId, _currentAccount);
        }
    }

    /// <inheritdoc />
    public void SetServerTimeZone(string accountId, TimeSpan utcOffset)
    {
        lock (_gate)
        {
            _serverOffsets[accountId] = utcOffset;
            if (_accounts.TryGetValue(accountId, out var file))
            {
                file.Value.ServerTimeZoneOffset = utcOffset;
            }
        }
    }

    /// <inheritdoc />
    public IDisposable UseForRun(string? accountId = null)
    {
        Get();
        lock (_gate)
        {
            if (accountId is not null)
            {
                _runtimeAccount = GetOrCreateAccount(accountId, _currentAccount);
            }

            _runCount++;
        }

        ApplyAccounts();
        return new RunScope(this);
    }

    /// <inheritdoc />
    public void CopyAccount(string sourceId, string targetId)
    {
        Get();
        // 被覆盖的账号可能还有没落盘的改动，先写完再另存
        Flush();
        lock (_gate)
        {
            // 1. 覆盖前另存一份，再写入来源现在的内容（包括还没有落盘的改动）
            var source = GetOrCreateAccount(sourceId, _currentAccount);
            var target = _accounts.GetValueOrDefault(targetId);
            target?.Discard();
            var copy = Clone(source);
            var file = CreateAccountFile(targetId, copy);
            file.Backup("before_copy");
            BackupLists(copy.DirectoryPath);
            _accounts[targetId] = file;
            file.SaveInitial();
            CopyLists(source.DirectoryPath, copy.DirectoryPath);

            // 2. 正在使用目标账号的配置换到新内容
            if (target is not null)
            {
                _currentAccount = ReferenceEquals(_currentAccount, target.Value) ? copy : _currentAccount;
                _runtimeAccount = ReferenceEquals(_runtimeAccount, target.Value) ? copy : _runtimeAccount;
                _gameAccount = ReferenceEquals(_gameAccount, target.Value) ? copy : _gameAccount;
            }

            if (_views.TryGetValue(targetId, out var view))
            {
                view.UseAccount(copy);
            }
        }

        ApplyAccounts();
    }

    /// <inheritdoc />
    public void ForgetAccount(string accountId)
    {
        lock (_gate)
        {
            if (_accounts.Remove(accountId, out var file))
            {
                file.Discard();
            }
        }
    }

    /// <summary>
    /// 首次读取：软件设置 → 确定当前账号 → 需要时把旧文件中的账号部分移出 → 组合两份配置。
    /// </summary>
    private AllConfig Load()
    {
        // 1. 软件设置；旧版本的文件还包含账号部分
        var software = ReadSoftware(out var json);
        var legacyAccount = ExtractLegacyAccount(json);
        _software = new PersistedConfigFile<SoftwareConfig>(_filePath, software, OnFileChanged, OnFileSaved);
        if (_backgroundAccountId is not null)
        {
            _software.Discard();
            software.CurrentAccountId = _backgroundAccountId;
        }

        // 2. 当前账号：保存的账号已不存在时使用第一个
        var accounts = LoadAccounts(GetLegacyServerTimeZone(json));
        var profile = accounts.FirstOrDefault(item => item.Id == software.CurrentAccountId) ?? accounts.FirstOrDefault();
        var accountId = profile?.Id ?? software.CurrentAccountId;
        AccountConfig account;
        if (accountId.Length == 0)
        {
            // 账号列表读不出，也不知道上次是哪个账号：只在内存中使用，不写进任何账号
            _software.Backup("before_accounts");
            account = legacyAccount ?? MigrateLegacyConfig(new AccountConfig());
        }
        else
        {
            foreach (var item in accounts)
            {
                _serverOffsets[item.Id] = TimeSpan.FromMinutes(PuloniaServerTime.GetUtcOffsetMinutes(item.ServerTimeZone));
            }

            var isUpgrade = legacyAccount is not null && !File.Exists(GetAccountFilePath(accountId));
            if (isUpgrade)
            {
                _software.Backup("before_accounts");
            }

            account = GetOrCreateAccount(accountId, legacyAccount);

            // 3. 账号部分已经落盘，才从软件设置文件中去掉
            software.CurrentAccountId = accountId;
            _accountStore.CurrentAccountId = accountId;
            if (isUpgrade && File.Exists(GetAccountFilePath(accountId)))
            {
                MoveLegacyLists(account.DirectoryPath);
                _software.Save();
            }
        }

        // 4. 界面和运行各一份，共用同一组设置对象
        software.NotificationConfig.PropertyChanged += (_, _) => NotificationService.Instance().RefreshNotifiers();
        _currentAccount = _runtimeAccount = account;
        _runtime = new AllConfig(software, account);
        Config = _runtime;
        // 覆盖 Environment.Exit 等不经过 Application.Exit 的退出路径
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        return new AllConfig(software, account);
    }

    /// <summary>
    /// 读取账号列表，首次使用时建立。读不出时记录原因并返回空列表，不阻止程序启动。
    /// </summary>
    /// <param name="serverTimeZone">首次建立时第一个账号的服务器时区</param>
    private IReadOnlyList<PuloniaGenshinAccountProfile> LoadAccounts(PuloniaTaskServerTimeZone serverTimeZone)
    {
        try
        {
            // 存储内部的等待都不回到调用线程，在界面启动前同步等待不会死锁
            return _accountStore.LoadAccountSettingsAsync(serverTimeZone).GetAwaiter().GetResult().Accounts;
        }
        catch (Exception e)
        {
            Serilog.Log.Error(e, "账号列表读取失败");
            PersistedConfigFile<SoftwareConfig>.ShowConfigExceptionDialog("读取账号列表", e);
            return [];
        }
    }

    /// <summary>
    /// 取得账号的设置；第一次使用时从文件读取，没有文件时按模板建立并立即落盘。调用方必须持有 <see cref="_gate"/>。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="template">没有设置文件时复制的内容，为空时使用默认值</param>
    private AccountConfig GetOrCreateAccount(string accountId, AccountConfig? template)
    {
        if (_accounts.TryGetValue(accountId, out var loaded))
        {
            return loaded.Value;
        }

        var path = GetAccountFilePath(accountId);
        var isNew = !File.Exists(path);
        var file = CreateAccountFile(accountId, isNew
            ? template is null ? MigrateLegacyConfig(new AccountConfig()) : Clone(template)
            : ReadAccount(path));
        _accounts[accountId] = file;
        if (isNew)
        {
            file.SaveInitial();
            if (template is { DirectoryPath.Length: > 0 })
            {
                CopyLists(template.DirectoryPath, file.Value.DirectoryPath);
            }
        }

        return file.Value;
    }

    /// <summary>
    /// 建立账号设置的文件对象，不写盘。
    /// </summary>
    private PersistedConfigFile<AccountConfig> CreateAccountFile(string accountId, AccountConfig account)
    {
        account.DirectoryPath = _accountStore.GetAccountDirectory(accountId);
        if (_serverOffsets.TryGetValue(accountId, out var offset))
        {
            account.ServerTimeZoneOffset = offset;
        }

        var file = new PersistedConfigFile<AccountConfig>(GetAccountFilePath(accountId), account, OnFileChanged, OnFileSaved);
        if (_backgroundAccountId is not null)
        {
            file.Discard();
        }

        return file;
    }

    /// <summary>已读取的账号设置；没有读取过时为 null。</summary>
    private AccountConfig? GetLoadedAccount(string accountId)
    {
        lock (_gate)
        {
            return _accounts.GetValueOrDefault(accountId)?.Value;
        }
    }

    /// <summary>账号设置文件的完整路径。</summary>
    private string GetAccountFilePath(string accountId)
        => Path.Combine(_accountStore.GetAccountDirectory(accountId), AccountConfigFileName);

    /// <summary>任意一份文件的内容变化后转发给订阅者。</summary>
    private void OnFileChanged() => Changed?.Invoke();

    /// <summary>任意一份文件有新内容落盘后转发给订阅者。</summary>
    private void OnFileSaved() => Saved?.Invoke();

    /// <summary>
    /// 让两份配置换到各自应该使用的账号。通知在锁外发出，订阅者可以再次读取配置；
    /// 界面和任务同时切换时，由后完成的一方按最新的结果纠正。
    /// </summary>
    private void ApplyAccounts()
    {
        while (true)
        {
            AccountConfig current;
            AccountConfig runtime;
            lock (_gate)
            {
                current = _currentAccount!;
                runtime = _runtimeAccount!;
            }

            if (ReferenceEquals(_current!.Account, current) && ReferenceEquals(_runtime!.Account, runtime))
            {
                return;
            }

            _runtime!.UseAccount(runtime);
            UseCurrentAccount(current);
        }
    }

    /// <summary>
    /// 界面用的配置换到另一份账号设置。界面绑定着其中的列表，必须在 UI 线程上更换；没有界面时（单元测试）直接执行。
    /// </summary>
    /// <param name="account">要使用的账号设置</param>
    private void UseCurrentAccount(AccountConfig account)
    {
        if (Application.Current?.Dispatcher is { HasShutdownStarted: false } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.Invoke(() => UseCurrentAccount(account));
            return;
        }

        if (!ReferenceEquals(_current!.Account, account))
        {
            _current.UseAccount(account);
            CurrentAccountChanged?.Invoke();
        }
    }

    /// <summary>一次运行结束；没有其他运行时回到本机游戏所属的账号。</summary>
    private void EndRun()
    {
        lock (_gate)
        {
            if (--_runCount == 0)
            {
                _runtimeAccount = _gameAccount ?? _currentAccount;
            }
        }

        ApplyAccounts();
    }

    /// <summary>有未保存的改动时写盘。</summary>
    /// <param name="showDialogOnError">失败时是否弹窗</param>
    private void Flush(bool showDialogOnError)
    {
        var (software, accounts) = GetFiles();
        software?.Flush(showDialogOnError);
        foreach (var account in accounts)
        {
            account.Flush(showDialogOnError);
        }
    }

    /// <summary>取得已经读取的全部文件。写盘要等 UI 线程生成快照，必须在锁外进行，否则会与等锁的 UI 线程互相等待。</summary>
    private (PersistedConfigFile<SoftwareConfig>? Software, PersistedConfigFile<AccountConfig>[] Accounts) GetFiles()
    {
        lock (_gate)
        {
            return (_software, [.. _accounts.Values]);
        }
    }

    /// <summary>进程退出前写盘；进程即将结束，弹窗没有意义。</summary>
    private void OnProcessExit(object? sender, EventArgs e)
    {
        try
        {
            Flush(showDialogOnError: false);
        }
        catch
        {
            // 退出阶段不抛异常
        }
    }

    /// <summary>
    /// 从磁盘读取软件设置，同时返回原始内容供升级使用。
    /// 不与写入互斥：写入是"临时文件 + 原子替换"，读取方只会看到完整的旧文件或新文件，不会被写入阻塞
    /// </summary>
    /// <param name="json">文件的原始内容；文件不存在或损坏时为 null</param>
    private SoftwareConfig ReadSoftware(out JsonObject? json)
    {
        json = null;
        try
        {
            if (!File.Exists(_filePath))
            {
                return new SoftwareConfig();
            }

            json = JsonNode.Parse(File.ReadAllText(_filePath), documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = JsonOptions.AllowTrailingCommas, CommentHandling = JsonOptions.ReadCommentHandling
            }) as JsonObject;
            return json.Deserialize<SoftwareConfig>(JsonOptions) ?? new SoftwareConfig();
        }
        catch (Exception e)
        {
            Console.WriteLine(e.Message);
            Console.WriteLine(e.StackTrace);
            new PersistedConfigFile<SoftwareConfig>(_filePath, new SoftwareConfig()).Backup();
            PersistedConfigFile<SoftwareConfig>.ShowConfigExceptionDialog("读取", e);
            return new SoftwareConfig();
        }
    }

    /// <summary>
    /// 读取账号设置并迁移旧字段；文件损坏时另存一份并使用默认值。
    /// </summary>
    /// <param name="path">账号设置文件的完整路径</param>
    private static AccountConfig ReadAccount(string path)
    {
        try
        {
            return MigrateLegacyConfig(JsonSerializer.Deserialize<AccountConfig>(File.ReadAllText(path), JsonOptions) ?? new AccountConfig());
        }
        catch (Exception e)
        {
            Serilog.Log.Error(e, "账号设置读取失败：{Path}", path);
            new PersistedConfigFile<AccountConfig>(path, new AccountConfig()).Backup();
            PersistedConfigFile<AccountConfig>.ShowConfigExceptionDialog("读取", e);
            return MigrateLegacyConfig(new AccountConfig());
        }
    }

    /// <summary>
    /// 取出旧版本 config.json 中属于账号的部分；已经升级过的文件不包含它们，返回 null。
    /// </summary>
    /// <param name="json">config.json 的原始内容</param>
    internal static AccountConfig? ExtractLegacyAccount(JsonObject? json)
    {
        if (json is null)
        {
            return null;
        }

        // 1. 大部分是整段移动，段名不变
        var account = new JsonObject();
        foreach (var property in JsonOptions.GetTypeInfo(typeof(AccountConfig)).Properties)
        {
            if (json.TryGetPropertyValue(property.Name, out var value))
            {
                account[property.Name] = value?.DeepClone();
            }
        }

        if (account.Count == 0)
        {
            return null;
        }

        // 2. 原“其他配置”中只有这两项属于账号
        var general = new JsonObject();
        foreach (var name in new[] { "autoFetchDispatchAdventurersGuildCountry", "miyousheConfig" })
        {
            if (json["otherConfig"]?[name] is { } value)
            {
                general[name] = value.DeepClone();
            }
        }

        account["accountGeneralConfig"] = general;
        return MigrateLegacyConfig(account.Deserialize<AccountConfig>(JsonOptions)!);
    }

    /// <summary>旧版本“其他配置”中的服务器时区；没有时为 UTC+8。</summary>
    private static PuloniaTaskServerTimeZone GetLegacyServerTimeZone(JsonObject? json)
        => TimeSpan.TryParse(json?["otherConfig"]?["serverTimeZoneOffset"]?.ToString(), out var offset)
            ? PuloniaServerTime.ToServerTimeZone(offset)
            : PuloniaTaskServerTimeZone.UtcPlus8;

    /// <summary>统一迁移读取或新建的账号设置；所有读取返回分支均经过这里。</summary>
    /// <param name="config">反序列化或新建的配置。</param>
    /// <returns>已完成旧字段迁移的配置。</returns>
    internal static AccountConfig MigrateLegacyConfig(AccountConfig config)
    {
        config.AutoPickConfig.MigrateLegacyConfig();
        config.AutoDomainConfig.MigrateLegacyResinUsage();
        config.AutoStygianOnslaughtConfig.MigrateLegacyResinUsage();
        config.AutoBossConfig.MigrateLegacyResinUsage();
        config.AutoLeyLineOutcropConfig.MigrateLegacyResinUsage();
        return config;
    }

    /// <summary>复制一份账号设置，不包含账号身份。</summary>
    private static AccountConfig Clone(AccountConfig source)
        => JsonSerializer.Deserialize<AccountConfig>(JsonSerializer.Serialize(source, JsonOptions), JsonOptions)!;

    /// <summary>复制不随设置保存的账号身份：服务器时区和数据目录。</summary>
    private static void CopyAccountIdentity(AccountConfig source, AccountConfig target)
    {
        target.ServerTimeZoneOffset = source.ServerTimeZoneOffset;
        target.DirectoryPath = source.DirectoryPath;
    }

    /// <summary>
    /// 首次升级：把 User 目录下的名单文件移到第一个账号，原文件留在 User/backup。失败时只记录，不影响启动。
    /// </summary>
    private void MoveLegacyLists(string accountDirectory)
    {
        var userDirectory = Path.GetDirectoryName(_filePath)!;
        foreach (var name in ListFileNames)
        {
            var source = Path.Combine(userDirectory, name);
            try
            {
                if (!File.Exists(source))
                {
                    continue;
                }

                CopyFile(source, Path.Combine(accountDirectory, ListDirectoryName, name));
                var backup = Path.Combine(userDirectory, "backup", name);
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                File.Move(source, backup, overwrite: true);
            }
            catch (Exception e)
            {
                Serilog.Log.Error(e, "名单文件移动失败：{Path}", source);
            }
        }
    }

    /// <summary>把一个账号的名单文件复制到另一个账号；来源没有的名单在目标中删除，保证两边相同。</summary>
    private static void CopyLists(string sourceDirectory, string targetDirectory)
    {
        foreach (var name in ListFileNames)
        {
            var source = Path.Combine(sourceDirectory, ListDirectoryName, name);
            var target = Path.Combine(targetDirectory, ListDirectoryName, name);
            if (File.Exists(source))
            {
                CopyFile(source, target);
            }
            else if (File.Exists(target))
            {
                File.Delete(target);
            }
        }
    }

    /// <summary>覆盖前另存账号的名单文件。</summary>
    private static void BackupLists(string accountDirectory)
    {
        var lists = Path.Combine(accountDirectory, ListDirectoryName);
        if (!Directory.Exists(lists))
        {
            return;
        }

        var backup = Path.Combine(accountDirectory, "backup", $"{ListDirectoryName}_before_copy_{DateTime.Now:yyyyMMdd_HHmmss_fff}");
        foreach (var file in Directory.EnumerateFiles(lists))
        {
            CopyFile(file, Path.Combine(backup, Path.GetFileName(file)));
        }
    }

    /// <summary>复制文件，需要时建立目录。</summary>
    private static void CopyFile(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target, overwrite: true);
    }

    /// <summary>一次运行对账号设置的占用，释放时结束。</summary>
    private sealed class RunScope(ConfigService owner) : IDisposable
    {
        /// <summary>防止重复释放。</summary>
        private int _disposed;

        /// <inheritdoc />
        public void Dispose()
        {
            if (System.Threading.Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.EndRun();
            }
        }
    }
}

public class OpenCvRectJsonConverter : JsonConverter<Rect>
{
    public override unsafe Rect Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        RectHelper helper = JsonSerializer.Deserialize<RectHelper>(ref reader, options);
        return *(Rect*)&helper;
    }

    public override unsafe void Write(Utf8JsonWriter writer, Rect value, JsonSerializerOptions options)
    {
        RectHelper helper = *(RectHelper*)&value;
        JsonSerializer.Serialize(writer, helper, options);
    }

    // DO NOT MODIFY: Keep the layout same as OpenCvSharp.Rect
    private struct RectHelper
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }
}

public class OpenCvPointJsonConverter : JsonConverter<Point>
{
    public override unsafe Point Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        PointHelper helper = JsonSerializer.Deserialize<PointHelper>(ref reader, options);
        return *(Point*)&helper;
    }

    public override unsafe void Write(Utf8JsonWriter writer, Point value, JsonSerializerOptions options)
    {
        PointHelper helper = *(PointHelper*)&value;
        JsonSerializer.Serialize(writer, helper, options);
    }

    // DO NOT MODIFY: Keep the layout same as OpenCvSharp.Point
    private struct PointHelper
    {
        public int X { get; set; }
        public int Y { get; set; }
    }
}
