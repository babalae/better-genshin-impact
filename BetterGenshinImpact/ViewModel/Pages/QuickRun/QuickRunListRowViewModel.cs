using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>列表中的一组卡片。</summary>
/// <param name="Title">组名；没有时不显示标题。</param>
/// <param name="Cards">卡片；空的组不显示。</param>
public sealed record QuickRunSection(string Title, IReadOnlyList<QuickRunCardViewModel> Cards)
{
    /// <summary>组名后面的内容，例如角色选择的武器名称；没有时为空。</summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary>标题旁的修改按钮选择什么；没有按钮时为 null。</summary>
    public QuickRunChoiceKind? Choice { get; init; }

    /// <summary>相同的连续几组放得下时并排在同一行；为 null 时单独占行。</summary>
    public string? RowKey { get; init; }

    /// <summary>并排时至少占几列，用来让上下两行的后一组对齐。</summary>
    public int MinColumns { get; init; }

    /// <summary>并排时占用的列数。</summary>
    public int Columns => Math.Max(MinColumns, Cards.Count);
}

/// <summary>一行中的一个位置。</summary>
/// <param name="Content">卡片或组标题。</param>
/// <param name="Column">从第几列开始。</param>
/// <param name="ColumnSpan">占几列。</param>
public sealed record QuickRunSlot(object Content, int Column, int ColumnSpan = 1);

/// <summary>
/// 列表中的一行：一行组标题、一行卡片，或者一个占满整行的条目，三者只有一个有值。
/// 按行虚拟化，几百张卡片时也只建立看得见的几行。
/// </summary>
public sealed class QuickRunListRowViewModel
{
    /// <summary>一共分成几列，决定卡片宽度。</summary>
    public int Columns { get; private init; } = 1;

    /// <summary>组标题，内容为 <see cref="QuickRunSection"/>；不是标题行时为 null。</summary>
    public IReadOnlyList<QuickRunSlot>? Titles { get; private init; }

    /// <summary>卡片；不是卡片行时为 null。</summary>
    public IReadOnlyList<QuickRunSlot>? Cards { get; private init; }

    /// <summary>占满整行的条目；不是条目行时为 null。</summary>
    public QuickRunItemCardViewModel? Item { get; private init; }

    /// <summary>找出离指定列最近的卡片，用于方向键上下移动。</summary>
    /// <param name="column">列。</param>
    /// <returns>卡片；标题行为 null。</returns>
    public QuickRunCardViewModel? FindNearest(int column)
        => Item ?? (QuickRunCardViewModel?)Cards?.MinBy(slot => Math.Abs(slot.Column - column))?.Content;

    /// <summary>卡片在这一行的第几列。</summary>
    /// <param name="card">卡片。</param>
    /// <returns>列；不在这一行时为 null。</returns>
    public int? FindColumn(QuickRunCardViewModel? card)
        => card is null ? null : ReferenceEquals(Item, card) ? 0 : Cards?.FirstOrDefault(slot => ReferenceEquals(slot.Content, card))?.Column;

    /// <summary>把各组排成行。</summary>
    /// <param name="sections">各组卡片。</param>
    /// <param name="columns">一行最多几列。</param>
    /// <returns>从上到下的行。</returns>
    public static IReadOnlyList<QuickRunListRowViewModel> Create(IEnumerable<QuickRunSection> sections, int columns)
    {
        var rows = new List<QuickRunListRowViewModel>();
        var pending = new Queue<QuickRunSection>(sections.Where(section => section.Cards.Count > 0));
        while (pending.TryDequeue(out var section))
        {
            // 1. 后面几组能放进同一行时并排
            var line = new List<QuickRunSection> { section };
            while (section.RowKey is not null && pending.TryPeek(out var next) && next.RowKey == section.RowKey
                   && line.Sum(item => item.Columns) + next.Columns <= columns) line.Add(pending.Dequeue());

            // 2. 标题：各自从本组第一张卡片的位置开始，最后一个占满剩余宽度
            var starts = line.Select((_, i) => line.Take(i).Sum(item => item.Columns)).ToArray();
            if (line.Any(item => item.Title.Length > 0))
                rows.Add(new QuickRunListRowViewModel
                {
                    Columns = columns,
                    Titles = line.Select((item, i) => new QuickRunSlot(item, starts[i], (i + 1 < line.Count ? starts[i + 1] : columns) - starts[i])).ToArray()
                });

            // 3. 卡片：并排的几组只有一行，单独的一组可以换行；名称较长的条目各占一行
            if (section.Cards[0] is QuickRunItemCardViewModel { IsRow: true })
                rows.AddRange(section.Cards.OfType<QuickRunItemCardViewModel>().Select(item => new QuickRunListRowViewModel { Item = item }));
            else if (line.Count > 1)
                rows.Add(new QuickRunListRowViewModel
                {
                    Columns = columns, Cards = line.SelectMany((item, i) => item.Cards.Select((card, n) => new QuickRunSlot(card, starts[i] + n))).ToArray()
                });
            else
                rows.AddRange(section.Cards.Chunk(columns).Select(chunk => new QuickRunListRowViewModel
                {
                    Columns = columns, Cards = chunk.Select((card, n) => new QuickRunSlot(card, n)).ToArray()
                }));
        }

        return rows;
    }
}
