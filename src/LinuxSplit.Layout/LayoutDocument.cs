using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LinuxSplit.Layout;

public enum LayoutDirection { Vertical, Horizontal }
/// <summary>
/// Solid colour, gradients, image, LiveSplit's alternating split rows (Color1 / Color2 per row; split lists only) and
/// LiveSplit's timer backgrounds coloured from the timer's ahead/behind colour (Timer only; others draw them as Solid/gradients).
/// </summary>
public enum BackgroundKind { Solid, VerticalGradient, HorizontalGradient, Image, Alternating, PlainDelta, VerticalDelta, HorizontalDelta }
/// <summary>How a background image covers its area: Fill (crop to cover, LiveSplit's behaviour), Fit (whole image), Stretch, Center (original size), Tile.</summary>
public enum ImageFit { Fill, Fit, Stretch, Center, Tile }
public enum ImageAlign { Center, Top, Bottom, Left, Right }
public enum VerticalAlign { Top, Center, Bottom }
public enum TimerSource { Current, RealTime, GameTime }
public enum TextAlign { Left, Center, Right }
/// <summary>What happens to text wider than its space: shrink (down to MinFontScale) then cut with "…", only "…", or clip.</summary>
public enum TextOverflow { ShrinkThenEllipsis, Ellipsis, Clip }
public enum ComparisonTimeType { FinalTime, CurrentSplit, CurrentSegment }
/// <summary>Which units the timer always shows: Automatic 15.23 → 1:25.43 → 1:25:43.82; Minutes 0:15.23; Hours 0:00:15.23.</summary>
public enum TimeDigits { Automatic, Minutes, Hours }
/// <summary>LiveSplit's title alignment: Auto centres the text unless a game icon is shown.</summary>
public enum TitleAlignment { Auto, Left, Center }
/// <summary>Whether a layout keeps the timer window above other windows (LiveSplit stores this in the layout).</summary>
public enum WindowTopmost { UseAppSetting, Always, Never }

/// <summary>
/// A font: family (empty = inherited; Windows fonts fall back to similar installed fonts), size in pixels (0 =
/// inherited) and style.
/// </summary>
public sealed class FontSpec
{
    [Description("Font family (empty = inherited)")] public string Family { get; set; } = "";
    [Description("Size in pixels (0 = inherited)")] public double Size { get; set; }
    public bool Bold { get; set; }
    public bool Italic { get; set; }

    public FontSpec Clone() => (FontSpec)MemberwiseClone();
}

/// <summary>A background: solid colour, two-colour gradient, or image (with a colour behind it).</summary>
public sealed class Background
{
    public BackgroundKind Kind { get; set; } = BackgroundKind.Solid;
    [Description("Colour (#RRGGBB or #AARRGGBB)")] public string Color1 { get; set; } = "#FF0F0F0F";
    [Description("Second gradient colour")] public string Color2 { get; set; } = "#FF1C1C1C";
    [Description("Image file (absolute path; not exported in shared configs)")] public string ImagePath { get; set; } = "";
    [Description("Image opacity (0-1)")] [System.ComponentModel.DataAnnotations.Range(0, 1)] public double ImageOpacity { get; set; } = 1;
    /// <summary>LiveSplit's ImageBlur (0-1): a Gaussian blur of ImageBlur × 10 image pixels (see <see cref="LayoutImages.BlurSigma"/>).</summary>
    [Description("Image blur (0-1)")] [System.ComponentModel.DataAnnotations.Range(0, 1)] public double ImageBlur { get; set; }
    [Description("Fill: crop to cover the area (LiveSplit). Fit: the whole image. Stretch. Center: original size. Tile: repeated.")]
    public ImageFit ImageFit { get; set; } = ImageFit.Fill;
    [Description("Which part stays visible when the image is cropped or smaller than the area")] public ImageAlign ImageAlign { get; set; } = ImageAlign.Center;

    public Background Clone() => (Background)MemberwiseClone();
}

/// <summary>Layout-wide style. Components inherit it unless they override a value.</summary>
public sealed class LayoutStyle
{
    /// <summary>Settings from a newer LinuXSplit that this version does not know: kept and written back unchanged (not shared in exports).</summary>
    [Browsable(false)][JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
    [Description("Text font (names, labels, title)")] public string FontFamily { get; set; } = "";
    [Description("Text font size in pixels")] public double FontSize { get; set; } = 14;
    [Description("Text font bold")] public bool FontBold { get; set; }
    [Description("Text font italic")] public bool FontItalic { get; set; }
    [Description("Font for split times and deltas (empty family = text font, size 0 = text size)")] public FontSpec TimesFont { get; set; } = new();
    [Description("Font for the timer (empty family = text font; the size is set on the timer)")] public FontSpec TimerFont { get; set; } = new() { Bold = true };
    public string TextColor { get; set; } = "#FFFFFFFF";
    [Description("Ahead and gaining time")] public string AheadColor { get; set; } = "#FF00CC36";
    [Description("Ahead but losing time")] public string AheadLosingColor { get; set; } = "#FF52CC73";
    [Description("Behind but gaining time")] public string BehindGainingColor { get; set; } = "#FFCC5C52";
    [Description("Behind and losing time")] public string BehindColor { get; set; } = "#FFCC1200";
    [Description("Best segment colour")] public string GoldColor { get; set; } = "#FFD8AF1F";
    [Description("Colour best segments with the best segment colour")] public bool ShowBestSegments { get; set; } = true;
    [Description("Best segments cycle through rainbow colours (like LiveSplit)")] public bool UseRainbowColor { get; set; }
    [Description("Text shadows (1 and 2 px down and right, like LiveSplit)")] public bool DropShadows { get; set; }
    public string ShadowColor { get; set; } = "#80000000";
    [Description("Text outline colour (transparent = no outline; LiveSplit's outline width: 2.1 px + 5.5 % of the text size)")]
    public string TextOutlineColor { get; set; } = "#00000000";
    public string PausedColor { get; set; } = "#FF7A7A7A";
    public string NotRunningColor { get; set; } = "#FFACACAC";
    public string PersonalBestColor { get; set; } = "#FF16A6FF";
    public TextOverflow Overflow { get; set; } = TextOverflow.ShrinkThenEllipsis;
    [Description("Smallest automatic font scale for long text (0.5-1)")] public double MinFontScale { get; set; } = 0.75;
    public Background Background { get; set; } = new();
    [Description("Opacity of the whole layout (0.1-1; LiveSplit's window opacity). With a transparent window the desktop shows through.")]
    [System.ComponentModel.DataAnnotations.Range(0.1, 1)] public double Opacity { get; set; } = 1;
    [Description("Border around the layout (transparent = none)")] public string BorderColor { get; set; } = "#00000000";
    [Description("Layout border thickness in pixels")] public double BorderThickness { get; set; }
    [Description("Space around all components in pixels")] public double LayoutPadding { get; set; }
    [Description("Space between components in pixels")] public double ComponentSpacing { get; set; }
    [Description("Left and right space inside components in pixels")] public double ContentInset { get; set; } = 6;
    [Description("Space between a row's columns (label and value, split columns) in pixels")] public double CellSpacing { get; set; } = 8;
}

/// <summary>
/// One component of a classic layout. Subclasses hold type-specific settings. Every public, settable property of a
/// simple type (string, number, bool, enum) is editable generically, so editors need no per-type code.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(TitleComponent), "title")]
[JsonDerivedType(typeof(SplitsComponent), "splits")]
[JsonDerivedType(typeof(TimerComponent), "timer")]
[JsonDerivedType(typeof(PreviousSegmentComponent), "previousSegment")]
[JsonDerivedType(typeof(SumOfBestComponent), "sumOfBest")]
[JsonDerivedType(typeof(TextComponent), "text")]
[JsonDerivedType(typeof(SeparatorComponent), "separator")]
[JsonDerivedType(typeof(AutosplitterStatusComponent), "autosplitterStatus")]
[JsonDerivedType(typeof(DeltaComponent), "delta")]
[JsonDerivedType(typeof(SubsplitsComponent), "subsplits")]
[JsonDerivedType(typeof(ComparisonTimeComponent), "comparisonTime")]
[JsonDerivedType(typeof(ManualGameTimeComponent), "manualGameTime")]
[JsonDerivedType(typeof(GraphComponent), "graph")]
[JsonDerivedType(typeof(PossibleTimeSaveComponent), "possibleTimeSave")]
[JsonDerivedType(typeof(RunPredictionComponent), "runPrediction")]
[JsonDerivedType(typeof(TotalPlaytimeComponent), "totalPlaytime")]
[JsonDerivedType(typeof(CurrentComparisonComponent), "currentComparison")]
[JsonDerivedType(typeof(CurrentTimingMethodComponent), "currentTimingMethod")]
[JsonDerivedType(typeof(BlankSpaceComponent), "blankSpace")]
[JsonDerivedType(typeof(DetailedTimerComponent), "detailedTimer")]
[JsonDerivedType(typeof(CounterComponent), "counter")]
[JsonDerivedType(typeof(HotkeyIndicatorComponent), "hotkeyIndicator")]
[JsonDerivedType(typeof(PbChanceComponent), "pbChance")]
[JsonDerivedType(typeof(SoundComponent), "sound")]
[JsonDerivedType(typeof(UnsupportedComponent), "unsupported")]
public abstract class LayoutComponent
{
    /// <summary>Settings from a newer LinuXSplit that this version does not know: kept and written back unchanged (not shared in exports).</summary>
    [Browsable(false)][JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
    [JsonIgnore] public abstract string DisplayName { get; }
    /// <summary>Off hides the component everywhere (desktop, web, previews) and keeps its settings; LiveSplit export omits it.</summary>
    [Browsable(false)] public bool Enabled { get; set; } = true;
    [Description("Font size override (0 = layout default)")] public double FontSize { get; set; }
    [Description("Text colour override (empty = layout default)")] public string TextColor { get; set; } = "";
    [Description("Extra vertical padding in pixels")] public double Padding { get; set; } = 2;
    public Background? Background { get; set; }
    [Description("Own text font (family, size and style) instead of the layout's")] public FontSpec? Font { get; set; }
    [Description("Own times font (values, split times, deltas) instead of the layout's times font")] public FontSpec? TimesFont { get; set; }
    [Description("Value colour of label/value components (empty = text colour; ahead/behind colours still apply)")] public string ValueColor { get; set; } = "";
    [Description("Text shadow colour (empty = layout setting; transparent = no shadow)")] public string ShadowColor { get; set; } = "";
    [Description("Text outline colour (empty = layout setting; transparent = no outline)")] public string OutlineColor { get; set; } = "";
    [Description("Opacity of this component (0.1-1)")] [System.ComponentModel.DataAnnotations.Range(0.1, 1)] public double Opacity { get; set; } = 1;
    [Description("Border colour (empty or transparent = none)")] public string BorderColor { get; set; } = "";
    [Description("Border thickness in pixels")] public double BorderThickness { get; set; }
    [Description("Minimum height in pixels (0 = from the content)")] public double MinHeight { get; set; }
    [Description("Where the content sits when the component is taller than it")] public VerticalAlign VerticalAlign { get; set; } = VerticalAlign.Top;
    [Description("Width in a horizontal layout in pixels (0 = an equal share)")] public double HorizontalWidth { get; set; }
    /// <summary>The LiveSplit component settings this component was imported from: export keeps unchanged and unknown values.</summary>
    [Browsable(false)] public string LiveSplitXml { get; set; } = "";

    public LayoutComponent Clone()
    {
        var json = JsonSerializer.Serialize(this, LayoutJson.Options);
        return JsonSerializer.Deserialize<LayoutComponent>(json, LayoutJson.Options)!;
    }
}

public sealed class TitleComponent : LayoutComponent
{
    public override string DisplayName => "Title";
    public bool ShowGame { get; set; } = true;
    public bool ShowCategory { get; set; } = true;
    public bool ShowAttemptCount { get; set; } = true;
    [Description("Finished runs (shown as finished/attempts when both are on)")] public bool ShowFinishedRunsCount { get; set; }
    [Description("Show the splits file's game icon")] public bool ShowGameIcon { get; set; } = true;
    [Description("Game and category on one line (off = two lines, like LiveSplit)")] public bool SingleLine { get; set; } = true;
    public TitleAlignment Alignment { get; set; } = TitleAlignment.Auto;
    [Description("Append the run's variables (from the splits file) to the category")] public bool ShowVariables { get; set; }
    public bool ShowPlatform { get; set; }
    public bool ShowRegion { get; set; }
}

public sealed class SplitsComponent : LayoutComponent, ISplitList
{
    public override string DisplayName => "Splits";
    [Description("Number of split rows shown when AutoFill is off")] public int VisibleSplits { get; set; } = 10;
    [Description("Automatically fill the window height with as many splits as fit (off = fixed VisibleSplits)")] public bool AutoFill { get; set; } = true;
    [Description("Upcoming splits kept visible below the current one")] public int UpcomingSplits { get; set; } = 1;
    public bool AlwaysShowLastSplit { get; set; } = true;
    public bool ShowDelta { get; set; } = true;
    public bool ShowSegmentTime { get; set; }
    public string CurrentSplitColor { get; set; } = "#FF3373F4";
    [Description("Bottom colour of the current split's gradient (empty = solid)")] public string CurrentSplitColor2 { get; set; } = "";
    [Description("Show names without LiveSplit's subsplit notation (leading '-', {Section})")] public bool CleanSubsplitNames { get; set; } = true;
    [Description("Show a row with column labels (+/-, Segment, Time) above the splits")] public bool ShowColumnLabels { get; set; }
    [Description("Delta at the right edge and the split time left of it (LiveSplit column order)")] public bool DeltaRightmost { get; set; }
    [Description("Row height in pixels (0 = from the font size)")] public double RowHeight { get; set; }
    [Description("Show segment icons from the splits file")] public bool ShowIcons { get; set; } = true;
    [Description("Icon size in pixels")] public double IconSize { get; set; } = 24;
    [Description("Own columns instead of Show Delta / Show Segment Time (the first column is the rightmost, as in LiveSplit)")]
    public List<SplitColumn>? Columns { get; set; }
    [Description("Name on the first row, the columns on a second row")] public bool TwoRows { get; set; }
    [Description("Split time decimals (0-3)")] public int SplitTimeDecimals { get; set; }
    [Description("Delta decimals (0-3)")] public int DeltaDecimals { get; set; } = 1;
    [Description("No delta decimals once a delta is a minute or more")] public bool DeltaDropDecimals { get; set; }
    [Description("Segment time decimals (0-3)")] public int SegmentTimeDecimals { get; set; } = 1;
    [Description("Times of finished splits (empty = text colour)")] public string BeforeTimesColor { get; set; } = "";
    [Description("Times of the current split (empty = text colour)")] public string CurrentTimesColor { get; set; } = "";
    [Description("Times of upcoming splits (empty = text colour)")] public string AfterTimesColor { get; set; } = "";
    [Description("Live delta of the current split in custom columns (empty = text colour)")] public string DeltasColor { get; set; } = "";
}

/// <summary>The column and time display settings shared by the Splits and Subsplits components (one column engine for both).</summary>
public interface ISplitList
{
    bool ShowDelta { get; set; }
    bool ShowSegmentTime { get; set; }
    bool DeltaRightmost { get; set; }
    bool ShowColumnLabels { get; set; }
    List<SplitColumn>? Columns { get; set; }
    bool TwoRows { get; set; }
    int SplitTimeDecimals { get; set; }
    int DeltaDecimals { get; set; }
    bool DeltaDropDecimals { get; set; }
    int SegmentTimeDecimals { get; set; }
    string BeforeTimesColor { get; set; }
    string CurrentTimesColor { get; set; }
    string AfterTimesColor { get; set; }
    string DeltasColor { get; set; }
    double RowHeight { get; set; }
}

/// <summary>What a split column shows before its segment is reached (livesplit-core's ColumnStartWith).</summary>
public enum ColumnStartWith { Empty, ComparisonTime, ComparisonSegmentTime, PossibleTimeSave }

/// <summary>What replaces it once the update trigger is met (livesplit-core's ColumnUpdateWith).</summary>
public enum ColumnUpdateWith { DontUpdate, SplitTime, Delta, DeltaWithFallback, SegmentTime, SegmentDelta, SegmentDeltaWithFallback }

/// <summary>
/// When the value is replaced (livesplit-core's ColumnUpdateTrigger): as soon as the segment starts, once the live delta
/// is shown (Contextual: losing time against the comparison or the best segment), or once the segment is split.
/// </summary>
public enum ColumnUpdateTrigger { OnStartingSegment, Contextual, OnEndingSegment }

/// <summary>
/// A split list column (livesplit-core's time column; LiveSplit 1.8's six column types are fixed combinations, see
/// <see cref="FromLiveSplit"/>). Comparison "" or "Current Comparison" and timing method Current follow the timer.
/// </summary>
public sealed class SplitColumn
{
    public string Name { get; set; } = "Column";
    public ColumnStartWith StartWith { get; set; } = ColumnStartWith.Empty;
    public ColumnUpdateWith UpdateWith { get; set; } = ColumnUpdateWith.DontUpdate;
    public ColumnUpdateTrigger UpdateTrigger { get; set; } = ColumnUpdateTrigger.Contextual;
    public string Comparison { get; set; } = "Current Comparison";
    public TimerSource TimingMethod { get; set; } = TimerSource.Current;
    /// <summary>A LiveSplit custom variable column (its name); shown empty, kept for export.</summary>
    [Browsable(false)] public string Variable { get; set; } = "";

    /// <summary>LiveSplit 1.8's column types (livesplit-core's layout parser uses the same combinations).</summary>
    public static readonly IReadOnlyList<(string Type, ColumnStartWith Start, ColumnUpdateWith Update, ColumnUpdateTrigger Trigger)> LiveSplitTypes =
    [
        ("Delta", ColumnStartWith.Empty, ColumnUpdateWith.Delta, ColumnUpdateTrigger.Contextual),
        ("SplitTime", ColumnStartWith.ComparisonTime, ColumnUpdateWith.SplitTime, ColumnUpdateTrigger.OnEndingSegment),
        ("DeltaorSplitTime", ColumnStartWith.ComparisonTime, ColumnUpdateWith.DeltaWithFallback, ColumnUpdateTrigger.Contextual),
        ("SegmentDelta", ColumnStartWith.Empty, ColumnUpdateWith.SegmentDelta, ColumnUpdateTrigger.Contextual),
        ("SegmentTime", ColumnStartWith.ComparisonSegmentTime, ColumnUpdateWith.SegmentTime, ColumnUpdateTrigger.OnEndingSegment),
        ("SegmentDeltaorSegmentTime", ColumnStartWith.ComparisonSegmentTime, ColumnUpdateWith.SegmentDeltaWithFallback, ColumnUpdateTrigger.Contextual),
    ];

    /// <summary>A column of a LiveSplit type (unknown types become a split time column).</summary>
    public static SplitColumn FromLiveSplit(string name, string type, string comparison = "Current Comparison", TimerSource method = TimerSource.Current)
    {
        var t = LiveSplitTypes.FirstOrDefault(x => x.Type == type);
        if (t.Type is null) t = LiveSplitTypes[1];
        return new SplitColumn { Name = name, StartWith = t.Start, UpdateWith = t.Update, UpdateTrigger = t.Trigger, Comparison = comparison, TimingMethod = method };
    }

    /// <summary>The LiveSplit type of this column: the exact combination, else the type with the same update value.</summary>
    public string LiveSplitType
    {
        get
        {
            if (Variable.Length > 0) return "CustomVariable";
            foreach (var t in LiveSplitTypes)
                if (t.Start == StartWith && t.Update == UpdateWith && t.Trigger == UpdateTrigger) return t.Type;
            return UpdateWith switch
            {
                ColumnUpdateWith.Delta => "Delta",
                ColumnUpdateWith.DeltaWithFallback => "DeltaorSplitTime",
                ColumnUpdateWith.SegmentDelta => "SegmentDelta",
                ColumnUpdateWith.SegmentDeltaWithFallback => "SegmentDeltaorSegmentTime",
                ColumnUpdateWith.SegmentTime => "SegmentTime",
                _ => StartWith is ColumnStartWith.ComparisonSegmentTime or ColumnStartWith.PossibleTimeSave ? "SegmentTime" : "SplitTime",
            };
        }
    }

    /// <summary>The legacy columns (Show Delta / Show Segment Time / Delta Rightmost) as LiveSplit columns.</summary>
    public static List<SplitColumn> Legacy(bool delta, bool segment, bool deltaRightmost)
    {
        var leftToRight = new List<SplitColumn>();
        if (delta && !deltaRightmost) leftToRight.Add(FromLiveSplit("+/-", "Delta"));
        if (segment) leftToRight.Add(FromLiveSplit("Segment", "SegmentTime"));
        leftToRight.Add(FromLiveSplit("Time", "SplitTime"));
        if (delta && deltaRightmost) leftToRight.Add(FromLiveSplit("+/-", "Delta"));
        leftToRight.Reverse(); // LiveSplit order: the first column is the rightmost
        return leftToRight;
    }
}

/// <summary>
/// LiveSplit Classic's Subsplits view: sections from the subsplit naming convention. The active section is expanded
/// (heading plus indented subsplits), others are collapsed to one row with the section's time. Sections can be
/// toggled by clicking. Purely presentational: segment data and indexes are never changed.
/// </summary>
public sealed class SubsplitsComponent : LayoutComponent, ISplitList
{
    public override string DisplayName => "Subsplits";
    [Description("Number of rows shown when AutoFill is off")] public int VisibleSplits { get; set; } = 12;
    [Description("Automatically fill the window height with as many rows as fit (off = fixed VisibleSplits)")] public bool AutoFill { get; set; } = true;
    [Description("Upcoming rows kept visible below the current one")] public int UpcomingSplits { get; set; } = 1;
    public bool AlwaysShowLastSplit { get; set; } = true;
    [Description("Expand every section")] public bool AlwaysShowSubsplits { get; set; }
    [Description("Show only the active section")] public bool OnlyCurrentSection { get; set; }
    [Description("Show a heading row above an expanded section")] public bool ShowHeader { get; set; } = true;
    [Description("Show the section's delta or comparison time on its heading")] public bool HeaderTimes { get; set; } = true;
    [Description("Show the section's name on its heading")] public bool HeaderText { get; set; } = true;
    [Description("Comparison of the heading's times (\"Current Comparison\" follows the timer)")] public string HeaderComparison { get; set; } = "Current Comparison";
    [Description("Timing method of the heading's times (Current follows the timer)")] public TimerSource HeaderTimingMethod { get; set; } = TimerSource.Current;
    public bool ShowDelta { get; set; } = true;
    public bool ShowSegmentTime { get; set; }
    [Description("Subsplit indentation in pixels")] public double Indent { get; set; } = 14;
    [Description("Thin line between sections")] public bool SectionSeparators { get; set; } = true;
    public string SeparatorColor { get; set; } = "#30FFFFFF";
    public string CurrentSplitColor { get; set; } = "#FF3373F4";
    [Description("Bottom colour of the current split's gradient (empty = solid)")] public string CurrentSplitColor2 { get; set; } = "";
    public string HeaderColor { get; set; } = "#40FFFFFF";
    [Description("Bottom colour of the heading's gradient (empty = solid)")] public string HeaderColor2 { get; set; } = "";
    public string HeaderTextColor { get; set; } = "";
    [Description("Colour of the times on the heading (empty = text colour)")] public string HeaderTimesColor { get; set; } = "";
    [Description("Heading time decimals (0-3)")] public int HeaderDecimals { get; set; } = 1;
    [Description("Live section timer on the heading of the active section")] public bool SectionTimer { get; set; }
    public string SectionTimerColor { get; set; } = "#FF777777";
    [Description("Section timer with a light-to-dark gradient, like the timer")] public bool SectionTimerGradient { get; set; } = true;
    [Description("Section timer decimals (0-3)")] public int SectionTimerDecimals { get; set; } = 1;
    [Description("Show a row with column labels (+/-, Segment, Time) above the splits")] public bool ShowColumnLabels { get; set; }
    [Description("Delta at the right edge and the split time left of it (LiveSplit column order)")] public bool DeltaRightmost { get; set; }
    [Description("Row height in pixels (0 = from the font size)")] public double RowHeight { get; set; }
    [Description("Show segment icons from the splits file")] public bool ShowIcons { get; set; } = true;
    [Description("Show the section's icon on its heading and collapsed row")] public bool ShowSectionIcon { get; set; } = true;
    [Description("Show the icon of a section's last split")] public bool ShowIconSectionSplit { get; set; } = true;
    [Description("Icon size in pixels")] public double IconSize { get; set; } = 24;
    [Description("Heading font size (0 = layout default)")] public double HeaderFontSize { get; set; }
    public bool HeaderBold { get; set; } = true;
    [Description("Subsplit text colour (empty = layout default)")] public string SubsplitTextColor { get; set; } = "";
    [Description("Background of subsplit rows (empty = none)")] public string SubsplitColor { get; set; } = "";
    [Description("Bottom colour of the subsplit rows' gradient (empty = solid)")] public string SubsplitColor2 { get; set; } = "";
    [Description("Own columns instead of Show Delta / Show Segment Time (the first column is the rightmost, as in LiveSplit)")]
    public List<SplitColumn>? Columns { get; set; }
    [Description("Name on the first row, the columns on a second row")] public bool TwoRows { get; set; }
    [Description("Split time decimals (0-3)")] public int SplitTimeDecimals { get; set; }
    [Description("Delta decimals (0-3)")] public int DeltaDecimals { get; set; } = 1;
    [Description("No delta decimals once a delta is a minute or more")] public bool DeltaDropDecimals { get; set; }
    [Description("Segment time decimals (0-3)")] public int SegmentTimeDecimals { get; set; } = 1;
    [Description("Times of finished splits (empty = text colour)")] public string BeforeTimesColor { get; set; } = "";
    [Description("Times of the current split (empty = text colour)")] public string CurrentTimesColor { get; set; } = "";
    [Description("Times of upcoming splits (empty = text colour)")] public string AfterTimesColor { get; set; } = "";
    [Description("Live delta of the current split in custom columns (empty = text colour)")] public string DeltasColor { get; set; } = "";
}

public sealed class TimerComponent : LayoutComponent
{
    public override string DisplayName => "Timer";
    public TimerSource Source { get; set; } = TimerSource.Current;
    [Description("Decimal places shown (0-3). A web display set to Seconds only shows none, without changing this.")]
    [System.ComponentModel.DataAnnotations.Range(0, 3)] public int Decimals { get; set; } = 2;
    [Description("Automatic: 15.23, 1:25.43, 1:25:43.82. Minutes: always 0:15.23. Hours: always 0:00:15.23.")] public TimeDigits Format { get; set; } = TimeDigits.Automatic;
    [Description("Timer text size (0 = 2.5 × layout font size)")] public double TimerFontSize { get; set; }
    [Description("Own timer font (family and style; the size follows the timer's own size settings) instead of the layout's timer font")] public FontSpec? TimerFont { get; set; }
    public bool ShowTimingMethodLabel { get; set; }
    [Description("Timer height in pixels (0 = from the text size)")] public double Height { get; set; }
    [Description("Draw the decimals smaller than the digits")] public bool SmallDecimals { get; set; }
    [Description("Size of the smaller decimals relative to the digits (0.2-1; LiveSplit's default is 0.7)")]
    [System.ComponentModel.DataAnnotations.Range(0.2, 1)] public double DecimalsScale { get; set; } = 0.7;
    [Description("Centre the timer (off = right-aligned)")] public bool Center { get; set; }
    [Description("Light-to-dark gradient on the timer text, like LiveSplit")] public bool ShowGradient { get; set; }
    [Description("Always use the colour below instead of ahead/behind colours")] public bool OverrideColor { get; set; }
    public string Color { get; set; } = "#FFAAAAAA";
    [Description("Own colour for the decimals (off = the timer colour)")] public bool OverrideDecimalsColor { get; set; }
    public string DecimalsColor { get; set; } = "#FFFFFFFF";

    /// <summary>The decimals' size factor actually drawn (1 = same size as the digits).</summary>
    public double EffectiveDecimalsScale => SmallDecimals ? Math.Clamp(double.IsNaN(DecimalsScale) ? 0.7 : DecimalsScale, 0.2, 1) : 1;
}

/// <summary>
/// LiveSplit's label/value components (InfoTextComponent, InfoTimeComponent): a label and a value on one row, or on two
/// rows (LiveSplit's Display2Rows: the label above, the value below). The label uses the text font and
/// <see cref="LayoutComponent.TextColor"/>, the value the times font and <see cref="LayoutComponent.ValueColor"/>.
/// </summary>
public abstract class LabelValueComponent : LayoutComponent
{
    [Description("Label on the first row, the value on a second row (LiveSplit: Display 2 Rows)")] public bool TwoRows { get; set; }
    [Description("Label alignment on its own row (two rows)")] public TextAlign LabelAlign { get; set; } = TextAlign.Left;
    [Description("Value alignment on its own row (two rows)")] public TextAlign ValueAlign { get; set; } = TextAlign.Right;
}

public sealed class PreviousSegmentComponent : LabelValueComponent
{
    public override string DisplayName => "Previous Segment";
    public string Label { get; set; } = "Previous Segment";
}

public sealed class SumOfBestComponent : LabelValueComponent
{
    public override string DisplayName => "Sum of Best";
    public string Label { get; set; } = "Sum of Best";
}

public sealed class TextComponent : LabelValueComponent
{
    public override string DisplayName => "Text";
    public string Left { get; set; } = "Text";
    public string Right { get; set; } = "";
    public TextAlign Align { get; set; } = TextAlign.Left;
    [Description("Own font for the right text (LiveSplit: Font2; off = the component's text font)")] public FontSpec? Font2 { get; set; }
}

/// <summary>
/// LiveSplit's Graph: the run's delta against a comparison at every split (and live), with ahead/behind areas,
/// gridlines, fills, best-segment points and shadows. Defaults are LiveSplit's.
/// </summary>
public sealed class GraphComponent : LayoutComponent
{
    public override string DisplayName => "Graph";
    [Description("Comparison the deltas are measured against (\"Current Comparison\" follows the timer)")] public string Comparison { get; set; } = "Current Comparison";
    [Description("Graph height in pixels (vertical layouts)")][System.ComponentModel.DataAnnotations.Range(20, 600)] public double Height { get; set; } = 120;
    [Description("Graph width in pixels (horizontal layouts, LiveSplit)")][System.ComponentModel.DataAnnotations.Range(20, 1000)] public double Width { get; set; } = 180;
    [Description("Live: the graph extends to the current time and shows the current segment while behind")] public bool IsLiveGraph { get; set; } = true;
    [Description("Upside down (ahead at the top)")] public bool FlipGraph { get; set; }
    [Description("Draw best segments in the gold colour")] public bool ShowBestSegments { get; set; }
    [Description("Draw the gridlines")] public bool ShowGridlines { get; set; } = true;
    [Description("Line thickness in pixels (LiveSplit: 1.75)")][System.ComponentModel.DataAnnotations.Range(0.5, 6)] public double LineWidth { get; set; } = 1.75;
    public string BehindGraphColor { get; set; } = "#FF732828";
    public string AheadGraphColor { get; set; } = "#FF287334";
    public string GridlinesColor { get; set; } = "#50000000";
    public string PartialFillColorBehind { get; set; } = "#19FFFFFF";
    public string CompleteFillColorBehind { get; set; } = "#32FFFFFF";
    public string PartialFillColorAhead { get; set; } = "#19FFFFFF";
    public string CompleteFillColorAhead { get; set; } = "#32FFFFFF";
    public string GraphColor { get; set; } = "#FFFFFFFF";
    public string GraphGoldColor { get; set; } = "#FFD8AF1F";
    public string ShadowsColor { get; set; } = "#38000000";
    [Description("Colour of the lines above and below the graph")] public string GraphLinesColor { get; set; } = "#FFFFFFFF";
}

/// <summary>
/// LiveSplit's Possible Time Save: how much of the current segment's comparison time is above its best segment
/// (Total: the same summed over the remaining segments, the current one counted live). Never negative.
/// </summary>
public sealed class PossibleTimeSaveComponent : LabelValueComponent
{
    public override string DisplayName => Total ? "Total Possible Time Save" : "Possible Time Save";
    [Description("Label (empty = automatic, like LiveSplit)")] public string Label { get; set; } = "";
    [Description("Comparison (\"Current Comparison\" follows the timer)")] public string Comparison { get; set; } = "Current Comparison";
    [Description("Sum over the remaining segments (Total Possible Time Save)")] public bool Total { get; set; }
    [Description("Decimal places (0-3)")][System.ComponentModel.DataAnnotations.Range(0, 3)] public int Decimals { get; set; } = 2;
    [Description("No decimals once the value is a minute or more")] public bool DropDecimals { get; set; }
}

/// <summary>
/// LiveSplit's Run Prediction: "Current Pace" (the comparison's final time shifted by the current delta, or the live
/// delta once it is worse), "Best Possible Time", "Worst Possible Time" or "Predicted Time" depending on the comparison.
/// </summary>
public sealed class RunPredictionComponent : LabelValueComponent
{
    public override string DisplayName => "Current Pace";
    [Description("Label (empty = automatic, like LiveSplit)")] public string Label { get; set; } = "";
    [Description("Comparison (\"Current Comparison\" follows the timer)")] public string Comparison { get; set; } = "Current Comparison";
    [Description("Decimal places (0-3)")][System.ComponentModel.DataAnnotations.Range(0, 3)] public int Decimals { get; set; }
}

/// <summary>LiveSplit's Total Playtime: the duration of every recorded attempt (minus pauses) plus the current one.</summary>
public sealed class TotalPlaytimeComponent : LabelValueComponent
{
    public override string DisplayName => "Total Playtime";
    public string Label { get; set; } = "Total Playtime";
    [Description("Show total hours (else days, e.g. \"2d 3:04:05\")")] public bool ShowTotalHours { get; set; }
}

/// <summary>LiveSplit's Current Comparison: the name of the comparison the timer compares against.</summary>
public sealed class CurrentComparisonComponent : LabelValueComponent
{
    public override string DisplayName => "Current Comparison";
    public string Label { get; set; } = "Comparing Against";
}

/// <summary>The timing method the timer currently shows (Real Time or Game Time). LinuXSplit only; not a LiveSplit component.</summary>
public sealed class CurrentTimingMethodComponent : LabelValueComponent
{
    public override string DisplayName => "Current Timing Method";
    public string Label { get; set; } = "Timing Method";
}

/// <summary>
/// LiveSplit's Detailed Timer: the run timer and the current segment's timer, with the segment's time in two
/// comparisons (default: the current comparison and Best Segments) and optionally the split name. The upper part
/// (100 − <see cref="SegmentTimerRatio"/> %) holds the split name and the timer, the lower part the comparisons and the
/// segment timer.
/// </summary>
public sealed class DetailedTimerComponent : LayoutComponent
{
    public DetailedTimerComponent() => Padding = 0;
    public override string DisplayName => "Detailed Timer";
    [Description("Total height in pixels")][System.ComponentModel.DataAnnotations.Range(20, 1000)] public double Height { get; set; } = 75;
    [Description("Share of the height for the segment timer and comparisons, in percent")][System.ComponentModel.DataAnnotations.Range(10, 90)] public double SegmentTimerRatio { get; set; } = 40;
    public TimerSource Source { get; set; } = TimerSource.Current;
    [Description("Own timer font (family and style; the size follows the timer's own size settings) instead of the layout's timer font")] public FontSpec? TimerFont { get; set; }
    [Description("Timer decimal places (0-3)")][System.ComponentModel.DataAnnotations.Range(0, 3)] public int Decimals { get; set; } = 2;
    public TimeDigits Format { get; set; } = TimeDigits.Automatic;
    [Description("Timer digit size in pixels (0 = from the height)")] public double TimerFontSize { get; set; }
    [Description("Timer decimals relative to the digits (LiveSplit: 0.7)")][System.ComponentModel.DataAnnotations.Range(0.2, 1)] public double DecimalsScale { get; set; } = 0.7;
    [Description("Light-to-dark gradient on the timer")] public bool ShowGradient { get; set; } = true;
    [Description("Always use the colour below for the timer instead of ahead/behind colours")] public bool OverrideColor { get; set; }
    public string Color { get; set; } = "#FFAAAAAA";
    [Description("Segment timer decimal places (0-3)")][System.ComponentModel.DataAnnotations.Range(0, 3)] public int SegmentDecimals { get; set; } = 2;
    public TimeDigits SegmentFormat { get; set; } = TimeDigits.Automatic;
    [Description("Segment timer digit size in pixels (0 = from the height)")] public double SegmentTimerFontSize { get; set; }
    [Description("Segment timer decimals relative to the digits")][System.ComponentModel.DataAnnotations.Range(0.2, 1)] public double SegmentDecimalsScale { get; set; } = 0.7;
    [Description("Light-to-dark gradient on the segment timer")] public bool SegmentTimerShowGradient { get; set; } = true;
    public string SegmentTimerColor { get; set; } = "#FFAAAAAA";
    [Description("First comparison (\"Current Comparison\" follows the timer)")] public string Comparison { get; set; } = "Current Comparison";
    [Description("Second comparison")] public string Comparison2 { get; set; } = "Best Segments";
    public bool HideComparison1 { get; set; }
    public bool HideComparison2 { get; set; }
    [Description("Decimal places of the comparison segment times (0-3)")][System.ComponentModel.DataAnnotations.Range(0, 3)] public int SegmentTimesDecimals { get; set; } = 2;
    public string SegmentLabelsColor { get; set; } = "#FFFFFFFF";
    public string SegmentTimesColor { get; set; } = "#FFFFFFFF";
    [Description("Font of the comparison names (empty family = layout font)")] public FontSpec SegmentLabelsFont { get; set; } = new() { Size = 13 };
    [Description("Font of the comparison times")] public FontSpec SegmentTimesFont { get; set; } = new() { Size = 13, Bold = true };
    [Description("Show the current split's name above the comparisons")] public bool ShowSplitName { get; set; }
    public string SplitNameColor { get; set; } = "#FFFFFFFF";
    public FontSpec SplitNameFont { get; set; } = new() { Size = 15 };
}

/// <summary>
/// LiveSplit's Counter: a number changed with the Counter hotkeys (increase, decrease, reset to the initial value).
/// The count is kept while LinuXSplit runs (not saved), and starts again when another layout is loaded.
/// </summary>
public sealed class CounterComponent : LabelValueComponent
{
    public override string DisplayName => "Counter";
    public string Label { get; set; } = "Counter";
    [Description("Value at the start and after Counter: reset")] public int InitialValue { get; set; }
    [Description("Amount added or removed by the Counter hotkeys")] public int Increment { get; set; } = 1;
    [Description("Respond to the Counter hotkeys (Settings → Hotkeys)")] public bool UseHotkeys { get; set; } = true;
}

/// <summary>
/// LiveSplit One's PB Chance: how likely the Personal Best is beaten, from where the PB lies on the skill curve of the
/// remaining segments' recorded history (livesplit-core's method; no simulation or invented estimate).
/// </summary>
public sealed class PbChanceComponent : LabelValueComponent
{
    public override string DisplayName => "PB Chance";
    public string Label { get; set; } = "PB Chance";
}

/// <summary>LiveSplit's Hotkey Indicator: a thin bar in one colour while global hotkeys are on, another while they are off.</summary>
public sealed class HotkeyIndicatorComponent : LayoutComponent
{
    public HotkeyIndicatorComponent() => Padding = 0;
    public override string DisplayName => "Hotkey Indicator";
    [Description("Bar height in pixels (vertical layouts)")][System.ComponentModel.DataAnnotations.Range(1, 50)] public double Height { get; set; } = 3;
    [Description("Bar width in pixels (horizontal layouts, LiveSplit)")][System.ComponentModel.DataAnnotations.Range(1, 50)] public double Width { get; set; } = 3;
    [Description("Colour while global hotkeys are on")] public string OnColor { get; set; } = "#FF29CC54";
    [Description("Colour while global hotkeys are off or paused")] public string OffColor { get; set; } = "#FFCC3729";
}

/// <summary>LiveSplit's Blank Space: empty space of a fixed height (with the component background, if any).</summary>
public sealed class BlankSpaceComponent : LayoutComponent
{
    public BlankSpaceComponent() => Padding = 0; // the space is exactly its height
    public override string DisplayName => "Blank Space";
    [Description("Height in pixels")][System.ComponentModel.DataAnnotations.Range(0, 1000)] public double Height { get; set; } = 24;
}

public sealed class SeparatorComponent : LayoutComponent
{
    public override string DisplayName => "Separator";
    public double Thickness { get; set; } = 1;
    public string Color { get; set; } = "#40FFFFFF";
}

/// <summary>The current delta against the comparison (live while behind, else the last split's).</summary>
public sealed class DeltaComponent : LabelValueComponent
{
    public override string DisplayName => "Delta";
    [Description("Label (empty = the comparison name)")] public string Label { get; set; } = "";
}

/// <summary>
/// An imported LiveSplit component LinuXSplit cannot render (e.g. Graph). It keeps the original component path and
/// settings XML so nothing is lost and LiveSplit layout export writes it back unchanged. No DLL is ever loaded.
/// </summary>
public sealed class UnsupportedComponent : LayoutComponent
{
    public override string DisplayName => $"Unsupported: {OriginalPath}";
    public string OriginalPath { get; set; } = "";
    public string OriginalSettingsXml { get; set; } = "";
    [Description("Show a placeholder row in the layout")] public bool ShowPlaceholder { get; set; } = true;
}

/// <summary>LiveSplit's Comparison Time: the final time, current split or current segment time of a comparison.</summary>
public sealed class ComparisonTimeComponent : LabelValueComponent
{
    public override string DisplayName => "Comparison Time";
    [Description("Label (empty = automatic)")] public string Label { get; set; } = "";
    public ComparisonTimeType TimeType { get; set; } = ComparisonTimeType.FinalTime;
    [Description("Current Comparison or any comparison name (Personal Best, Best Segments, Average Segments, a custom comparison…)")] public string Comparison { get; set; } = "Current Comparison";
    [Description("Decimal places (0-3)")] public int Decimals { get; set; }
    [Description("Timing method of the comparison time (Current follows the timer)")] public TimerSource TimingMethod { get; set; } = TimerSource.Current;
}

/// <summary>
/// LiveSplit's Manual Game Time: game time is entered by typing a time and pressing Enter, which sets game time and
/// splits. With <see cref="UseSegmentTimes"/> the entry is the segment's time (added to the previous split's game time).
/// Game time does not run on its own while this component is in the layout.
/// </summary>
public sealed class ManualGameTimeComponent : LayoutComponent
{
    public override string DisplayName => "Manual Game Time";
    public string Label { get; set; } = "Game Time Input";
    [Description("Entries are segment times (else cumulative split times)")] public bool UseSegmentTimes { get; set; } = true;
}

/// <summary>LiveSplit's Sound Effects events, in LiveSplit's order (the names of its settings elements).</summary>
public enum SoundEvent
{
    Split, SplitAheadGaining, SplitAheadLosing, SplitBehindGaining, SplitBehindLosing, BestSegment, UndoSplit, SkipSplit,
    PersonalBest, NotAPersonalBest, Reset, Pause, Resume, StartTimer,
}

/// <summary>The sound of one event: files (one is picked at random among those that exist) and the event's volume.</summary>
public sealed class SoundSetting
{
    public SoundEvent Event { get; set; }
    public List<string> Files { get; set; } = [];
    [System.ComponentModel.DataAnnotations.Range(0, 100)] public int Volume { get; set; } = 100;
}

/// <summary>
/// LiveSplit's Sound Effects: plays a sound when the timer starts, splits (by how the split went), skips, undoes,
/// pauses, resumes, resets or finishes. Invisible. Only timer events play sounds (never displays or previews); the
/// Layout Editor can test a sound explicitly.
/// </summary>
public sealed class SoundComponent : LayoutComponent
{
    public SoundComponent() => Padding = 0;
    public override string DisplayName => "Sound Effects";
    [Description("Volume of all sounds (0-100)")][System.ComponentModel.DataAnnotations.Range(0, 100)] public int GeneralVolume { get; set; } = 100;
    [Browsable(false)] public List<SoundSetting> Sounds { get; set; } = Enum.GetValues<SoundEvent>().Select(e => new SoundSetting { Event = e }).ToList();
    /// <summary>LiveSplit's output device number (Windows); kept for export, LinuXSplit uses the default output.</summary>
    [Browsable(false)] public int OutputDevice { get; set; }

    /// <summary>The setting of <paramref name="e"/> (an empty one if the layout has none; read only).</summary>
    public SoundSetting Of(SoundEvent e) => Sounds.FirstOrDefault(x => x.Event == e) ?? new SoundSetting { Event = e };

    /// <summary>The stored setting of <paramref name="e"/>, added if missing (for editing).</summary>
    public SoundSetting Edit(SoundEvent e)
    {
        var s = Sounds.FirstOrDefault(x => x.Event == e);
        if (s is null) Sounds.Add(s = new SoundSetting { Event = e });
        return s;
    }
}

/// <summary>Shows whether the autosplitter is attached (process, version) and the last script error.</summary>
public sealed class AutosplitterStatusComponent : LayoutComponent
{
    public override string DisplayName => "Autosplitter Status";
    public bool ShowWhenDetached { get; set; } = true;
}

/// <summary>
/// A renderer-independent classic layout: an ordered component list plus layout-wide style. Serialised as versioned
/// JSON; consumed by the native renderer now and a browser renderer later (Phase 7).
/// </summary>
public sealed class LayoutDocument
{
    /// <summary>Settings from a newer LinuXSplit that this version does not know: kept and written back unchanged (not shared in exports).</summary>
    [Browsable(false)][JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
    /// <summary>2: AutoFill split lists (version-1 layouts are migrated to AutoFill on when loaded).</summary>
    /// <summary>3: split display settings and custom columns (Splits); 4: the same for Subsplits.</summary>
    public const int CurrentSchemaVersion = 4;
    public const int MaxSplitColumns = 20;
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string Name { get; set; } = "Default";
    public LayoutDirection Direction { get; set; } = LayoutDirection.Vertical;
    [Description("Window width in pixels (vertical layouts)")] public double Width { get; set; } = 300;
    [Description("Keep the timer above other windows (Use app setting = Settings window)")] public WindowTopmost AlwaysOnTop { get; set; } = WindowTopmost.UseAppSetting;
    [Description("Clicks go through the timer window while the timer runs and another window is active (X11/XWayland and Windows)")]
    public bool MousePassThroughWhileRunning { get; set; }
    /// <summary>The LiveSplit layout this was imported from (without components): export keeps unchanged and unknown values.</summary>
    [Browsable(false)] public string LiveSplitXml { get; set; } = "";
    /// <summary>LiveSplit units per pixel at import (LiveSplit scales the whole layout to its window); export divides by it.</summary>
    [Browsable(false)] public double LiveSplitScale { get; set; } = 1;
    /// <summary>The imported components' total LiveSplit height (units); export only adjusts the window height when it changes.</summary>
    [Browsable(false)] public double LiveSplitHeightUnits { get; set; }
    public LayoutStyle Style { get; set; } = new();
    public List<LayoutComponent> Components { get; set; } = [];

    public static readonly string[] ComponentTypes =
        ["title", "splits", "subsplits", "comparisonTime", "manualGameTime", "timer", "previousSegment", "sumOfBest", "delta", "text", "separator", "autosplitterStatus", "graph",
         "possibleTimeSave", "totalPossibleTimeSave", "runPrediction", "totalPlaytime", "currentComparison", "currentTimingMethod", "blankSpace", "detailedTimer", "counter", "hotkeyIndicator", "pbChance", "sound"];

    public static LayoutComponent CreateComponent(string type) => type switch
    {
        "title" => new TitleComponent(),
        "splits" => new SplitsComponent(),
        "timer" => new TimerComponent(),
        "previousSegment" => new PreviousSegmentComponent(),
        "sumOfBest" => new SumOfBestComponent(),
        "text" => new TextComponent(),
        "separator" => new SeparatorComponent(),
        "autosplitterStatus" => new AutosplitterStatusComponent(),
        "delta" => new DeltaComponent(),
        "subsplits" => new SubsplitsComponent(),
        "comparisonTime" => new ComparisonTimeComponent(),
        "manualGameTime" => new ManualGameTimeComponent(),
        "graph" => new GraphComponent(),
        "possibleTimeSave" => new PossibleTimeSaveComponent(),
        "totalPossibleTimeSave" => new PossibleTimeSaveComponent { Total = true },
        "runPrediction" => new RunPredictionComponent(),
        "totalPlaytime" => new TotalPlaytimeComponent(),
        "currentComparison" => new CurrentComparisonComponent(),
        "currentTimingMethod" => new CurrentTimingMethodComponent(),
        "blankSpace" => new BlankSpaceComponent(),
        "detailedTimer" => new DetailedTimerComponent(),
        "counter" => new CounterComponent(),
        "hotkeyIndicator" => new HotkeyIndicatorComponent(),
        "pbChance" => new PbChanceComponent(),
        "sound" => new SoundComponent(),
        _ => throw new ArgumentException($"Unknown component type '{type}'."),
    };

    /// <summary>LiveSplit's default layout: title, splits, timer, previous segment, sum of best.</summary>
    public static LayoutDocument CreateDefault() => new()
    {
        Components =
        [
            new TitleComponent(), new SplitsComponent(), new TimerComponent(), new PreviousSegmentComponent(),
            new SumOfBestComponent(), new AutosplitterStatusComponent(),
        ],
    };

    public string ToJson() => JsonSerializer.Serialize(this, LayoutJson.Options);

    /// <summary>Parses and validates; throws <see cref="LayoutFormatException"/> with a readable reason.</summary>
    public static LayoutDocument FromJson(string json)
    {
        LayoutDocument? doc;
        try { doc = JsonSerializer.Deserialize<LayoutDocument>(MigrateTimers(json), LayoutJson.Options); }
        catch (JsonException ex) { throw new LayoutFormatException($"Invalid layout JSON: {ex.Message}"); }
        if (doc is null) throw new LayoutFormatException("Empty layout.");
        if (doc.SchemaVersion > CurrentSchemaVersion)
            throw new LayoutFormatException($"Layout schema {doc.SchemaVersion} is newer than supported ({CurrentSchemaVersion}).");
        if (doc.SchemaVersion < 2)
        {
            // Version 1 stored AutoFill = false only as a default (imported layouts); responsive lists are the new default.
            foreach (var c in doc.Components)
            {
                if (c is SplitsComponent sp) sp.AutoFill = true;
                if (c is SubsplitsComponent ss) ss.AutoFill = true;
            }
        }
        // Version 2 had no split display settings, version 3 none for Subsplits: imported split lists take them from their
        // LiveSplit settings, and their columns when the shown columns were not changed (else the changed legacy columns stay).
        if (doc.SchemaVersion < 3) foreach (var sp in doc.Components.OfType<SplitsComponent>()) MigrateSplitDisplay(sp, new SplitsComponent());
        if (doc.SchemaVersion < 4) foreach (var ss in doc.Components.OfType<SubsplitsComponent>()) MigrateSplitDisplay(ss, new SubsplitsComponent());
        doc.SchemaVersion = CurrentSchemaVersion;
        doc.Validate();
        return doc;
    }

    private static void MigrateSplitDisplay<T>(T list, T probe) where T : LayoutComponent, ISplitList
    {
        if (list.LiveSplitXml.Length == 0) return;
        System.Xml.Linq.XElement? settings;
        try { settings = System.Xml.Linq.XElement.Parse(list.LiveSplitXml).Element("Settings"); }
        catch (System.Xml.XmlException) { return; }
        if (settings is null) return;
        LslFile.ApplySplitDisplay(settings, probe, columns: true);
        LslFile.ApplySplitDisplay(settings, list, columns: false);
        if (probe.Columns is { } columns && LslFile.LegacyColumnsMatch(columns, list)) list.Columns = columns;
    }

    /// <summary>
    /// Timers saved before <see cref="TimerComponent.SmallDecimals"/> existed: a decimals scale below 1 meant smaller
    /// decimals. Adds the flag so those layouts look the same (no schema change: older versions still read new files).
    /// </summary>
    private static string MigrateTimers(string json)
    {
        if (json.Contains("\"smallDecimals\"", StringComparison.Ordinal) || !json.Contains("\"timer\"", StringComparison.Ordinal)) return json;
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 32 }) is not System.Text.Json.Nodes.JsonObject root ||
                root["components"] is not System.Text.Json.Nodes.JsonArray components) return json;
            foreach (var c in components.OfType<System.Text.Json.Nodes.JsonObject>())
            {
                if ((string?)c["type"] != "timer" || c.ContainsKey("smallDecimals")) continue;
                double scale = c["decimalsScale"] is { } v && v.GetValueKind() == JsonValueKind.Number ? v.GetValue<double>() : 1;
                c["smallDecimals"] = scale < 0.999;
            }
            return root.ToJsonString();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { return json; }
    }

    public LayoutDocument Clone() => FromJson(ToJson());

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name)) throw new LayoutFormatException("A layout needs a name.");
        if (Width is < 50 or > 4000) throw new LayoutFormatException("Width must be between 50 and 4000.");
        if (Style.FontSize is < 4 or > 200) throw new LayoutFormatException("Font size must be between 4 and 200.");
        if (Style.MinFontScale is < 0.5 or > 1) throw new LayoutFormatException("The minimum font scale must be between 0.5 and 1.");
        if (Components.Count > 100) throw new LayoutFormatException("At most 100 components.");
        if (Components.OfType<ISplitList>().Any(c => c.Columns?.Count > MaxSplitColumns))
            throw new LayoutFormatException($"At most {MaxSplitColumns} split columns.");
        if (Components.OfType<SoundComponent>().Any(c => c.Sounds.Count > 64 || c.Sounds.Any(x => x.Files.Count > 32 || x.Files.Any(f => f.Length > 4096))))
            throw new LayoutFormatException("Sound Effects: at most 32 sound files per event.");
        Style.TimesFont ??= new();
        Style.TimerFont ??= new() { Bold = true };
        if (LiveSplitScale is < 0.05 or > 20 || double.IsNaN(LiveSplitScale)) LiveSplitScale = 1;
        foreach (var font in AllFonts())
            if (font.Size is < 0 or > 400) throw new LayoutFormatException("Font sizes must be between 0 and 400.");
        foreach (var component in Components)
        {
            if (component is SplitsComponent { RowHeight: < 0 or > 400 } or SubsplitsComponent { RowHeight: < 0 or > 400 } or TimerComponent { Height: < 0 or > 2000 })
                throw new LayoutFormatException("Row and timer heights must be between 0 and 400 (timer 2000).");
            if (component is SplitsComponent { IconSize: < 0 or > 400 } or SubsplitsComponent { IconSize: < 0 or > 400 })
                throw new LayoutFormatException("Icon sizes must be between 0 and 400.");
            if (component is TimerComponent t)
            {
                t.DecimalsScale = double.IsNaN(t.DecimalsScale) ? 0.7 : Math.Clamp(t.DecimalsScale, 0.2, 1);
                t.Decimals = Math.Clamp(t.Decimals, 0, 3);
                if (!Enum.IsDefined(t.Format)) t.Format = TimeDigits.Automatic;
            }
        }
        foreach (string color in AllColors())
            if (color.Length > 0 && !LayoutColor.TryParse(color, out _)) throw new LayoutFormatException($"Invalid colour '{color}'.");
    }

    private IEnumerable<FontSpec> AllFonts()
    {
        yield return Style.TimesFont;
        yield return Style.TimerFont;
        foreach (var c in Components)
        {
            if (c.Font is { } f) yield return f;
            if (c.TimesFont is { } times) yield return times;
            if (c is TimerComponent { TimerFont: { } t1 }) yield return t1;
            if (c is DetailedTimerComponent { TimerFont: { } t2 }) yield return t2;
            if (c is TextComponent { Font2: { } f2 }) yield return f2;
        }
    }

    private IEnumerable<string> AllColors()
    {
        var s = Style;
        foreach (var c in new[] { s.TextColor, s.AheadColor, s.AheadLosingColor, s.BehindGainingColor, s.BehindColor, s.GoldColor, s.PausedColor,
                     s.NotRunningColor, s.PersonalBestColor, s.ShadowColor, s.Background.Color1, s.Background.Color2 }) yield return c;
        foreach (var component in Components)
        {
            yield return component.TextColor;
            if (component.Background is { } b) { yield return b.Color1; yield return b.Color2; }
            if (component is SplitsComponent sp) { yield return sp.CurrentSplitColor; yield return sp.CurrentSplitColor2; }
            if (component is SubsplitsComponent ss)
            {
                foreach (var c in new[] { ss.CurrentSplitColor, ss.CurrentSplitColor2, ss.HeaderColor, ss.HeaderColor2, ss.HeaderTextColor, ss.HeaderTimesColor,
                             ss.SeparatorColor, ss.SubsplitTextColor, ss.SectionTimerColor }) yield return c;
            }
            if (component is TimerComponent tm) { yield return tm.Color; yield return tm.DecimalsColor; }
            if (component is SeparatorComponent se) yield return se.Color;
        }
    }
}

public sealed class LayoutFormatException(string message) : Exception(message);

public static class LayoutJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        MaxDepth = 32,
    };
}

/// <summary>ARGB colour parsed from #RGB, #RRGGBB or #AARRGGBB.</summary>
public readonly record struct LayoutColor(byte A, byte R, byte G, byte B)
{
    public static bool TryParse(string text, out LayoutColor color)
    {
        color = default;
        if (string.IsNullOrEmpty(text) || text[0] != '#') return false;
        string hex = text[1..];
        if (hex.Length == 3) hex = string.Concat(hex.Select(c => $"{c}{c}"));
        if (hex.Length == 6) hex = "FF" + hex;
        if (hex.Length != 8 || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out uint v)) return false;
        color = new LayoutColor((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    public static LayoutColor Parse(string text, LayoutColor fallback) => TryParse(text, out var c) ? c : fallback;

    public (double H, double S, double V) ToHsv()
    {
        double r = R / 255.0, g = G / 255.0, b = B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = d == 0 ? 0 : max == r ? 60 * (((g - b) / d % 6 + 6) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        return (h, max == 0 ? 0 : d / max, max);
    }

    public static LayoutColor FromHsv(double h, double s, double v, byte alpha = 255)
    {
        s = Math.Clamp(s, 0, 1);
        v = Math.Clamp(v, 0, 1);
        h = ((h % 360) + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = (int)(h / 60) switch { 0 => (c, x, 0.0), 1 => (x, c, 0.0), 2 => (0.0, c, x), 3 => (0.0, x, c), 4 => (x, 0.0, c), _ => (c, 0.0, x) };
        static byte B(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return new LayoutColor(alpha, B(r + m), B(g + m), B(b + m));
    }

    /// <summary>The colour half-way between two colours (channel averages).</summary>
    public static LayoutColor Mix(LayoutColor a, LayoutColor b) =>
        new((byte)((a.A + b.A) / 2), (byte)((a.R + b.R) / 2), (byte)((a.G + b.G) / 2), (byte)((a.B + b.B) / 2));

    /// <summary>
    /// LiveSplit's timer gradient, top colour: half the saturation, 1.5 × the value + 0.1. Like LiveSplit (which builds
    /// it from hue, saturation and value only), the gradient is opaque even when the colour is transparent.
    /// </summary>

    public LayoutColor GradientTop()
    {
        var (h, s, v) = ToHsv();
        return FromHsv(h, 0.5 * s, Math.Min(1, 1.5 * v + 0.1));
    }

    /// <summary>LiveSplit's timer gradient, bottom colour: 0.8 × the value.</summary>
    public LayoutColor GradientBottom()
    {
        var (h, s, v) = ToHsv();
        return FromHsv(h, s, 0.8 * v);
    }

    /// <summary>LiveSplit's rainbow best-segment colour at a wall-clock time: hue steps 10° every 100 ms, mixed 2:1 with white.</summary>
    public static LayoutColor Rainbow(double wallClockMs)
    {
        long step = (long)Math.Floor(wallClockMs / 100);
        var c = FromHsv(((step % 36) + 36) % 36 * 10, 1, 1);
        return new LayoutColor(255, (byte)((c.R * 2 + 255) / 3), (byte)((c.G * 2 + 255) / 3), (byte)((c.B * 2 + 255) / 3));
    }
    public override string ToString() => $"#{A:X2}{R:X2}{G:X2}{B:X2}";
}
