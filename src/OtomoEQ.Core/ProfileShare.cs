using System.Text.Json;
using System.Text.Json.Serialization;

namespace OtomoEQ.Core;

/// <summary>
/// Files for passing profiles to other people. They hold only the name, programs, bands and volume:
/// device names, your own EQ files and microphone settings mean nothing on another PC.
/// Imported files come from strangers, so everything in them is checked.
/// </summary>
public static class ProfileShare
{
    // Files from before the rename still work.
    public const string Extension = ".otomoeq", OldExtension = ".appeq";
    const int Version = 1, MaxProfiles = 500, MaxBands = 100, MaxApps = 50, MaxName = 80;

    sealed class SharedFile
    {
        public int OtomoEq { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int AppEq { get; set; }
        public List<Shared> Profiles { get; set; } = [];
    }

    sealed class Shared
    {
        public string Name { get; set; } = "";
        public List<string> Apps { get; set; } = [];
        public List<Band> Bands { get; set; } = [];
        public double? PreampDb { get; set; }
    }

    /// <param name="Added">The new profiles, already in the set.</param>
    /// <param name="TakenApps">Programs left out because another profile already has them.</param>
    /// <param name="Louder">Profiles that can make some sounds louder than without them.</param>
    public sealed record Result(List<Profile> Added, List<string> TakenApps, List<string> Louder);

    /// <summary>Names many games use, which only identify a game together with its folder.</summary>
    public static bool IsGenericExe(string exe) => Path.GetFileNameWithoutExtension(exe).ToLowerInvariant()
        is "game" or "launcher" or "client" or "start" or "main" or "play" or "app" or "win64" or "application";

    public static string Export(IEnumerable<Profile> profiles) => JsonSerializer.Serialize(new SharedFile
    {
        OtomoEq = Version,
        Profiles = [.. profiles.Select(p => new Shared
        {
            Name = p.Name,
            // Folders differ between PCs and can contain the user's name.
            Apps = [.. p.Apps.Select(a => FileName(a)).Where(a => !IsGenericExe(a)).Distinct(StringComparer.OrdinalIgnoreCase)],
            Bands = p.Bands,
            PreampDb = p.PreampDb,
        })],
    }, ProfileSet.Json);

    /// <summary>Adds the profiles in a file to the set. Throws JsonException, changing nothing, if the file is bad.</summary>
    public static Result Import(string json, ProfileSet set)
    {
        SharedFile file;
        try { file = JsonSerializer.Deserialize<SharedFile>(json, ProfileSet.Json) ?? throw new JsonException(); }
        catch (JsonException e) { throw new JsonException("This isn't an OtomoEQ profile file, or it's damaged.", e); }
        int version = Math.Max(file.OtomoEq, file.AppEq);
        if (version > Version) throw new JsonException("This file was made by a newer version of OtomoEQ.");
        if (version < 1 || file.Profiles.Count == 0) throw new JsonException("There are no OtomoEQ profiles in this file.");
        if (file.Profiles.Count > MaxProfiles) throw new JsonException("This file has too many profiles.");
        // A list can hold null whatever its type says.
        if (file.Profiles.Any(p => p is null || p.Bands.Any(b => b is null) || p.Apps.Any(a => a is null))) throw new JsonException("This OtomoEQ profile file is damaged.");
        foreach (var p in file.Profiles)
        {
            p.Name = new string([.. p.Name.Where(c => !char.IsControl(c))]).Trim();
            if (p.Name.Length > MaxName) p.Name = p.Name[..MaxName].Trim();
            if (p.Name.Length == 0) p.Name = "Imported profile";
            if (p.Bands.Count > MaxBands || p.Apps.Count > MaxApps) throw new JsonException($"\"{p.Name}\" has too many bands or programs.");
            ProfileSet.CheckBands(p.Name, p.Bands);
            if (p.PreampDb is < -60 or > 20) throw new JsonException($"\"{p.Name}\" has a volume change outside -60 to 20 dB.");
        }

        var result = new Result([], [], []);
        foreach (var p in file.Profiles)
        {
            var profile = new Profile { Name = set.UniqueName(p.Name), Bands = p.Bands, PreampDb = p.PreampDb };
            foreach (string app in p.Apps.Select(FileName).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || app.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || IsGenericExe(app)) continue;
                if (set.ForApp(app) is not null) result.TakenApps.Add(app); else profile.Apps.Add(app);
            }
            set.Profiles.Add(profile);
            result.Added.Add(profile);
            if (Response.PeakDb(profile.Bands) + ApoConfig.Preamp(profile) > 0.5) result.Louder.Add(profile.Name);
        }
        return result;
    }

    static string FileName(string app) => app[(app.LastIndexOfAny(['\\', '/']) + 1)..].Trim();
}
