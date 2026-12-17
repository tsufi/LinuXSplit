internal static partial class Phase13Tests
{
    private static partial IEnumerable<(string, Action)> Sections(string root) =>
    [
        ("hotkey bindings, aliases, conflicts, held keys", Hotkeys),
        ("global hotkey service: off, active, toggled, conflicts, unavailable, denied, errors", HotkeyService),
        ("remote commands through the timer pipeline", RemoteCommands),
        ("daily statistics, rollover, persistence", () => Statistics(root)),
        ("LiveSplit Server protocol, permissions, authentication, malformed input, several clients", () => LiveSplitServerTests(root)),
        ("integration API: state, events with stable ids, WebSocket clients, tokens, origins, control", () => IntegrationApiTests(root).GetAwaiter().GetResult()),
        ("theme API statistics in the sandbox", () => ThemeStatistics(root).GetAwaiter().GetResult()),
        ("firewall commands and LAN addresses", Firewall),
        ("window placement across monitor changes", Placement),
        ("settings defaults, validation and export filtering", SettingsTests),
    ];
}
