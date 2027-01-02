using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.I18n;
using BetterGenshinImpact.Service;
using Newtonsoft.Json;
using System;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Generic;

namespace BetterGenshinImpact.GameTask.AutoDomain.TrainingGuide;

/// <summary>
/// 提升指南的秘境名、入口名与材料名本地化映射表，将当前游戏语言 OCR 文本映射回内部标准简体名称。
/// </summary>
internal static class TrainingGuideLocalization
{
    private sealed record LocalizationBundle(
        FrozenDictionary<string, string> Domains,
        (string Localized, string Canonical)[] DomainsByLengthDesc,
        FrozenDictionary<string, string> Entries,
        FrozenDictionary<string, string> Materials)
    {
        public static readonly LocalizationBundle Empty = new(
            FrozenDictionary<string, string>.Empty,
            [],
            FrozenDictionary<string, string>.Empty,
            FrozenDictionary<string, string>.Empty);
    }

    private sealed class RawLocalizationBundle
    {
        [JsonProperty("domains")]
        public Dictionary<string, string>? Domains { get; set; }

        [JsonProperty("entries")]
        public Dictionary<string, string>? Entries { get; set; }

        [JsonProperty("materials")]
        public Dictionary<string, string>? Materials { get; set; }
    }

    private static readonly ConcurrentDictionary<string, Lazy<LocalizationBundle>> Bundles =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 将规范化后的本地化秘境名映射为标准简体秘境名；整串未命中时，将行内包含的本地化秘境名替换为标准名，
    /// 以兼容 OCR 行附带地区名或杂字的场景。
    /// </summary>
    public static string ToCanonicalDomainName(string normalizedDomain, string? language = null)
    {
        var bundle = LoadBundle(language ?? ConfigService.Config?.OtherConfig.GameCultureInfoName);
        if (bundle.Domains.TryGetValue(normalizedDomain, out var canonical))
        {
            return canonical;
        }

        if (bundle.DomainsByLengthDesc.Length == 0 || string.IsNullOrEmpty(normalizedDomain))
        {
            return normalizedDomain;
        }

        var result = normalizedDomain;
        foreach (var (localized, standard) in bundle.DomainsByLengthDesc)
        {
            if (result.Contains(localized, StringComparison.Ordinal))
            {
                result = result.Replace(localized, standard, StringComparison.Ordinal);
            }
        }

        return result;
    }

    /// <summary>将规范化后的本地化入口名映射为标准简体入口名，未命中时返回原值。</summary>
    public static string ToCanonicalEntryName(string normalizedEntry, string? language = null)
    {
        var bundle = LoadBundle(language ?? ConfigService.Config?.OtherConfig.GameCultureInfoName);
        return bundle.Entries.TryGetValue(normalizedEntry, out var canonical) ? canonical : normalizedEntry;
    }

    /// <summary>将规范化后的本地化材料名映射为标准简体材料名，未命中时返回原值。</summary>
    public static string ToCanonicalMaterialName(string normalizedMaterial, string? language = null)
    {
        var bundle = LoadBundle(language ?? ConfigService.Config?.OtherConfig.GameCultureInfoName);
        return bundle.Materials.TryGetValue(normalizedMaterial, out var canonical) ? canonical : normalizedMaterial;
    }

    private static LocalizationBundle LoadBundle(string? language)
    {
        var effectiveLanguage = GameTextService.Instance.GetEffectiveLanguage(language);
        if (string.Equals(effectiveLanguage, GameTextService.BaseLanguage, StringComparison.OrdinalIgnoreCase))
        {
            return LocalizationBundle.Empty;
        }

        var lazy = Bundles.GetOrAdd(effectiveLanguage, static lang => new Lazy<LocalizationBundle>(() =>
        {
            var json = Global.ReadAllTextIfExist($@"GameTask\I18n\TrainingGuide\{lang}.json");
            if (string.IsNullOrWhiteSpace(json))
            {
                return LocalizationBundle.Empty;
            }

            var raw = JsonConvert.DeserializeObject<RawLocalizationBundle>(json);
            if (raw == null)
            {
                return LocalizationBundle.Empty;
            }

            var domains = BuildNormalizedMap(raw.Domains, static s => s.Replace(" ", ""));
            var domainsByLengthDesc = new List<(string Localized, string Canonical)>(domains.Count);
            foreach (var (localized, canonical) in domains)
            {
                domainsByLengthDesc.Add((localized, canonical));
            }
            domainsByLengthDesc.Sort(static (a, b) => b.Localized.Length.CompareTo(a.Localized.Length));

            return new LocalizationBundle(
                domains,
                domainsByLengthDesc.ToArray(),
                BuildNormalizedMap(raw.Entries, static s => TrainingGuideMaterialCatalog.Normalize(s).Replace(':', '：')),
                BuildNormalizedMap(raw.Materials, TrainingGuideMaterialCatalog.Normalize));
        }));
        return lazy.Value;
    }

    private static FrozenDictionary<string, string> BuildNormalizedMap(
        Dictionary<string, string>? source,
        Func<string, string> normalizeKey)
    {
        if (source is not { Count: > 0 })
        {
            return FrozenDictionary<string, string>.Empty;
        }

        var dict = new Dictionary<string, string>(source.Count, StringComparer.Ordinal);
        foreach (var (localized, canonical) in source)
        {
            if (string.IsNullOrWhiteSpace(localized) || string.IsNullOrWhiteSpace(canonical))
            {
                continue;
            }

            dict[normalizeKey(localized)] = canonical;
        }

        return dict.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
