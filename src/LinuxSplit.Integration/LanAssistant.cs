using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LinuxSplit.Integration;

/// <summary>A local network address of this computer.</summary>
public sealed record LanAddress(string Interface, IPAddress Address, int PrefixLength)
{
    /// <summary>The local network (e.g. 192.168.1.0/24).</summary>
    public string Network
    {
        get
        {
            byte[] bytes = Address.GetAddressBytes();
            for (int i = 0; i < bytes.Length; i++)
            {
                int bits = Math.Clamp(PrefixLength - i * 8, 0, 8);
                bytes[i] &= (byte)(0xFF << (8 - bits));
            }
            return $"{new IPAddress(bytes)}/{PrefixLength}";
        }
    }
}

/// <summary>A firewall tool found on this computer.</summary>
public sealed record FirewallTool(string Name, bool Installed, bool? Active);

/// <summary>
/// Help for LAN access (dual-PC streaming): this computer's addresses, the firewall tools that are installed, and
/// copy-ready commands that allow the needed TCP ports for one trusted computer or the local network.
/// LinuXSplit never changes firewall or router settings itself and never asks for elevated rights: the user runs the
/// shown command (with sudo) if they choose to.
/// </summary>
public static class LanAssistant
{
    public static IReadOnlyList<LanAddress> Addresses() =>
        [.. NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(a => (n, a)))
            .Where(x => x.a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(x.a.Address))
            .Select(x => new LanAddress(x.n.Name, x.a.Address, x.a.PrefixLength > 0 ? x.a.PrefixLength : 24))];

    /// <summary>A source the user typed: one address ("192.168.1.50") or a network ("192.168.1.0/24"). Null if invalid.</summary>
    public static string? ParseSource(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Contains('/'))
            return IPNetwork.TryParse(text, out var net) ? net.ToString() : null;
        return IPAddress.TryParse(text, out var ip) && text.All(c => char.IsAsciiHexDigit(c) || c is '.' or ':') ? ip.ToString() : null;
    }

    /// <summary>Contiguous port ranges ("27455-27456").</summary>
    public static IReadOnlyList<(int From, int To)> Ranges(IEnumerable<int> ports)
    {
        var sorted = ports.Where(p => p is > 0 and <= 65535).Distinct().Order().ToList();
        var ranges = new List<(int, int)>();
        foreach (int p in sorted)
        {
            if (ranges.Count > 0 && ranges[^1].Item2 == p - 1) ranges[^1] = (ranges[^1].Item1, p);
            else ranges.Add((p, p));
        }
        return ranges;
    }

    /// <summary>
    /// Commands that allow TCP <paramref name="ports"/> from <paramref name="source"/> (validated by
    /// <see cref="ParseSource"/>, so nothing typed can inject shell syntax). Keys: ufw, firewalld, nftables, windows.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Commands(IEnumerable<int> ports, string source, string comment = "LinuXSplit")
    {
        string src = ParseSource(source) ?? throw new ArgumentException("Enter an address like 192.168.1.50 or a network like 192.168.1.0/24.", nameof(source));
        var ranges = Ranges(ports);
        if (ranges.Count == 0) throw new ArgumentException("No ports.", nameof(ports));
        string R(string sep, (int From, int To) r) => r.From == r.To ? r.From.ToString() : $"{r.From}{sep}{r.To}";
        bool v6 = src.Contains(':');
        var ufw = string.Join("\n", ranges.Select(r => $"sudo ufw allow from {src} to any port {R(":", r)} proto tcp comment '{comment}'"));
        var firewalld = string.Join("\n", ranges.Select(r =>
            $"sudo firewall-cmd --permanent --add-rich-rule='rule family=\"{(v6 ? "ipv6" : "ipv4")}\" source address=\"{src}\" port port=\"{R("-", r)}\" protocol=\"tcp\" accept'"))
            + "\nsudo firewall-cmd --reload";
        var nft = string.Join("\n", ranges.Select(r => $"sudo nft add rule inet filter input {(v6 ? "ip6" : "ip")} saddr {src} tcp dport {(r.From == r.To ? r.From.ToString() : $"{r.From}-{r.To}")} accept"))
            + "\n# Assumes the common 'inet filter' table with an 'input' chain; adjust to your ruleset, and save it to make it permanent.";
        var windows = $"New-NetFirewallRule -DisplayName '{comment}' -Direction Inbound -Protocol TCP -LocalPort {string.Join(",", ranges.Select(r => R("-", r)))} -RemoteAddress {src} -Action Allow" +
                      "\n# In an administrator PowerShell, on the computer that runs LinuXSplit (for LinuXSplit on Windows in the future).";
        return new Dictionary<string, string> { ["ufw"] = ufw, ["firewalld"] = firewalld, ["nftables"] = nft, ["windows"] = windows };
    }

    /// <summary>Installed firewall front ends and whether their service is active (read-only checks).</summary>
    public static IReadOnlyList<FirewallTool> DetectFirewalls()
    {
        static bool OnPath(string tool) =>
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Concat(["/usr/sbin", "/sbin"]).Any(d => d.Length > 0 && File.Exists(Path.Combine(d, tool)));
        static bool? ServiceActive(string unit)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo("systemctl", ["is-active", unit]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
                if (p is null || !p.WaitForExit(2000)) return null;
                return p.StandardOutput.ReadToEnd().Trim() == "active";
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
        }
        if (!OperatingSystem.IsLinux()) return [];
        return
        [
            new("ufw", OnPath("ufw"), OnPath("ufw") ? ServiceActive("ufw") : null),
            new("firewalld", OnPath("firewall-cmd"), OnPath("firewall-cmd") ? ServiceActive("firewalld") : null),
            new("nftables", OnPath("nft"), OnPath("nft") ? ServiceActive("nftables") : null),
        ];
    }
}
