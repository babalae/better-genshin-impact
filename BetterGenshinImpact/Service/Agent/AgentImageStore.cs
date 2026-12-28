using BetterGenshinImpact.Service.ExternalAccess.Core;
using System;
using System.Collections.Generic;
using System.Threading;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>
/// 助手截取的画面，只保存在内存中，不写入对话文件。对话记录里只有说明文字，发给模型和显示到界面时再按文字找到图片。
/// </summary>
public sealed class AgentImageStore
{
    /// <summary>最多保留的数量，超出时去掉最早的。</summary>
    private const int MaxCount = 10;

    /// <summary>说明文字和图片，最早的在前。</summary>
    private readonly List<(string Text, ExternalImage Image)> _images = [];

    /// <summary>已经保存过的数量，用来编号。</summary>
    private int _count;

    /// <summary>工具在后台线程添加图片，界面线程读取。</summary>
    private readonly Lock _lock = new();

    /// <summary>保存一张图片。</summary>
    /// <param name="image">图片。</param>
    /// <returns>作为工具结果写进对话记录的说明。编号区分同时截取的画面，时间区分重新打开软件前后的画面。</returns>
    public string Add(ExternalImage image)
    {
        lock (_lock)
        {
            var text = $"画面 {++_count}，截取于 {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}，图片附在后面。{image.Description}看不到图片说明它已不再保留，需要时重新截取。";
            _images.Add((text, image));
            if (_images.Count > MaxCount)
            {
                _images.RemoveAt(0);
            }

            return text;
        }
    }

    /// <summary>按说明文字查找图片；不是图片的说明，或图片已不再保留时为 null。</summary>
    /// <param name="text">工具结果的文字。</param>
    public ExternalImage? Find(string? text)
    {
        lock (_lock)
        {
            return _images.FindLast(item => item.Text == text).Image;
        }
    }
}
