using System.Collections.ObjectModel;
using System.Collections.Specialized;
using BetterGenshinImpact.Helpers.Extensions;

namespace BetterGenshinImpact.UnitTest.HelperTests;

/// <summary>集合原位更新的测试。</summary>
public sealed class ObservableCollectionExtensionsTests
{
    /// <summary>变多、变少、变空都得到新的内容，并且不触发整体重置。</summary>
    [Theory]
    [InlineData("abc", "xyz")]
    [InlineData("abc", "x")]
    [InlineData("a", "xyz")]
    [InlineData("", "xy")]
    [InlineData("abc", "")]
    public void ReplaceWith_UpdatesInPlace(string before, string after)
    {
        var collection = new ObservableCollection<char>(before);
        collection.CollectionChanged += (_, e) => Assert.NotEqual(NotifyCollectionChangedAction.Reset, e.Action);
        collection.ReplaceWith(after.ToArray());
        Assert.Equal(after.ToArray(), collection.ToArray());
    }
}
