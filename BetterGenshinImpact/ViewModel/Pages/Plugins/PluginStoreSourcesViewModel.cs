using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Plugins.Store;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using static BetterGenshinImpact.ViewModel.Pages.Plugins.PluginText;

namespace BetterGenshinImpact.ViewModel.Pages.Plugins;

/// <summary>
/// 商店源管理对话框：列出内置源和自定义源，添加（先校验索引）、删除自定义源。见 Docs/design/plugin-store.md 第 2.4 节。
/// </summary>
public sealed partial class PluginStoreSourcesViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// 插件商店。
    /// </summary>
    private readonly PluginStoreService _store;

    /// <summary>
    /// 是否有进行中的下载；期间不能删除当前源。
    /// </summary>
    private readonly Func<bool> _isBusy;

    /// <summary>
    /// 新源的名称。
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private string _newName = string.Empty;

    /// <summary>
    /// 新源的索引地址。
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private string _newUrl = string.Empty;

    /// <summary>
    /// 添加失败的原因。
    /// </summary>
    [ObservableProperty]
    private string? _errorText;

    /// <summary>
    /// 是否正在校验新源。
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private bool _isAdding;

    /// <summary>
    /// 创建商店源管理。
    /// </summary>
    /// <param name="store">插件商店。</param>
    /// <param name="isBusy">是否有进行中的下载。</param>
    internal PluginStoreSourcesViewModel(PluginStoreService store, Func<bool> isBusy)
    {
        _store = store;
        _isBusy = isBusy;
        _store.Sources.CollectionChanged += OnSourcesChanged;
        RebuildRows();
    }

    /// <summary>
    /// 源列表。
    /// </summary>
    public ObservableCollection<PluginStoreSourceRow> Rows { get; } = [];

    /// <summary>
    /// 停止跟踪源列表。对话框关闭时调用。
    /// </summary>
    public void Dispose() => _store.Sources.CollectionChanged -= OnSourcesChanged;

    /// <summary>
    /// 校验并添加新源，成功后清空输入并切换过去。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task AddAsync()
    {
        IsAdding = true;
        ErrorText = null;
        try
        {
            var source = await _store.AddCustomSourceAsync(NewName, NewUrl);
            NewName = string.Empty;
            NewUrl = string.Empty;
            if (!_isBusy())
            {
                _store.SelectSource(source);
            }

            RebuildRows();
        }
        catch (PluginStoreException e)
        {
            ErrorText = e.Message;
        }
        catch (OperationCanceledException)
        {
            ErrorText = T("连接超时，请检查地址和网络。");
        }
        finally
        {
            IsAdding = false;
        }
    }

    /// <summary>
    /// 删除自定义源。
    /// </summary>
    [RelayCommand]
    private void Remove(PluginStoreSourceRow? row)
    {
        if (row is null || row.Source.IsBuiltin || (row.IsCurrent && _isBusy()))
        {
            return;
        }

        _store.RemoveCustomSource(row.Source);
        RebuildRows();
    }

    /// <summary>
    /// 是否可以添加：已填写地址且没有正在校验。
    /// </summary>
    private bool CanAdd() => !IsAdding && !string.IsNullOrWhiteSpace(NewUrl);

    /// <summary>
    /// 源列表变化时重建。
    /// </summary>
    private void OnSourcesChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildRows();

    /// <summary>
    /// 按商店的源列表重建行。
    /// </summary>
    private void RebuildRows()
    {
        Rows.Clear();
        foreach (var source in _store.Sources)
        {
            Rows.Add(new PluginStoreSourceRow(source, source == _store.CurrentSource));
        }
    }
}

/// <summary>
/// 商店源管理中的一行。
/// </summary>
/// <param name="Source">商店源。</param>
/// <param name="IsCurrent">是否为当前使用的源。</param>
public sealed record PluginStoreSourceRow(PluginStoreSource Source, bool IsCurrent)
{
    /// <summary>
    /// 显示名称。
    /// </summary>
    public string Name => Source.Name;

    /// <summary>
    /// 索引地址。
    /// </summary>
    public string Url => Source.IndexUrl.AbsoluteUri;

    /// <summary>
    /// 类别文字：内置或自定义。
    /// </summary>
    public string KindText => Source.IsBuiltin ? T("内置") : T("自定义");

    /// <summary>
    /// 是否可以删除：只有自定义源可以。
    /// </summary>
    public bool CanRemove => !Source.IsBuiltin;
}
