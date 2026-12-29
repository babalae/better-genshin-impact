using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.AccountRecords;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.Controls;

/// <summary>
/// 库存导入窗口：选择 JSON 文件、确认字典补充，再局部合并到打开窗口时所选的账号。
/// 文件中的 UID 与该账号不同时不导入，避免把其他账号的库存记到这里。
/// </summary>
public partial class AccountRecordsImportViewModel : ObservableObject
{
    /// <summary>无异常导入完成后请求关闭窗口。</summary>
    public event Action? CloseRequested;
    /// <summary>本次导入接受的条目数。</summary>
    [ObservableProperty] private int _acceptedCount;
    /// <summary>本次导入异常条目数。</summary>
    [ObservableProperty] private int _rejectedCount;
    /// <summary>被忽略的重复输入数量。</summary>
    [ObservableProperty] private int _duplicateCount;
    /// <summary>重复项中已有的未处理异常。</summary>
    [ObservableProperty] private int _duplicateErrorCount;
    /// <summary>无异常关闭后提供给主页面的摘要。</summary>
    public string? CompletionSummary { get; private set; }
    /// <summary>仅在导入结果含异常时展示处理提示。</summary>
    [ObservableProperty] private bool _hasImportErrors;
    /// <summary>库存持久化入口。</summary>
    private readonly InventoryStore _store;
    /// <summary>导入目标账号，打开窗口时固定。</summary>
    private readonly PuloniaGenshinAccountProfile _account;
    /// <summary>预览通过的文件快照，避免导入时文件已被替换。</summary>
    private JObject? _package;
    /// <summary>文件内补充字典的预览行。</summary>
    public ObservableCollection<string> Definitions { get; } = [];
    /// <summary>目标账号说明，例如“导入到账号“小号”（UID 100000001）”。</summary>
    public string TargetText => $"导入到账号“{_account.Name}”（{(_account.Uid is { } uid ? "UID " + uid : "未填写 UID")}）";
    /// <summary>当前文件摘要。</summary>
    [ObservableProperty] private string _summary = "请选择库存 JSON 文件，内容为一个账号的当前库存总数。";
    /// <summary>导入反馈或读取错误。</summary>
    [ObservableProperty] private string _message = "";
    /// <summary>是否允许用文件中的分类补充本地字典空缺。</summary>
    [ObservableProperty] private bool _includeDefinitions;
    /// <summary>导入过程中锁定界面，避免目标账号和文件发生变化。</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanInteract))] private bool _isBusy;
    /// <summary>文件已读取，允许用户确认导入。</summary>
    [ObservableProperty] private bool _hasPackage;
    /// <summary>操作进行期间禁用输入。</summary>
    public bool CanInteract => !IsBusy;
    /// <summary>是否进入过写入阶段；导入按批次保存，部分失败时也需要刷新已保存的内容。</summary>
    public bool HasWritten { get; private set; }

    /// <summary>由库存页签提供库存服务和目标账号。</summary>
    /// <param name="store">库存服务</param>
    /// <param name="account">导入目标，已保存的账号</param>
    public AccountRecordsImportViewModel(InventoryStore store, PuloniaGenshinAccountProfile account)
    {
        _store = store;
        _account = account;
    }

    /// <summary>读取并预览，失败时清除旧包以避免误导入。</summary>
    [RelayCommand]
    private async Task ChooseFile()
    {
        var dialog = new OpenFileDialog { Filter = "库存 JSON|*.json", Title = I18nService.Instance.Translate("选择库存文件"), CheckFileExists = true };
        if (dialog.ShowDialog() != true) return;
        await LoadFileAsync(dialog.FileName);
    }

    /// <summary>读取文件并核对 UID；属于其他账号时说明原因，不允许导入。</summary>
    /// <param name="path">库存 JSON 文件路径</param>
    internal async Task LoadFileAsync(string path)
    {
        IsBusy = true;
        _package = null;
        HasPackage = false;
        IncludeDefinitions = false;
        Definitions.Clear();
        Message = "";
        HasImportErrors = false;
        CompletionSummary = null;
        try
        {
            var package = await InventoryStore.ReadExchangeAsync(path);
            var account = ((JObject)package["accounts"]!).Properties().Single();
            var count = ((JObject)account.Value["inventory"]!).Count;
            foreach (var item in ((JObject)package["itemDefinitions"]!).Properties())
                Definitions.Add($"{item.Name}：{item.Value["category"]}");
            Summary = $"{Path.GetFileName(path)}\n文件 UID：{account.Name} · 库存 {count} 项 · 字典补充 {Definitions.Count} 项";
            if (package["note"]?.Type == JTokenType.String) Summary += "\n" + (string?)package["note"];
            if (_account.Uid is { } uid && uid != account.Name)
            {
                Message = $"文件属于 UID {account.Name}，当前账号是 UID {uid}，不能导入。请在“管理账号”窗口选中对应的账号后再导入。";
                return;
            }
            _package = package;
            HasPackage = true;
        }
        catch (Exception ex) { Summary = "文件未载入。"; Message = AccountRecordsErrorMessages.Describe(ex); }
        finally { IsBusy = false; }
    }

    /// <summary>用户确认后导入，保留错误供库存红灯处理。</summary>
    [RelayCommand]
    private async Task Import()
    {
        if (_package == null || IsBusy) return;
        var closeAfterImport = false;
        HasImportErrors = false;
        CompletionSummary = null;
        Message = "";
        IsBusy = true;
        try
        {
            HasWritten = true;
            var result = await AccountRecordsInteractionGate.Instance.ExecuteManualAsync(() => _store.ImportInventoryAsync(_package, _account.Id, IncludeDefinitions));
            AcceptedCount = result.Accepted.Count;
            RejectedCount = result.Rejected.Count;
            DuplicateCount = result.DuplicateCount;
            DuplicateErrorCount = result.DuplicateErrorCount;
            HasImportErrors = RejectedCount > 0 || DuplicateErrorCount > 0;
            CompletionSummary = $"接受 {AcceptedCount} 项，忽略重复 {DuplicateCount} 项（已有异常 {DuplicateErrorCount} 项），新增异常 {RejectedCount} 项，分类提醒 {result.Warnings.Count} 项。";
            if (result.Warnings.Count > 0)
                Message = $"分类提醒 {result.Warnings.Count} 项：已保留本地分类，数量独立处理。关闭窗口后可在库存中查看橘灯详情。\n{CompletionSummary}";
            closeAfterImport = !HasImportErrors && result.Warnings.Count == 0;
            HasPackage = false;
            _package = null;
        }
        catch (Exception ex) { Message = $"导入未完成：{AccountRecordsErrorMessages.Describe(ex)}\n已经成功保存的批次会保留。"; }
        finally { IsBusy = false; }
        if (closeAfterImport) CloseRequested?.Invoke();
    }
}
