using BetterGenshinImpact.Core.Llm;
using BetterGenshinImpact.GameTask.AutoArtifactSalvage;
using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.AutoCombo.ComboBuild;
using BetterGenshinImpact.GameTask.AutoCook;
using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.AutoEat;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFishing;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation;
using BetterGenshinImpact.GameTask.AutoLeyLineOutcrop;
using BetterGenshinImpact.GameTask.AutoMusicGame;
using BetterGenshinImpact.GameTask.AutoPick;
using BetterGenshinImpact.GameTask.AutoSkip;
using BetterGenshinImpact.GameTask.AutoStygianOnslaught;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using BetterGenshinImpact.GameTask.AutoWood;
using BetterGenshinImpact.GameTask.GetGridIcons;
using BetterGenshinImpact.GameTask.MapMask;
using BetterGenshinImpact.GameTask.QuickTeleport;
using BetterGenshinImpact.GameTask.Runtime.WebPage;
using BetterGenshinImpact.GameTask.SkillCd;
using BetterGenshinImpact.GameTask.UseRedeemCode;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.Service.Agent;
using BetterGenshinImpact.Service.Notification;
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;

namespace BetterGenshinImpact.Core.Config;

/// <summary>
/// 更好的原神配置：由 <see cref="SoftwareConfig"/>（全部账号共用）和一个账号的 <see cref="AccountConfig"/> 组合而成，本身不保存。
/// <para>
/// 程序中有两个实例：界面用的跟随当前账号，运行用的跟随正在执行的任务，见 <c>ConfigService</c>。
/// 两者共用同一个软件设置；属于同一个账号时也共用同一个账号设置，修改立即互相可见。
/// </para>
/// <para>
/// 切换账号会整体换掉账号部分：长期存在的对象每次从这里读取，不要把账号部分的某一段存成字段；
/// 需要订阅变化时使用 <see cref="ObserveAccount{T}"/>。
/// </para>
/// </summary>
public sealed class AllConfig : ObservableObject
{
    /// <summary>保证替换账号设置与转移订阅一起完成；不在锁内通知订阅者。</summary>
    private readonly object _accountGate = new();

    /// <summary>当前账号的设置，切换账号时整体替换。</summary>
    private volatile AccountConfig _account;

    /// <summary>建立只在内存中使用的默认配置。</summary>
    public AllConfig() : this(new SoftwareConfig(), new AccountConfig())
    {
    }

    /// <summary>组合软件设置和一个账号的设置。</summary>
    /// <param name="software">软件设置</param>
    /// <param name="account">账号设置</param>
    public AllConfig(SoftwareConfig software, AccountConfig account)
    {
        Software = software;
        _account = account;
        // 根上的属性名与这里相同，直接转发通知
        software.PropertyChanged += (_, e) => OnPropertyChanged(e);
        account.PropertyChanged += OnAccountPropertyChanged;
    }

    /// <summary>全部账号共用的软件设置。</summary>
    public SoftwareConfig Software { get; }

    /// <summary>所属账号的设置。</summary>
    public AccountConfig Account => _account;

    /// <summary>换成另一个账号的设置之后触发，参数为换下来的账号设置；在调用 <see cref="UseAccount"/> 的线程上触发。</summary>
    public event Action<AccountConfig>? AccountChanged;

    /// <summary>
    /// 换成另一个账号的设置，并通知界面重新读取全部账号设置。
    /// </summary>
    /// <param name="account">要使用的账号设置</param>
    public void UseAccount(AccountConfig account)
    {
        AccountConfig previous;
        lock (_accountGate)
        {
            previous = _account;
            if (ReferenceEquals(previous, account))
            {
                return;
            }

            previous.PropertyChanged -= OnAccountPropertyChanged;
            _account = account;
            account.PropertyChanged += OnAccountPropertyChanged;
        }

        // 绑定路径都从这些属性开始，逐个通知即可让整条路径换到新账号
        foreach (var name in AccountPropertyNames)
        {
            OnPropertyChanged(name);
        }

        AccountChanged?.Invoke(previous);
    }

    /// <summary>
    /// 订阅账号设置中的一段；换账号后自动改为订阅新账号的同一段，并以空属性名调用一次，表示全部属性都可能变化。
    /// </summary>
    /// <param name="section">取得要订阅的一段</param>
    /// <param name="handler">变化处理，参数与 <see cref="INotifyPropertyChanged.PropertyChanged"/> 相同</param>
    /// <returns>取消订阅的句柄</returns>
    public IDisposable ObserveAccount<T>(Func<AccountConfig, T> section, PropertyChangedEventHandler handler)
        where T : class, INotifyPropertyChanged
        => new AccountObserver<T>(this, section, handler);

    /// <summary>复制一份独立的配置，修改它不影响原来的，也不会保存。</summary>
    public AllConfig Clone()
    {
        var account = Copy(_account);
        account.ServerTimeZoneOffset = _account.ServerTimeZoneOffset;
        account.DirectoryPath = _account.DirectoryPath;
        return new AllConfig(Copy(Software), account);

        static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(
            JsonSerializer.Serialize(value, ConfigService.JsonOptions), ConfigService.JsonOptions)!;
    }

    /// <summary>转发账号设置根上的属性变化。</summary>
    private void OnAccountPropertyChanged(object? sender, PropertyChangedEventArgs e) => OnPropertyChanged(e);

    /// <summary>账号部分的属性名，换账号时逐个通知。</summary>
    private static readonly string[] AccountPropertyNames =
        [.. typeof(AccountConfig).GetProperties().Select(property => property.Name)
            .Where(name => typeof(AllConfig).GetProperty(name) is not null), nameof(Account)];

    /// <summary>随账号切换重新订阅的句柄。</summary>
    private sealed class AccountObserver<T> : IDisposable where T : class, INotifyPropertyChanged
    {
        /// <summary>所属的配置。</summary>
        private readonly AllConfig _owner;

        /// <summary>取得要订阅的一段。</summary>
        private readonly Func<AccountConfig, T> _section;

        /// <summary>变化处理。</summary>
        private readonly PropertyChangedEventHandler _handler;

        /// <summary>现在订阅着的对象。</summary>
        private T _current;

        /// <summary>订阅现在账号的这一段。</summary>
        public AccountObserver(AllConfig owner, Func<AccountConfig, T> section, PropertyChangedEventHandler handler)
        {
            _owner = owner;
            _section = section;
            _handler = handler;
            _current = section(owner.Account);
            _current.PropertyChanged += handler;
            owner.AccountChanged += OnAccountChanged;
        }

        /// <summary>换到新账号的同一段，并通知订阅者重新读取。</summary>
        private void OnAccountChanged(AccountConfig previous)
        {
            _current.PropertyChanged -= _handler;
            _current = _section(_owner.Account);
            _current.PropertyChanged += _handler;
            _handler(_current, new PropertyChangedEventArgs(string.Empty));
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _owner.AccountChanged -= OnAccountChanged;
            _current.PropertyChanged -= _handler;
        }
    }

    #region 软件设置

    /// <inheritdoc cref="SoftwareConfig.CaptureMode"/>
    public string CaptureMode
    {
        get => Software.CaptureMode;
        set => Software.CaptureMode = value;
    }

    /// <inheritdoc cref="SoftwareConfig.CloudWebCaptureMode"/>
    public CloudWebCaptureMode CloudWebCaptureMode
    {
        get => Software.CloudWebCaptureMode;
        set => Software.CloudWebCaptureMode = value;
    }

    /// <inheritdoc cref="SoftwareConfig.DetailedErrorLogs"/>
    public bool DetailedErrorLogs
    {
        get => Software.DetailedErrorLogs;
        set => Software.DetailedErrorLogs = value;
    }

    /// <inheritdoc cref="SoftwareConfig.NotShowNewVersionNoticeEndVersion"/>
    public string NotShowNewVersionNoticeEndVersion
    {
        get => Software.NotShowNewVersionNoticeEndVersion;
        set => Software.NotShowNewVersionNoticeEndVersion = value;
    }

    /// <inheritdoc cref="SoftwareConfig.TriggerInterval"/>
    public int TriggerInterval
    {
        get => Software.TriggerInterval;
        set => Software.TriggerInterval = value;
    }

    /// <inheritdoc cref="SoftwareConfig.WgcMinUpdateIntervalMs"/>
    public int WgcMinUpdateIntervalMs
    {
        get => Software.WgcMinUpdateIntervalMs;
        set => Software.WgcMinUpdateIntervalMs = value;
    }

    /// <inheritdoc cref="SoftwareConfig.WgcV2UseCpuConvert"/>
    public bool WgcV2UseCpuConvert
    {
        get => Software.WgcV2UseCpuConvert;
        set => Software.WgcV2UseCpuConvert = value;
    }

    /// <inheritdoc cref="SoftwareConfig.AutoFixWin11BitBlt"/>
    public bool AutoFixWin11BitBlt
    {
        get => Software.AutoFixWin11BitBlt;
        set => Software.AutoFixWin11BitBlt = value;
    }

    /// <inheritdoc cref="SoftwareConfig.NextScheduledTask"/>
    public List<ValueTuple<string, int, string, string>> NextScheduledTask
    {
        get => Software.NextScheduledTask;
        set => Software.NextScheduledTask = value;
    }

    /// <inheritdoc cref="SoftwareConfig.DisableInputMonitor"/>
    public bool DisableInputMonitor
    {
        get => Software.DisableInputMonitor;
        set => Software.DisableInputMonitor = value;
    }

    /// <inheritdoc cref="SoftwareConfig.CurrentAccountId"/>
    public string CurrentAccountId
    {
        get => Software.CurrentAccountId;
        set => Software.CurrentAccountId = value;
    }

    /// <inheritdoc cref="SoftwareConfig.NextScriptGroupName"/>
    public string NextScriptGroupName
    {
        get => Software.NextScriptGroupName;
        set => Software.NextScriptGroupName = value;
    }

    /// <inheritdoc cref="SoftwareConfig.MaskWindowConfig"/>
    public MaskWindowConfig MaskWindowConfig
    {
        get => Software.MaskWindowConfig;
        set => Software.MaskWindowConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.CommonConfig"/>
    public CommonConfig CommonConfig
    {
        get => Software.CommonConfig;
        set => Software.CommonConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.GenshinStartConfig"/>
    public GenshinStartConfig GenshinStartConfig
    {
        get => Software.GenshinStartConfig;
        set => Software.GenshinStartConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.LlmConfig"/>
    public LlmConfig LlmConfig
    {
        get => Software.LlmConfig;
        set => Software.LlmConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.AutoComboBuildConfig"/>
    public AutoComboBuildConfig AutoComboBuildConfig
    {
        get => Software.AutoComboBuildConfig;
        set => Software.AutoComboBuildConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.AgentConfig"/>
    public AgentConfig AgentConfig
    {
        get => Software.AgentConfig;
        set => Software.AgentConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.AutoRedeemCodeConfig"/>
    public AutoRedeemCodeConfig AutoRedeemCodeConfig
    {
        get => Software.AutoRedeemCodeConfig;
        set => Software.AutoRedeemCodeConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.MacroConfig"/>
    public MacroConfig MacroConfig
    {
        get => Software.MacroConfig;
        set => Software.MacroConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.KeyMacroConfig"/>
    public KeyMacroConfig KeyMacroConfig
    {
        get => Software.KeyMacroConfig;
        set => Software.KeyMacroConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.RecordConfig"/>
    public RecordConfig RecordConfig
    {
        get => Software.RecordConfig;
        set => Software.RecordConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.MusicConfig"/>
    public MusicConfig MusicConfig
    {
        get => Software.MusicConfig;
        set => Software.MusicConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.QuestVoiceConfig"/>
    public QuestVoiceConfig QuestVoiceConfig
    {
        get => Software.QuestVoiceConfig;
        set => Software.QuestVoiceConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.ScriptConfig"/>
    public ScriptConfig ScriptConfig
    {
        get => Software.ScriptConfig;
        set => Software.ScriptConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.HotKeyConfig"/>
    public HotKeyConfig HotKeyConfig
    {
        get => Software.HotKeyConfig;
        set => Software.HotKeyConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.NotificationConfig"/>
    public NotificationConfig NotificationConfig
    {
        get => Software.NotificationConfig;
        set => Software.NotificationConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.KeyBindingsConfig"/>
    public KeyBindingsConfig KeyBindingsConfig
    {
        get => Software.KeyBindingsConfig;
        set => Software.KeyBindingsConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.OtherConfig"/>
    public OtherConfig OtherConfig
    {
        get => Software.OtherConfig;
        set => Software.OtherConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.DevConfig"/>
    public DevConfig DevConfig
    {
        get => Software.DevConfig;
        set => Software.DevConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.HardwareAccelerationConfig"/>
    public HardwareAccelerationConfig HardwareAccelerationConfig
    {
        get => Software.HardwareAccelerationConfig;
        set => Software.HardwareAccelerationConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.ChildSessionConfig"/>
    public ChildSessionConfig ChildSessionConfig
    {
        get => Software.ChildSessionConfig;
        set => Software.ChildSessionConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.ExternalAccessConfig"/>
    public ExternalAccessConfig ExternalAccessConfig
    {
        get => Software.ExternalAccessConfig;
        set => Software.ExternalAccessConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.NetworkConfig"/>
    public NetworkConfig NetworkConfig
    {
        get => Software.NetworkConfig;
        set => Software.NetworkConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.StorageConfig"/>
    public StorageConfig StorageConfig
    {
        get => Software.StorageConfig;
        set => Software.StorageConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.GuideWindowConfig"/>
    public GuideWindowConfig GuideWindowConfig
    {
        get => Software.GuideWindowConfig;
        set => Software.GuideWindowConfig = value;
    }

    /// <inheritdoc cref="SoftwareConfig.PluginConfig"/>
    public PluginConfig PluginConfig
    {
        get => Software.PluginConfig;
        set => Software.PluginConfig = value;
    }

    #endregion

    #region 账号设置

    /// <inheritdoc cref="AccountConfig.SelectedOneDragonFlowConfigName"/>
    public string SelectedOneDragonFlowConfigName
    {
        get => Account.SelectedOneDragonFlowConfigName;
        set => Account.SelectedOneDragonFlowConfigName = value;
    }

    /// <inheritdoc cref="AccountConfig.AccountGeneralConfig"/>
    public AccountGeneralConfig AccountGeneralConfig
    {
        get => Account.AccountGeneralConfig;
        set => Account.AccountGeneralConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.AutoPickConfig"/>
    public AutoPickConfig AutoPickConfig
    {
        get => Account.AutoPickConfig;
        set => Account.AutoPickConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.AutoSkipConfig"/>
    public AutoSkipConfig AutoSkipConfig
    {
        get => Account.AutoSkipConfig;
        set => Account.AutoSkipConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.AutoFishingConfig"/>
    public AutoFishingConfig AutoFishingConfig
    {
        get => Account.AutoFishingConfig;
        set => Account.AutoFishingConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.QuickTeleportConfig"/>
    public QuickTeleportConfig QuickTeleportConfig
    {
        get => Account.QuickTeleportConfig;
        set => Account.QuickTeleportConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.AutoGeniusInvokationConfig"/>
    public AutoGeniusInvokationConfig AutoGeniusInvokationConfig
    {
        get => Account.AutoGeniusInvokationConfig;
        set => Account.AutoGeniusInvokationConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.AutoWoodConfig"/>
    public AutoWoodConfig AutoWoodConfig
    {
        get => Account.AutoWoodConfig;
        set => Account.AutoWoodConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.AutoFightConfig"/>
    public AutoFightConfig AutoFightConfig
    {
        get => Account.AutoFightConfig;
        set => Account.AutoFightConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.AutoMusicGameConfig"/>
    public AutoMusicGameConfig AutoMusicGameConfig
    {
        get => Account.AutoMusicGameConfig;
        set => Account.AutoMusicGameConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.AutoDomainConfig"/>
    public AutoDomainConfig AutoDomainConfig
    {
        get => Account.AutoDomainConfig;
        set => Account.AutoDomainConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.AutoBossConfig"/>
    public AutoBossConfig AutoBossConfig
    {
        get => Account.AutoBossConfig;
        set => Account.AutoBossConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.AutoStygianOnslaughtConfig"/>
    public AutoStygianOnslaughtConfig AutoStygianOnslaughtConfig
    {
        get => Account.AutoStygianOnslaughtConfig;
        set => Account.AutoStygianOnslaughtConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.AutoArtifactSalvageConfig"/>
    public AutoArtifactSalvageConfig AutoArtifactSalvageConfig
    {
        get => Account.AutoArtifactSalvageConfig;
        set => Account.AutoArtifactSalvageConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.AutoEatConfig"/>
    public AutoEatConfig AutoEatConfig
    {
        get => Account.AutoEatConfig;
        set => Account.AutoEatConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.AutoLeyLineOutcropConfig"/>
    public AutoLeyLineOutcropConfig AutoLeyLineOutcropConfig
    {
        get => Account.AutoLeyLineOutcropConfig;
        set => Account.AutoLeyLineOutcropConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.AutoCookConfig"/>
    public AutoCookConfig AutoCookConfig
    {
        get => Account.AutoCookConfig;
        set => Account.AutoCookConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.MapMaskConfig"/>
    public MapMaskConfig MapMaskConfig
    {
        get => Account.MapMaskConfig;
        set => Account.MapMaskConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.SkillCdConfig"/>
    public SkillCdConfig SkillCdConfig
    {
        get => Account.SkillCdConfig;
        set => Account.SkillCdConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.GetGridIconsConfig"/>
    public GetGridIconsConfig GetGridIconsConfig
    {
        get => Account.GetGridIconsConfig;
        set => Account.GetGridIconsConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.PathingConditionConfig"/>
    public PathingConditionConfig PathingConditionConfig
    {
        get => Account.PathingConditionConfig;
        set => Account.PathingConditionConfig = value;
    }

    /// <inheritdoc cref="AccountConfig.TpConfig"/>
    public TpConfig TpConfig
    {
        get => Account.TpConfig;
        set => Account.TpConfig = value;
    }

    #endregion
}
