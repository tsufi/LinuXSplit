using LinuxSplit.Layout;

namespace LinuxSplit.Web;

/// <summary>
/// Built-in Split Ring web layouts ("builtin:&lt;id&gt;"). They are ordinary layout documents, rendered by the same
/// evaluator as native layouts, and can be copied into the Layout Editor to customise. They are only used when a
/// display selects them; the user's own timer layouts are never restyled.
/// </summary>
public static class BuiltinWebLayouts
{
    private const string Void = "#FF050506", Panel = "#FF0E0E11", Ember = "#FF3A0F16", Red = "#FFFF2A3D", Text = "#FFF2F2F5",
        Muted = "#FF8E8E99", Ahead = "#FF3DFFA0", Gold = "#FFFFD23F", Mono = "JetBrains Mono";

    public static readonly IReadOnlyList<(string Id, string Name, string Description)> All =
    [
        ("classic", "Classic", "Title, splits, timer, previous segment and sum of best."),
        ("minimal", "Minimal timer", "Just the timer."),
        ("obs-timer", "Transparent OBS timer", "Timer and delta on a transparent background."),
        ("full-splits", "Full splits overlay", "All splits with subsplit sections, segment times and deltas."),
        ("horizontal", "Horizontal streaming bar", "Title, current splits and timer in one row."),
    ];

    private static LayoutStyle Style(bool transparent) => new()
    {
        FontFamily = Mono, FontSize = 15, TextColor = Text, AheadColor = Ahead, BehindColor = Red, GoldColor = Gold,
        PausedColor = Muted, NotRunningColor = Muted, PersonalBestColor = "#FF6FC3FF",
        Background = transparent ? new Background { Color1 = "#00000000" } : new Background { Kind = BackgroundKind.VerticalGradient, Color1 = Panel, Color2 = Void },
    };

    public static LayoutDocument? Create(string id) => id switch
    {
        "classic" => new LayoutDocument
        {
            Name = "Split Ring Classic", Width = 340, Style = Style(false),
            Components =
            [
                new TitleComponent(),
                new SeparatorComponent { Color = "#40FF2A3D" },
                new SplitsComponent { CurrentSplitColor = Ember, VisibleSplits = 10 },
                new SeparatorComponent { Color = "#40FF2A3D" },
                new TimerComponent { Decimals = 2 },
                new PreviousSegmentComponent(),
                new SumOfBestComponent(),
            ],
        },
        "minimal" => new LayoutDocument
        {
            Name = "Split Ring Minimal", Width = 300, Style = Style(false),
            Components = [new TimerComponent { Decimals = 2, TimerFontSize = 48 }],
        },
        "obs-timer" => new LayoutDocument
        {
            Name = "Split Ring OBS Timer", Width = 320, Style = Style(true),
            Components = [new TimerComponent { Decimals = 2, TimerFontSize = 52 }, new DeltaComponent { Label = "Delta" }],
        },
        "full-splits" => new LayoutDocument
        {
            Name = "Split Ring Full Splits", Width = 380, Style = Style(false),
            Components =
            [
                new TitleComponent(),
                new SubsplitsComponent { CurrentSplitColor = Ember, ShowSegmentTime = true, VisibleSplits = 30, HeaderColor = "#30FF2A3D" },
                new SeparatorComponent { Color = "#40FF2A3D" },
                new TimerComponent { Decimals = 2 },
                new SumOfBestComponent(),
            ],
        },
        "horizontal" => new LayoutDocument
        {
            Name = "Split Ring Horizontal", Width = 300, Direction = LayoutDirection.Horizontal, Style = Style(false),
            Components =
            [
                new TitleComponent { ShowAttemptCount = false },
                new SplitsComponent { CurrentSplitColor = Ember, VisibleSplits = 3, AutoFill = false, UpcomingSplits = 1 },
                new TimerComponent { Decimals = 1, TimerFontSize = 34 },
            ],
        },
        _ => null,
    };
}

/// <summary>What a browser display cannot show like the desktop does (shown in the Web Display Manager).</summary>
public static class WebCompatibility
{
    public static IReadOnlyList<string> Report(LayoutDocument layout) =>
    [
        .. layout.Components.Select((c, i) => !c.Enabled ? null : c switch
        {
            UnsupportedComponent u => $"#{i + 1}: LiveSplit component \"{Path.GetFileName(u.OriginalPath)}\" is not supported; " +
                                      (u.ShowPlaceholder ? "a placeholder line is shown." : "it is hidden."),
            ManualGameTimeComponent => $"#{i + 1}: Manual Game Time input is read-only in browsers (enter times in LinuXSplit).",
            _ => null,
        }).OfType<string>(),
        .. layout.Style.Background.Kind == BackgroundKind.Image && !File.Exists(layout.Style.Background.ImagePath)
            ? ["The layout's background image file is missing."] : Array.Empty<string>(),
    ];
}
