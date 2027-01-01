using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace BetterGenshinImpact.Service.SettingSearch;

/// <summary>
/// 设置项的匹配与排序。同时匹配中文原文和当前界面语言的译文；界面语言变化后需要重新创建。
/// </summary>
public sealed class SettingSearchMatcher
{
    /// <summary>名称完全相同、开头相同、包含时的分数。</summary>
    private const int TitleEqualScore = 100, TitleStartScore = 80, TitleContainScore = 60;

    /// <summary>常用说法完全相同、包含时的分数。</summary>
    private const int KeywordEqualScore = 70, KeywordContainScore = 45;

    /// <summary>所在页面或卡片名称、说明文字匹配时的分数。</summary>
    private const int LocationScore = 25, DescriptionScore = 15;

    /// <summary>页面和整张卡片比卡片里的细项更可能是用户要找的东西。</summary>
    private const int WholeCardBonus = 25;

    /// <summary>面向开发者的设置排在后面。</summary>
    private const int DeveloperPenalty = 30;

    /// <summary>按条目原有顺序排列的匹配文本。</summary>
    private readonly SearchDocument[] _documents;

    /// <summary>预先整理全部条目的匹配文本。</summary>
    /// <param name="entries">全部条目</param>
    /// <param name="translate">把中文原文译为当前界面语言</param>
    public SettingSearchMatcher(IEnumerable<SettingSearchEntry> entries, Func<string, string> translate)
    {
        _documents = entries.Select(entry => SearchDocument.Create(entry, translate)).ToArray();
    }

    /// <summary>
    /// 搜索。空格分隔的多个词需要同时匹配；没有结果时，把输入拆成相邻两字再匹配，至少一半命中。
    /// </summary>
    /// <param name="query">用户输入</param>
    /// <param name="maxCount">最多返回多少条</param>
    public IReadOnlyList<SettingSearchMatch> Search(string query, int maxCount)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Normalize).Where(term => term.Length > 0).ToArray();
        if (terms.Length == 0) return [];

        // 1. 每个词都要匹配
        var results = Rank(terms, 1);
        // 2. 放宽：“剧情跳过”也能找到“快速跳过对话文本”
        if (results.Count == 0)
        {
            var text = string.Concat(terms);
            var pairs = Enumerable.Range(0, Math.Max(0, text.Length - 1)).Select(index => text.Substring(index, 2)).ToArray();
            if (pairs.Length > 0) results = Rank(pairs, 0.5);
        }

        return results.Take(maxCount).Select(document => document.Explain(terms)).ToArray();
    }

    /// <summary>计算分数并排序；同分时外层在前，再按界面上的先后。</summary>
    /// <param name="terms">已整理的词</param>
    /// <param name="requiredRatio">至少匹配多少比例的词</param>
    private List<SearchDocument> Rank(string[] terms, double requiredRatio)
    {
        var results = new List<(SearchDocument Document, double Score)>();
        foreach (var document in _documents)
        {
            var scores = terms.Select(document.Score).Where(score => score > 0).ToArray();
            if (scores.Length == 0 || scores.Length < terms.Length * requiredRatio) continue;
            // 只匹配到一部分时，整张卡片的加分也按比例减少
            var ratio = (double)scores.Length / terms.Length;
            results.Add((document, (scores.Sum() + document.Bonus) * ratio));
        }
        // OrderBy 是稳定排序，保留条目原有的先后
        return results.OrderByDescending(result => result.Score).ThenBy(result => result.Document.Entry.Path.Count)
            .Select(result => result.Document).ToList();
    }

    /// <summary>统一大小写和全半角，并去掉空白与标点。</summary>
    private static string Normalize(string text)
        => string.Concat(text.Normalize(NormalizationForm.FormKC).Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>一个条目整理后的匹配文本。</summary>
    private sealed record SearchDocument(SettingSearchEntry Entry, string[] Titles, string Location, string Description, string[] Keywords, int Bonus)
    {
        /// <summary>整理一个条目；界面语言为中文时原文与译文相同，只保留一份。</summary>
        public static SearchDocument Create(SettingSearchEntry entry, Func<string, string> translate)
        {
            string Both(string text)
            {
                var source = Normalize(text);
                var translated = Normalize(translate(text));
                // 换行不会出现在整理后的输入中，因此不会跨越两段文字匹配
                return translated == source ? source : source + "\n" + translated;
            }

            var location = entry.Path.Count == 0 ? [] : entry.Path.Take(entry.Path.Count - 1).Prepend(entry.PageTitle);
            var isWhole = entry.Kind is SettingSearchEntryKind.Page || entry is { Kind: SettingSearchEntryKind.Card, Path.Count: 1 };
            var isDeveloper = entry.Path.Any(name => name.Contains("开发者", StringComparison.Ordinal));
            return new SearchDocument(entry, Both(entry.Title).Split('\n'), string.Join('\n', location.Select(Both)), Both(entry.Description),
                entry.Keywords.Select(Normalize).ToArray(), (isWhole ? WholeCardBonus : 0) - (isDeveloper ? DeveloperPenalty : 0));
        }

        /// <summary>一个词的匹配分数，取最好的一种；不匹配时为 0。</summary>
        public int Score(string term)
        {
            if (Titles.Contains(term)) return TitleEqualScore;
            if (Titles.Any(title => title.StartsWith(term, StringComparison.Ordinal))) return TitleStartScore;
            if (Keywords.Contains(term)) return KeywordEqualScore;
            if (IsTitleMatch(term)) return TitleContainScore;
            if (Keywords.Any(keyword => keyword.Contains(term, StringComparison.Ordinal))) return KeywordContainScore;
            if (Location.Contains(term, StringComparison.Ordinal)) return LocationScore;
            return Description.Contains(term, StringComparison.Ordinal) ? DescriptionScore : 0;
        }

        /// <summary>说明为什么匹配：名称里看不出来时，给出对应的常用说法或说明文字。</summary>
        public SettingSearchMatch Explain(string[] terms)
        {
            var hidden = terms.Where(term => !IsTitleMatch(term)).ToArray();
            var keywordIndex = Array.FindIndex(Keywords, keyword => hidden.Any(term => keyword.Contains(term, StringComparison.Ordinal)));
            return new SettingSearchMatch(Entry, keywordIndex >= 0 ? Entry.Keywords[keywordIndex] : null,
                keywordIndex < 0 && hidden.Any(term => !Location.Contains(term, StringComparison.Ordinal) && Description.Contains(term, StringComparison.Ordinal)));
        }

        /// <summary>名称是否包含这个词。</summary>
        private bool IsTitleMatch(string term) => Titles.Any(title => title.Contains(term, StringComparison.Ordinal));
    }
}
