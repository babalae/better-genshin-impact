using CommunityToolkit.Mvvm.ComponentModel;
using System.Collections.Generic;

namespace BetterGenshinImpact.Core.Config;

/// <summary>自动配音设置，由 AllConfig 统一持久化；更改在下次启动配音时生效（关闭设置窗口时按新设置重新启动）。</summary>
public partial class QuestVoiceConfig : ObservableObject
{
    /// <summary>实时触发页的开关：打开后随截图器启动，独立任务运行期间暂停。</summary>
    [ObservableProperty] private bool _enabled;

    #region 引擎

    /// <summary>默认引擎：没有分配声线的角色使用它的默认声音；已分配声线的角色按声线自己的引擎朗读。</summary>
    [ObservableProperty] private string _providerId = "gpt-sovits";
    /// <summary>4 个引擎各自的连接和默认声音，键为引擎标识；GPT-SoVITS 与其他引擎使用同一结构。</summary>
    [ObservableProperty] private Dictionary<string, QuestVoiceEngineConfig> _engines = QuestVoiceEngineConfig.Defaults();
    /// <summary>GPT-SoVITS 实验性按句流式合成；默认关闭，下次启动配音生效。</summary>
    [ObservableProperty] private bool _streamingEnabled;
    /// <summary>连接超时，秒。</summary>
    [ObservableProperty] private int _connectTimeoutSeconds = 10;
    /// <summary>探测/切权请求超时，秒。</summary>
    [ObservableProperty] private int _requestTimeoutSeconds = 30;
    /// <summary>合成/排空等待上限，秒；超时不意味着 GPT 后端已空闲。</summary>
    [ObservableProperty] private int _synthesisTimeoutSeconds = 180;

    #endregion

    #region 角色与剧情

    /// <summary>角色、旅行者、旁白和声线目录文件路径，始终启用。</summary>
    [ObservableProperty] private string _routingCatalogPath = "User/QuestVoice/routing.json";
    /// <summary>配音语言：jpn 日语或 chs 中文。日语需要选定剧情，按剧情原文朗读。</summary>
    [ObservableProperty] private string _speechLanguage = "jpn";
    /// <summary>当前剧情（一个系列或单章）的章节 ID；为空表示不使用剧情原文，直接朗读识别到的文字。</summary>
    [ObservableProperty] private string[] _selectedChapterIds = [];
    /// <summary>旅行者自定义称呼，用于原文模板变量替换和识别旅行者台词。</summary>
    [ObservableProperty] private string _travelerNickname = "";
    /// <summary>选择荧时使用女性旅行者原文。</summary>
    [ObservableProperty] private bool _femaleTraveler;

    #endregion

    /// <summary>只在宿主已有截图中按此间隔取样，不创建捕获器。</summary>
    [ObservableProperty] private int _sampleIntervalMilliseconds = 150;

    /// <summary>旧配置或手动编辑可能缺少某些引擎条目，加载时补齐缺省值，读取方不再改写配置。</summary>
    partial void OnEnginesChanged(Dictionary<string, QuestVoiceEngineConfig> value)
    {
        if (value is null)
        {
            Engines = QuestVoiceEngineConfig.Defaults();
            return;
        }
        foreach (var (id, defaults) in QuestVoiceEngineConfig.Defaults())
        {
            if (!value.TryGetValue(id, out var current) || current is null) value[id] = defaults;
        }
    }
}
