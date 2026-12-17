using System.Runtime.InteropServices;
using System.Text;

namespace LinuxSplit.Desktop;

/// <summary>
/// Desktop launcher, session autostart and clean-shutdown detection (freedesktop.org standards, user level only:
/// nothing system-wide, no file associations, no root). Files are written only when the user asks for them.
/// Paths follow XDG_DATA_HOME / XDG_CONFIG_HOME, so tests use temporary folders.
/// </summary>
public static class DesktopIntegration
{
    public const string AppId = GlobalHotkeyBackends.AppId;

    public static string DataHome => Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } d ? d
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");

    public static string ConfigHome => Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c ? c
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");

    public static string LauncherPath => Path.Combine(DataHome, "applications", AppId + ".desktop");
    public static string IconPath => Path.Combine(DataHome, "icons", "hicolor", "256x256", "apps", AppId + ".png");
    public static string AutostartPath => Path.Combine(ConfigHome, "autostart", AppId + ".desktop");

    /// <summary>A value for Exec= (desktop entry spec: arguments in double quotes with \ " ` $ escaped).</summary>
    public static string Quote(string arg)
    {
        var sb = new StringBuilder("\"");
        foreach (char c in arg)
        {
            if (c is '"' or '`' or '$' or '\\') sb.Append('\\');
            sb.Append(c);
        }
        return sb.Append('"').ToString();
    }

    /// <summary>How to start this LinuXSplit: the native launcher, or `dotnet linuxsplit.dll` when run through dotnet.</summary>
    public static string ExecCommand()
    {
        string process = Environment.ProcessPath ?? "linuxsplit";
        if (Path.GetFileNameWithoutExtension(process).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return $"{Quote(process)} {Quote(typeof(DesktopIntegration).Assembly.Location)}";
        return Quote(process);
    }

    public static string Entry(string exec, bool autostart) => $"""
        [Desktop Entry]
        Type=Application
        Name=LinuXSplit
        GenericName=Speedrun Timer
        Comment=Speedrun timer with autosplitters, LiveSplit compatibility and OBS overlays
        Exec={exec}
        Icon={AppId}
        Terminal=false
        Categories=Game;Utility;
        Keywords=speedrun;timer;splits;livesplit;
        StartupWMClass=linuxsplit
        StartupNotify=true
        {(autostart ? "X-GNOME-Autostart-enabled=true\nX-KDE-autostart-after=panel\n" : "")}
        """.Replace("\n\n", "\n");

    /// <summary>Installs the application launcher and icon for this user (menus, task switcher, portal app ID).</summary>
    public static IReadOnlyList<string> InstallLauncher(byte[] iconPng)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LauncherPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(IconPath)!);
        File.WriteAllBytes(IconPath, iconPng);
        LinuxSplit.Configuration.ConfigStore.WriteAtomic(LauncherPath, Entry(ExecCommand(), autostart: false));
        return [LauncherPath, IconPath];
    }

    public static bool LauncherInstalled => File.Exists(LauncherPath);

    public static void RemoveLauncher()
    {
        if (File.Exists(LauncherPath)) File.Delete(LauncherPath);
        if (File.Exists(IconPath)) File.Delete(IconPath);
    }

    /// <summary>Starts (or stops starting) LinuXSplit with the desktop session (an XDG autostart entry for this user).</summary>
    public static void SetAutostart(bool enabled, bool minimized)
    {
        if (!enabled)
        {
            if (File.Exists(AutostartPath)) File.Delete(AutostartPath);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(AutostartPath)!);
        LinuxSplit.Configuration.ConfigStore.WriteAtomic(AutostartPath, Entry(ExecCommand() + (minimized ? " --minimized" : ""), autostart: true));
    }

    public static bool AutostartEnabled => File.Exists(AutostartPath);
}

/// <summary>
/// Notices when LinuXSplit did not shut down cleanly (crash, power loss, killed): a marker with the process ID exists
/// while it runs and is removed on a normal exit. Splits are recovered separately from recovery.lss.
/// </summary>
public sealed class SessionMarker
{
    private readonly string _path;

    public SessionMarker(string configRoot) => _path = Path.Combine(configRoot, "session.lock");

    /// <summary>Marks the session as running; true when the previous session ended without a clean shutdown.</summary>
    public bool Begin()
    {
        bool unclean = false;
        try
        {
            if (File.Exists(_path) && int.TryParse(File.ReadAllText(_path).Split('\n')[0], out int pid) && pid != Environment.ProcessId)
                unclean = !Alive(pid);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, $"{Environment.ProcessId}\n{DateTimeOffset.Now:O}\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return unclean;
    }

    /// <summary>Another LinuXSplit is running with this configuration.</summary>
    public bool OtherInstanceRunning()
    {
        try
        {
            return File.Exists(_path) && int.TryParse(File.ReadAllText(_path).Split('\n')[0], out int pid) && pid != Environment.ProcessId && Alive(pid);
        }
        catch (IOException) { return false; }
    }

    private static bool Alive(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited && p.ProcessName.Contains("linuxsplit", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
    }

    public void End()
    {
        try { if (File.Exists(_path)) File.Delete(_path); } catch (IOException) { }
    }
}

/// <summary>Stops LinuXSplit cleanly on SIGTERM, SIGINT and SIGHUP (logout, systemd, Ctrl+C): settings and splits are saved.</summary>
public static class ShutdownSignals
{
    private static readonly List<PosixSignalRegistration> Registrations = [];

    public static void Install(Action shutdown)
    {
        if (OperatingSystem.IsWindows() || Registrations.Count > 0) return;
        foreach (var signal in new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT, PosixSignal.SIGHUP })
            Registrations.Add(PosixSignalRegistration.Create(signal, ctx =>
            {
                ctx.Cancel = true; // shut down through the normal path instead
                shutdown();
            }));
    }
}
