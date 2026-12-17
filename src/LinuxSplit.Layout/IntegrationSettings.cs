namespace LinuxSplit.Configuration;

/// <summary>System-wide hotkeys (Phase 13). Off by default: enabling them asks the desktop for permission.</summary>
public sealed class GlobalHotkeySettings
{
    /// <summary>Register global hotkeys with the desktop (portal or X11).</summary>
    public bool Enabled { get; set; }
    /// <summary>Toggled by the Toggle Global Hotkeys action: when false, only that action still works.</summary>
    public bool Active { get; set; } = true;
    /// <summary>Action name → binding ("NumPad1", "Ctrl+Shift+F1"; empty = unbound). LiveSplit's defaults.</summary>
    public Dictionary<string, string> Bindings { get; set; } = new()
    {
        ["SplitOrStart"] = "NumPad1", ["Reset"] = "NumPad3", ["UndoSplit"] = "NumPad8", ["SkipSplit"] = "NumPad2", ["TogglePause"] = "",
        ["PreviousComparison"] = "NumPad4", ["NextComparison"] = "NumPad6", ["ToggleTimingMethod"] = "", ["ToggleAlwaysOnTop"] = "",
        ["ToggleGlobalHotkeys"] = "", ["CounterIncrement"] = "", ["CounterDecrement"] = "", ["CounterReset"] = "",
        ["SwitchSplits"] = "", ["OpenGameLibrary"] = "", ["OpenRunHistory"] = "", ["OpenRunAnalytics"] = "",
        ["PracticeStart"] = "", ["PracticeRestart"] = "", ["PracticeEnd"] = "", ["PracticeNextSection"] = "", ["PracticePreviousSection"] = "",
    };
}

/// <summary>Tray and session behaviour. Everything is off by default.</summary>
public sealed class DesktopSettings
{
    public bool TrayIcon { get; set; }
    /// <summary>Minimising hides the timer window to the tray (needs the tray icon).</summary>
    public bool MinimizeToTray { get; set; }
    public bool LaunchMinimized { get; set; }
    /// <summary>Start with the desktop session (a user autostart entry; machine-specific).</summary>
    public bool StartWithSession { get; set; }
}

/// <summary>What clients may do: read the timer, or also control it.</summary>
public enum ClientPermission { None, Read, Control }

/// <summary>
/// LiveSplit Server compatible TCP server (port 16834). Off by default and localhost only. LAN clients get read-only
/// access unless they authenticate with the control token; unauthenticated timer control is never offered on the LAN.
/// </summary>
public sealed class LiveSplitServerSettings
{
    public bool Enabled { get; set; }
    public int Port { get; set; } = 16834;
    /// <summary>Listen on all interfaces. Only set after the user confirmed the warning.</summary>
    public bool AllowLan { get; set; }
    /// <summary>What clients on this computer may do without a token (LiveSplit tools cannot authenticate).</summary>
    public ClientPermission LocalPermission { get; set; } = ClientPermission.Control;
    /// <summary>What LAN clients may do without a token (Read or None; Control always needs the token).</summary>
    public ClientPermission LanPermission { get; set; } = ClientPermission.Read;
    /// <summary>Token for "auth &lt;token&gt;" (grants control). Generated when the server is first enabled.</summary>
    public string ControlToken { get; set; } = "";
}

/// <summary>Versioned JSON/WebSocket integration API for bots and tools (Phase 13). Off by default, localhost only.</summary>
public sealed class IntegrationApiSettings
{
    public bool Enabled { get; set; }
    public int Port { get; set; } = 27458;
    public bool AllowLan { get; set; }
    /// <summary>Without a token, local clients may read; control always needs the control token.</summary>
    public ClientPermission LocalPermission { get; set; } = ClientPermission.Read;
    /// <summary>LAN clients need the read token to read (or the control token).</summary>
    public string ReadToken { get; set; } = "";
    public string ControlToken { get; set; } = "";
}

/// <summary>Persistent run statistics (daily attempts, resets, completed runs).</summary>
public sealed class RunStatisticsSettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>When a statistics day begins (local time, "HH:mm"); 06:00 counts a late-night session as one day.</summary>
    public string RolloverTime { get; set; } = "06:00";
}

/// <summary>Comparison choices (LiveSplit: the current comparison and the enabled comparison generators).</summary>
public sealed class ComparisonSettings
{
    /// <summary>The comparison chosen last (restored at start when the splits have it; otherwise Personal Best).</summary>
    public string Active { get; set; } = "Personal Best";
    /// <summary>Personal Best and generated comparisons that Next/Previous Comparison cycle through (LiveSplit's defaults).</summary>
    public List<string> QuickSwitch { get; set; } = ["Personal Best", "Best Segments", "Average Segments"];
    /// <summary>Custom comparisons left out of Next/Previous Comparison (all others take part).</summary>
    public List<string> QuickSwitchExcluded { get; set; } = [];
    /// <summary>LiveSplit's "Simple Sum of Best": ignore combined segments from skipped splits.</summary>
    public bool SimpleSumOfBest { get; set; }
}

/// <summary>What happens to timing records when a run is reset, and when splits files are written.</summary>
/// <summary>Where splits are kept. LiveSplit .lss files (XML) are the default; the SQLite library is an experimental opt-in.</summary>
public enum StorageBackend { Xml, Sqlite }

/// <summary>Splits storage (Settings → Storage; asked once in Getting Started).</summary>
public sealed class StorageSettings
{
    public StorageBackend Backend { get; set; } = StorageBackend.Xml;
    /// <summary>True once the user chose (or kept) a backend; until then Getting Started asks.</summary>
    public bool Chosen { get; set; }
    /// <summary>The library database (machine-specific); empty: the default ($XDG_DATA_HOME/linuxsplit/library.db).</summary>
    public string LibraryPath { get; set; } = "";
    /// <summary>The library entry (uuid) in use, when the current splits live in the library (machine-specific).</summary>
    public string CurrentEntry { get; set; } = "";
    /// <summary>Back up the library database when LinuXSplit starts with it (at most once a day).</summary>
    public bool BackupOnStart { get; set; } = true;
    /// <summary>Automatic backups kept (older automatic ones are removed; manual backups are never removed).</summary>
    public int BackupsKept { get; set; } = 7;
}

public sealed class SplitsSaveSettings
{
    /// <summary>LiveSplit's "Warn on Reset if better times": ask before recording an attempt that beat best times.</summary>
    public bool AskBeforeUpdatingTimes { get; set; } = true;
    /// <summary>Write the splits file after every recorded attempt (only files LinuXSplit created or saved before).</summary>
    public bool AutoSave { get; set; }
}
