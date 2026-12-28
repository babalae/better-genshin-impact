using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using BetterGenshinImpact.Core.Script.Group;
using BetterGenshinImpact.Service.I18n;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages;

// 领取下一组、显示状态和编辑队列都在调度器页面的 UI 线程完成。
public sealed class ScriptGroupRunQueue
{
    private readonly Action<List<string>> _saveOrder;
    private readonly ObservableCollection<ScriptGroupQueueItem> _items;
    private int _nextIndex;

    public ReadOnlyObservableCollection<ScriptGroupQueueItem> Items { get; }
    public int CurrentIndex => _nextIndex - 1;

    public ScriptGroupRunQueue(IEnumerable<ScriptGroup> groups, int startIndex, Action<List<string>> saveOrder)
    {
        _items = new(groups.Select(group => new ScriptGroupQueueItem(group)));
        Items = new(_items);
        _saveOrder = saveOrder;
        _nextIndex = startIndex;
        foreach (var item in _items.Take(startIndex))
            item.State = ScriptGroupQueueState.BeforeStart;
    }

    public ScriptGroupQueueItem? TakeNext()
    {
        if (_nextIndex >= _items.Count) return null;
        var item = _items[_nextIndex++];
        item.State = ScriptGroupQueueState.Running;
        return item;
    }

    public void Append(ScriptGroup group)
    {
        var item = new ScriptGroupQueueItem(group);
        _saveOrder([.. _items.Select(entry => entry.Name), item.Name]);
        _items.Add(item);
    }

    public void Remove(ScriptGroupQueueItem item)
    {
        if (!item.IsPending || !_items.Contains(item)) return;
        _saveOrder(_items.Where(entry => entry != item).Select(entry => entry.Name).ToList());
        _items.Remove(item);
    }

    public void StartNextLap()
    {
        _nextIndex = 0;
        foreach (var item in _items)
            item.State = ScriptGroupQueueState.Pending;
    }
}

public enum ScriptGroupQueueState { Pending, Running, Finished, BeforeStart }

public partial class ScriptGroupQueueItem(ScriptGroup group) : ObservableObject
{
    public ScriptGroup Group { get; } = group;
    public string Name { get; } = group.Name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPending))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private ScriptGroupQueueState _state;

    public bool IsPending => State == ScriptGroupQueueState.Pending;
    public string StatusText => I18nService.Instance.Translate(State switch
    {
        ScriptGroupQueueState.Running => "执行中",
        ScriptGroupQueueState.Finished => "已执行",
        ScriptGroupQueueState.BeforeStart => "起点之前",
        _ => "待执行"
    });
}
