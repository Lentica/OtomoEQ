namespace OtomoEQ.Core;

/// <summary>
/// Decides which profile applies. A profile stays active until its program closes
/// or another program that has a profile gets focus.
/// </summary>
public sealed class ProfileSelector(ProfileSet profiles)
{
    ProfileSet _profiles = profiles;
    (int Pid, string Exe)? _active;

    /// <summary>Name of a profile chosen by hand, or null for automatic switching.</summary>
    public string? Pinned { get; set; }
    /// <summary>Profile being edited, heard in place of the automatic choice while the editor is open.</summary>
    public Profile? Preview { get; set; }
    public bool Bypassed { get => _profiles.Bypassed; set => _profiles.Bypassed = value; }
    /// <summary>Process whose exit matters right now.</summary>
    public int? ActivePid => _active?.Pid;

    /// <summary>File name of the program that chose the profile, or null if it was picked by hand or is the default.</summary>
    public string? ActiveExe => (Pinned is null || _profiles.Find(Pinned) is null) && _active is { } a && _profiles.ForApp(a.Exe) is not null ? Path.GetFileName(a.Exe) : null;

    /// <summary>The profile whose EQ applies, or null when bypassed.</summary>
    public Profile? Current => Bypassed ? null : Preview ?? Assigned;

    /// <summary>
    /// The profile chosen by the running program or by hand. The microphone follows this one, so
    /// bypassing the EQ or editing another profile never changes how others hear you.
    /// </summary>
    public Profile Assigned =>
        Pinned is not null && _profiles.Find(Pinned) is { } pinned ? pinned
        : _active is { } a && _profiles.ForApp(a.Exe) is { } p ? p
        : _profiles.Default;

    public void Update(ProfileSet set)
    {
        _profiles = set;
        if (_active is { } a && set.ForApp(a.Exe) is null) _active = null;
    }

    public void OnFocus(int pid, string exe)
    {
        if (_profiles.ForApp(exe) is not null) _active = (pid, exe);
    }

    public void OnExit(int pid)
    {
        if (_active?.Pid == pid) _active = null;
    }
}
