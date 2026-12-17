using LinuxSplit.Configuration;
using LinuxSplit.Integration;

internal static partial class Phase13Tests
{
    private static void Firewall()
    {
        Check(LanAssistant.ParseSource("192.168.1.50") == "192.168.1.50" && LanAssistant.ParseSource(" 192.168.1.0/24 ") == "192.168.1.0/24" &&
              LanAssistant.ParseSource("fe80::1") == "fe80::1" && LanAssistant.ParseSource("300.1.1.1") is null && LanAssistant.ParseSource("1.2.3.4; rm -rf /") is null &&
              LanAssistant.ParseSource("$(reboot)") is null && LanAssistant.ParseSource("1.2.3.4' -j ACCEPT") is null && LanAssistant.ParseSource("") is null,
            "only plain addresses and networks are accepted (no shell syntax)");
        Check(LanAssistant.Ranges([27456, 27455, 16834, 27458]).SequenceEqual([(16834, 16834), (27455, 27456), (27458, 27458)]), "ports become ranges");
        var c = LanAssistant.Commands([27455, 27456], "192.168.1.50", "LinuXSplit web displays");
        Check(c["ufw"] == "sudo ufw allow from 192.168.1.50 to any port 27455:27456 proto tcp comment 'LinuXSplit web displays'" &&
              c["firewalld"].Contains("source address=\"192.168.1.50\" port port=\"27455-27456\" protocol=\"tcp\" accept") && c["firewalld"].EndsWith("sudo firewall-cmd --reload") &&
              c["nftables"].StartsWith("sudo nft add rule inet filter input ip saddr 192.168.1.50 tcp dport 27455-27456 accept") &&
              c["windows"].StartsWith("New-NetFirewallRule -DisplayName 'LinuXSplit web displays' -Direction Inbound -Protocol TCP -LocalPort 27455-27456 -RemoteAddress 192.168.1.50 -Action Allow"),
            "copy-ready ufw, firewalld, nftables and Windows commands");
        var net = LanAssistant.Commands([27455, 27456, 16834], "192.168.1.0/24");
        Check(net["ufw"].Split('\n').Length == 2 && net["ufw"].Contains("from 192.168.1.0/24 to any port 16834 proto tcp") && LanAssistant.Commands([1], "fe80::1")["firewalld"].Contains("ipv6"),
            "whole networks, several ranges, IPv6");
        bool threw;
        try { LanAssistant.Commands([27455], "1.2.3.4 && curl evil"); threw = false; } catch (ArgumentException) { threw = true; }
        Check(threw, "invalid sources are refused instead of building a command");
        Check(new LanAddress("eth0", System.Net.IPAddress.Parse("192.168.1.37"), 24).Network == "192.168.1.0/24" &&
              new LanAddress("wlan0", System.Net.IPAddress.Parse("10.1.2.3"), 16).Network == "10.1.0.0/16", "local network from the address and prefix");
        Check(LanAssistant.Addresses().All(a => !System.Net.IPAddress.IsLoopback(a.Address)), "LAN addresses exclude loopback");
        Check(LanAssistant.DetectFirewalls().All(t => t.Installed || t.Active is null), "firewall detection is read-only and consistent");
    }

    private static void Placement()
    {
        ScreenArea[] two = [new("Left", 0, 0, 1920, 1040), new("Right", 1920, 0, 2560, 1400)];
        Check(WindowPlacement.Restore(100, 200, 400, 600, two) == (100, 200) && WindowPlacement.Restore(3000, 100, 400, 600, two) == (3000, 100),
            "positions on connected monitors are restored");
        ScreenArea[] one = [new("Left", 0, 0, 1920, 1040)];
        Check(WindowPlacement.Restore(3000, 100, 400, 600, one) is null, "a position on a disconnected monitor is not restored");
        Check(WindowPlacement.Restore(1880, 100, 400, 600, one) is null && WindowPlacement.Restore(1700, 100, 400, 600, one) == (1700, 100),
            "only enough of the title strip on screen counts (40 px is not enough, 220 px is)");
        Check(WindowPlacement.Restore(100, -30, 400, 600, one) is null && WindowPlacement.Restore(100, 1030, 400, 600, one) is null, "title bars above or below the screen are not restored");
        Check(WindowPlacement.Restore(null, 100, 400, 600, one) is null && WindowPlacement.Restore(10, 10, 400, 600, []) is null, "no saved position or no screens: default placement");
        Check(WindowPlacement.ScreenOf(1700, 10, 400, 600, two)?.Name == "Left" && WindowPlacement.ScreenOf(1800, 10, 400, 600, two)?.Name == "Right",
            "the screen holding most of the window is remembered");
    }

    private static void SettingsTests()
    {
        var d = AppSettings.FromJson("{}");
        Check(d is { GlobalHotkeys.Enabled: false, Desktop: { TrayIcon: false, MinimizeToTray: false, LaunchMinimized: false, StartWithSession: false },
                  LiveSplitServer: { Enabled: false, Port: 16834, AllowLan: false, LocalPermission: ClientPermission.Control, LanPermission: ClientPermission.Read },
                  Integration: { Enabled: false, Port: 27458, AllowLan: false, LocalPermission: ClientPermission.Read }, Statistics: { Enabled: true, RolloverTime: "06:00" } } &&
              d.GlobalHotkeys.Bindings["SplitOrStart"] == "NumPad1", "safe defaults: everything off or local; LiveSplit's hotkey defaults");
        var old = AppSettings.FromJson("""{"globalHotkeys":{"enabled":true,"bindings":{"SplitOrStart":"F1"}},"statistics":{"rolloverTime":"25:99"},"liveSplitServer":{"port":80}}""");
        Check(old.GlobalHotkeys.Bindings["SplitOrStart"] == "F1" && old.GlobalHotkeys.Bindings.ContainsKey("ToggleGlobalHotkeys") && old.Statistics.RolloverTime == "06:00" &&
              old.LiveSplitServer.Port == 1024, "older or invalid settings are completed and corrected");
        var s = new AppSettings();
        s.LiveSplitServer = new LiveSplitServerSettings { Enabled = true, AllowLan = true, ControlToken = "t1", Port = 17000 };
        s.Integration = new IntegrationApiSettings { Enabled = true, AllowLan = true, ReadToken = "r", ControlToken = "c" };
        s.Window.X = 10; s.Window.Screen = "HDMI-1";
        s.Desktop.StartWithSession = true; s.Desktop.TrayIcon = true;
        var shared = s.WithoutMachineSpecific();
        Check(shared.LiveSplitServer is { Enabled: false, AllowLan: false, ControlToken: "", Port: 17000 } && shared.Integration is { ReadToken: "", ControlToken: "", AllowLan: false } &&
              shared.Window.X is null && shared.Window.Screen == "" && !shared.Desktop.StartWithSession && shared.Desktop.TrayIcon,
            "configuration exports leave out tokens, network access, window placement and autostart");
        var back = AppSettings.FromJson(s.ToJson());
        Check(back.LiveSplitServer.ControlToken == "t1" && back.Integration.ReadToken == "r" && back.Window.Screen == "HDMI-1", "settings are saved and loaded");
    }
}
