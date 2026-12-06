using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace BetterGenshinImpact.Core.Mask;

/// <summary>
/// 遮罩文字面板的简单标记解析：&lt;b&gt;…&lt;/b&gt; 转为强调区间，其余标签剔除
/// </summary>
public static partial class MaskWindowTextMarkup
{
    /// <summary>
    /// 匹配 HTML 标签。LLM 生成的标签写法不统一，如 &lt;b&gt;、&lt;B&gt;、&lt; /b&gt;、&lt;/br&gt;
    /// </summary>
    [GeneratedRegex(@"<\s*(/?)\s*([a-zA-Z]+)\s*>")]
    private static partial Regex HtmlTagRegex();

    /// <summary>
    /// 解析标记文本，返回剔除标签后的纯文本以及强调区间
    /// </summary>
    public static (string Text, List<MaskWindowDrawingTextRange> Highlights) Parse(string? markup)
    {
        var source = markup?.Trim() ?? string.Empty;
        var sb = new StringBuilder(source.Length);
        var highlights = new List<MaskWindowDrawingTextRange>();
        var boldStart = -1;
        var lastIndex = 0;

        foreach (Match tag in HtmlTagRegex().Matches(source))
        {
            // 追加标签前的正文
            sb.Append(source, lastIndex, tag.Index - lastIndex);
            lastIndex = tag.Index + tag.Length;

            if (!tag.Groups[2].Value.Equals("b", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var isClosing = tag.Groups[1].Length > 0;
            if (!isClosing)
            {
                boldStart = sb.Length;
            }
            else if (boldStart >= 0)
            {
                highlights.Add(new MaskWindowDrawingTextRange(boldStart, sb.Length - boldStart));
                boldStart = -1;
            }
        }

        sb.Append(source, lastIndex, source.Length - lastIndex);

        // 未闭合的 <b> 视为强调到结尾
        if (boldStart >= 0)
        {
            highlights.Add(new MaskWindowDrawingTextRange(boldStart, sb.Length - boldStart));
        }

        return (sb.ToString(), highlights);
    }
}
