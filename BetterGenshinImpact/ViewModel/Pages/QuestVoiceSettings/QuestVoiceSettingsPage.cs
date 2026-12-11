namespace BetterGenshinImpact.ViewModel.Pages.QuestVoiceSettings;

/// <summary>设置窗口左侧导航的页面，顺序与导航列表一致。</summary>
public enum QuestVoiceSettingsPage
{
    /// <summary>常规：配音语言、旅行者、默认引擎和配置检查。</summary>
    General,
    /// <summary>语音引擎：4 个引擎的连接和默认声音。</summary>
    Engines,
    /// <summary>声线：可分配给角色的声音。</summary>
    Voices,
    /// <summary>角色：旅行者、旁白、其他角色和具体角色的声线分配。</summary>
    Roles,
    /// <summary>剧情：当前剧情选择、剧情原文和预合成。</summary>
    Story,
    /// <summary>高级：识别间隔、超时、缓存和角色目录文件。</summary>
    Advanced
}
