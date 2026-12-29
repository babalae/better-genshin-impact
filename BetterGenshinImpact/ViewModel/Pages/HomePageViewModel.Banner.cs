using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wpf.Ui.Violeta.Controls;

namespace BetterGenshinImpact.ViewModel.Pages;

/// <summary>
/// 启动页的背景图片：没有进入游戏时显示，可以换成本地或网络图片。
/// </summary>
public partial class HomePageViewModel
{
    private readonly IBannerImageService _bannerImageService;
    private CancellationTokenSource? _bannerDownloadCancellationTokenSource;

    [ObservableProperty] private ImageSource _bannerImageSource;

    private const string DefaultBannerImagePath = "pack://application:,,,/Resources/Images/banner.jpg";
    private readonly string _customBannerImagePath = Global.Absolute("User/Images/custom_banner.jpg");

    [ObservableProperty]
    private bool _isCustomNetworkBanner = false;

    private void InitializeBannerImage()
    {
        LoadFallbackBannerImage();
        try
        {
            // 检查url文件
            var url = _bannerImageService.ReadConfiguredUrl();
            // 判断是否有内容
            if (!string.IsNullOrEmpty(url))
            {
                _ = DownloadAndApplyBannerImageAsync(url, true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "初始化背景图片失败，使用现有背景图片");
        }
    }

    private void LoadFallbackBannerImage()
    {
        IsCustomNetworkBanner = false;
        try
        {
            // 检查是否存在自定义图片
            if (File.Exists(_customBannerImagePath))
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(Path.GetFullPath(_customBannerImagePath));
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                BannerImageSource = bitmap;
                _logger.LogInformation("已加载自定义背景图片");
            }
            else
            {
                // 使用默认图片
                BannerImageSource = new BitmapImage(new Uri(DefaultBannerImagePath, UriKind.Absolute));
                _logger.LogInformation("已加载默认背景图片");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "初始化背景图片失败，使用默认图片");
            BannerImageSource = new BitmapImage(new Uri(DefaultBannerImagePath, UriKind.Absolute));
        }
    }

    private async Task DownloadAndApplyBannerImageAsync(string url, bool showErrorToast)
    {
        CancelBannerDownload();
        var cancellationTokenSource = new CancellationTokenSource();
        _bannerDownloadCancellationTokenSource = cancellationTokenSource;

        try
        {
            if (!await _bannerImageService.DownloadAndSaveAsync(url, cancellationTokenSource.Token))
            {
                return;
            }

            cancellationTokenSource.Token.ThrowIfCancellationRequested();
            RefreshBannerImage();
        }
        catch (OperationCanceledException) when (cancellationTokenSource.IsCancellationRequested)
        {
            // 新操作替代旧下载或恢复默认图片时无需提示。
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "下载自定义背景图片url失败，使用现有背景图片");
            if (showErrorToast)
            {
                Toast.Error(string.Format(I18nService.Instance.Translate("下载自定义背景图片url失败：{0}"), ex.Message));
            }

            LoadFallbackBannerImage();
        }
        finally
        {
            if (ReferenceEquals(_bannerDownloadCancellationTokenSource, cancellationTokenSource))
            {
                _bannerDownloadCancellationTokenSource = null;
            }

            cancellationTokenSource.Dispose();
        }
    }

    private void RefreshBannerImage()
    {
        IsCustomNetworkBanner = true;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.UriSource = new Uri(Path.GetFullPath(_bannerImageService.NetworkImagePath));
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        bitmap.EndInit();
        BannerImageSource = bitmap;
        _logger.LogInformation("已加载自定义背景图片url");
    }

    private void CancelBannerDownload()
    {
        var cancellationTokenSource = _bannerDownloadCancellationTokenSource;
        _bannerDownloadCancellationTokenSource = null;
        cancellationTokenSource?.Cancel();
        _bannerImageService.InvalidatePendingDownloads();
    }

    [RelayCommand]
    private void ChangeBannerImage()
    {
        try
        {
            var openFileDialog = new OpenFileDialog
            {
                Title = I18nService.Instance.Translate("选择背景图片"),
                Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.gif|所有文件|*.*",
                Multiselect = false
            };

            if (openFileDialog.ShowDialog() == true)
            {
                ResetBannerImage();
                
                var selectedFile = openFileDialog.FileName;

                // 确保目标目录存在
                var directory = Path.GetDirectoryName(_customBannerImagePath);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                // 复制图片到自定义路径
                File.Copy(selectedFile, _customBannerImagePath, true);

                // 更新UI
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(Path.GetFullPath(_customBannerImagePath));
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache; 
                bitmap.EndInit();
                BannerImageSource = bitmap;
                Toast.Success(I18nService.Instance.Translate("背景图片更换成功！"));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "更换背景图片失败");
            Toast.Error(string.Format(I18nService.Instance.Translate("更换背景图片失败: {0}"), ex.Message));
        }
    }

    [RelayCommand]
    private void ChangeWebBannerImage()
    {
        try
        {
            CancelBannerDownload();
            // 打开窗口
            var vm = App.GetService<WebImageInputViewModel>();
            var webImageInput = new WebImageInput(vm!);
            webImageInput.Owner = Application.Current.MainWindow;
            vm!.SubmitCompleted += RefreshBannerImage;
            try
            {
                webImageInput.ShowDialog();
            }
            finally
            {
                vm.SubmitCompleted -= RefreshBannerImage;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "更换背景图片失败");
            Toast.Error(string.Format(I18nService.Instance.Translate("更换背景图片失败: {0}"), ex.Message));
        }
    }

    [RelayCommand]
    private async Task RefreshWebBannerImageAsync()
    {
        try
        {
            // 检查url文件
            var url = _bannerImageService.ReadConfiguredUrl();
            // 判断是否有内容
            if (!string.IsNullOrEmpty(url))
            {
                await DownloadAndApplyBannerImageAsync(url, true);
            }
            else
            {
                CancelBannerDownload();
                LoadFallbackBannerImage();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "刷新背景图片失败");
            Toast.Error(string.Format(I18nService.Instance.Translate("刷新背景图片失败: {0}"), ex.Message));
        }
    }

    [RelayCommand]
    private void ResetBannerImage()
    {
        try
        {
            CancelBannerDownload();
            // 获取自定义图片的完整路径
            var customImageFullPath = Path.GetFullPath(_customBannerImagePath);
            _logger.LogInformation("尝试恢复默认背景图片，自定义图片路径: {CustomPath}", customImageFullPath);

            // 先切换到默认图片，释放自定义图片的文件锁
            var defaultBitmap = new BitmapImage();
            defaultBitmap.BeginInit();
            defaultBitmap.UriSource = new Uri(DefaultBannerImagePath, UriKind.Absolute);
            defaultBitmap.CacheOption = BitmapCacheOption.OnLoad;
            defaultBitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache; 
            defaultBitmap.EndInit();
            BannerImageSource = defaultBitmap;
            
            if (File.Exists(customImageFullPath))
            {
                File.Delete(customImageFullPath);
            }
            _bannerImageService.ResetNetworkImage();
            IsCustomNetworkBanner = false;
            Toast.Success(I18nService.Instance.Translate("已恢复为默认背景图片！"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "恢复默认背景图片失败");
            Toast.Warning(I18nService.Instance.Translate("已恢复为默认背景图片！但清除自定义图片失败，请手动删除文件。"));
        }
    }
}
