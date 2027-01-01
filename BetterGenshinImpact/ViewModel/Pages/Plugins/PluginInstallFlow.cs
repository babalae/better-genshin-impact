using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Plugins.Hosting;
using BetterGenshinImpact.Core.Plugins.Pluggables;
using BetterGenshinImpact.Core.Plugins.Store;
using BetterGenshinImpact.Infrastructure.Network.Download;
using BetterGenshinImpact.View.Windows;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using static BetterGenshinImpact.ViewModel.Pages.Plugins.PluginText;

namespace BetterGenshinImpact.ViewModel.Pages.Plugins;

/// <summary>
/// 安装插件的交互流程，从文件安装和从商店安装共用：检查安装包 → 确认 → 安装 → 询问是否启用 → 询问是否使用。
/// 以及启用插件后询问是否使用它提供的实现。见 Docs/design/plugin-store.md 第 2.3、5.3 节。
/// </summary>
public sealed class PluginInstallFlow
{
    /// <summary>
    /// 插件宿主。
    /// </summary>
    private readonly PluginManager _manager;

    /// <summary>
    /// 可插拔能力注册表。
    /// </summary>
    private readonly PluggableRegistry _registry;

    /// <summary>
    /// 插件商店。
    /// </summary>
    private readonly PluginStoreService _store;

    /// <summary>
    /// 补丁插件启用后询问是否重启。
    /// </summary>
    private readonly PatchPluginsViewModel _patches;

    /// <summary>
    /// 日志。
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建安装流程。
    /// </summary>
    public PluginInstallFlow(PluginManager manager, PluggableRegistry registry, PluginStoreService store,
        PatchPluginsViewModel patches, ILogger logger)
    {
        _patches = patches;
        _manager = manager;
        _registry = registry;
        _store = store;
        _logger = logger;
    }

    /// <summary>
    /// 从本地 zip 或 nupkg 安装插件：检查安装包、确认、安装，新插件询问是否立即启用。
    /// </summary>
    /// <returns>是否完成安装。</returns>
    public async Task<bool> InstallFromFileAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = T("选择插件安装包"),
            Filter = T("BetterGI 插件") + " (*.zip;*.nupkg)|*.zip;*.nupkg",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        // 1. 检查安装包
        PluginPackage package;
        try
        {
            package = _manager.InspectPackage(dialog.FileName);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            await ThemedMessageBox.ErrorAsync(F("无法读取安装包：{0}", e.Message), T("安装插件"));
            return false;
        }

        if (package.CompatibilityError is { } error)
        {
            await ThemedMessageBox.ErrorAsync(F("插件“{0}”无法在当前版本中使用：{1}", package.Manifest.Name, error), T("安装插件"));
            return false;
        }

        // 2. 确认
        if (await ThemedMessageBox.QuestionAsync(BuildConfirmation(package.Manifest.Name, package.Manifest.Id,
                package.Manifest.Version, package.Manifest.Authors.ToArray(), package.TotalBytes, source: null, thirdParty: false,
                package.Manifest.Patch),
                T("安装插件")) != MessageBoxResult.Yes)
        {
            return false;
        }

        // 3. 安装
        return await InstallPackageAsync(package);
    }

    /// <summary>
    /// 从商店安装或更新插件：确认 → 下载（失败换下一个来源）→ 检查安装包并核对与索引一致 → 安装。
    /// </summary>
    /// <param name="plugin">商店插件。</param>
    /// <param name="version">要安装的版本。</param>
    /// <param name="source">插件所在的商店源。</param>
    /// <param name="progress">下载进度，在后台线程报告。</param>
    /// <param name="ct">取消下载。</param>
    /// <returns>是否完成安装；取消或失败时为 false。</returns>
    public async Task<bool> InstallFromStoreAsync(StorePlugin plugin, StorePluginVersion version, PluginStoreSource source,
        IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        // 1. 确认：显示索引中的信息，大小为第一个来源的大小
        var size = version.Packages.FirstOrDefault()?.Size ?? 0;
        if (await ThemedMessageBox.QuestionAsync(BuildConfirmation(plugin.Name, plugin.Id, version.Version,
                plugin.Authors.ToArray(), size, source.Name, !source.IsBuiltin, version.Patch), T("安装插件")) != MessageBoxResult.Yes)
        {
            return false;
        }

        // 2. 下载
        PluginDownloadResult downloaded;
        try
        {
            downloaded = await _store.DownloadAsync(plugin, version, progress, ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (PluginStoreException e)
        {
            await ThemedMessageBox.ErrorAsync(F("下载插件“{0}”失败。\n\n{1}", plugin.Name, e.Message), T("安装插件"));
            return false;
        }

        try
        {
            // 3. 检查安装包，并核对与索引一致，防止索引与安装包对不上
            PluginPackage package;
            try
            {
                package = _manager.InspectPackage(downloaded.FilePath);
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                await ThemedMessageBox.ErrorAsync(F("无法读取安装包：{0}", e.Message), T("安装插件"));
                return false;
            }

            var manifest = package.Manifest;
            var mismatch = manifest.Id != plugin.Id || !string.Equals(manifest.Version, version.Version, StringComparison.OrdinalIgnoreCase)
                ? F("安装包中的插件（{0} {1}）与商店中的信息（{2} {3}）不一致。", manifest.Id, manifest.Version, plugin.Id, version.Version)
                : downloaded.Source.Nuget is { } nuget && !string.Equals(manifest.PackageId, nuget.Id, StringComparison.OrdinalIgnoreCase)
                    ? F("安装包的 NuGet 包标识（{0}）与商店中的信息（{1}）不一致。", manifest.PackageId, nuget.Id)
                    // 确认框按索引说明是否为补丁插件，索引没有如实标明时不能继续安装
                    : manifest.Patch != version.Patch
                        ? T("安装包是否为补丁插件与商店中的信息不一致。")
                        : null;
            if (mismatch is not null)
            {
                _logger.LogWarning("商店安装包与索引不一致：{Message}", mismatch);
                await ThemedMessageBox.ErrorAsync(mismatch + "\n\n" + T("已取消安装，请联系商店源的维护者。"), T("安装插件"));
                return false;
            }

            if (package.CompatibilityError is { } error)
            {
                await ThemedMessageBox.ErrorAsync(F("插件“{0}”无法在当前版本中使用：{1}", manifest.Name, error), T("安装插件"));
                return false;
            }

            // 4. 安装
            return await InstallPackageAsync(package);
        }
        finally
        {
            _store.DeleteDownloadedPackage(downloaded.FilePath);
        }
    }

    /// <summary>
    /// 启用成功后询问是否使用插件提供的实现：只在插件恰好提供一个实现、且当前没有选中它时询问。
    /// 提供多个实现时由用户在插件详情页选择。
    /// </summary>
    public async Task OfferToUseAsync(PluginEntry entry)
    {
        if (entry.Implementations is not [var implementation])
        {
            return;
        }

        if (_registry.GetSelection(implementation.PluggableId).SavedImplementationId == implementation.Id)
        {
            return;
        }

        var pluggable = _registry.All.FirstOrDefault(d => d.Id == implementation.PluggableId);
        if (pluggable is null)
        {
            return;
        }

        if (await ThemedMessageBox.QuestionAsync(
                F("插件“{0}”提供了{1}“{2}”，是否立即使用？", entry.Manifest.Name, pluggable.DisplayName, implementation.DisplayName),
                T("启用插件")) == MessageBoxResult.Yes)
        {
            _registry.Select(implementation.PluggableId, implementation.Id);
        }
    }

    /// <summary>
    /// 安装检查过的安装包；已加载时提示重启后生效，新插件询问是否立即启用，启用后询问是否使用。
    /// </summary>
    private async Task<bool> InstallPackageAsync(PluginPackage package)
    {
        var manifest = package.Manifest;
        try
        {
            var result = await _manager.InstallAsync(package);
            if (result.RequiresRestart)
            {
                await ThemedMessageBox.InformationAsync(T("该插件已加载，新版本将在重启 BetterGI 后生效。"), T("安装插件"));
            }
            else if (result.Entry.State == PluginState.Disabled
                     && await ThemedMessageBox.QuestionAsync(F("插件“{0}”已安装，是否立即启用？", manifest.Name), T("安装插件")) == MessageBoxResult.Yes)
            {
                if (_manager.Enable(result.Entry))
                {
                    if (manifest.Patch)
                    {
                        await _patches.OfferRestartAsync(result.Entry);
                    }
                    else
                    {
                        await OfferToUseAsync(result.Entry);
                    }
                }
                else
                {
                    await ThemedMessageBox.ErrorAsync(F("启用插件“{0}”失败：{1}", manifest.Name, result.Entry.Error), T("启用插件"));
                }
            }

            return true;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "安装插件 {Id} 失败", manifest.Id);
            await ThemedMessageBox.ErrorAsync(F("安装插件失败：{0}", e.Message), T("安装插件"));
            return false;
        }
    }

    /// <summary>
    /// 安装确认的内容：插件信息、版本变化、来源和权限提示。
    /// </summary>
    /// <param name="name">插件名称。</param>
    /// <param name="id">插件标识。</param>
    /// <param name="version">要安装的版本。</param>
    /// <param name="authors">作者。</param>
    /// <param name="bytes">大小：本地安装包为解压后大小，商店为下载大小。</param>
    /// <param name="source">商店源名称，从文件安装时为 null。</param>
    /// <param name="thirdParty">是否来自第三方源。</param>
    /// <param name="patch">是否为补丁插件。</param>
    private string BuildConfirmation(string name, string id, string version, string[] authors, long bytes, string? source,
        bool thirdParty, bool patch)
    {
        var installed = _manager.Find(id);
        var text = new StringBuilder();
        text.AppendLine(F("名称：{0}", name));
        text.AppendLine(F("标识：{0}", id));
        text.AppendLine(installed is null
            ? F("版本：{0}", version)
            : F("版本：{0} → {1}", installed.Manifest.Version, version));
        if (authors.Length > 0)
        {
            text.AppendLine(F("作者：{0}", string.Join("、", authors)));
        }

        if (bytes > 0)
        {
            text.AppendLine(F("大小：{0:F1} MB", bytes / 1024d / 1024d));
        }

        if (source is not null)
        {
            text.AppendLine(F("来源：{0}", source));
        }

        if (installed is not null && Global.IsNewVersion(version, installed.Manifest.Version))
        {
            text.AppendLine(T("注意：要安装的版本低于已安装的版本。"));
        }

        text.AppendLine();
        if (thirdParty)
        {
            text.AppendLine(T("此插件来自第三方源，未经 BetterGI 审核。"));
        }

        if (patch)
        {
            text.AppendLine(T("这是补丁插件，会直接修改 BetterGI 的内部代码，可能导致功能异常或无法启动。BetterGI 更新后它可能失效。"));
        }

        text.Append(T("插件拥有与 BetterGI 相同的系统权限（管理员），请只安装可信来源的插件。是否安装？"));
        return text.ToString();
    }
}
