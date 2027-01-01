using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.Agent;
using BetterGenshinImpact.Service.Agent.Model;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Service.Llm;
using BetterGenshinImpact.View.Controls.Markdown;
using BetterGenshinImpact.View.Pages;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel.Controls.Llm;
using BetterGenshinImpact.ViewModel.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace BetterGenshinImpact.ViewModel.Pages.Agent;

/// <summary>可以选择的一种模式，在助手设置中切换。</summary>
/// <param name="mode">模式。</param>
/// <param name="name">名称。</param>
/// <param name="description">说明哪些操作会先问用户。</param>
public sealed partial class AgentModeOption(AgentPermissionMode mode, string name, string description) : ObservableObject
{
    /// <summary>模式。</summary>
    public AgentPermissionMode Mode { get; } = mode;

    /// <summary>名称。</summary>
    public string Name { get; } = name;

    /// <summary>说明哪些操作会先问用户。</summary>
    public string Description { get; } = description;

    /// <summary>是否为当前模式。</summary>
    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>AI 助手的对话区：消息、确认卡片和输入框。</summary>
public sealed partial class AgentChatViewModel : ObservableObject
{
    /// <summary>切换到完全放行前的说明。</summary>
    private static string UnrestrictedWarning => I18nService.Instance.Translate("之后所有操作都不再询问，包括正在等你确认的，以及删除计划、清理空间、关闭游戏和退出软件，执行后可能无法恢复。\n\n助手读到的日志、脚本说明和游戏画面中，可能有诱导它做其他事情的内容。\n\n只对当前对话有效，新开或重新打开对话后恢复为平时的模式。");

    /// <summary>粘贴的图片的最大边长；多数模型会自己缩小更大的图片，发送原图只会更慢。</summary>
    private const int MaxImageSize = 2000;

    /// <summary>对话服务，消息直接绑定它的当前对话。</summary>
    public AgentService Service { get; }

    /// <summary>选择模型；也从这里取得当前模型能否看图、调用工具。</summary>
    public LlmModelPickerViewModel Models { get; }

    /// <summary>等待回复时的一句话。</summary>
    public AgentWaitingHint Waiting { get; }

    /// <summary>输入框中的文字。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    [NotifyPropertyChangedFor(nameof(ShowsSend))]
    private string _input = string.Empty;

    /// <summary>随输入框中的文字一起发送的图片。</summary>
    public ObservableCollection<ExternalImage> Attachments { get; } = [];

    /// <summary>图片没能附上的原因；没有问题时为 null。</summary>
    [ObservableProperty]
    private string? _attachmentError;

    /// <summary>对话是否还没有内容；此时显示示例。</summary>
    [ObservableProperty]
    private bool _isEmpty = true;

    /// <summary>可以选择的模式。</summary>
    public IReadOnlyList<AgentModeOption> Modes { get; } =
    [
        new(AgentPermissionMode.Confirm, I18nService.Instance.Translate("逐项确认"), I18nService.Instance.Translate("看画面、操作键鼠、启动任务每个对话问一次，修改每次都问")),
        new(AgentPermissionMode.Auto, I18nService.Instance.Translate("自动"), I18nService.Instance.Translate("直接执行；删除、退出和不能撤销的修改先问你")),
        new(AgentPermissionMode.Unrestricted, I18nService.Instance.Translate("完全放行"), I18nService.Instance.Translate("全部直接执行，包括删除和退出；只对当前对话有效"))
    ];

    /// <summary>当前模式。</summary>
    public AgentModeOption CurrentMode => Modes.First(option => option.IsSelected);

    /// <summary>是否显示发送按钮；正在回复而且没有输入内容时，只需要停止按钮。</summary>
    public bool ShowsSend => !Service.IsBusy || CanSend();

    /// <summary>窗口当前的账号。</summary>
    private readonly IPuloniaAccountService _accounts;

    /// <summary>打开页面和设置。</summary>
    private readonly AgentNavigator _navigator;

    /// <summary>右侧的对话和当前页面。</summary>
    private readonly AgentSidePanel _panel;

    /// <summary>逐字显示正在生成的回复。</summary>
    private readonly AgentReplyTyping _typing = new();

    /// <summary>正在监听的对话内容。</summary>
    private INotifyCollectionChanged? _items;

    /// <summary>建立对话区。</summary>
    public AgentChatViewModel(AgentService service, AllConfig config, IPuloniaAccountService accounts, AgentNavigator navigator, AgentSidePanel panel, AgentWaitingHint waiting, LlmModelCatalog catalog)
    {
        Service = service;
        Waiting = waiting;
        _accounts = accounts;
        _navigator = navigator;
        _panel = panel;
        accounts.CurrentAccountChanged += (_, _) => UpdateElsewhere(Service.Conversation.Items);
        service.Performed += approval => _ = ShowChangeAsync(approval);
        Models = new LlmModelPickerViewModel(catalog, () => config.AgentConfig.SelectedModel, value => config.AgentConfig.SelectedModel = value);
        Attachments.CollectionChanged += (_, _) =>
        {
            SendCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(ShowsSend));
        };
        service.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AgentService.Conversation))
            {
                WatchConversation();
            }
            else if (args.PropertyName == nameof(AgentService.IsBusy))
            {
                OnPropertyChanged(nameof(ShowsSend));
            }
            else if (args.PropertyName == nameof(AgentService.Mode))
            {
                UpdateMode();
            }
        };
        WatchConversation();
        UpdateMode();
    }

    /// <summary>发送输入框中的内容；还没有模型时先打开模型管理，保留输入的内容。正在回复时也能发送，助手会停下来先处理新的话，所以要允许同时执行。</summary>
    [RelayCommand(CanExecute = nameof(CanSend), AllowConcurrentExecutions = true)]
    private Task SendAsync()
    {
        if (Models.Current is null)
        {
            LlmModelManagerWindow.Open();
            return Task.CompletedTask;
        }

        var text = Input;
        var images = Attachments.ToArray();
        Input = string.Empty;
        Attachments.Clear();
        AttachmentError = null;
        return Service.SendAsync(text, images);
    }

    /// <summary>有文字或图片时才能发送。</summary>
    private bool CanSend() => !string.IsNullOrWhiteSpace(Input) || Attachments.Count > 0;

    /// <summary>附上剪贴板中的图片。</summary>
    /// <param name="data">剪贴板内容。</param>
    [RelayCommand]
    private void PasteImages(IDataObject data)
    {
        if (Models.Current?.Model is not { SupportsImages: true })
        {
            AttachmentError = Models.Current?.Model.IsTesting == true
                ? I18nService.Instance.Translate("正在测试当前模型能不能看图，请稍后再粘贴。")
                : I18nService.Instance.Translate("当前模型不能看图。可以换一个模型，或在模型管理中重新测试。");
            return;
        }

        try
        {
            foreach (var image in DataObjectImages.ReadAsJpeg(data, MaxImageSize))
            {
                Attachments.Add(new ExternalImage(image, "image/jpeg"));
            }

            AttachmentError = null;
        }
        catch (Exception exception)
        {
            AttachmentError = string.Format(I18nService.Instance.Translate("读取图片失败：{0}"), exception.Message);
        }
    }

    /// <summary>附上窗口当前账号的游戏画面。</summary>
    [RelayCommand]
    private async Task AttachScreenAsync()
    {
        try
        {
            Attachments.Add(await Service.CaptureScreenAsync());
            AttachmentError = null;
        }
        catch (ExternalAccessException exception)
        {
            AttachmentError = exception.Code == ExternalErrorCodes.RuntimeNotRunning
                ? I18nService.Instance.Translate("游戏没有打开，没有画面可以附上。")
                : string.Format(I18nService.Instance.Translate("截取画面失败：{0}"), exception.Message);
        }
    }

    /// <summary>去掉一张还没有发送的图片。</summary>
    [RelayCommand]
    private void RemoveAttachment(ExternalImage image) => Attachments.Remove(image);

    /// <summary>停止当前回复。</summary>
    [RelayCommand]
    private void Stop() => Service.Stop();

    /// <summary>把示例填进输入框，不直接发送。</summary>
    [RelayCommand]
    private void UseExample(string text) => Input = text;

    /// <summary>允许一个操作。</summary>
    [RelayCommand]
    private Task AllowAsync(AgentApproval approval) => Service.DecideAsync(approval, true);

    /// <summary>不允许一个操作。</summary>
    [RelayCommand]
    private Task RejectAsync(AgentApproval approval) => Service.DecideAsync(approval, false);

    /// <summary>
    /// 切换模式；切换到完全放行前先说明后果。
    /// 切换后可能接着回复，等到回复结束命令才算完成，所以要允许同时执行，否则这段时间不能再次切换。
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SetModeAsync(AgentPermissionMode mode)
    {
        if (mode == AgentPermissionMode.Unrestricted && Service.Mode != mode)
        {
            var result = await ThemedMessageBox.WarningAsync(UnrestrictedWarning,
                I18nService.Instance.Translate("完全放行"), MessageBoxButton.OKCancel, MessageBoxResult.Cancel);
            if (result != MessageBoxResult.OK)
            {
                return;
            }
        }

        await Service.SetModeAsync(mode);
    }

    /// <summary>撤销一次修改。</summary>
    [RelayCommand]
    private Task UndoAsync(AgentApproval approval) => Service.UndoAsync(approval);

    /// <summary>放大查看一张图片，可以切换到对话中的其他图片。</summary>
    [RelayCommand]
    private void ShowImage(AgentImage image) => AgentImageWindow.Show(new AgentImageWindowViewModel(Service.Conversation.Images, image));

    /// <summary>停止卡片上的运行，不影响对话。</summary>
    [RelayCommand]
    private Task StopRunAsync(AgentRun run) => Service.StopRunAsync(run);

    /// <summary>让助手查明运行失败的原因。</summary>
    [RelayCommand]
    private Task AskReasonAsync(AgentRun run)
    {
        var account = run.AccountName is { } name ? string.Format(I18nService.Instance.Translate("（账号：{0}）"), name) : string.Empty;
        return Service.SendAsync(string.Format(I18nService.Instance.Translate("“{0}”{1}没有跑成功，帮我查明原因。运行 ID：{2}"), run.Title, account, run.RunId));
    }

    /// <summary>窗口切换到助手正在操作的账号；与游戏有关时同时打开启动页看画面。</summary>
    [RelayCommand]
    private void ShowAccount(AgentAccountItem item)
    {
        _accounts.SelectAccount(item.AccountId!);
        if (item is not AgentApproval { Category: AgentOperationCategory.Change })
        {
            _panel.OpenBeside(typeof(HomePage));
        }
    }

    /// <summary>在设置页上找到改过的设置。</summary>
    [RelayCommand]
    private async Task LocateAsync(AgentApprovalRow row)
    {
        if (row.Setting is { } path && await _navigator.FindSettingAsync(path) is { } entry)
        {
            await _navigator.OpenAsync(entry);
        }
    }

    /// <summary>改动的设置正好在旁边的页面上时，滚动到它并高亮；在别的页面时不跳转，避免打断用户看画面。</summary>
    private async Task ShowChangeAsync(AgentApproval approval)
    {
        if (_panel.CurrentPage is not { } page || approval.AccountId != _accounts.CurrentAccountId)
        {
            return;
        }

        foreach (var path in approval.Rows.Select(row => row.Setting).OfType<string>())
        {
            if (await _navigator.FindSettingAsync(path) is { } entry && entry.PageType == page)
            {
                await _navigator.OpenAsync(entry);
                return;
            }
        }
    }

    /// <summary>从中断的地方继续。</summary>
    [RelayCommand]
    private Task RetryAsync() => Service.RetryAsync();

    /// <summary>在浏览器中打开回复里的网页；链接由模型写出，其他类型的地址不打开。</summary>
    [RelayCommand]
    private void OpenLink(MarkdownLinkRequest request)
    {
        if (request.Target is { IsAbsoluteUri: true } target && (target.Scheme == Uri.UriSchemeHttp || target.Scheme == Uri.UriSchemeHttps))
        {
            Process.Start(new ProcessStartInfo(target.AbsoluteUri) { UseShellExecute = true });
        }
    }

    /// <summary>更新选中的模式。</summary>
    private void UpdateMode()
    {
        foreach (var option in Modes)
        {
            option.IsSelected = option.Mode == Service.Mode;
        }

        OnPropertyChanged(nameof(CurrentMode));
    }

    /// <summary>换成另一个对话时重新监听它的内容。</summary>
    private void WatchConversation()
    {
        if (_items is not null)
        {
            _items.CollectionChanged -= OnItemsChanged;
        }

        _typing.Finish();
        _items = Service.Conversation.Items;
        _items.CollectionChanged += OnItemsChanged;
        IsEmpty = Service.Conversation.Items.Count == 0;
        UpdateElsewhere(Service.Conversation.Items);
    }

    /// <summary>更新是否还没有内容，以及新内容是否属于别的账号；新的回复开始逐字显示。</summary>
    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (args.NewItems?.OfType<AgentReply>().LastOrDefault(reply => reply.IsStreaming) is { } reply)
        {
            _typing.Start(reply);
        }
        else
        {
            // 后面有了别的内容：上面的文字不再变长，否则会推着下面的按钮移动，容易点错
            _typing.Finish();
        }

        IsEmpty = Service.Conversation.Items.Count == 0;
        UpdateElsewhere(args.NewItems?.OfType<AgentChatItem>() ?? []);
    }

    /// <summary>标出不属于窗口当前账号的内容。</summary>
    private void UpdateElsewhere(IEnumerable<AgentChatItem> items)
    {
        foreach (var item in items.OfType<AgentAccountItem>())
        {
            item.IsElsewhere = item.AccountId is { } accountId && accountId != _accounts.CurrentAccountId;
        }
    }
}
