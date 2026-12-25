using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OtomoEQ.Core;
using Microsoft.Win32;

namespace OtomoEQ;

/// <param name="Exes">Programs the game runs as, best guess first: file names, or full paths where the name alone is too common.</param>
sealed record Game(string Name, string Folder, string Source, List<string> Exes);

/// <summary>
/// Finds installed games from what launchers and Windows have recorded, then looks in each game's
/// folder for the program that is the game itself. Only reads; nothing is started.
/// </summary>
static partial class GameScan
{
    public sealed record Install(string Name, string Folder, string Source);

    /// <summary>Every game found, sorted by name. Slow on hard drives, so call it off the UI thread.</summary>
    public static List<Game> All(Action<int, int>? progress = null, CancellationToken cancel = default)
    {
        var known = KnownToWindows();
        var installs = Installs();
        // Games Windows has seen running that no launcher lists.
        foreach (string exe in known)
            if (!installs.Any(i => IsInside(exe, i.Folder)) && FolderOf(exe) is { } folder)
                installs.Add(new(Path.GetFileName(folder).Any(char.IsLetter) ? NameFromFolder(folder) : Path.GetFileNameWithoutExtension(exe), folder, "Windows"));
        return Resolve(installs, known, progress, cancel);
    }

    /// <summary>Treats each folder inside this one as a game, or the folder itself if it holds a program directly.</summary>
    public static List<Game> InFolder(string root, CancellationToken cancel = default)
    {
        var dirs = Safe(() => Directory.GetFiles(root, "*.exe").Any(f => !NotAGame().IsMatch(Path.GetFileNameWithoutExtension(f)))) ? [root]
            : Safe(() => Directory.GetDirectories(root)) ?? [];
        return Resolve([.. dirs.Select(d => new Install(NameFromFolder(d), d, "Folder"))], KnownToWindows(), null, cancel);
    }

    static List<Game> Resolve(List<Install> installs, List<string> known, Action<int, int>? progress, CancellationToken cancel)
    {
        installs = [.. installs.Where(i => Directory.Exists(i.Folder)).DistinctBy(i => Path.TrimEndingDirectorySeparator(i.Folder), StringComparer.OrdinalIgnoreCase)];
        var found = new List<(Install Install, List<string> Paths)>();
        int done = 0;
        // One thread per drive: hard drives get slower, not faster, with several.
        Parallel.ForEach(installs.GroupBy(i => Path.GetPathRoot(i.Folder), StringComparer.OrdinalIgnoreCase), new ParallelOptions { CancellationToken = cancel }, drive =>
        {
            foreach (var i in drive)
            {
                cancel.ThrowIfCancellationRequested();
                var paths = Programs(i, known);
                lock (found)
                {
                    if (paths.Count > 0) found.Add((i, paths));
                    progress?.Invoke(++done, installs.Count);
                }
            }
        });
        return [.. found.Select(f => new Game(f.Install.Name, f.Install.Folder, f.Install.Source,
                [.. f.Paths.Select(p => ProfileShare.IsGenericExe(p) ? p : Path.GetFileName(p)).Distinct(StringComparer.OrdinalIgnoreCase)]))
            .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    // ---- Which program is the game

    internal static List<string> Programs(Install game, List<string> known)
    {
        var seen = known.Where(k => IsInside(k, game.Folder)).ToList();
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var all = Safe(() => new DirectoryInfo(game.Folder).EnumerateFiles("*.exe", options).Take(2000).ToList()) ?? [];
        var likely = all.Where(f => !NotAGame().IsMatch(Path.GetFileNameWithoutExtension(f.Name))
            && !Path.GetRelativePath(game.Folder, f.DirectoryName!).Split('\\').Any(d => SideFolder().IsMatch(d))).ToList();

        // Unreal games start from a small stub; the real one is called Something-Win64-Shipping.exe.
        var pick = likely.Where(f => f.Name.Contains("-Shipping", StringComparison.OrdinalIgnoreCase)).ToList();
        if (pick.Count == 0) pick = [.. likely.Where(f => Resembles(f.Name, game.Name) || Resembles(f.Name, Path.GetFileName(Path.TrimEndingDirectorySeparator(game.Folder))))];
        if (pick.Count == 0 && seen.Count == 0) pick = [.. likely.OrderByDescending(f => f.Length).Take(1)];
        var paths = seen.Where(s => pick.Count == 0 || !NotAGame().IsMatch(Path.GetFileNameWithoutExtension(s)))
            .Concat(pick.OrderByDescending(f => f.Length).Select(f => f.FullName)).ToList();
        // Alternate versions next to it, such as AMS2.exe and AMS2AVX.exe.
        paths.AddRange([.. likely.Select(f => f.FullName).Where(f => paths.Any(p => Path.GetDirectoryName(p) == Path.GetDirectoryName(f) && SameStart(p, f)))]);
        return [.. paths.DistinctBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).Take(4)];

        static bool SameStart(string a, string b)
        {
            (a, b) = (Letters(Path.GetFileNameWithoutExtension(a)), Letters(Path.GetFileNameWithoutExtension(b)));
            return Math.Min(a.Length, b.Length) >= 3 && (a.StartsWith(b) || b.StartsWith(a));
        }
    }

    /// <summary>"cs2.exe" and "Counter-Strike 2", or "RainbowSix_DX11.exe" and "Tom Clancy's Rainbow Six Siege".</summary>
    internal static bool Resembles(string exe, string title)
    {
        string stem = Letters(Suffix().Replace(Path.GetFileNameWithoutExtension(exe), "")), name = Letters(title);
        if (stem.Length == 0 || name.Length == 0) return false;
        if (stem.Length >= 4 && name.Contains(stem) || name.Length >= 4 && stem.Contains(name)) return true;
        string initials = string.Concat(Words().Matches(title).Select(m => char.IsDigit(m.Value[0]) ? m.Value : m.Value[..1])).ToLowerInvariant();
        return initials.Length >= 2 && stem == initials;
    }

    static string Letters(string s) => string.Concat(s.Normalize(NormalizationForm.FormKD).Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();

    [GeneratedRegex(@"[A-Za-z]+|\d+")] private static partial Regex Words();
    [GeneratedRegex(@"([-_. ]?(win(64|32|dows)?|x64|x86|64|dx1[12]|d3d1[12]|vulkan|shipping|steam|final|release))+$", RegexOptions.IgnoreCase)] private static partial Regex Suffix();
    [GeneratedRegex(@"^(unins|uninst|setup|install|vc_?redist|dxsetup|dxwebsetup|dotnet|ndp\d|oalinst|touchup|cleanup|7z|curl|ffmpeg|python|node|createdump|start_protected_game|gamelaunchhelper|beservice|battleye|steamcmd|notification_helper|quicksfv|dowser|launch)|crash|cef|webhelper|webview|subprocess|launcher|updater|patcher|installer|uninstall|redist|anticheat|easyanti|server$|dedicated|editor|_(be|eac)$|helper|bugreport|reporter|diagnos|benchmark|config(uration|urator)?$|settings$|modkit|sdk", RegexOptions.IgnoreCase)]
    private static partial Regex NotAGame();
    [GeneratedRegex(@"^(_?_?commonredist|_?redist.*|redistributables?|__?installer|directx|dotnet.*|support|easyanticheat.*|battleye|engine|tools?|.*sdk|monobleedingedge|_?backup|crash.*|dedicatedserver|thirdparty|prerequisites?)$", RegexOptions.IgnoreCase)]
    private static partial Regex SideFolder();

    // ---- Where games are installed

    static List<Install> Installs()
    {
        var list = new List<Install>();
        void Try(Func<IEnumerable<Install>> source) { if (Safe(() => source().ToList()) is { } found) list.AddRange(found); }

        if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string steam) Try(() => Steam(steam));
        string data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        Try(() => Epic(Path.Combine(data, @"Epic\EpicGamesLauncher\Data\Manifests")));
        Try(() => Riot(Path.Combine(data, @"Riot Games\Metadata")));
        Try(() => DriveInfo.GetDrives().Where(d => d is { DriveType: DriveType.Fixed, IsReady: true }).SelectMany(d => Xbox(Path.Combine(d.Name, "XboxGames"))));
        Try(() => FromRegistry(@"SOFTWARE\GOG.com\Games", "path", "gameName", "GOG"));
        Try(() => FromRegistry(@"SOFTWARE\Ubisoft\Launcher\Installs", "InstallDir", null, "Ubisoft"));
        Try(() => FromRegistry(@"SOFTWARE\EA Games", "Install Dir", "DisplayName", "EA"));
        return list;
    }

    internal static IEnumerable<Install> Steam(string steam)
    {
        string index = File.ReadAllText(Path.Combine(steam, @"steamapps\libraryfolders.vdf"));
        foreach (string library in Vdf(index, "path").Append(Path.GetFullPath(steam)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string apps = Path.Combine(library, "steamapps");
            foreach (string file in Safe(() => Directory.GetFiles(apps, "appmanifest_*.acf")) ?? [])
            {
                string text = Safe(() => File.ReadAllText(file)) ?? "";
                // Runtimes and SteamVR are listed like games.
                if (Vdf(text, "appid").FirstOrDefault() is "228980" or "250820") continue;
                if (Vdf(text, "name").FirstOrDefault() is { } name && Vdf(text, "installdir").FirstOrDefault() is { } dir)
                    yield return new(Tidy(name), Path.Combine(apps, "common", dir), "Steam");
            }
        }
    }

    static IEnumerable<string> Vdf(string text, string key) =>
        Regex.Matches(text, $"\"{key}\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"").Select(m => Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1"));

    internal static IEnumerable<Install> Epic(string manifests)
    {
        if (!Directory.Exists(manifests)) yield break;
        foreach (string file in Directory.GetFiles(manifests, "*.item"))
        {
            string? name = null, folder = null;
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(file));
                if (json.RootElement.TryGetProperty("DisplayName", out var n)) name = n.GetString();
                if (json.RootElement.TryGetProperty("InstallLocation", out var f)) folder = f.GetString();
            }
            catch (Exception e) when (e is JsonException or IOException or InvalidOperationException) { }
            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(folder)) yield return new(Tidy(name), Path.GetFullPath(folder), "Epic");
        }
    }

    internal static IEnumerable<Install> Riot(string metadata)
    {
        if (!Directory.Exists(metadata)) yield break;
        foreach (string file in Directory.GetFiles(metadata, "*.product_settings.yaml", SearchOption.AllDirectories))
        {
            var m = Regex.Match(File.ReadAllText(file), "^product_install_full_path:\\s*\"?([^\"\\r\\n]+)", RegexOptions.Multiline);
            if (!m.Success) continue;
            string folder = Path.GetFullPath(m.Groups[1].Value.Trim());
            // Such as Riot Games\VALORANT\live
            string named = Path.GetFileName(folder).Equals("live", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(folder)! : folder;
            yield return new(NameFromFolder(named), folder, "Riot");
        }
    }

    internal static IEnumerable<Install> Xbox(string root) =>
        Directory.Exists(root) ? Directory.GetDirectories(root).Where(d => Directory.Exists(Path.Combine(d, "Content"))).Select(d => new Install(NameFromFolder(d), Path.Combine(d, "Content"), "Xbox")) : [];

    static IEnumerable<Install> FromRegistry(string path, string folderValue, string? nameValue, string source)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32); // where these launchers write
        using var root = machine.OpenSubKey(path);
        foreach (string id in root?.GetSubKeyNames() ?? [])
        {
            using var k = root!.OpenSubKey(id);
            if (k?.GetValue(folderValue) is not string { Length: > 0 } folder) continue;
            folder = Path.GetFullPath(folder);
            yield return new(nameValue is not null && k.GetValue(nameValue) is string { Length: > 0 } name ? Tidy(name) : NameFromFolder(folder), folder, source);
        }
    }

    /// <summary>Programs that Windows' own Game Bar has recognized as games and that still exist.</summary>
    static List<string> KnownToWindows()
    {
        var list = new List<string>();
        using var root = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
        foreach (string id in root?.GetSubKeyNames() ?? [])
        {
            using var k = root!.OpenSubKey(id);
            if (k?.GetValue("MatchedExeFullPath") is string { Length: > 0 } exe && File.Exists(exe)) list.Add(exe);
        }
        return list;
    }

    // ---- Names and folders

    /// <summary>The game's own folder, above technical ones such as Binaries\Win64.</summary>
    internal static string? FolderOf(string exe)
    {
        string? dir = Path.GetDirectoryName(exe);
        while (dir is not null && Technical().IsMatch(Path.GetFileName(dir)))
        {
            bool unreal = Path.GetFileName(dir).Equals("Binaries", StringComparison.OrdinalIgnoreCase);
            dir = Path.GetDirectoryName(dir);
            // Unreal keeps Binaries in a project folder inside the game's folder.
            if (unreal && dir is not null && Path.GetDirectoryName(dir) is { } above && Path.GetPathRoot(above) != above) dir = above;
        }
        return dir is null || Path.GetPathRoot(dir) == dir ? null : dir;
    }

    [GeneratedRegex(@"^(binaries|bin|bin64|win64|win32|x64|x86|retail|game|launcher|content|build|pc|windowsnoeditor|windowsclient|windows|client)$", RegexOptions.IgnoreCase)] private static partial Regex Technical();

    internal static string NameFromFolder(string folder)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        name = Tidy(name.Contains(' ') ? name : name.Replace('.', ' ').Replace('_', ' '));
        return name.EndsWith(" game", StringComparison.OrdinalIgnoreCase) ? name[..^5] : name; // "Genshin Impact game"
    }

    static string Tidy(string name) => Regex.Replace(name.Replace("™", "").Replace("®", ""), @"\s+", " ").Trim();

    static bool IsInside(string path, string folder) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + "\\", StringComparison.OrdinalIgnoreCase);

    static T? Safe<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { return default; }
    }
}
