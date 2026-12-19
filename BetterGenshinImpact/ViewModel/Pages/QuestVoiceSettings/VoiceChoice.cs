namespace BetterGenshinImpact.ViewModel.Pages.QuestVoiceSettings;

/// <summary>声线下拉的一项：稳定引用和友好名称；诊断提示只影响显示，不修改持久化身份。</summary>
public sealed record VoiceChoice(string Id, string DisplayName);
