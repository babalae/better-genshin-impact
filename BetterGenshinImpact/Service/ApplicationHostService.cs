using BetterGenshinImpact.View;
using BetterGenshinImpact.View.Pages;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using Microsoft.Extensions.Hosting;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.GameHosting;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.ViewModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wpf.Ui;

namespace BetterGenshinImpact.Service;

/// <summary>
/// Managed host of the application.
/// 主程序启动：创建主窗口，处理本次和之后再次启动时的命令行。后台进程没有主窗口，不使用这个服务。
/// </summary>
public class ApplicationHostService(
    IServiceProvider serviceProvider,
    BackgroundProcessHub processes,
    AccountGameService games,
    AccountRunScheduler scheduler,
    ILogger<ApplicationHostService> logger) : IHostedService
{
    private INavigationWindow? _navigationWindow;

    /// <summary>
    /// Triggered when the application host is ready to start the service.
    /// </summary>
    /// <param name="cancellationToken">Indicates that the start process has been aborted.</param>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await ExternalDispatch.OnUiAsync(() =>
        {
            games.Start();
            scheduler.Start();
            CreateMainWindow();
            return HandleCommandLineAsync(CommandLineOptions.Instance);
        });
        processes.ActivationRequested += OnActivationRequested;
        processes.MarkActivationReady();
    }

    /// <summary>
    /// Triggered when the application host is performing a graceful shutdown.
    /// </summary>
    /// <param name="cancellationToken">Indicates that the shutdown process should no longer be graceful.</param>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        processes.ActivationRequested -= OnActivationRequested;
        return Task.CompletedTask;
    }

    /// <summary>
    /// 创建主窗口并跳转到主页。
    /// </summary>
    private void CreateMainWindow()
    {
        if (Application.Current.Windows.OfType<MainWindow>().Any())
        {
            return;
        }

        _navigationWindow = serviceProvider.GetRequiredService<INavigationWindow>();
        if (_navigationWindow is Window window) Application.Current.MainWindow = window;
        _navigationWindow.ShowWindow();
        // 无论如何，先跳到主页，否则通过参数启动的任务在执行完之前，不会加载快捷键
        _ = _navigationWindow.Navigate(typeof(HomePage));
    }

    /// <summary>
    /// 程序已经运行时再次启动：显示主窗口，再处理转交过来的命令行。
    /// </summary>
    /// <param name="arguments">完整的命令行</param>
    private void OnActivationRequested(string[] arguments) => _ = ExternalDispatch.OnUiAsync(async () =>
    {
        try
        {
            serviceProvider.GetRequiredService<NotifyIconViewModel>().ShowMainWindow();
            await HandleCommandLineAsync(CommandLineOptions.Parse(arguments));
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "处理再次启动时的命令行失败");
        }
    });

    /// <summary>
    /// 执行命令行中的任务；没有任务时不做任何事。
    /// </summary>
    /// <param name="options">命令行</param>
    private async Task HandleCommandLineAsync(CommandLineOptions options)
    {
        if (!options.HasTaskArgs)
        {
            return;
        }

        // 跳转到对应的页面，让用户看到正在执行的内容
        var page = options.Action switch
        {
            CommandLineAction.StartOneDragon => typeof(OneDragonFlowPage),
            CommandLineAction.StartGroups => typeof(ScriptControlPage),
            CommandLineAction.Start => typeof(HomePage),
            _ => null
        };
        if (page is not null)
        {
            _ = _navigationWindow?.Navigate(page);
        }

        await serviceProvider.GetRequiredService<CommandLineRunner>().RunAsync(options);
        if (options.IsPuloniaAction)
        {
            // 先提交再打开窗口，窗口默认选中最近一次运行，即这次提交的运行
            serviceProvider.GetRequiredService<IPuloniaWindowService>().ShowHistory();
        }
    }
}
