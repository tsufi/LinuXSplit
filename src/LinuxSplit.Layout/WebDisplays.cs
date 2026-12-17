using System.Security.Cryptography;

namespace LinuxSplit.Configuration;

/// <summary>
/// One browser display (OBS browser source, second monitor, phone…). The URL contains <see cref="Token"/>; it only
/// ever grants read access to display data. Regenerating or deleting the display revokes the URL.
/// </summary>
public sealed class WebDisplay
{
    /// <summary>Stable identifier (never changes, unlike the token).</summary>
    public string Id { get; set; } = NewId();
    public string Name { get; set; } = "Display";
    /// <summary>Unguessable URL secret (128 bit).</summary>
    public string Token { get; set; } = NewToken();
    public bool Enabled { get; set; } = true;
    /// <summary>
    /// What to show: "active" (the timer's current layout), "layout:&lt;name&gt;" (a saved native layout),
    /// "builtin:&lt;id&gt;" (a Split Ring web layout) or "theme:&lt;id&gt;" (an imported HTML/CSS/JS theme).
    /// </summary>
    public string Layout { get; set; } = "builtin:classic";
    /// <summary>Canvas size in CSS pixels (0 = follow the browser window, e.g. phones).</summary>
    public int Width { get; set; }
    public int Height { get; set; }
    public double Scale { get; set; } = 1;
    /// <summary>No background at all (OBS overlays); the layout's own backgrounds are dropped.</summary>
    public bool Transparent { get; set; }
    /// <summary>Redraws per second for the running timer: 60, 30, 15, or 1 (seconds only).</summary>
    public int Fps { get; set; } = 30;
    /// <summary>Optional font for this display only (CSS family name); empty = the layout's font.</summary>
    public string FontFamily { get; set; } = "";
    /// <summary>Options for an imported theme (key → value), passed to its API as read-only configuration.</summary>
    public Dictionary<string, string> ThemeOptions { get; set; } = [];

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    public static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
    public static readonly int[] FpsChoices = [60, 30, 15, 1];
}

/// <summary>The embedded display server (Phase 7). Off by default and bound to localhost unless LAN is approved.</summary>
public sealed class WebServerSettings
{
    public bool Enabled { get; set; }
    public int Port { get; set; } = 27455;
    /// <summary>Listen on all interfaces (LAN). Only set after the user confirmed the warning.</summary>
    public bool AllowLan { get; set; }
    public List<WebDisplay> Displays { get; set; } = [];

    /// <summary>The port of the separate origin that serves untrusted themes.</summary>
    public int ThemePort => Port + 1;
}
