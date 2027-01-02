using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Music.Model;
using BetterGenshinImpact.GameTask.Music.Pitch;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;

namespace BetterGenshinImpact.GameTask.Music.Service;

public sealed class InstrumentProfileService : IInstrumentProfileService
{
    private static readonly Encoding Utf8WithoutBom = new UTF8Encoding(false);
    private readonly ILogger<InstrumentProfileService> _logger = App.GetLogger<InstrumentProfileService>();
    private readonly string _profilePath = Global.Absolute(@"User\Music\instrument-profiles.json");

    public InstrumentProfileService()
    {
        Profiles = Load();
        EnsureBuiltInProfiles();
        StandardProfile = Profiles.First(x => x.Name == BuiltInInstruments.DefaultName);
    }

    public ObservableCollection<InstrumentProfile> Profiles { get; }

    public InstrumentProfile StandardProfile { get; }

    public InstrumentProfile Find(string? name)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            foreach (var candidate in name.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var profile = Profiles.FirstOrDefault(x => x.Matches(candidate));
                if (profile != null)
                {
                    return profile;
                }
            }
        }

        return StandardProfile;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_profilePath)!);
            var json = JsonConvert.SerializeObject(Profiles, Formatting.Indented);
            File.WriteAllText(_profilePath, json, Utf8WithoutBom);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "保存乐器档案失败");
        }
    }

    private ObservableCollection<InstrumentProfile> Load()
    {
        try
        {
            if (File.Exists(_profilePath))
            {
                var json = File.ReadAllText(_profilePath, Utf8WithoutBom);
                var profiles = JsonConvert.DeserializeObject<List<InstrumentProfile>>(json);
                if (profiles is { Count: > 0 })
                {
                    foreach (var profile in profiles)
                    {
                        profile.Aliases ??= [];
                        profile.Mappings ??= [];
                        if (string.IsNullOrWhiteSpace(profile.Kind))
                        {
                            profile.Kind = "pitched";
                        }
                        foreach (var mapping in profile.Mappings)
                        {
                            if (mapping.Pitches.Length == 0)
                            {
                                mapping.Pitches = [mapping.MidiNote];
                            }
                        }
                    }

                    return new ObservableCollection<InstrumentProfile>(profiles);
                }
            }
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "读取乐器档案失败，将使用默认档案");
        }

        return [];
    }

    private void EnsureBuiltInProfiles()
    {
        if (BuiltInInstruments.SyncProfiles(Profiles))
        {
            Save();
        }
    }
}
