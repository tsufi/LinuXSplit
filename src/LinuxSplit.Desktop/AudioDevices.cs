using System.Diagnostics;
using System.Text.Json.Nodes;

namespace LinuxSplit.Desktop;

/// <summary>An audio output: <see cref="Id"/> is what the player is given (a PipeWire/PulseAudio sink name or an ALSA PCM name).</summary>
public sealed record AudioDevice(string Id, string Label);

/// <summary>
/// Lists the audio outputs the sound player can use, read-only (nothing is changed in the audio setup):
/// pw-play and paplay use PipeWire/PulseAudio sinks (<c>pactl list sinks</c>, which PipeWire answers through
/// pipewire-pulse); aplay uses ALSA PCM names (<c>aplay -L</c>). The system default is not listed: it is the empty id.
/// </summary>
public static class AudioDevices
{
    /// <summary>Runs a program and returns its standard output (null when it could not run or failed).</summary>
    public delegate string? Runner(string program, IReadOnlyList<string> args);

    /// <summary>Outputs for <paramref name="player"/> ("pw-play", "paplay" or "aplay"); empty when none can be listed.</summary>
    public static IReadOnlyList<AudioDevice> List(string? player, Runner? run = null)
    {
        run ??= Run;
        if (player is null) return [];
        if (Path.GetFileName(player) == "aplay") return ParseAplay(run("aplay", ["-L"]));
        var json = run("pactl", ["-f", "json", "list", "sinks"]);
        var sinks = ParsePactlJson(json);
        return sinks.Count > 0 || json is not null && json.TrimStart().StartsWith('[') ? sinks : ParsePactlShort(run("pactl", ["list", "short", "sinks"]));
    }

    /// <summary><c>pactl -f json list sinks</c> (pactl 16+): name and description of each sink.</summary>
    internal static List<AudioDevice> ParsePactlJson(string? json)
    {
        var list = new List<AudioDevice>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        try
        {
            if (JsonNode.Parse(json) is not JsonArray sinks) return list;
            foreach (var s in sinks)
            {
                string? name = (string?)s?["name"];
                if (string.IsNullOrWhiteSpace(name)) continue;
                string? description = (string?)s?["description"];
                list.Add(new AudioDevice(name, string.IsNullOrWhiteSpace(description) ? name : description!));
            }
        }
        catch (System.Text.Json.JsonException) { list.Clear(); }
        catch (InvalidOperationException) { list.Clear(); }
        return list;
    }

    /// <summary><c>pactl list short sinks</c> (older pactl): index, name, driver, format, state, tab-separated.</summary>
    internal static List<AudioDevice> ParsePactlShort(string? text) =>
        (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('\t'))
            .Where(f => f.Length >= 2 && f[1].Trim().Length > 0)
            .Select(f => new AudioDevice(f[1].Trim(), f[1].Trim()))
            .ToList();

    /// <summary>
    /// <c>aplay -L</c>: a PCM name at the start of a line, then indented description lines. "null" (discards sound) and
    /// "default" (the system default, already offered) are left out.
    /// </summary>
    internal static List<AudioDevice> ParseAplay(string? text)
    {
        var list = new List<AudioDevice>();
        string? name = null;
        var description = new List<string>();
        void Flush()
        {
            if (name is not null && name is not "null" and not "default")
                list.Add(new AudioDevice(name, description.Count > 0 ? $"{string.Join(", ", description)} ({name})" : name));
            name = null;
            description.Clear();
        }
        foreach (var line in (text ?? "").Split('\n'))
        {
            if (line.Trim().Length == 0) continue;
            if (char.IsWhiteSpace(line[0])) { if (name is not null) description.Add(line.Trim()); continue; }
            Flush();
            name = line.Trim();
        }
        Flush();
        return list;
    }

    private static string? Run(string program, IReadOnlyList<string> args)
    {
        try
        {
            var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var a in args) start.ArgumentList.Add(a);
            using var p = Process.Start(start);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(3000)) { try { p.Kill(); } catch (InvalidOperationException) { } return null; }
            return p.ExitCode == 0 ? output.Result : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; } // not installed
    }
}
