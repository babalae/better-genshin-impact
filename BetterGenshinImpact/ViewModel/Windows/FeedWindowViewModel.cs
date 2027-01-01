using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.ViewModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.UseRedeemCode;
using BetterGenshinImpact.GameTask.UseRedeemCode.Model;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service.Interface;
using Wpf.Ui.Violeta.Controls;

namespace BetterGenshinImpact.ViewModel.Windows;

public partial class FeedWindowViewModel : ViewModel
{
    [ObservableProperty] private ObservableCollection<FeedItem> _cnFeedItems = new();
    [ObservableProperty] private ObservableCollection<FeedItem> _globalFeedItems = new();
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isDisplayBtnGetLiveCodes;
    [ObservableProperty] private bool _isCnServerSelected = true;
    [ObservableProperty] private bool _isGlobalServerSelected;

    /// <summary>
    /// 兑换码动态的下载服务
    /// </summary>
    private readonly RedeemCodeFeedService _feedService = App.GetService<RedeemCodeFeedService>()!;

    public CommonConfig CommonConfig { get; }

    public FeedWindowViewModel()
    {
        var configService = App.GetService<IConfigService>();
        CommonConfig = configService?.Get().CommonConfig ?? new CommonConfig();
        IsDisplayBtnGetLiveCodes = GamePreviewLiveDateCalculator.IsWithinPreviewRange(DateTime.Now);
    }

    [RelayCommand]
    private async Task GetLiveRedeemCodes()
    {
        IsLoading = true;
        try
        {
            var getter = new GetLiveRedeemCode();
            var codeList = await getter.GetCodeMsgAsync();

            if (codeList.Count == 0)
            {
                Toast.Warning(I18nService.Instance.Translate("暂无前瞻兑换码信息"));
                return;
            }

            var displayItems = codeList
                .Select(c => string.IsNullOrWhiteSpace(c.Items) ? null : c.Items)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToList();

            var item = new FeedItem
            {
                Title = I18nService.Instance.Translate("【实时获取】前瞻直播兑换码"),
                Content = displayItems.Count > 0 ? string.Join("\n", displayItems) : string.Empty,
                Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                Codes = codeList.Select(c => c.Code).ToList()
            };

            // 插入到国服列表顶部，方便查看
            if (CnFeedItems.Count > 0 && CnFeedItems[0].Title == item.Title)
            {
                // 如果已经存在相同标题的项，则更新内容和时间
                CnFeedItems[0].Content = item.Content;
                CnFeedItems[0].Time = item.Time;
                CnFeedItems[0].Codes = item.Codes;
            }
            else
            {
                CnFeedItems.Insert(0, item);
            }


            Toast.Success(I18nService.Instance.Translate("已实时获取前瞻兑换码"));
        }
        catch (Exception ex)
        {
            Toast.Error(string.Format(I18nService.Instance.Translate("获取前瞻兑换码失败: {0}"), ex.Message));
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task Refresh()
    {
        await LoadRemoteDataAsync();
    }

    [RelayCommand]
    private void SelectCnServer()
    {
        IsCnServerSelected = true;
        IsGlobalServerSelected = false;
    }

    [RelayCommand]
    private void SelectGlobalServer()
    {
        IsCnServerSelected = false;
        IsGlobalServerSelected = true;
    }

    /// <summary>复制用户点击的单个兑换码。</summary>
    /// <param name="code">当前标签显示的兑换码。</param>
    [RelayCommand]
    private void CopyCode(string? code)
    {
        if (!string.IsNullOrWhiteSpace(code))
            CopyCodesToClipboard(code, string.Format(I18nService.Instance.Translate("已复制：{0}"), code));
    }

    /// <summary>按原顺序逐行复制当前条目的全部兑换码。</summary>
    /// <param name="item">包含兑换码的动态条目。</param>
    [RelayCommand]
    private void CopyItemCodes(FeedItem? item)
    {
        if (item?.Codes is { Count: > 0 } codes)
            CopyCodesToClipboard(string.Join("\n", codes), I18nService.Instance.Translate("兑换码已复制到剪贴板"));
    }

    /// <summary>将兑换码写入剪贴板并提示复制结果。</summary>
    /// <param name="text">单个兑换码或按行拼接的多个兑换码。</param>
    /// <param name="successMessage">复制成功后的提示；单个复制时写明兑换码，连续点击不同标签才能看出变化。</param>
    private static void CopyCodesToClipboard(string text, string successMessage)
    {
        try
        {
            UIDispatcherHelper.Invoke(() => Clipboard.SetDataObject(text));
            // 按实际复制的整段文本登记，避免主窗口再次激活时提示自动兑换。
            RedeemCodeManager.AddNotDetectClipboardText(text);
            Toast.Information(successMessage);
        }
        catch (Exception ex)
        {
            Toast.Error(string.Format(I18nService.Instance.Translate("复制兑换码失败: {0}"), ex.Message));
        }
    }

    [RelayCommand]
    private async Task AutoRedeemItem(FeedItem item)
    {
        if (item?.Codes != null && item.Codes.Count != 0)
        {
            var codes = item.Codes;
            await new TaskRunner().RunSoloTaskAsync(rt => new UseRedemptionCodeTask(rt, App.GetService<AllConfig>()!), new UseRedemptionCodeParam { Codes = codes });
        }
    }

    public async Task LoadRemoteDataAsync()
    {
        IsLoading = true;
        try
        {
            var items = await _feedService.GetFeedsAsync();
            var (cnFeeds, globalFeeds) = RedeemCodeFeedService.SplitByServer(items);

            CnFeedItems.Clear();
            foreach (var feed in cnFeeds)
            {
                CnFeedItems.Add(feed);
            }

            GlobalFeedItems.Clear();
            foreach (var feed in globalFeeds)
            {
                GlobalFeedItems.Add(feed);
            }
        }
        catch (Exception ex)
        {
            Toast.Error(string.Format(I18nService.Instance.Translate("获取兑换码失败: {0}"), ex.Message));
        }
        finally
        {
            IsLoading = false;
        }
    }
}
