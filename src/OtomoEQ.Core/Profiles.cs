using System.Text.Json;
using System.Text.Json.Serialization;

namespace OtomoEQ.Core;

public enum BandType { Peak, LowShelf, HighShelf }

public sealed class Band
{
    public BandType Type { get; set; } = BandType.Peak;
    public double Freq { get; set; } = 1000;
    public double Gain { get; set; }
    public double Q { get; set; } = 1;

    public Band Copy() => (Band)MemberwiseClone();
}

public sealed class Profile
{
    public string Name { get; set; } = "";
    /// <summary>What screen readers say for the profile in a list.</summary>
    public override string ToString() => Name;
    /// <summary>Program names ("game.exe") or full paths.</summary>
    public List<string> Apps { get; set; } = [];
    /// <summary>Equalizer APO device patterns. Empty means every output device.</summary>
    public List<string> Devices { get; set; } = [];
    public List<Band> Bands { get; set; } = [];
    /// <summary>Optional existing EQ file, relative to Equalizer APO's config folder.</summary>
    public string? LayerFile { get; set; }
    /// <summary>Null means "lower the volume just enough to offset the boosts in Bands".</summary>
    public double? PreampDb { get; set; }
    /// <summary>Remove background noise from the microphone chosen in ProfileSet.</summary>
    public bool NoiseSuppression { get; set; }

    public bool Matches(string exePath) => Apps.Any(a =>
        string.Equals(a.Contains('\\') ? exePath : Path.GetFileName(exePath), a, StringComparison.OrdinalIgnoreCase));
}

/// <summary>What the editor's graph names above the curve.</summary>
public enum RangeLabels { Tone, Games, Off }

public sealed class ProfileSet
{
    public string DefaultProfile { get; set; } = "Default";
    /// <summary>Such as "Ctrl+Alt+B". Empty turns the hotkey off.</summary>
    public string BypassHotkey { get; set; } = "Ctrl+Alt+B";
    /// <summary>All of OtomoEQ's EQ is off, until the user turns it back on. Only written when it is, so version 1.0.0 can read the file otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Bypassed { get; set; }
    /// <summary>Equalizer APO device pattern of the microphone, shared by all profiles.</summary>
    public string? Microphone { get; set; }
    /// <summary>Show a short note on screen when the active profile changes or the EQ is turned on or off.</summary>
    public bool ShowSwitches { get; set; } = true;
    public RangeLabels RangeLabels { get; set; }
    public List<Profile> Profiles { get; set; } = [];

    [JsonIgnore]
    public Profile Default => Find(DefaultProfile) ?? new Profile { Name = DefaultProfile };

    public Profile? Find(string name) =>
        Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    public Profile? ForApp(string exePath) => Profiles.FirstOrDefault(p => p.Matches(exePath));

    public string UniqueName(string wanted)
    {
        string name = wanted;
        for (int i = 2; Find(name) is not null; i++) name = $"{wanted} {i}";
        return name;
    }

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, // a misspelled setting should be reported, not ignored
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static ProfileSet Parse(string json)
    {
        var set = JsonSerializer.Deserialize<ProfileSet>(json, Json) ?? throw new JsonException("The file is empty.");
        if (set.Profiles.Any(p => p is null || p.Bands.Any(b => b is null) || p.Apps.Any(a => a is null) || p.Devices.Any(d => d is null)))
            throw new JsonException("A list has an empty (null) entry.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in set.Profiles)
        {
            if (string.IsNullOrWhiteSpace(p.Name)) throw new JsonException("A profile has no name.");
            if (!names.Add(p.Name)) throw new JsonException($"Two profiles are named \"{p.Name}\".");
            CheckBands(p.Name, p.Bands);
        }
        return set;
    }

    internal static void CheckBands(string profile, List<Band> bands)
    {
        foreach (var b in bands)
            if (b.Freq is < 1 or > 24000 || b.Q is < 0.01 or > 100 || Math.Abs(b.Gain) > 40)
                throw new JsonException($"\"{profile}\" has a band outside 1-24000 Hz, Q 0.01-100 or +/-40 dB.");
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}
