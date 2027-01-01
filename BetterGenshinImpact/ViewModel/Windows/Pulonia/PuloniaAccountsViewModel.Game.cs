using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using OpenCvSharp;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// “管理账号”窗口中需要本实例游戏的操作：从当前游戏读取 UID、导入或采集账号图片、测试切换。
/// 每个操作都先取得本实例的游戏任务租约，期间禁止其他编辑，可以取消。
/// </summary>
public partial class PuloniaAccountsViewModel
{
    /// <summary>持有游戏操作期间的输入所有权。</summary>
    private readonly PuloniaGameTaskCoordinator _coordinator;

    /// <summary>账号切换、UID 读取与图片采集。</summary>
    private readonly IPuloniaGenshinAccountSwitcher _switcher;

    /// <summary>进行中的游戏操作的取消源；没有操作时为 null。</summary>
    private CancellationTokenSource? _operation;

    /// <summary>是否有进行中的游戏操作，界面据此显示“取消”。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelOperationCommand))]
    private bool _isGameOperationRunning;

    /// <summary>所选账号的图片预览；没有图片或文件读不出来时为 null。</summary>
    [ObservableProperty] private ImageSource? _accountImage;

    /// <summary>没有图片可以预览时的说明；有预览时为空。</summary>
    [ObservableProperty] private string _accountImageText = "";

    /// <summary>
    /// “测试切换”的说明：在网页版云原神里玩的账号各登录各的，不需要切换；账号没有 UID 时不能切换；否则说明会做什么。
    /// </summary>
    public string TestSwitchHint
    {
        get
        {
            if (SelectedAccount is not { } account)
                return "";
            if (account.Saved?.Place == GamePlace.Cloud)
                return "这个账号在网页版云原神里玩，不需要切换。";
            if (string.IsNullOrEmpty(account.Saved?.Uid))
                return "先在“资料”中填写 UID 并保存，才能测试切换。";
            return "在本机的游戏中切换到这个账号并核对 UID，使用已保存的资料。";
        }
    }

    /// <summary>重新读取所选账号的图片预览；读入内存后立即关闭文件，不妨碍保存时清理旧图片。</summary>
    private void RefreshAccountImage()
    {
        AccountImage = null;
        AccountImageText = "";
        if (SelectedAccount is not { } account)
            return;
        if (string.IsNullOrWhiteSpace(account.ImagePath))
        {
            AccountImageText = "还没有图片";
            return;
        }
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.UriSource = new Uri(_store.GetAccountImagePath(account.ImagePath));
            image.EndInit();
            image.Freeze();
            AccountImage = image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or NotSupportedException or ArgumentException)
        {
            AccountImageText = "图片无法读取，请重新采集或导入";
        }
    }

    /// <summary>是否可以对所选账号执行游戏操作。</summary>
    private bool CanRunGameOperation() => CanEdit && SelectedAccount is not null;

    /// <summary>能否测试切换：所选账号不在网页版云原神里玩，已保存并填写了 UID。</summary>
    private bool CanTestSwitch() => CanRunGameOperation() && SelectedAccount?.Saved is { Place: not GamePlace.Cloud, Uid.Length: > 0 };

    /// <summary>
    /// 从当前游戏读取 UID 填入草稿：只截图识别右下角，不按键。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRunGameOperation))]
    private async Task ReadUidAsync()
    {
        if (SelectedAccount is not { } account)
            return;
        await RunGameOperationAsync("正在读取游戏中的 UID…", "未能读取 UID：", async (lease, ct) =>
        {
            if (await _switcher.TryReadUidAsync(lease.Runtime, [], ct) is not { } uid)
            {
                Message = "没有读到 UID，请确认已进入游戏、画面右下角能看到 UID 后重试。";
                return;
            }
            account.Uid = uid;
            Message = $"已读取 UID {uid}，保存后生效。";
        });
    }

    /// <summary>导入 1080p 登录列表中的账号标识图片，验证可解码后另存为该账号的新 PNG，不覆盖已有图片。</summary>
    [RelayCommand(CanExecute = nameof(CanRunGameOperation))]
    private async Task ImportImageAsync()
    {
        if (SelectedAccount is not { } account || IsBusy)
            return;
        var picker = new OpenFileDialog { Filter = "账号图片|*.png;*.jpg;*.jpeg", Title = I18nService.Instance.Translate("选择 1080p 登录列表中的账号标识裁剪图") };
        if (picker.ShowDialog() != true)
            return;
        IsBusy = true;
        try
        {
            var bytes = await File.ReadAllBytesAsync(picker.FileName);
            using var image = Cv2.ImDecode(bytes, ImreadModes.Color);
            if (image.Empty() || image.Width > 1920 || image.Height > 1080)
                throw new InvalidOperationException("请选择可解码的 1080p 账号标识裁剪图片，或使用“采集当前账号图片”。");
            // 每次导入都新建 account-images\<账号ID>-<时间>.png，已有运行快照引用的旧图片保持不变。
            account.ImagePath = await _store.CreateAccountImageAsync(account.Id, image.ImEncode(".png"));
            Message = "图片已导入，保存后生效。";
        }
        catch (Exception ex) { Message = "图片未导入：" + ex.Message; }
        finally { IsBusy = false; }
    }

    /// <summary>采集前确认会进入登录界面；识别当前 UID 并为所选账号新建账号图片，过程共用游戏任务输入租约。</summary>
    [RelayCommand(CanExecute = nameof(CanRunGameOperation))]
    private async Task CaptureImageAsync()
    {
        if (SelectedAccount is not { } account)
            return;
        if (await ThemedMessageBox.ShowAsync(I18nService.Instance.Translate("将从当前已登录的账号识别 UID，退出到登录界面采集账号标识，再返回游戏。请确认当前登录的是要保存的账号。"),
                I18nService.Instance.Translate("采集账号图片"), MessageBoxButton.YesNo, ThemedMessageBox.MessageBoxIcon.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await RunGameOperationAsync("正在采集账号图片…", "采集未完成：", async (lease, ct) =>
        {
            var result = await _switcher.CaptureCurrentAccountAsync(lease.Runtime, account.Id, ct);
            account.Uid = result.Uid;
            account.ImagePath = result.ImagePath;
            Message = "采集完成，已返回游戏，保存后生效。";
        });
    }

    /// <summary>
    /// 测试切换：在本实例取得游戏租约，按已保存的登录资料切换到所选账号并核验 UID。网页版云原神实例与没有 UID 的账号不可用。
    /// </summary>
    /// <remarks>
    /// 切换期间同样取得目标账号的占用，账号正在别处运行时不切换。
    /// </remarks>
    [RelayCommand(CanExecute = nameof(CanTestSwitch))]
    private async Task TestSwitchAsync()
    {
        if (SelectedAccount is not { Saved: { Place: not GamePlace.Cloud, Uid.Length: > 0 } saved } account)
            return;
        // 1. 切换按已保存的资料进行，草稿有修改时先保存，避免测试的不是界面上看到的资料
        if (account.IsDirty)
        {
            Message = "这个账号有未保存的修改，请先保存，再测试切换。";
            return;
        }
        // 2. 切换会登出游戏中现在的账号，先确认
        if (await ThemedMessageBox.ShowAsync(string.Format(I18nService.Instance.Translate("将在本机的游戏中切换到账号“{0}”（UID {1}）并核验 UID，当前登录的账号会被登出。如果另一处正登录着“{2}”，那里会被挤下线。\n\n确定继续吗？"), saved.Name, saved.Uid, saved.Name),
                I18nService.Instance.Translate("测试切换"), MessageBoxButton.YesNo, ThemedMessageBox.MessageBoxIcon.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        // 3. 取得目标账号的占用：账号正在别处运行时不切换，避免两处同时使用同一账号
        IDisposable? occupancy;
        PuloniaLockOwner? occupant;
        try { occupancy = _accounts.TryAcquireAccountOccupancy(saved.Id, null, out occupant); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PuloniaTaskValidationException)
        {
            Message = $"无法取得账号“{saved.Name}”的占用，未切换：{ex.Message}";
            return;
        }
        if (occupancy is null)
        {
            Message = $"账号“{saved.Name}”正在{(occupant is null ? "另一处" : PuloniaAccountService.DescribeOccupant(occupant))}运行，未切换。";
            return;
        }
        using var heldOccupancy = occupancy;
        // 4. 切换并核验
        await RunGameOperationAsync($"正在切换到“{saved.Name}”…", "测试切换失败：", async (lease, ct) =>
        {
            var uid = await _switcher.PrepareAsync(lease.Runtime, saved, ct);
            Message = $"已切换到“{saved.Name}”，UID {uid} 核验通过。";
        });
    }

    /// <summary>取消进行中的游戏操作。</summary>
    [RelayCommand(CanExecute = nameof(IsGameOperationRunning))]
    private void CancelOperation() => _operation?.Cancel();

    /// <summary>
    /// 取得本实例的游戏任务租约后执行操作；期间不能编辑、可以取消，失败时在窗口底部说明原因。
    /// </summary>
    /// <param name="progress">进行中的说明</param>
    /// <param name="failurePrefix">失败说明的前缀</param>
    /// <param name="operation">持有租约时执行的操作</param>
    private async Task RunGameOperationAsync(string progress, string failurePrefix,
        Func<PuloniaGameTaskLease, CancellationToken, Task> operation)
    {
        if (IsBusy)
            return;
        using var cancellation = new CancellationTokenSource();
        _operation = cancellation;
        IsBusy = true;
        IsGameOperationRunning = true;
        Message = progress;
        try
        {
            using var lease = await _coordinator.AcquireAsync(cancellation.Token);
            await operation(lease, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Message = "操作已取消。";
        }
        catch (Exception ex)
        {
            Message = failurePrefix + ex.Message;
        }
        finally
        {
            _operation = null;
            IsGameOperationRunning = false;
            IsBusy = false;
        }
    }

    /// <summary>通知游戏操作命令重新计算可执行状态。</summary>
    private void NotifyGameCommands()
    {
        ReadUidCommand.NotifyCanExecuteChanged();
        ImportImageCommand.NotifyCanExecuteChanged();
        CaptureImageCommand.NotifyCanExecuteChanged();
        TestSwitchCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(TestSwitchHint));
    }
}
