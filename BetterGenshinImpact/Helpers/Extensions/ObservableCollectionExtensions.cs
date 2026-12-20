using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace BetterGenshinImpact.Helpers.Extensions;

/// <summary>界面列表所用集合的扩展。</summary>
public static class ObservableCollectionExtensions
{
    /// <summary>
    /// 把集合的内容换成另一组：逐项替换，再增删末尾。
    /// 列表控件会沿用已经建立的行，只更新绑定；清空后重新添加或更换整个集合时，每一行的控件都要重新建立，明显更慢。
    /// </summary>
    /// <param name="collection">界面正在显示的集合。</param>
    /// <param name="items">新的内容。</param>
    public static void ReplaceWith<T>(this ObservableCollection<T> collection, IReadOnlyList<T> items)
    {
        // 1. 共有的位置逐项替换
        for (var i = 0; i < collection.Count && i < items.Count; i++) collection[i] = items[i];
        // 2. 从末尾移除多出的，或者补上不足的
        while (collection.Count > items.Count) collection.RemoveAt(collection.Count - 1);
        for (var i = collection.Count; i < items.Count; i++) collection.Add(items[i]);
    }
}
