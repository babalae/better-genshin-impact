using BetterGenshinImpact.GameTask.QuestVoice.Domain;
using BetterGenshinImpact.GameTask.QuestVoice.Genshin;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using Serilog;

namespace BetterGenshinImpact.GameTask.QuestVoice.Features.Continuous;

/// <summary>从严格双语节点配对得到的可信目标台词，不包含 OCR 原文推测或机器翻译。</summary>
public sealed record QuestVoiceScriptMatch(string NodeKey, string TargetText, string Language, string Speaker);

/// <summary>
/// 原神在线剧本的只读映射：把识别到的中文对白对应到剧情节点，再取配音语言（日语或中文）的原文。
/// 只允许当前选定章节内、双语严格配对且文本唯一的长句。
/// 短句、重句、结构节点、角色冲突均不自动匹配，避免把相似的剧情台词当作同一个节点。
/// </summary>
public sealed class QuestVoiceScriptMapper
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private sealed record ScriptRow(string Key, string Speaker, string Chinese, string Target);
    private readonly Dictionary<string, ScriptRow[]> _byChinese;

    /// <summary>加载到的可信台词数量，供诊断与验证使用。</summary>
    public int SpeakableLines { get; }
    /// <summary>用作本轮实际合成的目标语言。</summary>
    public string TargetLanguage { get; }

    private QuestVoiceScriptMapper(IEnumerable<ScriptRow> rows, string language)
    {
        TargetLanguage = language;
        var accepted = rows.Where(row => !string.IsNullOrWhiteSpace(row.Target)).ToArray();
        SpeakableLines = accepted.Length;
        _byChinese = accepted.GroupBy(row => Normalize(row.Chinese), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
    }

    /// <summary>
    /// 中文 OCR 必须与唯一原文对应；观察到角色时还需角色名严格相同。
    /// 长句无角色信息时仅在整个章节全局唯一时接受；不提供语义近似猜测。
    /// </summary>
    public QuestVoiceScriptMatch? TryMatch(string chineseOcr, string? observedSpeaker)
    {
        var normalized = Normalize(chineseOcr);
        if (normalized.Length < 6 || !_byChinese.TryGetValue(normalized, out var candidates))
            return null;

        ScriptRow[] matches;
        if (!string.IsNullOrWhiteSpace(observedSpeaker))
        {
            var name = Normalize(observedSpeaker);
            matches = candidates.Where(row => Normalize(row.Speaker) == name).ToArray();
        }
        else if (normalized.Length >= 10)
        {
            matches = candidates;
        }
        else return null;

        if (matches.Length != 1) return null;
        var selected = matches[0];
        return new(selected.Key, selected.Target, TargetLanguage == "jpn" ? "ja" : "zh", selected.Speaker);
    }

    /// <summary>统一全角、空格和标点；不删除实义文字，不把短句送入高风险模糊检索。</summary>
    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var value = text.Normalize(NormalizationForm.FormKC);
        return string.Concat(value.Where(c => !char.IsWhiteSpace(c) && !char.IsPunctuation(c) && !char.IsSymbol(c)));
    }

    /// <summary>用已严格校验的单章 CHS/JP 配对建立当前会话的只读映射，便于离线验证。</summary>
    public static QuestVoiceScriptMapper FromMapping(DialogueLanguageMap mapping,
        string nickname, bool femaleTraveler, string language = "jpn") =>
        FromMappings([mapping], nickname, femaleTraveler, language);

    /// <summary>所选章节共用一份严格唯一映射，跨章节重复的台词不做猜测；language 为 jpn 或 chs。</summary>
    public static QuestVoiceScriptMapper FromMappings(IEnumerable<DialogueLanguageMap> mappings,
        string nickname, bool femaleTraveler, string language = "jpn")
    {
        var japanese = language != "chs";
        var context = new QuestTextContext(nickname,
            femaleTraveler ? TravelerGender.Female : TravelerGender.Male);
        string Render(QuestNode? node) => node?.Texts.FirstOrDefault()?.Template.Render(context)?.Trim() ?? "";
        var rows = mappings.SelectMany(mapping => mapping.Entries)
            .Where(row => row.Status == MappingStatus.Matched &&
                row.Chs is { Type: "SingleDialog" } && row.Jp is { Type: "SingleDialog" })
            .Select(row => new ScriptRow(row.Chs!.Key, row.Chs.Role, Render(row.Chs), japanese ? Render(row.Jp) : Render(row.Chs)))
            .Where(row => !string.IsNullOrWhiteSpace(row.Chinese) && !string.IsNullOrWhiteSpace(row.Target));
        return new QuestVoiceScriptMapper(rows, japanese ? "jpn" : "chs");
    }
    /// <summary>从 Yatta 缓存加载当前剧情；没有选剧情时返回空。超时不阻止实时配音启动，失败退回识别文字合成。</summary>
    public static async Task<QuestVoiceScriptMapper?> TryLoadAsync(
        QuestVoiceConfig config, string programDirectory, CancellationToken token)
    {
        var selected = config.SelectedChapterIds ?? [];
        if (selected.Length == 0 || selected.Length > 100) return null;
        var ids = selected.Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal).ToArray();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Min(90, 10 + ids.Length * 8)));
        try
        {
            var source = new YattaQuestDataSource();
            var store = new QuestJSONStore(System.IO.Path.Combine(programDirectory, "User", "QuestVoice"), "cache/quests");
            var loader = new QuestDataLoader(source, Http, store);
            var mappings = new List<DialogueLanguageMap>();
            foreach (var id in ids)
            {
                timeout.Token.ThrowIfCancellationRequested();
                mappings.Add(await QuestLanguagePairLoader.LoadAsync(loader, id,
                    cancellationToken: timeout.Token).ConfigureAwait(false));
            }
            var matcher = FromMappings(mappings, config.TravelerNickname, config.FemaleTraveler, config.SpeechLanguage);
            Log.Information("QuestVoice Yatta CHS→JP script ready chapters={Chapters} lines={Count}",
                ids.Length, matcher.SpeakableLines);
            return matcher.SpeakableLines == 0 ? null : matcher;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            Log.Warning(error, "QuestVoice Yatta series route unavailable; P0 falls back to original text");
            return null;
        }    }
}
