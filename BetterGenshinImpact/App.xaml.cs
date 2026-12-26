using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recognition.ONNX;
using BetterGenshinImpact.Core.Monitor;
using BetterGenshinImpact.Core.Plugins.Hosting;
using BetterGenshinImpact.Core.Plugins.Pluggables;
using BetterGenshinImpact.Core.Plugins.Store;
using BetterGenshinImpact.Core.Script;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.GameTask.SoloTask.Execution;
using BetterGenshinImpact.GameTask.AutoSkip.Audio;
using BetterGenshinImpact.GameTask.Cultivation;
using BetterGenshinImpact.GameTask.Music.Service;
using BetterGenshinImpact.GameTask.ResinPlan;
using BetterGenshinImpact.GameTask.ResinPlan.Calendar;
using BetterGenshinImpact.GameTask.QuestVoice;
using BetterGenshinImpact.GameTask.QuestVoice.Features.Diagnostics;
using BetterGenshinImpact.GameTask.QuestVoice.Features.Routing;
using BetterGenshinImpact.GameTask.MapMask.Track;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.Runtime.Win32;
using BetterGenshinImpact.GameTask.Runtime.WebPage;
using BetterGenshinImpact.GuideRoute;
using BetterGenshinImpact.GuideRoute.Files;
using BetterGenshinImpact.GuideRoute.Locating;
using BetterGenshinImpact.GuideRoute.Mask;
using BetterGenshinImpact.GuideRoute.Pointer;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Helpers.Extensions;
using BetterGenshinImpact.Helpers.Win32;
using BetterGenshinImpact.Infrastructure.Cache;
using BetterGenshinImpact.Infrastructure.Network;
using BetterGenshinImpact.Infrastructure.Network.Download;
using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Infrastructure.Temp;
using BetterGenshinImpact.Infrastructure.WebView;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.Pulonia.Remote;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.Service.AccountRecords;
using BetterGenshinImpact.Service.ChildSession;
using BetterGenshinImpact.Service.ExternalAccess;
using BetterGenshinImpact.Service.ExternalAccess.Logging;
using BetterGenshinImpact.Service.Guide;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.GameTask.I18n;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.Service.KeyMacro;
using BetterGenshinImpact.Service.Notification;
using BetterGenshinImpact.Service.Notifier;
using BetterGenshinImpact.View;
using BetterGenshinImpact.View.Mask;
using BetterGenshinImpact.View.Pages;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel;
using BetterGenshinImpact.ViewModel.Controls;
using BetterGenshinImpact.ViewModel.Pages;
using BetterGenshinImpact.ViewModel.Pages.Plugins;
using BetterGenshinImpact.ViewModel.Pages.View;
using BetterGenshinImpact.ViewModel.SoloTaskSettings;
using BetterGenshinImpact.ViewModel.Windows;
using LazyCache;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog;
using Serilog.Events;
using Serilog.Sinks.RichTextBox.Abstraction;
using Wpf.Ui;
using Wpf.Ui.DependencyInjection;
using Wpf.Ui.Violeta.Appearance;
using Wpf.Ui.Violeta.Controls;

// Wine 平台适配
using BetterGenshinImpact.Platform.Wine;
using BetterGenshinImpact.Service.Tavern;

namespace BetterGenshinImpact;

public partial class App : Application
{
    /// <summary>应用宿主已经构建时才供静态服务入口使用。</summary>
    private static volatile IServiceProvider? _applicationServices;

    /// <summary>
    /// 宿主由 WPF 应用实例创建，静态访问 App 不会执行启动流程。
    /// 在基类构造前完成提权，避免消息循环在宿主就绪前触发 OnStartup。
    /// </summary>
    private readonly IHost _host = CreateStartupHost();

    /// <summary>命令行正在收尾，主窗口等待应用统一关闭并释放资源。</summary>
    internal bool IsCliShutdown { get; private set; }

    /// <summary>保留启动请求的结果，Dispatcher 尚未恢复启动续体时也能取到已确定的退出码。</summary>
    private Task<int>? _cliRun;

    /// <summary>用户已确认关闭窗口或从托盘退出，启动流程将在交付结果后关闭应用。</summary>
    private bool _cliCloseRequested;

    /// <summary>通过退出检查后，由启动流程等待自动退出或仍需交付结果文件的运行归档并关闭。</summary>
    internal bool TryCancelCliRunOnExit()
    {
        if (IsCliShutdown || _cliCloseRequested) return true;
        var options = CommandLineOptions.Instance;
        // 已交付结果的常驻实例按普通流程关闭。
        if (!options.ExitOnComplete && (options.ResultPath is null || _cliRun is { IsCompleted: true }))
            return false;
        _cliCloseRequested = true;
        _host.Services.GetRequiredService<PuloniaCliRunner>().RequestExit();
        return true;
    }

    /// <summary>在 WPF 初始化资源之前发布已构建的应用服务。</summary>
    public App()
    {
        _applicationServices = _host.Services;
    }

    /// <summary>处理命令行早退和 Pulonia 启动失败，普通启动保留宿主原有的异常处理。</summary>
    private static IHost CreateStartupHost()
    {
        CommandLineOptions options;
        try
        {
            options = CommandLineOptions.Instance;
        }
        catch (Exception ex) when (ex is ArgumentException or PuloniaTaskValidationException)
        {
            Environment.Exit(PuloniaCliRunner.ReportInvalidArguments(Environment.GetCommandLineArgs(), ex));
            throw;
        }

        try
        {
            // 列举计划不构建宿主，不提权、不占用实例管道、不初始化窗口或游戏。
            if (options.Action == CommandLineAction.PuloniaPlans)
            {
                using (var store = new PuloniaTaskStore())
                    PuloniaCliRunner.WritePlansAsync(store, options.OutputPath).GetAwaiter().GetResult();
                Environment.Exit(0);
            }

            return CreateHost();
        }
        catch (Exception ex) when (options.IsPuloniaAction)
        {
            Environment.Exit(PuloniaCliRunner.ReportFailure(options.ResultPath, options.PuloniaPlanId, ex));
            throw;
        }
    }

    // The.NET Generic Host provides dependency injection, configuration, logging, and other services.
    // https://docs.microsoft.com/dotnet/core/extensions/generic-host
    // https://docs.microsoft.com/dotnet/core/extensions/dependency-injection
    // https://docs.microsoft.com/dotnet/core/extensions/configuration
    // https://docs.microsoft.com/dotnet/core/extensions/logging
    /// <summary>仅在创建应用实例时执行集成检查、提权、实例协调及宿主注册。</summary>
    private static IHost CreateHost() => Host.CreateDefaultBuilder()
        .CheckIntegration()
        .UseElevated()
        .UseInstanceIpc()
        .UseDefaultServiceProvider((context, options) =>
        {
#if DEBUG
            options.ValidateOnBuild = true;
            options.ValidateScopes = true;
#endif
        })
        .ConfigureLogging(builder => { builder.ClearProviders(); })
        .ConfigureServices((context, services) =>
            {
                // 提前初始化配置
                var configService = new ConfigService();
                services.AddSingleton<IConfigService>(sp => configService);
                var all = configService.Get();
                // 只读的配置根，与 IConfigService.Get() 是同一个实例；需要保存的继续使用 IConfigService
                services.AddSingleton(all);

                // 网络：在任何请求发出前接管默认代理，第三方 SDK 和自建的 HttpClient 也跟随“网络与代理”设置
                var appWebProxy = new AppWebProxy(all.NetworkConfig, HttpClient.DefaultProxy);
                HttpClient.DefaultProxy = appWebProxy;
                services.AddBgiHttpClients(appWebProxy);

                var logFolder = Path.Combine(AppContext.BaseDirectory, "log");
                Directory.CreateDirectory(logFolder);
                var logFile = Path.Combine(logFolder, "better-genshin-impact.log");
                var instanceContext = InstanceBootstrap.Current.Context;
                // 网页版实例带上实例名，例如 WebView(小号A):S1:P1234:T…
                var instanceTypeLabel = instanceContext.InstanceName is { } instanceName
                    ? $"{instanceContext.InstanceType}({instanceName})"
                    : instanceContext.InstanceType.ToString();
                var instanceIdentity =
                    $"{instanceTypeLabel}:S{instanceContext.WindowsSessionId}:P{instanceContext.ProcessId}:T{instanceContext.StartedAt.ToUnixTimeMilliseconds()}";

                // 外部日志分发器必须先于 Serilog 创建，确保启动阶段日志也能进入回放缓冲。
                var externalLogHub = new ExternalLogHub();
                services.AddSingleton(externalLogHub);

                var richTextBox = new RichTextBoxImpl();
                services.AddSingleton<IRichTextBox>(richTextBox);

                var loggerConfiguration = new LoggerConfiguration()
                    .WriteTo.Logger(fileLoggerConfiguration => fileLoggerConfiguration
                        // 原始诊断独立留档；不再在文件额外复制仅供悬浮显示的OCR摘要。
                        .Filter.ByExcluding(QuestVoiceLog.IsSummary)
                        .Enrich.WithProperty("BgiInstance", instanceIdentity)
                        .WriteTo.File(logFile,
                            outputTemplate:
                            "[{Timestamp:HH:mm:ss.fff}] [{Level:u3}] [{BgiInstance}] {SourceContext}{NewLine}{Message}{NewLine}{Exception}{NewLine}",
                            rollingInterval: RollingInterval.Day,
                            shared: true,
                            retainedFileCountLimit: 31,
                            retainedFileTimeLimit: TimeSpan.FromDays(21)))
                    .WriteTo.Console(outputTemplate:
                        "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
                    .MinimumLevel.Debug()
                    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
                    .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Warning);
                loggerConfiguration.WriteTo.Sink(
                    new ExternalLogSink(externalLogHub, instanceIdentity),
                    LogEventLevel.Debug);
                // 日志遮罩输出：仅当“遮罩启用且日志框可见”时才真正写入，隐藏时避免不必要的 UI 开销（#3161）。
                // 条件改为运行时每次写入时动态判断，因此启动后通过快捷键切换 ShowLogBox 也能即时恢复日志（#3357）。
                loggerConfiguration.WriteTo.Sink(
                    new ConditionalLogEventSink(
                        new LoggerConfiguration()
                            .Filter.ByIncludingOnly(QuestVoiceLog.IsOverlayVisible)
                            .WriteTo.Sink(new BoundedRichTextBoxSink(richTextBox), LogEventLevel.Information)
                            .CreateLogger(),
                        () => all.MaskWindowConfig is { MaskEnabled: true, ShowLogBox: true }),
                    LogEventLevel.Information);

                Log.Logger = loggerConfiguration.CreateLogger();
                services.AddLogging(c => c.AddSerilog());

                // 配置和日志已经就绪，在任何推理服务或会话初始化前选定原生运行库。
                all.HardwareAccelerationConfig ??= new();
                var inferenceStartupStatus = InferenceRuntimeService.PrepareStartup(all.HardwareAccelerationConfig, InstanceBootstrap.Current.Context.IsRoot);
                // 只规范配置并绑定运行库；待验证状态在主窗口实际开始验证时才落盘。
                configService.Save();
                services.AddSingleton(inferenceStartupStatus);
                var onnxRuntimeLoader = new OnnxRuntimeLoader(all.HardwareAccelerationConfig, AppContext.BaseDirectory);
                services.AddSingleton(onnxRuntimeLoader);
                services.AddSingleton<IOnnxRuntimeSelection>(onnxRuntimeLoader);
                // 下载服务同时是下载中心的任务列表和下载目录的存储区域，见 Docs/design/infrastructure-foundation.md 第 7 节
                services.AddSingleton(sp => new DownloadService(
                    sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientNames.Download),
                    AppPaths.Downloads,
                    sp.GetRequiredService<ILogger<DownloadService>>()));
                services.AddSingleton<IDownloadService>(sp => sp.GetRequiredService<DownloadService>());
                services.AddSingleton<IDownloadMonitor>(sp => sp.GetRequiredService<DownloadService>());
                services.AddSingleton<IStorageAreaProvider>(sp => sp.GetRequiredService<DownloadService>());
                services.AddSingleton<DownloadCenterViewModel>();
                // 运行库安装包经下载服务下载；NuGet、NVIDIA 元数据走 Default 客户端（自动解压缩 gzip）
                services.AddSingleton(sp => new OnnxRuntimeInstaller(
                    AppContext.BaseDirectory,
                    sp.GetRequiredService<IDownloadService>(),
                    sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientNames.Default)));
                services.AddSingleton<IOnnxRuntimeInstaller>(sp => sp.GetRequiredService<OnnxRuntimeInstaller>());
                services.AddSingleton<IInferenceDeviceDiscovery, InferenceDeviceDiscovery>();
                services.AddSingleton<IInferenceBenchmarkLeaseProvider>(sp => new InferenceBenchmarkCoordinator(
                    BetterGenshinImpact.GameTask.Common.TaskControl.TaskSemaphore,
                    () => sp.GetRequiredService<TaskTriggerDispatcher>().PauseForInference()));
                services.AddSingleton<InferenceModelDiagnostics>();
                services.AddSingleton<IInferenceModelDiagnostics>(sp => sp.GetRequiredService<InferenceModelDiagnostics>());
                services.AddSingleton<InferenceRuntimeService>();
                services.AddSingleton<HardwareAccelerationViewModelFactory>();
                services.AddSingleton<IInferenceSettingsInteraction, InferenceSettingsInteraction>();

                // 游戏语言可以由插件提供，此时插件尚未加载，不在这里校验或重置配置；
                // 不可用的游戏语言（插件未启用，或历史版本可选的 ja/ru）在取值时回退，PluginManager.Initialize() 末尾记录警告
                services.AddSingleton(GameTextService.Instance);

                var i18nService = I18nService.Instance;
                var uiLanguage = all.OtherConfig.UiCultureInfoName switch
                {
                    "zh-CN" => "zh-Hans",
                    "en-US" => "en",
                    "ja-JP" => "ja",
                    _ => all.OtherConfig.UiCultureInfoName,
                };
                if (uiLanguage != all.OtherConfig.UiCultureInfoName)
                {
                    all.OtherConfig.UiCultureInfoName = uiLanguage;
                    configService.Save();
                }

                i18nService.ChangeLanguage(uiLanguage);
                services.AddSingleton(i18nService);

                services.AddNavigationViewPageProvider();
                services.AddSingleton(InstanceBootstrap.Current);
                // 基础设施：存储区域、旧目录清理与临时文件，见 Docs/design/infrastructure-foundation.md
                services.AddSingleton<PendingCleanupStore>();
                services.AddSingleton<IStorageService, StorageService>();
                services.AddHostedService(sp => new LegacyDataCleaner(
                    instanceContext.IsRoot, sp.GetRequiredService<ILogger<LegacyDataCleaner>>()));
                // 临时目录按“实例类型-进程号”命名，多个实例共用 Data/Temp 时互不影响
                services.AddSingleton(sp => new TempFileService(
                    $"{instanceContext.InstanceType.ToString().ToLowerInvariant()}-{instanceContext.ProcessId}",
                    sp.GetRequiredService<ILogger<TempFileService>>()));
                services.AddSingleton<ITempFileService>(sp => sp.GetRequiredService<TempFileService>());
                services.AddSingleton<IStorageAreaProvider>(sp => sp.GetRequiredService<TempFileService>());
                services.AddHostedService(sp => sp.GetRequiredService<TempFileService>());
                services.AddSingleton<IStorageAreaProvider, ScriptUpdateBackupStorageAreaProvider>();
                services.AddSingleton<IStorageAreaProvider, InferenceCacheStorageAreaProvider>();
                services.AddSingleton<IStorageAreaProvider, AppStorageAreaProvider>();
                services.AddSingleton<IStorageAreaProvider, MapTrackStorageAreaProvider>();
                // WebView2：环境入口是创建环境的唯一位置，同时登记软件内网页的 Profile；云原神实例的缓存由实例存储登记
                services.AddSingleton(sp => new WebViewEnvironmentProvider(
                    instanceContext.InstanceName, sp.GetRequiredService<ILogger<WebViewEnvironmentProvider>>()));
                services.AddSingleton<IWebViewEnvironmentProvider>(sp => sp.GetRequiredService<WebViewEnvironmentProvider>());
                services.AddSingleton<IStorageAreaProvider>(sp => sp.GetRequiredService<WebViewEnvironmentProvider>());
                services.AddSingleton<IStorageAreaProvider, CloudGameStorageAreaProvider>();
                services.AddTransient<NetworkSettingsViewModel>();
                services.AddTransient<StorageManagementViewModel>();
                services.AddTransient<StorageManagementWindow>();
                services.AddSingleton<Func<StorageManagementWindow>>(sp => () => sp.GetRequiredService<StorageManagementWindow>());
                // 窗口、任务栏、Alt+Tab 与托盘共用同一份实例视觉身份。
                services.AddSingleton(_ => InstanceVisualIdentity.Create(
                    instanceContext,
                    $"BetterGI · 更好的原神 · {Global.Version}{(RuntimeHelper.IsDebug ? " · Dev" : string.Empty)}"));
                // 独立任务：启动时扫描主程序集中带 [SoloTaskInfo] 的任务类
                services.AddSingleton(_ => new SoloTaskRegistry([typeof(App).Assembly]));
                // 可插拔机制：扫描主程序集中的可插拔能力和内置实现，把每个可插拔能力接口注册为代理；
                // 插件宿主在启动时发现、启用插件，见 Docs/design/plugin-system.md
                all.PluginConfig ??= new();
                var pluggables = new PluggableRegistry([typeof(App).Assembly], all.PluginConfig);
                services.AddSingleton(pluggables);
                pluggables.RegisterProxies(services);
                services.AddSingleton<PluginManager>();
                services.AddSingleton<IPluginSettingsDialogs, PluginSettingsDialogs>();
                // 插件商店：拉取商店源索引、下载安装包，见 Docs/design/plugin-store.md
                services.AddSingleton<PluginStoreService>();
                services.AddSingleton<IPluginStoreSourcesDialog, PluginStoreSourcesDialog>();
                services.AddSingleton<SoloTaskExecutionService>();
                services.AddSingleton<InstanceService>();
                services.AddHostedService(sp => sp.GetRequiredService<InstanceService>());
                // 外部访问服务：协议适配层统一复用同一能力服务，仅 Primary 实例实际监听端口。
                services.AddSingleton<ExternalAccessState>();
                services.AddSingleton<ExternalAccessTokenService>();
                services.AddSingleton<IBgiExternalCapabilityService, BgiExternalCapabilityService>();
                services.AddSingleton<ExternalLogWebSocketHandler>();
                services.AddSingleton<ExternalAccessHost>();
                services.AddHostedService(sp => sp.GetRequiredService<ExternalAccessHost>());
                // App Host
                services.AddHostedService<ApplicationHostService>();
                // Page resolver service
                services.AddSingleton<INavigationService, NavigationService>();
                services.AddSingleton<IUpdateService, UpdateService>();
                services.AddSingleton<ISnackbarService, SnackbarService>();

                // Main window with navigation
                services.AddView<INavigationWindow, MainWindow, MainWindowViewModel>();
                services.AddSingleton<NotifyIconViewModel>();
                services.AddSingleton<ChildSessionService>();
                services.AddTransient<ChildSessionWindowViewModel>();
                services.AddTransient<ChildSessionWindow>();
                services.AddTransient<ChildSessionDiagnosticsWindowViewModel>();
                services.AddTransient<ChildSessionDiagnosticsWindow>();

                // Views
                services.AddView<HomePage, HomePageViewModel>();
                services.AddView<ScriptControlPage, ScriptControlViewModel>();
                services.AddView<TriggerSettingsPage, TriggerSettingsPageViewModel>();
                services.AddView<QuickRunPage, QuickRunPageViewModel>();
                services.AddView<MacroSettingsPage, MacroSettingsPageViewModel>();
                services.AddView<KeyMacroPage, KeyMacroPageViewModel>();
                services.AddView<CommonSettingsPage, CommonSettingsPageViewModel>();
                services.AddView<TaskSettingsPage, TaskSettingsPageViewModel>();
                services.AddView<HotKeyPage, HotKeyPageViewModel>();
                services.AddView<NotificationSettingsPage, NotificationSettingsPageViewModel>();
                services.AddView<KeyMouseRecordPage, KeyMouseRecordPageViewModel>();
                services.AddView<JsListPage, JsListViewModel>();
                services.AddView<MapPathingPage, MapPathingViewModel>();
                services.AddView<OneDragonFlowPage, OneDragonFlowViewModel>();
                services.AddView<PuloniaTaskPlanPage, PuloniaTaskPlanViewModel>();
                services.AddView<PuloniaOneDragonPage, PuloniaOneDragonViewModel>();
                // 执行记录与账户是独立窗口，由窗口服务打开；单例的执行记录只供任务计划页“执行记录”页签使用，窗口另建实例
                services.AddSingleton<PuloniaTaskHistoryViewModel>();
                services.AddSingleton<BetterGenshinImpact.ViewModel.Windows.Pulonia.PuloniaAccountsViewModel>();
                services.AddSingleton<BetterGenshinImpact.ViewModel.Pages.Pulonia.IPuloniaWindowService,
                    BetterGenshinImpact.View.Windows.Pulonia.PuloniaWindowService>();
                // 账户库存：按账户保存在 Pulonia 账户目录内，显示在账户窗口“库存”页签；脚本与 JSON 文件写入同一份数据。
                services.AddSingleton<InventoryCatalog>();
                services.AddSingleton<InventoryStore>();
                services.AddSingleton<InventoryIconCache>();
                // 图标需要重新扫描或上传才能补齐，独立登记并要求确认清理。
                services.AddSingleton<IStorageAreaProvider>(sp => sp.GetRequiredService<InventoryIconCache>());
                services.AddTransient<AccountRecordsInventoryViewModel>();
                services.AddView<MusicPage, MusicPageViewModel>();
                // 自动配音：入口为实时触发页卡片，设置在独立窗口；设置模型为单例以保留草稿。
                services.AddSingleton<RoutingCatalogStore>();
                services.AddSingleton<QuestVoiceSettingsViewModel>();
                services.AddSingleton<QuestVoiceCardViewModel>();
                services.AddSingleton(sp => new QuestVoiceSessionFactory(all.QuestVoiceConfig, Core.Config.Global.StartUpPath,
                    sp.GetRequiredService<OcrFactory>(), sp.GetRequiredService<InferenceRuntimeService>()));
                services.AddSingleton<IQuestVoiceSessionFactory>(sp => sp.GetRequiredService<QuestVoiceSessionFactory>());
                services.AddSingleton<QuestVoiceSessionController>();
                services.AddSingleton<QuestVoiceService>();
                services.AddSingleton<PathingConfigViewModel>();
                services.AddSingleton<IBannerImageService, BannerImageService>();
                services.AddTransient<WebImageInputViewModel>();
                // services.AddView<PathingConfigView, PathingConfigViewModel>();
                services.AddView<KeyBindingsSettingsPage, KeyBindingsSettingsPageViewModel>();
                services.AddView<GuideWindowSettingsPage, GuideWindowSettingsPageViewModel>();
                services.AddView<PluginsPage, PluginsPageViewModel>();

                // 一条龙 ViewModels
                // services.AddSingleton<CraftViewModel>();
                // services.AddSingleton<DailyCommissionViewModel>();
                // services.AddSingleton<DailyRewardViewModel>();
                // services.AddSingleton<DomainViewModel>();
                // services.AddSingleton<ForgingViewModel>();
                // services.AddSingleton<LeyLineBlossomViewModel>();
                // services.AddSingleton<MailViewModel>();
                // services.AddSingleton<SereniteaPotViewModel>();
                // services.AddSingleton<TcgViewModel>();

                // My Services
                services.AddSingleton<DirectInputMonitor>();
                services.AddSingleton<RawInputMonitor>();
                services.AddSingleton<IRelativeMouseInputMonitorFactory, RelativeMouseInputMonitorFactory>();
                services.AddSingleton<OverlayMetricsService>();
                services.AddSingleton<CustomHtmlMaskService>();

                // 遮罩窗口：业务侧只依赖 IMaskWindowDrawingBoard / IMaskWindowHost / IMaskWindowMapState
                services.AddSingleton<MaskWindowDrawingBoard>();
                services.AddSingleton<IMaskWindowDrawingBoard>(sp => sp.GetRequiredService<MaskWindowDrawingBoard>());
                services.AddSingleton<IMaskWindowSnapshotSource<MaskWindowDrawingSnapshot>>(sp => sp.GetRequiredService<MaskWindowDrawingBoard>());
                services.AddSingleton<MaskWindowMapState>();
                services.AddSingleton<IMaskWindowMapState>(sp => sp.GetRequiredService<MaskWindowMapState>());
                services.AddSingleton<IMaskWindowSnapshotSource<MaskWindowMapSnapshot>>(sp => sp.GetRequiredService<MaskWindowMapState>());
                services.AddSingleton<MaskWindowViewModel>();
                services.AddTransient<MaskWindow>();
                services.AddSingleton<Func<MaskWindow>>(sp => () => sp.GetRequiredService<MaskWindow>());
                services.AddSingleton<IMaskWindowHost, MaskWindowHost>();
                // 悬浮小窗：服务只依赖窗口接口，窗口按需创建，见 Docs/design/guide-window.md
                services.AddSingleton<GuideLibraryStore>();
                services.AddTransient<GuideWindowViewModel>();
                services.AddTransient<GuideWindow>();
                services.AddSingleton<Func<IGuideWindowView>>(sp => () => sp.GetRequiredService<GuideWindow>());
                services.AddTransient<GuideSubtitleWindowViewModel>();
                services.AddTransient<GuideSubtitleWindow>();
                services.AddSingleton<Func<IGuideSubtitleView>>(sp => () => sp.GetRequiredService<GuideSubtitleWindow>());
                // 视频跟跑：代码集中在 GuideRoute 目录，见 Docs/design/guide-route.md
                services.AddSingleton<IVideoMiniMapDetector>(sp => new YoloMiniMapDetector(() =>
                    sp.GetRequiredService<BgiOnnxFactory>().CreateYoloPredictor(BgiOnnxModel.MiniMapDetect)));
                services.AddSingleton<VideoMiniMapLocator>();
                services.AddSingleton<VideoRouteRecognizer>();
                services.AddSingleton<MapRouteState>();
                services.AddSingleton<IMaskWindowSnapshotSource<MapRouteScene>>(sp => sp.GetRequiredService<MapRouteState>());
                services.AddSingleton<VideoMiniMapStore>();
                services.AddSingleton<VideoPointerState>();
                services.AddSingleton<IMaskWindowSnapshotSource<VideoPointerScene>>(sp => sp.GetRequiredService<VideoPointerState>());
                services.AddSingleton<VideoPointerService>();
                services.AddSingleton<VideoRouteFileStore>();
                services.AddSingleton<VideoRouteGenerator>();
                services.AddSingleton<GuideRouteService>();
                services.AddSingleton<GuideWindowService>();
                services.AddSingleton<IGuideWindowService>(sp => sp.GetRequiredService<GuideWindowService>());
                services.AddHostedService(sp => sp.GetRequiredService<GuideWindowService>());
                services.AddSingleton<DialogueOptionVoiceDiagnosticState>();
                services.AddSingleton<DialogueOptionVoiceDiagnosticService>();
                services.AddHostedService(sp => sp.GetRequiredService<DialogueOptionVoiceDiagnosticService>());
                // 移动轨迹：由地图遮罩触发器提供定位结果，见 Docs/design/map-track.md
                services.AddSingleton(sp => new MapTrackRecorder(sp.GetRequiredService<AllConfig>().MapMaskConfig,
                    MapTrackRecorder.DefaultDirectory, sp.GetRequiredService<TimeProvider>(),
                    sp.GetRequiredService<ILogger<MapTrackRecorder>>()));
                services.AddSingleton<TaskTriggerDispatcher>();
                services.AddSingleton<GameScreenshotService>();
                services.AddSingleton<TaskStopService>();
                services.AddSingleton<WindowsNotificationSuppressionService>();
                // 游戏运行环境：按实例类型选定 Provider，见 Docs/design/game-runtime.md
                services.AddSingleton<Win32RuntimeProvider>();
                services.AddSingleton<IGameRuntimeProvider>(sp => sp.GetRequiredService<Win32RuntimeProvider>());
                services.AddSingleton<WebPageRuntimeProvider>();
                services.AddSingleton<IGameRuntimeProvider>(sp => sp.GetRequiredService<WebPageRuntimeProvider>());
                services.AddTransient<CloudWebHostWindow>();
                services.AddSingleton<Func<CloudWebHostWindow>>(sp => () => sp.GetRequiredService<CloudWebHostWindow>());
                services.AddSingleton<GameRuntimeService>();
                services.AddSingleton<BetterGenshinImpact.Core.Recorder.KeyMouseRecordService>();
                // 按键宏：宏目录存储与热键宿主，宿主随应用启动注册热键，见 Docs/design/key-macro.md
                services.AddSingleton<KeyMacroStore>();
                services.AddSingleton<KeyMacroHotkeyHost>();
                services.AddHostedService(sp => sp.GetRequiredService<KeyMacroHotkeyHost>());
                // 云原神网页版实例：实例名存储与启动器（Primary 首页的管理窗口使用）
                services.AddSingleton<WebViewInstanceStore>();
                services.AddSingleton<WebViewInstanceLauncher>();
                services.AddTransient<CloudWebInstanceWindowViewModel>();
                services.AddTransient<CloudWebInstanceWindow>();
                services.AddSingleton<Func<CloudWebInstanceWindow>>(sp => () => sp.GetRequiredService<CloudWebInstanceWindow>());
                services.AddSingleton<RecognitionTemplateAssetService>();
                services.AddSingleton<RecognitionTemplateEditorService>();
                services.AddSingleton<NotificationService>();
                services.AddHostedService(sp => sp.GetRequiredService<NotificationService>());
                services.AddSingleton<NotifierManager>();
                services.AddSingleton<IScriptService, ScriptService>();
                // Pulonia：纯任务保持无游戏依赖；游戏能力通过统一协调器按需准备会话和输入所有权。
                services.AddSingleton<PuloniaTaskStore>();
                // Pulonia 账户：实例键由实例上下文映射，账户服务负责账户目录、账户占用与账户进度。
                // 开发期不做数据迁移：旧格式的 User/Pulonia 数据直接删除后重建。
                services.AddSingleton<IPuloniaInstanceKeyProvider>(sp =>
                    PuloniaInstanceKeyProvider.FromContext(sp.GetRequiredService<InstanceBootstrap>().Context));
                services.AddSingleton<IPuloniaAccountService, PuloniaAccountService>();
                // 本实例的在线标记 online.lock：所有实例启动时打开并保持到退出，供触发器设置页判断实例是否在线
                services.AddSingleton<PuloniaInstancePresence>();
                services.AddHostedService(sp => sp.GetRequiredService<PuloniaInstancePresence>());
                services.AddSingleton<PuloniaTaskBuilder>();
                services.AddSingleton<PuloniaTaskClipboardService>();
                services.AddSingleton<PuloniaGameTaskCoordinator>();
                services.AddSingleton<IPuloniaGenshinAccountSwitcher, PuloniaGenshinAccountSwitcher>();
                services.AddSingleton<IPuloniaTaskExecutor, PuloniaShellTaskExecutor>();
                services.AddSingleton<IPuloniaTaskExecutor, PuloniaPathingTaskExecutor>();
                services.AddSingleton<IPuloniaTaskExecutor, PuloniaJavaScriptTaskExecutor>();
                services.AddSingleton<IPuloniaTaskExecutor, PuloniaKeyMouseTaskExecutor>();
                services.AddSingleton<IPuloniaTaskExecutor, PuloniaSoloTaskExecutor>();
                services.AddSingleton<PuloniaTaskResourceCatalog>();
                services.AddSingleton(_ => BetterGenshinImpact.Core.Script.Repositories.ScriptRepositoryStore.Shared);
                services.AddSingleton<PuloniaRepositoryManagementService>();
                // 计划的“完成后”设置：通知、检查每日奖励和关闭游戏、软件或电脑
                services.AddSingleton<IPuloniaRunCompletion, PuloniaRunCompletion>();
                // 每个实例都是协调器：读写本实例的 User/Pulonia/instances/<实例目录名>/state.json，消费本实例的队列。
                // 调度宿主与页面都依赖接口，只注册这一份单例；容器关闭时释放它（IAsyncDisposable）。
                services.AddSingleton<IPuloniaTaskService>(sp => new PuloniaTaskService(
                    sp.GetRequiredService<PuloniaTaskStore>(),
                    sp.GetRequiredService<PuloniaTaskBuilder>(),
                    sp.GetServices<IPuloniaTaskExecutor>(),
                    sp.GetRequiredService<PuloniaGameTaskCoordinator>(),
                    sp.GetRequiredService<TaskStopService>(),
                    sp.GetRequiredService<TimeProvider>(),
                    sp.GetService<IPuloniaGenshinAccountSwitcher>(),
                    sp.GetRequiredService<ILogger<PuloniaTaskService>>(),
                    sp.GetRequiredService<IPuloniaAccountService>(),
                    sp.GetRequiredService<IPuloniaRunCompletion>(),
                    CommandLineOptions.Instance.ExitOnComplete));
                // Pulonia 一步下发（pulonia.run.*）：主实例用下发客户端提交、停止并跟踪下发到子实例的运行；
                // 子实例用下发宿主接受下发并回报状态（随宿主启动订阅，主实例上不启用）。
                // 两者都在首次使用时才取得多实例服务，避免与其构造互相依赖
                services.AddSingleton(sp => new PuloniaRunDispatcher(
                    () => sp.GetRequiredService<InstanceService>(),
                    sp.GetRequiredService<TimeProvider>(),
                    sp.GetRequiredService<ILogger<PuloniaRunDispatcher>>()));
                services.AddSingleton(sp => new PuloniaRunDispatchHost(
                    sp.GetRequiredService<IPuloniaTaskService>(),
                    sp.GetRequiredService<IPuloniaInstanceKeyProvider>(),
                    () => sp.GetRequiredService<InstanceService>(),
                    sp.GetRequiredService<ILogger<PuloniaRunDispatchHost>>()));
                services.AddHostedService(sp => sp.GetRequiredService<PuloniaRunDispatchHost>());
                // 执行记录跨实例显示：合并本实例运行、其他实例 state.json 与共享历史，按修改标记缓存；执行记录、账户窗口、新一条龙页与标题栏共用
                services.AddSingleton(sp => new PuloniaRunOverview(
                    sp.GetRequiredService<IPuloniaTaskService>(),
                    sp.GetRequiredService<PuloniaTaskStore>(),
                    sp.GetRequiredService<IPuloniaAccountService>().CurrentInstanceKey));
                services.AddSingleton(TimeProvider.System);
                services.AddSingleton<PuloniaCliRunner>();
                services.AddSingleton<PuloniaTaskTriggerHost>();
                services.AddHostedService(sp => sp.GetRequiredService<PuloniaTaskTriggerHost>());
                // Pulonia 任务计划页、新一条龙页与账户窗口共用同一编辑会话；共享设置、路线 CD 与运行预览窗口由视图层提供。
                // 路线 CD 总览只在账户窗口使用，由账户窗口的视图模型按会话创建，不再单独注册。
                services.AddSingleton<BetterGenshinImpact.ViewModel.Pages.Pulonia.PuloniaPlanEditingSession>();
                // 触发设置的实例目录：执行实例选项（含未在线的云原神实例）、在线判断与其他实例的触发游标
                services.AddSingleton(sp => new BetterGenshinImpact.ViewModel.Pages.Pulonia.PuloniaTriggerInstanceCatalog(
                    sp.GetRequiredService<PuloniaTaskStore>(),
                    sp.GetRequiredService<IPuloniaAccountService>(),
                    sp.GetRequiredService<PuloniaRunOverview>(),
                    sp.GetRequiredService<WebViewInstanceStore>()));
                services.AddSingleton<BetterGenshinImpact.ViewModel.Pages.Pulonia.IPuloniaTaskSettingsDialogs,
                    BetterGenshinImpact.View.Windows.Pulonia.PuloniaTaskSettingsDialogs>();
                // 战斗队伍目录与窗口；任务设置、默认队伍选择与体力计划只依赖视图模型层接口。
                services.AddSingleton<BetterGenshinImpact.ViewModel.Combat.ICombatTeamService,
                    BetterGenshinImpact.View.Windows.Pulonia.CombatTeamService>();
                // 树脂设置公共弹窗；各宿主页面在后续接入时只依赖视图模型层接口。
                services.AddSingleton<BetterGenshinImpact.ViewModel.Resin.IResinSettingsDialogs, ResinSettingsDialogs>();
                // 体力计划的活动日历与时钟：设置页预览和运行共用；时钟只在附加调试器时可以改成模拟时间。
                services.AddSingleton<ResinEventCalendarService>();
                // 快速运行：养成资料（内置，联网后每天更新一次）与业务入口
                services.AddSingleton<CultivationCatalog>();
                services.AddSingleton<QuickRunService>();
                services.AddSingleton<ResinPlanClock>();
                // 体力计划子任务设置弹窗；设置视图模型只依赖接口，隔离环境下不打开窗口。
                services.AddSingleton<BetterGenshinImpact.ViewModel.SoloTaskSettings.IResinPlanSettingsDialogs, ResinPlanSettingsDialogs>();
                services.AddSingleton<IMusicScoreParser, MusicScoreParser>();
                services.AddSingleton<IMusicStateStore, MusicStateStore>();
                services.AddSingleton<IInstrumentProfileService, InstrumentProfileService>();
                services.AddSingleton<IMusicTimelineBuilder, MusicTimelineBuilder>();
                services.AddSingleton<IMusicLibraryService, MusicLibraryService>();
                services.AddSingleton<IMusicCoverService, MusicCoverService>();
                services.AddSingleton<IMusicInstrumentSwitcher, MusicInstrumentSwitcher>();
                services.AddSingleton<IKeyInputTransport, PostMessageKeyInputTransport>();
                services.AddSingleton<IKeyInputTransport, SendInputKeyInputTransport>();
                services.AddSingleton<IMusicPlaybackService, MusicPlaybackService>();
                services.AddSingleton<BgiOnnxFactory>();
                // 绑定当前推理运行时的会话工厂，供可插拔实现（如各 OCR 模型）在构造函数中注入
                services.AddTransient(sp => sp.GetRequiredService<BgiOnnxFactory>().ForCurrentRuntime());
                services.AddSingleton<OcrFactory>();
                services.AddMemoryCache();
                services.AddSingleton<IAppCache, CachingService>();
                // 文件缓存与远程图片，见 Docs/design/infrastructure-foundation.md 第 5 节
                services.AddSingleton(sp => new FileCache(AppPaths.FileCache, sp.GetRequiredService<TimeProvider>(),
                    sp.GetRequiredService<ILogger<FileCache>>()));
                services.AddSingleton<IFileCache>(sp => sp.GetRequiredService<FileCache>());
                services.AddSingleton<IStorageAreaProvider>(sp => sp.GetRequiredService<FileCache>());
                services.AddHostedService(sp => new CacheMaintenanceService(
                    sp.GetRequiredService<FileCache>(), all.StorageConfig, instanceContext.IsRoot,
                    sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<CacheMaintenanceService>>()));
                services.AddSingleton<IRemoteImageService, RemoteImageService>();
                services.AddSingleton<IMihoyoMapApiService, MihoyoMapApiService>();
                services.AddSingleton<IKongyingTavernApiService, KongyingTavernApiService>();
                services.AddSingleton<IHoYoLabMapApiService, HoYoLabMapApiService>();
                services.AddSingleton<IMaskMapPointService, MaskMapPointService>();

                services.AddSingleton(TimeProvider.System);
                services.AddSingleton<IServerTimeProvider, ServerTimeProvider>();

                // Configuration
                //services.Configure<AppConfig>(context.Configuration.GetSection(nameof(AppConfig)));

                I18N.Culture = new CultureInfo("zh-Hans"); // #1846
            }
        )
        .Build();

    /// <summary>
    /// 异常与退出阶段直接使用应用拥有的 Serilog，不向可能已释放的 DI 容器索取日志服务。
    /// </summary>
    private static readonly ExceptionLogWriter _exceptionLog = new(() => Log.ForContext<App>());

    /// <summary>取得已初始化的应用服务容器，未启动应用时抛出异常。</summary>
    public static IServiceProvider ServiceProvider => _applicationServices
        ?? throw new InvalidOperationException("BetterGI 应用宿主尚未初始化。");

    /// <summary>为当前运行环境获取日志记录器，独立运行的组件使用空日志记录器。</summary>
    public static ILogger<T> GetLogger<T>()
    {
        return _applicationServices?.GetService<ILogger<T>>() ?? NullLogger<T>.Instance;
    }

    /// <summary>
    /// Gets registered service.
    /// </summary>
    /// <typeparam name="T">Type of the service to get.</typeparam>
    /// <returns>Instance of the service or <see langword="null"/>.</returns>
    public static T? GetService<T>() where T : class
    {
        return _applicationServices?.GetService<T>();
    }

    /// <summary>
    /// Gets registered service.
    /// </summary>
    /// <returns>Instance of the service or <see langword="null"/>.</returns>
    /// <returns></returns>
    public static object? GetService(Type type)
    {
        return _applicationServices?.GetService(type);
    }

    /// <summary>
    /// Occurs when the application is loading.
    /// </summary>
    protected override async void OnStartup(StartupEventArgs e)
    {
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Normal;
        // Wine 平台适配
        WinePlatformAddon.ApplyApplicationConfig();
        base.OnStartup(e);

        try
        {
            // 分配控制台窗口以支持控制台输出
            ConsoleHelper.AllocateConsole("BetterGI Console");
            RegisterEvents();
            if (InstanceBootstrap.Current?.Context.IsRoot == true)
            {
                // 推迟到本次启动的清理（推理缓存、网页数据等）必须在使用方加载之前执行
                TryExecutePendingCleanup();
            }

            var inferenceRuntime = _host.Services.GetRequiredService<InferenceRuntimeService>();
            // 此处只准备设备配置；模型验证和提示由主实例的 MainWindowViewModel.OnLoaded 执行。
            await inferenceRuntime.InitializeAsync();
            // 插件：主窗口创建前发现并启用插件。OCR 预热在主窗口加载后执行，届时插件提供的模型已经可用
            _host.Services.GetRequiredService<PluginManager>().Initialize();
            // 主窗口在宿主启动时创建；先在 UI 线程注册独立任务设置界面的隐式模板
            SoloTaskSettingsTemplates.Register(Current.Resources, App.GetService<SoloTaskRegistry>()!);
            await _host.StartAsync();
            ServerTimeHelper.Initialize(_host.Services.GetRequiredService<IServerTimeProvider>());
            // 自动配音随截图器和开关自动启停，启动时创建服务以订阅运行环境、任务模式和开关。
            _host.Services.GetRequiredService<QuestVoiceService>();
            if (InstanceBootstrap.Current?.Context.IsRoot == true)
            {
                // 宿主启动完成后实例上下文已初始化；主实例尽力清理遗留锁，失败也不影响启动。
                TryCleanupPuloniaLockFiles();
                await UrlProtocolHelper.RegisterAsync();
            }

            // 宿主已经启动完成。只有新进程自己的命令行可以决定自动退出。
            var options = CommandLineOptions.Instance;
            if (options.IsManagedPuloniaRun)
            {
                _cliRun = _host.Services.GetRequiredService<PuloniaTaskTriggerHost>().HandleActivationAsync(options);
                var code = await _cliRun;
                if (options.ExitOnComplete || _cliCloseRequested)
                    await ShutdownCliAsync(code);
            }
        }
        catch (Exception ex)
        {
            if (CommandLineOptions.Instance is { IsManagedPuloniaRun: true } options)
            {
                await ShutdownCliAsync(PuloniaCliRunner.ReportFailure(options.ResultPath, options.PuloniaPlanId, ex));
                return;
            }
            Debug.WriteLine(ex);
            ConsoleHelper.WriteError($"应用程序启动失败: {ex.Message}");

            var dialogShown = false;
            try
            {
                // 启动失败发生在 MainWindow 创建前，日志遮罩可能不可用；
                // 视为致命异常，记录日志并尝试弹窗。
                dialogShown = HandleException(ex, isTerminating: true);
            }
            catch (Exception ex2)
            {
                Debug.WriteLine(ex2);
                ConsoleHelper.WriteError($"应用程序启动失败打印日志时又失败了: {ex2.Message}");
            }

            // 启动早期 WPF Dispatcher 可能尚未就绪，HandleException 可能因此不弹窗。
            // 仅在未显示 WPF 弹窗时，用不依赖 WPF 的 WinForms MessageBox 兜底，
            // 避免用户连续看到两个错误对话框。
            if (!dialogShown)
            {
                try
                {
                    System.Windows.Forms.MessageBox.Show(
                        $"应用程序启动失败：{ex.Message}",
                        "BetterGI 启动失败",
                        System.Windows.Forms.MessageBoxButtons.OK,
                        System.Windows.Forms.MessageBoxIcon.Error);
                }
                catch
                {
                    // 弹窗失败不影响退出。
                }
            }

            // 启动失败 = 无可用的主界面，直接退出，避免留下无窗口的残留进程。
            Shutdown();
        }

    }

    /// <summary>尽力执行上次登记、推迟到本次启动的存储清理；失败时只记录日志，不影响 BetterGI 启动。</summary>
    private void TryExecutePendingCleanup()
    {
        try
        {
            _host.Services.GetRequiredService<PendingCleanupStore>().ExecutePending();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "执行推迟的存储清理失败，已跳过且不影响程序启动。");
        }
    }

    /// <summary>尽力清理 Pulonia 遗留锁；失败时只记录日志，不影响 BetterGI 启动。</summary>
    private static void TryCleanupPuloniaLockFiles()
    {
        try
        {
            // 主实例清理空闲锁，其他实例正在持有的活跃锁会因无法独占打开而保留。
            var removedLockCount = BetterGenshinImpact.Core.Script.Repositories.ScriptRepositoryStore.Shared
                .CleanupStaleLockFiles();
            if (removedLockCount > 0)
                Log.Information("已清理 {LockFileCount} 个 Pulonia 遗留锁文件。", removedLockCount);
        }
        catch (Exception ex)
        {
            try
            {
                Debug.WriteLine(ex);
                Log.Warning(ex, "清理 Pulonia 遗留锁文件失败，已跳过且不影响程序启动。");
            }
            catch
            {
                // 启动早期日志组件也可能不可用，锁清理失败必须保持完全无害。
            }
        }
    }

    /// <summary>在 Dispatcher 仍可处理续体时等待宿主停止。WPF 生成的 void Main 不使用 Run 的返回值。</summary>
    private async Task ShutdownCliAsync(int exitCode)
    {
        IsCliShutdown = true;
        try
        {
            // 在 Dispatcher 仍可响应且本进程仍持有根管道时，等待 Pulonia 停止并写回 state.json。
            if (_host.Services.GetService<IPuloniaTaskService>() is IAsyncDisposable pulonia)
                await pulonia.DisposeAsync();
        }
        catch (Exception ex) { _exceptionLog.Error(ex, "停止 Pulonia 任务服务时发生异常。"); }

        // 无人值守退出只短暂等待有效草稿落盘，保存失败后继续关闭宿主。
        try
        {
            var settings = _host.Services.GetRequiredService<QuestVoiceSettingsViewModel>();
            if (!await settings.FlushSettingsAsync().WaitAsync(TimeSpan.FromSeconds(2)))
                _exceptionLog.Warning("命令行退出前未能保存自动配音路线草稿。");
        }
        catch (TimeoutException) { _exceptionLog.Warning("命令行退出前等待保存自动配音路线草稿超时。"); }
        catch (Exception ex) { _exceptionLog.Error(ex, "命令行退出前保存自动配音路线草稿时发生异常。"); }

        try { await StopHostAsync(); }
        catch (Exception ex) { _exceptionLog.Error(ex, "停止命令行宿主时发生异常。"); }
        finally
        {
            Environment.ExitCode = exitCode;
            Shutdown(exitCode);
        }
    }

    /// <summary>在界面线程可用时停止应用服务，保留容器供窗口关闭回调使用。</summary>
    private async Task StopHostAsync()
    {
        ConsoleHelper.WriteLine("BetterGI 应用程序正在关闭...");

        // 先通知当前运行退出，再停止宿主服务，避免任务在依赖项释放后继续执行。
        _host.Services.GetService<TaskStopService>()?.StopAll(TaskStopReason.ApplicationShutdown);

        // 排空触发器在途 tick：本方法 finally 末尾会运行期销毁 ncnn Vulkan 全局实例，
        // 若此时仍有 ncnn 推理在跑，拆卸期 atexit 的 destroy_gpu_instance 会进入 Intel ICD（igvk64）
        // 的 loader-lock 路径并 fail-fast（0xc0000409）。TaskTriggerDispatcher 不是 hosted service，
        // _host.StopAsync() 不会停它的 timer，必须显式同步停表并借同一把 _locker 等待上一帧识别结束。
        // 必须在第一个 await 之前同步完成（async void 的续体排回已停止的 Dispatcher 会死锁）。
        var triggerDispatcher = _host.Services.GetService<TaskTriggerDispatcher>();
        try { triggerDispatcher?.StopTimer(); } catch { /* 退出路径不抛 */ }
        try { triggerDispatcher?.PauseForInference().Dispose(); } catch { }

        // BetterGI 先于游戏退出时，写回启动游戏前临时关闭的 Windows 自动 HDR
        try
        {
            WindowsAutoHdrRegistryHelper.Restore();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }

        // 在推理运行时、日志和临时文件清理之前排空配音任务；退出可以关闭本地 HTTP。
        try
        {
            await _host.Services.GetRequiredService<QuestVoiceService>().StopAsync(applicationExit: true);
        }
        catch (Exception ex)
        {
            _exceptionLog.Error(ex, "自动配音退出收尾失败。");
        }

        // 写入防抖窗口内尚未落盘的配置改动
        try
        {
            _host.Services.GetService<IConfigService>()?.Flush();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }

        // 临时文件由 TempFileService 在宿主停止时删除

        try
        {
            await _host.Services.GetRequiredService<InferenceRuntimeService>().StopAsync();
            await _host.Services.GetRequiredService<OnnxRuntimeInstaller>().StopAsync();
            await _host.Services.GetRequiredService<InferenceModelDiagnostics>().StopAsync();
            await _host.StopAsync();
        }
        catch (Exception ex)
        {
            _exceptionLog.Error(ex, "停止应用宿主时发生异常。");
        }
    }

    /// <summary>
    /// Occurs when the application is closing.
    /// </summary>
    protected override async void OnExit(ExitEventArgs e)
    {
        // 直接 Shutdown 或系统注销时，WPF 不等待异步收尾。未确认终态不能按成功或取消退出。
        if (CommandLineOptions.Instance.ExitOnComplete)
            e.ApplicationExitCode = _cliRun is { IsCompletedSuccessfully: true } ? _cliRun.Result : 1;
        base.OnExit(e);
        try
        {
            if (!IsCliShutdown)
                await StopHostAsync();
        }
        finally
        {
            try
            {
                _host.Dispose();
            }
            catch (Exception ex)
            {
                // 服务释放异常发生时容器可能已经失效，不能再调用 GetLogger。
                _exceptionLog.Error(ex, "释放应用宿主时发生异常。");
            }
            finally
            {
                try
                {
                    Log.CloseAndFlush();
                }
                catch (Exception ex)
                {
                    _exceptionLog.Error(ex, "关闭与刷新日志时发生异常。");
                }
                finally
                {
                    // 运行期销毁 ncnn Vulkan 全局实例（ncnn 官方要求的退出前调用）。
                    // 仅在 shim 已加载过时执行；导出缺失视为运行库版本错配，记调试日志后跳过。
                    try { Core.Recognition.Ncnn.NcnnShim.TryDestroyGpuInstance(); }
                    catch (Exception ex) { Debug.WriteLine(ex); }

                    // 释放控制台窗口
                    ConsoleHelper.FreeConsoleWindow();
                }
            }
        }
    }

    /// <summary>
    /// 注册事件
    /// </summary>
    private void RegisterEvents()
    {
        //Task线程内未捕获异常处理事件
        TaskScheduler.UnobservedTaskException += TaskSchedulerUnobservedTaskException;

        //UI线程未捕获异常处理事件（UI主线程）
        this.DispatcherUnhandledException += AppDispatcherUnhandledException;

        //非UI线程未捕获异常处理事件(例如自己创建的一个子线程)
        AppDomain.CurrentDomain.UnhandledException += CurrentDomainUnhandledException;

        //进程退出兜底：销毁 ncnn Vulkan 全局实例。
        //OnExit 是 async void，首个 await 之后主线程立即返回、CLR 关停不等待续体，
        //收尾段落可能整段跑不到（实测 g_shutdown 仍为 false）；ProcessExit 在 CLR 关停阶段、
        //早于任何 DLL 卸载时同步执行，是唯一可靠的退出点。
        AppDomain.CurrentDomain.ProcessExit += OnProcessExitDestroyNcnn;
    }

    /// <summary>
    ///     退出阶段兜底：销毁 ncnn Vulkan 全局实例，让 ncnn 注册的 atexit 钩子在
    ///     <c>DLL_PROCESS_DETACH</c> 时走 <c>created == 0</c> 早退，不再进驱动拆卸路径。
    ///     <para>
    ///         Vulkan ICD（igvk64.dll）比 ncnn_shim.dll 后加载，因此在 <c>LdrShutdownProcess</c>
    ///         中先卸载；此后 ncnn 的 atexit 钩子再调 vkDestroyInstance 会打到已被拆除的驱动状态，
    ///         驱动抛 C++ 异常而拆卸期没有可用的异常处理器，最终 __fastfail(7)
    ///         （0xc0000409，表现为关闭时"闪退"并留下 CrashDumps）。
    ///     </para>
    ///     <see cref="Core.Recognition.Ncnn.NcnnShim.TryDestroyGpuInstance" /> 幂等且不抛异常，
    ///     与 OnExit 末尾的调用重复无害（ncnn 侧 created==0 早退）。
    /// </summary>
    private static void OnProcessExitDestroyNcnn(object? sender, EventArgs e)
    {
        try
        {
            Core.Recognition.Ncnn.NcnnShim.TryDestroyGpuInstance();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private static void TaskSchedulerUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        try
        {
            // 忽略V8引擎释放后pending的Task回调抛出的异常
            if (IsV8EngineReleasedException(e.Exception))
            {
                return;
            }

            HandleException(e.Exception);
        }
        catch (Exception ex)
        {
            _exceptionLog.Error(e.Exception, "原始未处理任务异常。");
            _exceptionLog.Error(ex, "处理任务异常时再次发生异常。");
        }
        finally
        {
            e.SetObserved();
        }
    }

    private static bool IsV8EngineReleasedException(Exception? ex)
    {
        if (ex is AggregateException ae)
        {
            var innerExceptions = ae.Flatten().InnerExceptions;
            return innerExceptions.Count > 0 && innerExceptions.All(IsV8EngineReleasedException);
        }

        while (ex != null)
        {
            if (ex.Message?.Contains("V8 object has been released") == true)
            {
                return true;
            }

            if (ex is ObjectDisposedException ode
                && ode.ObjectName?.StartsWith("Microsoft.ClearScript.V8.") == true)
            {
                return true;
            }

            ex = ex.InnerException;
        }

        return false;
    }

    //非UI线程未捕获异常处理事件(例如自己创建的一个子线程)
    private static void CurrentDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        try
        {
            if (e.ExceptionObject is Exception exception)
            {
                // 用官方的 IsTerminating 判断是否致命：致命异常进程将终止，需同步弹窗确保用户可见。
                HandleException(exception, isTerminating: e.IsTerminating);
            }
        }
        catch (Exception ex)
        {
            if (e.ExceptionObject is Exception original)
                _exceptionLog.Error(original, "原始未处理线程异常。");
            _exceptionLog.Error(ex, "处理线程异常时再次发生异常。");
        }
        finally
        {
            //ignore
        }
    }

    //UI线程未捕获异常处理事件（UI主线程）
    private static void AppDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            HandleException(e.Exception);
        }
        catch (Exception ex)
        {
            _exceptionLog.Error(e.Exception, "原始未处理 UI 异常。");
            _exceptionLog.Error(ex, "处理 UI 异常时再次发生异常。");
        }
        finally
        {
            //处理完后，我们需要将Handler=true表示已此异常已处理过
            e.Handled = true;
        }
    }

    /// <summary>
    /// 处理未处理异常。返回 true 表示已尝试显示弹窗（或已处理），false 表示未弹窗（Dispatcher 不可用）。
    /// </summary>
    private static bool HandleException(Exception e, bool isTerminating = false)
    {
        // 错误日志最先落盘并推送到日志遮罩（LogError ≥ Information 会进入遮罩 LogTextBox）。
        // 文件日志：Debug 级别也写盘；遮罩：仅 Information 以上可见。
        // 致命异常（IsTerminating）在日志末尾加 [FATAL] 标记，便于区分。
        var logMessage = isTerminating ? "UnHandle Exception [FATAL]" : "UnHandle Exception";
        // 保留外层堆栈和全部 InnerException，不让异常处理自己的生命周期错误覆盖原始错误。
        _exceptionLog.Error(e, logMessage);

        // 可恢复异常（默认）：仅日志，不弹模态窗，避免阻塞 UI 线程。
        // 通过日志遮罩提示用户：非致命异常已记录。
        if (!isTerminating)
        {
            const string nonFatalMessage = "发生非致命异常，已记录日志，请查看日志详情。";
            _exceptionLog.Warning(nonFatalMessage);
            return false;
        }

        // 终止性异常（如线程池未处理异常导致进程即将结束）：进程终止前同步弹窗兜底，
        // 确保用户能看到报告（阻塞无妨，进程反正要终止）。
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null
            || dispatcher.HasShutdownStarted
            || dispatcher.HasShutdownFinished)
        {
            // Dispatcher 不可用（如启动早期或已关闭）：仅日志，不弹窗。
            return false;
        }

        // 确认 Dispatcher 可用后才记录"正在弹窗"，避免与实际行为不一致。
        const string popupShownMessage = "发生致命异常，正在弹窗提示，同时已记录日志。";
        _exceptionLog.Warning(popupShownMessage);

        try
        {
            if (dispatcher.CheckAccess())
            {
                ShowExceptionDialog(e);
            }
            else
            {
                // 双信号：startedSignal 表示 UI 线程开始执行弹窗（有限超时），
                // completedSignal 表示弹窗已关闭（无超时等待）。
                // ShowExceptionDialog 是模态的，用户读完并关闭才返回；
                // 若只在"开始"后立即返回，进程终止会强杀刚创建的弹窗。
                using var startedSignal = new System.Threading.ManualResetEventSlim(false);
                using var completedSignal = new System.Threading.ManualResetEventSlim(false);
                dispatcher.InvokeAsync(new Action(() =>
                {
                    try
                    {
                        startedSignal.Set();
                        ShowExceptionDialog(e);
                    }
                    finally
                    {
                        completedSignal.Set();
                    }
                }));

                // 只为"UI 是否开始执行"设置超时：UI 线程被阻塞/死锁时避免无限等待。
                if (!startedSignal.Wait(TimeSpan.FromSeconds(3)))
                {
                    _exceptionLog.Warning("弹窗调度超时，异常已记录，进程即将退出。");
                    return false;
                }

                // 一旦确认开始执行，就等待弹窗关闭，确保用户能读完致命异常详情。
                completedSignal.Wait();
            }

            return true;
        }
        catch
        {
            // 弹窗失败不影响进程退出。
            return false;
        }
    }

    private static void ShowExceptionDialog(Exception e)
    {
        try
        {
            ExceptionReport.Show(e);
        }
        catch
        {
            // Fallback.
            System.Windows.Forms.MessageBox.Show(
                $"""
                 程序异常：{e.Source}
                 --
                 {e.StackTrace}
                 --
                 {e.Message}
                 """
            );
        }
    }
}
