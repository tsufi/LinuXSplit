using System.Globalization;
using System.Xml.Linq;
using LinuxSplit.Configuration;

namespace LinuxSplit.Layout;

/// <summary>
/// LiveSplit layouts (.lsl). Import converts compatible components into a <see cref="LayoutDocument"/> by
/// component file name only; LiveSplit component DLLs are never loaded. Fonts and background images, stored by
/// LiveSplit as .NET BinaryFormatter blobs, are read by scanning bytes (never deserialised): fonts give family, size,
/// style and unit, images give the embedded PNG/JPEG/GIF/BMP data. Anything not converted is listed in the
/// <see cref="ImportReport"/>; unconvertible components become <see cref="UnsupportedComponent"/> placeholders that
/// keep their XML for export.
/// <para>Sizes: LiveSplit scales the whole layout so its components fill the window height (vertical mode). Import
/// applies that scale (<see cref="LayoutDocument.LiveSplitScale"/>), so fonts, row heights and the timer get the
/// pixel sizes LiveSplit shows. Export divides by it again.</para>
/// <para>Export merges into the imported XML: a value is only written when it differs from what the original file
/// converts to, so untouched and unknown settings (and fonts) stay byte-identical.</para>
/// </summary>
public static class LslFile
{
    public static (LayoutDocument Layout, ImportReport Report) Import(string path, string assetDir, string? name = null)
    {
        var root = LssFile.ReadXml(path).Root;
        if (root?.Name.LocalName != "Layout") throw new LayoutFormatException("Not a LiveSplit layout file (no <Layout> root).");
        var c = new Converter(root, assetDir);
        var doc = c.Convert(name ?? Path.GetFileNameWithoutExtension(path));
        doc.Validate();
        return (doc, new ImportReport("LiveSplit layout", (string?)root.Attribute("version") ?? "?", c.Notes, c.Warnings));
    }

    /// <summary>A LiveSplit font in LiveSplit units (pixels before the layout scale).</summary>
    public sealed record LslFont(string Family, float Size, bool Bold, bool Italic);

    /// <summary>Approximate GDI+ line height of a font in ems (MeasureString("A").Height).</summary>
    private static double LineEm(string family) => LayoutMetrics.LineEm(family);

    private sealed class Converter
    {
        public readonly List<string> Notes = [];
        public readonly List<string> Warnings = [];
        private readonly XElement _root;
        private readonly XElement _settings;
        private readonly string? _assetDir;
        private readonly double _width;
        /// <summary>Pixels per LiveSplit unit.</summary>
        public readonly double Scale;
        /// <summary>The sum of the components' LiveSplit heights (LiveSplit scales this to the window height).</summary>
        public readonly double NaturalTotal;
        private readonly LslFont _text, _times;
        private LslFont _timer; // swapped for a component's own timer font while it is converted (LiveSplit's FontOverrides.ApplyTo)
        /// <summary>The layout's version attribute (LiveSplit reads settings by version; missing: 1.0).</summary>
        private readonly Version _version;
        /// <summary>Before LiveSplit 1.3 the text and times fonts were called SplitNamesFont and MainFont.</summary>
        private bool BeforeFonts => _version < new Version(1, 3);
        private string TextFontName => BeforeFonts ? "SplitNamesFont" : "TextFont";
        private string TimesFontName => BeforeFonts ? "MainFont" : "TimesFont";

        /// <param name="assetDir">Where background images go; null = do not extract (export baselines).</param>
        /// <param name="scale">Fixed scale (export baselines); null = computed from the window height like LiveSplit.</param>
        public Converter(XElement root, string? assetDir, double? scale = null)
        {
            _root = root;
            _settings = root.Element("Settings") ?? new XElement("Settings");
            _assetDir = assetDir;
            _version = System.Version.TryParse((string?)root.Attribute("version"), out var version) ? version : new Version(1, 0);
            _text = FontOf(_settings, TextFontName) ?? new LslFont("", 16, false, false);
            _times = FontOf(_settings, TimesFontName) ?? _text with { Bold = true };
            _timer = FontOf(_settings, "TimerFont") ?? new LslFont(_text.Family, 43.75f, true, false);
            bool horizontal = Horizontal;
            _width = Num(root, horizontal ? "HorizontalWidth" : "VerticalWidth", 300);
            NaturalTotal = (root.Element("Components")?.Elements("Component") ?? []).Sum(e => NaturalHeight((string?)e.Element("Path") ?? "", e.Element("Settings") ?? new XElement("Settings")));
            if (scale is { } fixedScale) Scale = fixedScale;
            else
            {
                double total = NaturalTotal;
                double windowHeight = Num(root, "VerticalHeight", -1);
                Scale = !horizontal && windowHeight > 0 && total > 0 ? Math.Clamp(windowHeight / total, 0.3, 3) : 1;
                if (Math.Abs(Scale - 1) < 0.005) Scale = 1; // window heights are whole pixels
                if (Math.Abs(Scale - 1) > 0.005)
                    Notes.Add($"LiveSplit scales this layout by {Scale:0.###} to fit its {windowHeight:0} px window; fonts, rows and the timer use the scaled sizes.");
            }
        }

        private bool Horizontal => ((string?)_root.Element("Mode")) == "Horizontal";

        private double Px(double units) => Math.Round(units * Scale, 2);

        /// <summary>A component's height in LiveSplit units (its VerticalHeight), used for the layout scale.</summary>
        private double NaturalHeight(string path, XElement s)
        {
            double row = 25 + Num(s, "SplitHeight", 6);
            double Line(LslFont f) => f.Size * LineEm(f.Family);
            double rowTwo = Num(s, "SplitHeight", 6) + 0.85 * (Line(_times) + Line(_text));
            switch (path)
            {
                case "LiveSplit.Title.dll":
                    var title = Bool(s, "OverrideTitleFont") == true ? FontOf(s, "TitleFont") ?? _text : _text;
                    return Line(title) * 1.7;
                case "LiveSplit.Splits.dll" or "LiveSplit.Subsplits.dll":
                    double r = Bool(s, "Display2Rows") == true ? rowTwo : row;
                    return r * Math.Max(1, Num(s, "VisualSplitCount", 8)) + (Bool(s, "ShowColumnLabels") == true ? row : 0);
                case "LiveSplit.Timer.dll": return Num(s, "TimerHeight", 50);
                case "LiveSplit.DetailedTimer.dll": return Num(s, "Height", 75);
                case "LiveSplit.BlankSpace.dll": return Num(s, "SpaceHeight", 24);
                case "LiveSplit.HotkeyIndicator.dll": return Num(s, "IndicatorHeight", 3);
                case "LiveSplit.Graph.dll": return Num(s, "Height", 120) + 2; // the graph and its two lines
                case "": return 2;
                case "LiveSplit.ScriptableAutoSplit.dll": return 0;
                // LiveSplit 1.8 InfoTextComponent: two rows are 0.9 × (value line + label line), without padding; the value
                // uses the times font for time components. One row is 25 here (LiveSplit draws 31; kept for existing layouts).
                default: return Bool(s, "Display2Rows") == true ? 0.9 * (Line(TimeValue(path) ? _times : _text) + Line(_text)) : 25;
            }
        }

        private LslFont? FontOf(XElement e, string name) => Font(e, name);

        public LayoutDocument Convert(string name)
        {
            var s = _settings;
            var doc = new LayoutDocument
            {
                Name = ConfigStore.IsValidName(name) ? name : "Imported layout",
                Direction = Horizontal ? LayoutDirection.Horizontal : LayoutDirection.Vertical,
                Width = Math.Clamp(_width > 0 ? _width : 300, 50, 4000),
                LiveSplitScale = Scale,
                LiveSplitHeightUnits = Math.Round(NaturalTotal, 3),
            };
            var st = doc.Style;
            st.TextColor = Color(s, "TextColor") ?? st.TextColor;
            st.AheadColor = Color(s, "AheadGainingTimeColor") ?? st.AheadColor;
            st.AheadLosingColor = Color(s, "AheadLosingTimeColor") ?? st.AheadLosingColor;
            st.BehindGainingColor = Color(s, "BehindGainingTimeColor") ?? st.BehindGainingColor;
            st.BehindColor = Color(s, "BehindLosingTimeColor") ?? st.BehindColor;
            st.GoldColor = Color(s, "BestSegmentColor") ?? st.GoldColor;
            st.PausedColor = Color(s, "PausedColor") ?? st.PausedColor;
            st.NotRunningColor = Color(s, "NotRunningColor") ?? st.NotRunningColor;
            st.PersonalBestColor = Color(s, "PersonalBestColor") ?? st.PersonalBestColor;
            st.ShowBestSegments = Bool(s, "ShowBestSegments") ?? true;
            st.UseRainbowColor = Bool(s, "UseRainbowColor") ?? false;
            st.DropShadows = Bool(s, "DropShadows") ?? false;
            st.ShadowColor = Color(s, "ShadowsColor") ?? st.ShadowColor;
            if (BeforeFonts) Notes.Add($"LiveSplit {_version} layout: fonts read from SplitNamesFont and MainFont, as LiveSplit does; export writes the current format (1.6.1).");
            else if (_version < new Version(1, 6, 1)) Notes.Add($"LiveSplit {_version} layout: the background gradient is read from BackgroundGradient, as LiveSplit does; export writes the current format (1.6.1).");
            if (FontOf(s, TextFontName) is { } text)
            {
                st.FontFamily = text.Family;
                st.FontSize = Math.Clamp(Px(text.Size), 4, 200);
                st.FontBold = text.Bold;
                st.FontItalic = text.Italic;
                Notes.Add($"Text font: {Describe(text)} → {st.FontSize:0.#} px.");
            }
            if (FontOf(s, TimesFontName) is { } times)
            {
                st.TimesFont = new FontSpec { Family = times.Family, Size = Math.Clamp(Px(times.Size), 4, 200), Bold = times.Bold, Italic = times.Italic };
                Notes.Add($"Times font: {Describe(times)} → {st.TimesFont.Size:0.#} px.");
            }
            if (FontOf(s, "TimerFont") is { } timer)
            {
                st.TimerFont = new FontSpec { Family = timer.Family, Bold = timer.Bold, Italic = timer.Italic };
                Notes.Add($"Timer font: {Describe(timer)} (sized by each timer's height).");
            }
            foreach (var family in new[] { st.FontFamily, st.TimesFont.Family, st.TimerFont.Family }.Where(f => f.Length > 0).Distinct())
                if (FontFallbacks.For(family).Count > 1)
                    Notes.Add($"Font {family}: if it is not installed, {string.Join(", ", FontFallbacks.For(family).Skip(1))} is used.");
            st.Background = LayoutBackground(s);
            if (Bool(s, "AlwaysOnTop") == true) doc.AlwaysOnTop = WindowTopmost.Always;
            doc.MousePassThroughWhileRunning = Bool(s, "MousePassThroughWhileRunning") ?? false;
            if (doc.MousePassThroughWhileRunning)
                Notes.Add("MousePassThroughWhileRunning: clicks go through the timer while it runs and another window is active (X11/XWayland and Windows).");
            st.TextOutlineColor = Color(s, "TextOutlineColor") ?? st.TextOutlineColor;
            st.Opacity = Math.Clamp(Num(s, "Opacity", 1), 0.1, 1);
            if (st.Opacity < 1) Notes.Add("Opacity: the whole layout is drawn with this opacity; the desktop shows through when the window is transparent.");

            var keep = new XElement(_root);
            keep.Element("Components")?.RemoveNodes();
            doc.LiveSplitXml = keep.ToString(SaveOptions.DisableFormatting);
            foreach (var component in _root.Element("Components")?.Elements("Component") ?? [])
            {
                string path = (string?)component.Element("Path") ?? "";
                var settings = component.Element("Settings") ?? new XElement("Settings");
                var converted = ConvertWithTimerFont(path, settings, component);
                ApplyFontOverrides(converted, component);
                if (converted is not UnsupportedComponent) converted.LiveSplitXml = component.ToString(SaveOptions.DisableFormatting);
                doc.Components.Add(converted);
            }
            return doc;
        }

        /// <summary>
        /// LiveSplit 1.8's per-component font overrides (a FontOverrides element next to Settings): the text font, the
        /// times font and (for the Timer and the Detailed Timer) the timer font become the component's own fonts. The
        /// Title keeps its own title font setting when it has one.
        /// </summary>
        internal void ApplyFontOverrides(LayoutComponent c, XElement component)
        {
            if (c is UnsupportedComponent || component.Element("FontOverrides") is not { } fo) return;
            FontSpec Spec(LslFont f) => new() { Family = f.Family, Size = Math.Clamp(Px(f.Size), 4, 200), Bold = f.Bold, Italic = f.Italic };
            if (Bool(fo, "OverrideTextFont") == true && FontOf(fo, "TextFont") is { } text && !(c is TitleComponent && c.Font is not null)) c.Font = Spec(text);
            if (Bool(fo, "OverrideTimesFont") == true && FontOf(fo, "TimesFont") is { } times) c.TimesFont = Spec(times);
            if (TimerOverride(component) is { } timer)
            {
                // The size is not kept: the timer's size settings (converted with this font's size) give it.
                var own = new FontSpec { Family = timer.Family, Bold = timer.Bold, Italic = timer.Italic };
                if (c is TimerComponent t) t.TimerFont = own;
                else if (c is DetailedTimerComponent dt) dt.TimerFont = own;
            }
        }

        private LslFont? TimerOverride(XElement component) =>
            component.Element("FontOverrides") is { } fo && Bool(fo, "OverrideTimerFont") == true ? FontOf(fo, "TimerFont") : null;

        /// <summary>Converts a component with its own timer font in effect, as LiveSplit sizes the timer from that font.</summary>
        internal LayoutComponent ConvertWithTimerFont(string path, XElement settings, XElement component)
        {
            var layoutTimer = _timer;
            if (TimerOverride(component) is { } own) _timer = own;
            try { return ConvertComponent(path, settings); }
            finally { _timer = layoutTimer; }
        }

        private static string Describe(LslFont f) => $"{f.Family} {f.Size:0.##}{(f.Bold ? " bold" : "")}{(f.Italic ? " italic" : "")}";

        /// <summary>Extra padding that gives a component LiveSplit's height (its rows are font-sized).</summary>
        private double PaddingFor(string path, XElement s, double rows, double fontPx)
        {
            // Two-row information components: each row is TwoRowLine of its font's line (LayoutMetrics.TwoRowLine).
            var value = TimeValue(path) ? _times : _text;
            double content = rows == 2 && path != "LiveSplit.Splits.dll" && path != "LiveSplit.Subsplits.dll"
                ? LayoutMetrics.TwoRowLine * (LineEm(_text.Family) * fontPx + LineEm(value.Family) * Px(value.Size))
                : rows * fontPx * LayoutMetrics.LineHeight;
            return Math.Clamp(Math.Round((Px(NaturalHeight(path, s)) - content) / 2, 1), 0, 100);
        }

        /// <summary>LiveSplit components whose value is drawn in the times font (InfoTimeComponent); the others use the text font.</summary>
        private static bool TimeValue(string path) =>
            path is not ("LiveSplit.Text.dll" or "LiveSplit.CurrentComparison.dll" or "LiveSplit.Counter.dll" or "PBChance.dll" or "LiveSplit.CurrentTimingMethod.dll");

        public LayoutComponent ConvertComponent(string path, XElement s)
        {
            LayoutComponent result;
            double textPx = Px(_text.Size);
            switch (path)
            {
                case "LiveSplit.Title.dll":
                {
                    var title = new TitleComponent
                    {
                        ShowGame = Bool(s, "ShowGameName") ?? true, ShowCategory = Bool(s, "ShowCategoryName") ?? true,
                        ShowAttemptCount = Bool(s, "ShowAttemptCount") ?? true, ShowFinishedRunsCount = Bool(s, "ShowFinishedRunsCount") ?? false,
                        ShowGameIcon = Bool(s, "DisplayGameIcon") ?? true, SingleLine = Bool(s, "SingleLine") ?? false,
                        Alignment = ((string?)s.Element("TextAlignment")) switch { "1" or "Left" => TitleAlignment.Left, "2" or "Center" => TitleAlignment.Center, _ => TitleAlignment.Auto },
                        ShowVariables = Bool(s, "ShowVariables") ?? true, ShowPlatform = Bool(s, "ShowPlatform") ?? false, ShowRegion = Bool(s, "ShowRegion") ?? false,
                        TextColor = Bool(s, "OverrideTitleColor") == true ? Color(s, "TitleColor") ?? "" : "",
                    };
                    double size = textPx;
                    if (Bool(s, "OverrideTitleFont") == true && FontOf(s, "TitleFont") is { } tf)
                    {
                        title.Font = new FontSpec { Family = tf.Family, Size = Math.Clamp(Px(tf.Size), 4, 200), Bold = tf.Bold, Italic = tf.Italic };
                        size = title.Font.Size;
                    }
                    bool twoLines = !title.SingleLine && title.ShowGame && title.ShowCategory;
                    title.Padding = twoLines ? Math.Clamp(Math.Round((Px(NaturalHeight(path, s)) - 2 * size * 1.15) / 2, 1), 0, 100) : PaddingFor(path, s, 1, size);
                    result = title;
                    break;
                }
                case "LiveSplit.Subsplits.dll":
                {
                    var cols = s.Element("Columns")?.Elements("Settings").Select(x => (string?)x.Element("Type") ?? "").ToList() ?? [];
                    bool overrideHeader = Bool(s, "OverrideHeaderColor") == true;
                    var sub = new SubsplitsComponent
                    {
                        VisibleSplits = (int)Num(s, "VisualSplitCount", 12), UpcomingSplits = (int)Num(s, "SplitPreviewCount", 1),
                        AlwaysShowLastSplit = Bool(s, "AlwaysShowLastSplit") ?? true,
                        AlwaysShowSubsplits = Bool(s, "ShowSubsplits") ?? false, OnlyCurrentSection = Bool(s, "CurrentSectionOnly") ?? false,
                        ShowHeader = Bool(s, "ShowHeader") ?? true, HeaderTimes = Bool(s, "HeaderTimes") ?? true,
                        HeaderText = Bool(s, "HeaderText") ?? true,
                        HeaderComparison = (string?)s.Element("HeaderComparison") is { Length: > 0 } hc ? hc : "Current Comparison",
                        HeaderTimingMethod = (string?)s.Element("HeaderTimingMethod") switch { "Real Time" => TimerSource.RealTime, "Game Time" => TimerSource.GameTime, _ => TimerSource.Current },
                        Indent = Bool(s, "IndentSubsplits") == false ? 0 : 14,
                        SectionSeparators = Bool(s, "ShowThinSeparators") ?? true,
                        ShowDelta = cols.Count == 0 || cols.Any(t => t.Contains("Delta")), ShowSegmentTime = cols.Any(t => t.Contains("SegmentTime")),
                        CurrentSplitColor = Color(s, "CurrentSplitTopColor") ?? "#FF3373F4",
                        CurrentSplitColor2 = Gradient(s, "CurrentSplitGradient", "CurrentSplitBottomColor", "Subsplits current split"),
                        HeaderColor = Color(s, "HeaderTopColor") ?? "#40FFFFFF",
                        HeaderColor2 = Gradient(s, "HeaderGradient", "HeaderBottomColor", "Subsplits heading"),
                        HeaderTextColor = overrideHeader ? Color(s, "HeaderTextColor") ?? "" : "",
                        HeaderTimesColor = overrideHeader ? Color(s, "HeaderTimesColor") ?? "" : "",
                        HeaderDecimals = Accuracy(s, "HeaderAccuracy", 1),
                        SectionTimer = Bool(s, "SectionTimer") ?? false,
                        SectionTimerColor = Color(s, "SectionTimerColor") ?? "#FF777777",
                        SectionTimerGradient = Bool(s, "SectionTimerGradient") ?? true,
                        SectionTimerDecimals = Accuracy(s, "SectionTimerAccuracy", 1),
                        SeparatorColor = Color(_settings, "ThinSeparatorsColor") is { } thin && !thin.StartsWith("#0") ? thin : "#30FFFFFF",
                        RowHeight = Px(25 + Num(s, "SplitHeight", 6)),
                        ShowIcons = Bool(s, "DisplayIcons") ?? true, ShowSectionIcon = Bool(s, "ShowSectionIcon") ?? true,
                        ShowIconSectionSplit = Bool(s, "ShowIconSectionSplit") ?? true,
                        IconSize = Math.Clamp(Px(Num(s, "IconSize", 24)), 0, 400),
                        Padding = 0,
                    };
                    Notes.Add($"Subsplits: the number of rows follows the window height (AutoFill); the file's count {sub.VisibleSplits} is kept for fixed mode and export.");
                    if (Bool(s, "HideSubsplits") == true)
                    {
                        sub.ShowHeader = false;
                        Warnings.Add("Subsplits: HideSubsplits is approximated (sections still expand while active; collapse them by clicking).");
                    }
                    if (sub.SectionTimer && LayoutColor.Parse(sub.SectionTimerColor, default).A == 0 && sub.SectionTimerGradient)
                        Notes.Add("Subsplits: the section timer colour is transparent; like LiveSplit, its gradient is drawn opaque.");
                    if (Bool(s, "OverrideSubsplitColor") == true && Color(s, "SubsplitTopColor") is { } subBg)
                    {
                        sub.SubsplitColor = subBg;
                        sub.SubsplitColor2 = Gradient(s, "SubsplitGradient", "SubsplitBottomColor", "Subsplits subsplit rows");
                    }
                    if ((int)Num(s, "MinimumMajorSplits", 0) > 0) Warnings.Add("Subsplits: MinimumMajorSplits is not supported.");
                    sub.ShowColumnLabels = Bool(s, "ShowColumnLabels") ?? false;
                    sub.DeltaRightmost = DeltaRightmost(cols);
                    ApplySplitDisplay(s, sub, columns: true);
                    if (sub.Columns?.Any(x => x.Variable.Length > 0) == true)
                        Notes.Add("Subsplits: custom variable columns show the values of the splits file's custom variables and of WebAssembly autosplitters (ASL scripts cannot set them).");
                    Unsupported(path, s, "AutomaticAbbreviation");
                    result = sub;
                    break;
                }
                case "LiveSplit.Splits.dll":
                    var columns = s.Element("Columns")?.Elements("Settings").Select(x => (string?)x.Element("Type") ?? "").ToList() ?? [];
                    result = new SplitsComponent
                    {
                        VisibleSplits = (int)Num(s, "VisualSplitCount", 10), UpcomingSplits = (int)Num(s, "SplitPreviewCount", 1),
                        AlwaysShowLastSplit = Bool(s, "AlwaysShowLastSplit") ?? true,
                        ShowDelta = columns.Count == 0 || columns.Any(t => t.Contains("Delta")),
                        ShowSegmentTime = columns.Any(t => t.Contains("SegmentTime")),
                        CurrentSplitColor = Color(s, "CurrentSplitTopColor") ?? "#FF3373F4",
                        CurrentSplitColor2 = Gradient(s, "CurrentSplitGradient", "CurrentSplitBottomColor", "Splits current split"),
                        RowHeight = Px(25 + Num(s, "SplitHeight", 6)),
                        ShowIcons = Bool(s, "DisplayIcons") ?? true,
                        IconSize = Math.Clamp(Px(Num(s, "IconSize", 24)), 0, 400),
                        Padding = 0,
                    };
                    Notes.Add($"Splits: the number of rows follows the window height (AutoFill); the file's count {((SplitsComponent)result).VisibleSplits} is kept for fixed mode and export.");
                    ((SplitsComponent)result).ShowColumnLabels = Bool(s, "ShowColumnLabels") ?? false;
                    ((SplitsComponent)result).DeltaRightmost = DeltaRightmost(columns);
                    ApplySplitDisplay(s, (SplitsComponent)result, columns: true);
                    if (((SplitsComponent)result).Columns?.Any(x => x.Variable.Length > 0) == true)
                        Notes.Add("Splits: custom variable columns show the values of the splits file's custom variables and of WebAssembly autosplitters (ASL scripts cannot set them).");
                    Unsupported(path, s, "AutomaticAbbreviations");
                    break;
                case "LiveSplit.DetailedTimer.dll":
                {
                    double height = Num(s, "Height", 75), ratio = Math.Clamp(Num(s, "SegmentTimerSizeRatio", 40), 10, 90);
                    var (digits, decimals) = TimerFormatOf(s);
                    var (segmentDigits, segmentDecimals) = TimerFormatOf(new XElement("Settings", new XElement("TimerFormat", (string?)s.Element("SegmentTimerFormat") ?? "1.23")));
                    // LiveSplit sizes both timers from their part of the height; a layout timer font other than the default scales them.
                    double em = _timer.Size;
                    double Size(double units) => Math.Abs(em - 43.75) < 0.01 ? 0 : Math.Clamp(Math.Round(em * units / 45 * Scale, 1), 4, 400);
                    FontSpec Spec(string name, double size, bool bold) => FontOf(s, name) is { } f
                        ? new FontSpec { Family = f.Family, Size = Math.Clamp(Px(f.Size), 4, 200), Bold = f.Bold, Italic = f.Italic }
                        : new FontSpec { Size = Px(size), Bold = bold };
                    var detailed = new DetailedTimerComponent
                    {
                        Height = Math.Clamp(Px(height), 20, 1000),
                        SegmentTimerRatio = ratio,
                        Source = ((string?)s.Element("TimingMethod")) switch { "Real Time" => TimerSource.RealTime, "Game Time" => TimerSource.GameTime, _ => TimerSource.Current },
                        Decimals = decimals, Format = digits,
                        TimerFontSize = Size(height * (100 - ratio) / 100),
                        DecimalsScale = Math.Clamp(Num(s, "DecimalsSize", 35) / 50, 0.2, 1),
                        ShowGradient = Bool(s, "TimerShowGradient") ?? true,
                        OverrideColor = Bool(s, "OverrideTimerColors") ?? false,
                        Color = Color(s, "TimerColor") ?? "#FFAAAAAA",
                        SegmentDecimals = segmentDecimals, SegmentFormat = segmentDigits,
                        SegmentTimerFontSize = Size(height * ratio / 100),
                        SegmentDecimalsScale = Math.Clamp(Num(s, "SegmentTimerDecimalsSize", 35) / 50, 0.2, 1),
                        SegmentTimerShowGradient = Bool(s, "SegmentTimerShowGradient") ?? true,
                        SegmentTimerColor = Color(s, "SegmentTimerColor") ?? "#FFAAAAAA",
                        Comparison = (string?)s.Element("Comparison") is { Length: > 0 } c1 ? c1 : "Current Comparison",
                        Comparison2 = (string?)s.Element("Comparison2") is { Length: > 0 } c2 ? c2 : "Best Segments",
                        HideComparison1 = Bool(s, "HideComparison1") ?? false,
                        HideComparison2 = Bool(s, "HideComparison") ?? false,
                        SegmentTimesDecimals = Accuracy(s, "SegmentTimesAccuracy", 2),
                        SegmentLabelsColor = Color(s, "SegmentLabelsColor") ?? "#FFFFFFFF",
                        SegmentTimesColor = Color(s, "SegmentTimesColor") ?? "#FFFFFFFF",
                        SegmentLabelsFont = Spec("SegmentLabelsFont", 13, false),
                        SegmentTimesFont = Spec("SegmentTimesFont", 13, true),
                        ShowSplitName = Bool(s, "ShowSplitName") ?? false,
                        SplitNameColor = Color(s, "SplitNameColor") ?? "#FFFFFFFF",
                        SplitNameFont = Spec("SplitNameFont", 15, false),
                    };
                    if (Bool(s, "DisplayIcon") == true) Warnings.Add("Detailed Timer: the segment icon is not shown yet.");
                    result = detailed;
                    break;
                }
                case "LiveSplit.Timer.dll":
                {
                    var (digits, decimals) = TimerFormatOf(s);
                    double height = Num(s, "TimerHeight", path == "LiveSplit.DetailedTimer.dll" ? Num(s, "Height", 69) : 50);
                    double decimalsSize = Num(s, "DecimalsSize", 35);
                    // LiveSplit: the timer font is scaled by min(height / 45, width factor); decimals are TimerFont × DecimalsSize / 50.
                    double em = _timer.Size, small = em / 50 * decimalsSize;
                    double unscaledWidth = Math.Max(10, (6 * 0.56 + 2 * 0.3) * em + (decimals > 0 ? (0.3 + decimals * 0.56) * small : 0) + 11);
                    double widthUnits = (_width > 0 ? _width : 300) / Scale;
                    double factor = Math.Min(height / 45, Math.Max(0.1, (widthUnits - 14) / Math.Max(1, unscaledWidth - 14)));
                    var timer = new TimerComponent
                    {
                        Decimals = decimals,
                        Format = digits,
                        Source = ((string?)s.Element("TimingMethod")) switch
                        {
                            "Real Time" => TimerSource.RealTime, "Game Time" => TimerSource.GameTime, _ => TimerSource.Current,
                        },
                        Height = Math.Clamp(Px(height), 0, 2000),
                        TimerFontSize = Math.Clamp(Math.Round(em * factor * Scale, 1), 6, 400),
                        SmallDecimals = decimalsSize < 50,
                        DecimalsScale = Math.Clamp(decimalsSize / 50, 0.2, 1),
                        Center = Bool(s, "CenterTimer") ?? false,
                        ShowGradient = Bool(s, "ShowGradient") ?? true,
                        OverrideColor = Bool(s, "OverrideSplitColors") ?? false,
                        Color = Color(s, "TimerColor") ?? "#FFAAAAAA",
                        Padding = 0,
                    };
                    Notes.Add($"Timer: height {height:0} → {timer.Height:0.#} px, digits {timer.TimerFontSize:0.#} px, decimals at {timer.DecimalsScale:0.##}×.");
                    if (decimalsSize > 50) Warnings.Add("Timer: decimals larger than the digits are shown at the digits' size.");
                    if (FormatWarning(s) is { } formatWarning) Warnings.Add(formatWarning);
                    result = timer;
                    break;
                }
                case "LiveSplit.PreviousSegment.dll":
                    result = Info(new PreviousSegmentComponent(), path, s, textPx);
                    break;
                case "LiveSplit.SumOfBest.dll":
                    result = Info(new SumOfBestComponent(), path, s, textPx);
                    break;
                case "LiveSplit.Delta.dll":
                    result = Info(new DeltaComponent(), path, s, textPx);
                    break;
                case "LiveSplit.Text.dll":
                    result = Info(new TextComponent { Left = (string?)s.Element("Text1") ?? "", Right = (string?)s.Element("Text2") ?? "" }, path, s, textPx);
                    // Text's own fonts before LiveSplit 1.8 (1.8 moves Font1 into FontOverrides): Font1 is the left text.
                    if (Bool(s, "OverrideFont1") == true && FontOf(s, "Font1") is { } font1)
                        result.Font = new FontSpec { Family = font1.Family, Size = Math.Clamp(Px(font1.Size), 4, 200), Bold = font1.Bold, Italic = font1.Italic };
                    // Font2 is the right text (LiveSplit 1.8 keeps it in the Text settings).
                    if (Bool(s, "OverrideFont2") == true && FontOf(s, "Font2") is { } font2)
                        ((TextComponent)result).Font2 = new FontSpec { Family = font2.Family, Size = Math.Clamp(Px(font2.Size), 4, 200), Bold = font2.Bold, Italic = font2.Italic };
                    break;
                case "":
                    result = new SeparatorComponent { Color = Color(_settings, "SeparatorsColor") ?? "#40FFFFFF", Padding = 0 };
                    break;
                case "LiveSplit.BlankSpace.dll":
                    result = new BlankSpaceComponent { Height = Math.Clamp(Px(Num(s, "SpaceHeight", 24)), 0, 1000), Padding = 0 };
                    break;
                case "LiveSplit.PossibleTimeSave.dll":
                    result = Info(new PossibleTimeSaveComponent
                    {
                        Comparison = (string?)s.Element("Comparison") is { Length: > 0 } ptsCmp ? ptsCmp : "Current Comparison",
                        Total = Bool(s, "TotalTimeSave") ?? false,
                        Decimals = Accuracy(s, "Accuracy", 2),
                        DropDecimals = Bool(s, "DropDecimals") ?? false,
                    }, path, s, textPx);
                    break;
                case "LiveSplit.RunPrediction.dll":
                    result = Info(new RunPredictionComponent
                    {
                        Comparison = (string?)s.Element("Comparison") is { Length: > 0 } rpCmp ? rpCmp : "Current Comparison",
                        Decimals = Accuracy(s, "Accuracy", 0),
                    }, path, s, textPx);
                    break;
                case "LiveSplit.TotalPlaytime.dll":
                    result = Info(new TotalPlaytimeComponent { ShowTotalHours = Bool(s, "ShowTotalHours") ?? false }, path, s, textPx);
                    break;
                case "LiveSplit.HotkeyIndicator.dll":
                    result = new HotkeyIndicatorComponent
                    {
                        Height = Math.Clamp(Px(Num(s, "IndicatorHeight", 3)), 1, 50),
                        Width = Math.Clamp(Px(Num(s, "IndicatorWidth", 3)), 1, 50),
                        OnColor = Color(s, "HotkeysOnColor") ?? "#FF29CC54",
                        OffColor = Color(s, "HotkeysOffColor") ?? "#FFCC3729",
                        Padding = 0,
                    };
                    break;
                case "LiveSplit.Counter.dll":
                {
                    var counter = new CounterComponent
                    {
                        Label = (string?)s.Element("CounterText") ?? "Counter",
                        InitialValue = (int)Num(s, "InitialValue", 0),
                        Increment = (int)Num(s, "Increment", 1),
                        Padding = PaddingFor(path, s, 1, textPx),
                    };
                    if (Bool(s, "OverrideTextColor") == true && Color(s, "CounterTextColor") is { } counterText) counter.TextColor = counterText;
                    var keys = new[] { ("IncrementKey", "increase"), ("DecrementKey", "decrease"), ("ResetKey", "reset") }
                        .Where(k => ((string?)s.Element(k.Item1) ?? "None") is not ("" or "None")).Select(k => $"{k.Item2}: {(string?)s.Element(k.Item1)}").ToList();
                    if (keys.Count > 0)
                        Notes.Add($"Counter: its keys ({string.Join(", ", keys)}) are not taken over; bind Counter: increase / decrease / reset in Settings → Hotkeys.");
                    result = counter;
                    break;
                }
                case "LiveSplit.CurrentComparison.dll":
                    result = Info(new CurrentComparisonComponent(), path, s, textPx);
                    break;
                case "LiveSplit.ComparisonTime.dll":
                {
                    result = new ComparisonTimeComponent
                    {
                        TimeType = ((string?)s.Element("Type")) switch { "CurrentSplit" => ComparisonTimeType.CurrentSplit, "CurrentSegment" => ComparisonTimeType.CurrentSegment, _ => ComparisonTimeType.FinalTime },
                        Comparison = (string?)s.Element("Comparison") ?? "Current Comparison",
                        Decimals = Accuracy(s, "Accuracy", 0),
                        TextColor = Bool(s, "OverrideTextColor") == true ? Color(s, "TextColor") ?? "" : "",
                        TwoRows = Bool(s, "Display2Rows") ?? false,
                        Padding = PaddingFor(path, s, Bool(s, "Display2Rows") == true ? 2 : 1, textPx),
                        TimingMethod = (string?)s.Element("TimingMethod") switch { "Real Time" => TimerSource.RealTime, "Game Time" => TimerSource.GameTime, _ => TimerSource.Current },
                    };
                    break;
                }
                case "LiveSplit.Graph.dll":
                {
                    var g = new GraphComponent
                    {
                        Height = Math.Clamp(Px(Num(s, "Height", 120)), 20, 600),
                        Width = Math.Clamp(Px(Num(s, "Width", 180)), 20, 1000),
                        IsLiveGraph = Bool(s, "LiveGraph") ?? true,
                        FlipGraph = Bool(s, "FlipGraph") ?? false,
                        ShowBestSegments = Bool(s, "ShowBestSegments") ?? false,
                        Comparison = (string?)s.Element("Comparison") is { Length: > 0 } cmp ? cmp : "Current Comparison",
                        Padding = 0,
                    };
                    void Col(string name, Action<string> set, string? legacy = null)
                    {
                        if ((Color(s, name) ?? (legacy is null ? null : Color(s, legacy))) is { } v) set(v);
                    }
                    Col("BehindGraphColor", v => g.BehindGraphColor = v);
                    Col("AheadGraphColor", v => g.AheadGraphColor = v);
                    Col("GridlinesColor", v => g.GridlinesColor = v);
                    // Before version 1.5 one partial and one complete fill colour served both sides.
                    Col("PartialFillColorBehind", v => g.PartialFillColorBehind = v, "PartialFillColor");
                    Col("CompleteFillColorBehind", v => g.CompleteFillColorBehind = v, "CompleteFillColor");
                    Col("PartialFillColorAhead", v => g.PartialFillColorAhead = v, "PartialFillColor");
                    Col("CompleteFillColorAhead", v => g.CompleteFillColorAhead = v, "CompleteFillColor");
                    Col("GraphColor", v => g.GraphColor = v);
                    Col("GraphGoldColor", v => g.GraphGoldColor = v);
                    Col("ShadowsColor", v => g.ShadowsColor = v);
                    Col("GraphLinesColor", v => g.GraphLinesColor = v);
                    result = g;
                    break;
                }
                case "LiveSplit.ManualGameTime.dll":
                    result = new ManualGameTimeComponent { UseSegmentTimes = Bool(s, "UseSegmentTimes") ?? true, Padding = PaddingFor(path, s, 1, textPx) };
                    Notes.Add("Manual Game Time: type a time and press Enter in the timer window to set game time and split.");
                    break;
                case "LiveSplit.Sound.dll":
                {
                    var sound = new SoundComponent
                    {
                        GeneralVolume = Math.Clamp((int)Num(s, "GeneralVolume", 100), 0, 100),
                        OutputDevice = (int)Num(s, "OutputDevice", 0),
                        Sounds = Enum.GetValues<SoundEvent>().Select(e => new SoundSetting
                        {
                            Event = e, Files = SoundPaths(s.Element(e.ToString())),
                            Volume = Math.Clamp((int)Num(s, e + "Volume", 0), 0, 100), // LiveSplit reads a missing volume as 0
                        }).ToList(),
                    };
                    int files = sound.Sounds.Sum(x => x.Files.Count), missing = SoundEffects.MissingFiles(sound).Count;
                    Notes.Add($"Sound Effects: {files} sound file{(files == 1 ? "" : "s")}; sounds play only on timer events, through the default audio output.");
                    if (missing > 0)
                        Warnings.Add($"Sound Effects: {missing} sound file{(missing == 1 ? " is" : "s are")} not on this computer (Windows paths?). Choose them in Layout Editor → Sound Effects.");
                    if (sound.OutputDevice != 0) Notes.Add("Sound Effects: LiveSplit's output device is kept for export; LinuXSplit uses the default output.");
                    return sound; // invisible: no background
                }
                case "LiveSplit.ScriptableAutoSplit.dll":
                    result = new UnsupportedComponent { OriginalPath = path, OriginalSettingsXml = s.ToString(SaveOptions.DisableFormatting), ShowPlaceholder = false };
                    Warnings.Add($"Layout autosplitter ({(string?)s.Element("ScriptPath") ?? "no script"}): configure it in the Autosplitter window. Kept for export, not shown.");
                    return result;
                default:
                    Warnings.Add($"Component {path} is not supported; a placeholder keeps it (and its settings) in the layout.");
                    return new UnsupportedComponent { OriginalPath = path, OriginalSettingsXml = s.ToString(SaveOptions.DisableFormatting) };
            }
            result.Background = ComponentBackground(s, path);
            string shortName = path.Replace("LiveSplit.", "").Replace(".dll", "");
            Notes.Add($"Converted {(shortName.Length > 0 ? shortName : "Separator")}.");
            return result;
        }

        /// <summary>A Sound Effects path list: &lt;path&gt; elements, or the old single-path text (LiveSplit's ParsePathListSetting).</summary>
        private static List<string> SoundPaths(XElement? e)
        {
            if (e is null) return [];
            var paths = e.Elements("path").Select(p => p.Value).Where(p => p.Length > 0).Take(32).ToList();
            if (paths.Count == 0 && !e.HasElements && e.Value.Length > 0) paths.Add(e.Value);
            return paths;
        }

        /// <summary>
        /// Settings shared by LiveSplit's label/value components (InfoTimeComponent, InfoTextComponent): the label colour
        /// override, the value colour, two rows and the row height.
        /// </summary>
        private T Info<T>(T c, string path, XElement s, double textPx) where T : LabelValueComponent
        {
            if (Bool(s, "OverrideTextColor") == true && Color(s, "TextColor") is { } text) c.TextColor = text;
            if (Bool(s, "OverrideTimeColor") == true && Color(s, "TimeColor") is { } value) c.ValueColor = value;
            c.TwoRows = Bool(s, "Display2Rows") ?? false;
            c.Padding = PaddingFor(path, s, c.TwoRows ? 2 : 1, textPx);
            return c;
        }

        /// <summary>
        /// LiveSplit's timer format: TimerFormat is DigitsFormat + Accuracy ("1", "0:01", "0:00:01" or with leading
        /// zeros, then "", ".2", ".23", ".234"). Some files store DigitsFormat and Accuracy separately.
        /// </summary>
        public static (TimeDigits Digits, int Decimals) TimerFormatOf(XElement s)
        {
            string format = (string?)s.Element("TimerFormat") ?? "";
            if (format.Length == 0)
            {
                string accuracy = (string?)s.Element("Accuracy") ?? "";
                format = ((string?)s.Element("DigitsFormat") ?? "1") + (accuracy.StartsWith('.') ? accuracy
                    : Accuracy(s, "Accuracy", 2) switch { 0 => "", 1 => ".2", 3 => ".234", _ => ".23" });
            }
            int dot = format.LastIndexOf('.');
            int decimals = dot < 0 ? 0 : Math.Clamp(format.Length - dot - 1, 0, 3);
            string digits = (dot < 0 ? format : format[..dot]).Trim();
            return (digits.Count(c => c == ':') switch { 0 => TimeDigits.Automatic, 1 => TimeDigits.Minutes, _ => TimeDigits.Hours }, decimals);
        }

        private static string? FormatWarning(XElement s)
        {
            string format = (string?)s.Element("TimerFormat") ?? (string?)s.Element("DigitsFormat") ?? "";
            string digits = format.Split('.')[0];
            return digits.StartsWith("00") || digits == "01"
                ? $"Timer: the leading zero of format '{digits}' is not shown (e.g. 1:05 instead of 01:05)."
                : null;
        }

        /// <summary>LiveSplit draws its first column at the right edge: true when the delta comes before the split time.</summary>
        private static bool DeltaRightmost(List<string> types)
        {
            int delta = types.FindIndex(t => t.Contains("Delta")), time = types.FindIndex(t => t.Contains("SplitTime"));
            return delta >= 0 && (time < 0 || delta < time);
        }

        /// <summary>The bottom colour of a LiveSplit gradient setting ("" = plain).</summary>
        private string Gradient(XElement s, string kind, string bottom, string what)
        {
            string type = (string?)s.Element(kind) ?? "Plain";
            if (type == "Plain") return "";
            if (type == "Horizontal") Warnings.Add($"{what}: a horizontal gradient is drawn vertically.");
            return Color(s, bottom) ?? "";
        }

        private void Unsupported(string path, XElement s, params string[] names)
        {
            foreach (string n in names)
                if (Bool(s, n) == true) Warnings.Add($"{path.Replace("LiveSplit.", "").Replace(".dll", "")}: setting {n} is not supported.");
        }

        private Background LayoutBackground(XElement s)
        {
            var bg = new Background { Color1 = Color(s, "BackgroundColor") ?? "#FF0F0F0F", Color2 = Color(s, "BackgroundColor2") ?? "#FF0F0F0F" };
            if (BeforeFonts)
            {
                // LiveSplit before 1.3: one background colour; black meant transparent.
                if (bg.Color1 == "#FF000000") bg.Color1 = "#00000000";
                bg.Color2 = bg.Color1;
            }
            // Before 1.6.1 the kind was BackgroundGradient (Plain, Vertical, Horizontal); LiveSplit ignores BackgroundType there.
            string? type = _version >= new Version(1, 6, 1) ? (string?)s.Element("BackgroundType")
                : (string?)s.Element("BackgroundGradient") switch { null or "Plain" => "SolidColor", "Vertical" => "VerticalGradient", _ => "HorizontalGradient" };
            switch (type)
            {
                case "VerticalGradient": bg.Kind = BackgroundKind.VerticalGradient; break;
                case "HorizontalGradient": bg.Kind = BackgroundKind.HorizontalGradient; break;
                case "Image":
                    bg.Kind = BackgroundKind.Image;
                    bg.ImageOpacity = Math.Clamp(Num(s, "ImageOpacity", 1), 0, 1);
                    bg.ImageBlur = Math.Clamp(Num(s, "ImageBlur", 0), 0, 1);
                    if (_assetDir is null) break;
                    if (ExtractImage((string?)s.Element("BackgroundImage")) is { } image)
                    {
                        Directory.CreateDirectory(_assetDir);
                        string file = Path.Combine(_assetDir, $"{Guid.NewGuid():N}{image.Extension}");
                        File.WriteAllBytes(file, image.Data);
                        bg.ImagePath = file;
                        Notes.Add($"Background image extracted to {file}.");
                    }
                    else Warnings.Add("Missing asset: the background image could not be read from the layout; a solid colour is used.");
                    break;
            }
            return bg;
        }

        private Background? ComponentBackground(XElement s, string path)
        {
            string? c1 = Color(s, "BackgroundColor"), c2 = Color(s, "BackgroundColor2");
            string kind = (string?)s.Element("BackgroundGradient") ?? "Plain";
            if (c1 is null || (kind == "Plain" && c1.StartsWith("#00"))) return null;
            bool timer = path is "LiveSplit.Timer.dll" or "LiveSplit.DetailedTimer.dll";
            if (kind.Contains("Delta") && !timer) Warnings.Add($"{path.Replace("LiveSplit.", "").Replace(".dll", "")}: background mode {kind} is drawn without the delta colour.");
            return new Background
            {
                Kind = kind switch
                {
                    "Vertical" => BackgroundKind.VerticalGradient, "Horizontal" => BackgroundKind.HorizontalGradient, "Alternating" => BackgroundKind.Alternating,
                    "PlainWithDeltaColor" => BackgroundKind.PlainDelta, "VerticalWithDeltaColor" => BackgroundKind.VerticalDelta,
                    "HorizontalWithDeltaColor" => BackgroundKind.HorizontalDelta, _ => BackgroundKind.Solid,
                },
                Color1 = c1, Color2 = c2 ?? c1,
            };
        }
    }

    private static int Accuracy(XElement s, string name, int fallback) =>
        ((string?)s.Element(name)) switch { "Seconds" => 0, "Tenths" => 1, "Hundredths" => 2, "Milliseconds" => 3, _ => fallback };

    private static string AccuracyName(int decimals) => decimals switch { 1 => "Tenths", 2 => "Hundredths", 3 => "Milliseconds", _ => "Seconds" };

    private static double Num(XElement e, string name, double fallback) =>
        double.TryParse((string?)e.Element(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;

    private static bool? Bool(XElement e, string name) =>
        (string?)e.Element(name) is { } v ? string.Equals(v.Trim(), "True", StringComparison.OrdinalIgnoreCase) : null;

    /// <summary>
    /// The Splits component's display settings (accuracies, two rows, times and deltas colours) and, with
    /// <paramref name="columns"/>, its columns as custom columns. Also used to complete layouts saved before these settings existed.
    /// </summary>
    internal static void ApplySplitDisplay(XElement s, ISplitList sp, bool columns)
    {
        sp.SplitTimeDecimals = Accuracy(s, "SplitTimesAccuracy", 0);
        sp.DeltaDecimals = Accuracy(s, "DeltasAccuracy", 1);
        sp.DeltaDropDecimals = Bool(s, "DropDecimals") ?? true;
        sp.SegmentTimeDecimals = Accuracy(s, "SegmentTimesAccuracy", sp.SplitTimeDecimals); // LiveSplit 1.8 formats segment times like split times
        sp.TwoRows = Bool(s, "Display2Rows") ?? false;
        bool times = Bool(s, "OverrideTimesColor") == true;
        sp.BeforeTimesColor = times ? Color(s, "BeforeTimesColor") ?? "" : "";
        sp.CurrentTimesColor = times ? Color(s, "CurrentTimesColor") ?? "" : "";
        sp.AfterTimesColor = times ? Color(s, "AfterTimesColor") ?? "" : "";
        sp.DeltasColor = Bool(s, "OverrideDeltasColor") == true ? Color(s, "DeltasColor") ?? "" : "";
        if (columns && s.Element("Columns") is { } list)
            sp.Columns = [.. list.Elements("Settings").Select(x =>
            {
                string name = (string?)x.Element("Name") ?? "", type = (string?)x.Element("Type") ?? "SplitTime";
                var method = (string?)x.Element("TimingMethod") switch { "Real Time" => TimerSource.RealTime, "Game Time" => TimerSource.GameTime, _ => TimerSource.Current };
                var column = SplitColumn.FromLiveSplit(name, type, (string?)x.Element("Comparison") ?? "Current Comparison", method);
                if (type == "CustomVariable") column.Variable = name.Length > 0 ? name : "?";
                return column;
            })];
    }

    /// <summary>LiveSplit colours are AARRGGBB hex without '#'.</summary>
    private static string? Color(XElement e, string name) =>
        (string?)e.Element(name) is { Length: 8 } v && uint.TryParse(v, NumberStyles.HexNumber, null, out _) ? "#" + v.ToUpperInvariant() : null;

    /// <summary>
    /// Font family, size (converted to pixels from its GraphicsUnit), bold and italic from a BinaryFormatter
    /// System.Drawing.Font blob. The bytes are scanned, never deserialised.
    /// </summary>
    public static LslFont? Font(XElement e, string name)
    {
        if ((string?)e.Element(name) is not { Length: > 0 } text) return null;
        byte[] data;
        try { data = Convert.FromBase64String(text.Trim()); } catch (FormatException) { return null; }
        int start = IndexOf(data, "System.Drawing.Font"u8.ToArray());
        if (start < 0) return null;
        // After the class/member metadata, the Name value is a BinaryObjectString record (0x06, id, 7-bit length, UTF-8),
        // directly followed by the Size single. Style and Unit follow as enum records ("value__" Int32 members).
        for (int i = start; i < data.Length - 6; i++)
        {
            if (data[i] != 0x06) continue;
            int p = i + 5, len = 0, shift = 0;
            while (p < data.Length && shift < 35) { len |= (data[p] & 0x7F) << shift; shift += 7; if ((data[p++] & 0x80) == 0) break; }
            if (len is <= 0 or > 128 || p + len + 4 > data.Length) continue;
            string family = System.Text.Encoding.UTF8.GetString(data, p, len);
            float size = BitConverter.ToSingle(data, p + len);
            if (family.Length == 0 || family.Contains('.') || size is <= 1 or >= 500) continue;
            int after = p + len + 4;
            int? style = EnumValue(data, after, out int next);
            int? unit = style is null ? null : EnumValue(data, next, out _);
            double px = (unit ?? 2) switch
            {
                3 => size * 96.0 / 72, 4 => size * 96.0, 5 => size * 96.0 / 300, 6 => size * 96.0 / 25.4, _ => size,
            };
            return new LslFont(family, (float)px, ((style ?? 0) & 1) != 0, ((style ?? 0) & 2) != 0);
        }
        return null;
    }

    /// <summary>The Int32 "value__" of the next enum record at or after <paramref name="from"/>.</summary>
    private static int? EnumValue(byte[] data, int from, out int next)
    {
        next = from;
        int v = IndexOf(data, "value__"u8.ToArray(), from);
        if (v < 0 || v + 7 + 6 + 4 > data.Length) return null;
        int at = v + 7 + 6; // BinaryTypeEnum, PrimitiveTypeEnum, library id
        next = at + 4;
        return BitConverter.ToInt32(data, at);
    }

    private static readonly byte[] FontHeader = Convert.FromBase64String(
        "AAEAAAD/////AQAAAAAAAAAMAgAAAFFTeXN0ZW0uRHJhd2luZywgVmVyc2lvbj00LjAuMC4wLCBDdWx0dXJlPW5ldXRyYWwsIFB1YmxpY0tleVRva2VuPWIwM2Y1ZjdmMTFkNTBhM2EFAQAAABNTeXN0ZW0uRHJhd2luZy5Gb250BAAAAAROYW1lBFNpemUFU3R5bGUEVW5pdAEABAQLGFN5c3RlbS5EcmF3aW5nLkZvbnRTdHlsZQIAAAAbU3lzdGVtLkRyYXdpbmcuR3JhcGhpY3NVbml0AgAAAAIAAAA=");

    /// <summary>A System.Drawing.Font BinaryFormatter blob (pixel unit), as LiveSplit stores fonts. Pure data, no code.</summary>
    public static string FontBlob(string family, float sizePx, bool bold, bool italic)
    {
        var b = new List<byte>(FontHeader);
        void Lp(string s)
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(s);
            int n = bytes.Length;
            do { byte x = (byte)(n & 0x7F); n >>= 7; b.Add((byte)(x | (n > 0 ? 0x80 : 0))); } while (n > 0);
            b.AddRange(bytes);
        }
        void I(int v) => b.AddRange(BitConverter.GetBytes(v));
        b.Add(0x06); I(3); Lp(family.Length > 0 ? family : "Segoe UI");
        b.AddRange(BitConverter.GetBytes(sizePx));
        b.Add(0x05); I(-4); Lp("System.Drawing.FontStyle"); I(1); Lp("value__"); b.Add(0); b.Add(8); I(2); I((bold ? 1 : 0) | (italic ? 2 : 0));
        b.Add(0x05); I(-5); Lp("System.Drawing.GraphicsUnit"); I(1); Lp("value__"); b.Add(0); b.Add(8); I(2); I(2);
        b.Add(0x0B);
        return Convert.ToBase64String([.. b]);
    }

    public sealed record Image(byte[] Data, string Extension);

    /// <summary>The image bytes embedded in a BinaryFormatter Bitmap blob (PNG, JPEG, GIF or BMP), or null.</summary>
    public static Image? ExtractImage(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64)) return null;
        byte[] data;
        try { data = Convert.FromBase64String(base64.Trim()); } catch (FormatException) { return null; }
        int png = IndexOf(data, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        if (png >= 0)
        {
            int end = IndexOf(data, "IEND"u8.ToArray(), png);
            return end < 0 ? null : new Image(data[png..Math.Min(data.Length, end + 8)], ".png");
        }
        int jpg = IndexOf(data, [0xFF, 0xD8, 0xFF]);
        if (jpg >= 0)
        {
            int end = LastIndexOf(data, [0xFF, 0xD9]);
            return end > jpg ? new Image(data[jpg..(end + 2)], ".jpg") : null;
        }
        int gif = IndexOf(data, "GIF8"u8.ToArray());
        if (gif >= 0) return new Image(data[gif..], ".gif");
        int bmp = IndexOf(data, "BM"u8.ToArray());
        if (bmp >= 0 && bmp + 6 <= data.Length && BitConverter.ToInt32(data, bmp + 2) is int size && size > 26 && bmp + size <= data.Length)
            return new Image(data[bmp..(bmp + size)], ".bmp");
        return null;
    }

    private static int IndexOf(byte[] data, byte[] pattern, int from = 0) =>
        from >= data.Length ? -1 : data.AsSpan(from).IndexOf(pattern) is int i and >= 0 ? from + i : -1;

    private static int LastIndexOf(byte[] data, byte[] pattern) => data.AsSpan().LastIndexOf(pattern);

    // ---------------------------------------------------------------- export

    /// <summary>A font value in LiveSplit units (compared by value, written as a blob).</summary>
    private sealed record FontValue(string Family, double Size, bool Bold, bool Italic);

    /// <summary>The Columns of a split list (compared by the shown columns, rebuilt only when they change).</summary>
    private sealed record ColumnsValue(bool Delta, bool Segment, bool DeltaRightmost);

    /// <summary>A list of &lt;path&gt; elements (Sound Effects), compared by its joined text.</summary>
    private sealed record PathListValue(string Key)
    {
        public IReadOnlyList<string> Paths { get; init; } = [];
        public bool Equals(PathListValue? other) => other is not null && other.Key == Key;
        public override int GetHashCode() => Key.GetHashCode(StringComparison.Ordinal);
    }

    /// <summary>Custom split columns, compared by their LiveSplit settings.</summary>
    private sealed record CustomColumnsValue(string Key)
    {
        public IReadOnlyList<SplitColumn> Columns { get; init; } = [];

        public static CustomColumnsValue Of(IReadOnlyList<SplitColumn> columns) =>
            new(string.Join("\n", columns.Select(c => $"{c.Name}|{c.LiveSplitType}|{ComparisonName(c)}|{MethodName(c)}"))) { Columns = columns };

        /// <summary>The legacy columns these stand for (as layouts saved before custom columns were converted).</summary>
        public ColumnsValue Legacy
        {
            get
            {
                var types = Columns.Select(c => c.LiveSplitType).ToList();
                int delta = types.FindIndex(t => t.Contains("Delta")), time = types.FindIndex(t => t.Contains("SplitTime"));
                return new(types.Count == 0 || delta >= 0, types.Any(t => t.Contains("SegmentTime")), delta >= 0 && (time < 0 || delta < time));
            }
        }

        public bool Equals(CustomColumnsValue? other) => other is not null && other.Key == Key;
        public override int GetHashCode() => Key.GetHashCode(StringComparison.Ordinal);
    }

    /// <summary>True when <paramref name="columns"/> show what the legacy column flags of <paramref name="sp"/> show.</summary>
    internal static bool LegacyColumnsMatch(IReadOnlyList<SplitColumn> columns, ISplitList sp) =>
        CustomColumnsValue.Of(columns).Legacy == new ColumnsValue(sp.ShowDelta, sp.ShowSegmentTime, sp.DeltaRightmost);

    private static string ComparisonName(SplitColumn c) => c.Comparison.Length > 0 ? c.Comparison : "Current Comparison";
    private static string MethodName(SplitColumn c) => c.TimingMethod switch { TimerSource.RealTime => "Real Time", TimerSource.GameTime => "Game Time", _ => "Current Timing Method" };

    private static string C(string color) => LayoutColor.Parse(color, new(255, 255, 255, 255)).ToString()[1..];
    private static string N(double v) => Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture);
    private static string B(bool v) => v ? "True" : "False";

    private static IEnumerable<(string, object)> BackgroundValues(Background? bg)
    {
        if (bg is null)
        {
            yield return ("BackgroundColor", "00FFFFFF");
            yield return ("BackgroundGradient", "Plain");
            yield break;
        }
        yield return ("BackgroundColor", C(bg.Color1));
        yield return ("BackgroundColor2", C(bg.Color2));
        yield return ("BackgroundGradient", bg.Kind switch
        {
            BackgroundKind.VerticalGradient => "Vertical", BackgroundKind.HorizontalGradient => "Horizontal", BackgroundKind.Alternating => "Alternating",
            BackgroundKind.PlainDelta => "PlainWithDeltaColor", BackgroundKind.VerticalDelta => "VerticalWithDeltaColor",
            BackgroundKind.HorizontalDelta => "HorizontalWithDeltaColor", _ => "Plain",
        });
    }

    /// <summary>The LiveSplit timer font size (units) and height (units) a timer component stands for.</summary>
    private static (double FontSize, double Height) TimerUnits(TimerComponent t, LayoutDocument doc, double scale)
    {
        double size = t.TimerFontSize > 0 ? t.TimerFontSize : doc.Style.FontSize * 2.5;
        double height = (t.Height > 0 ? t.Height : size * LayoutMetrics.LineHeight) / scale;
        return (size / scale / Math.Max(0.1, height / 45), height);
    }

    /// <summary>The layout-level values LinuXSplit manages, as LiveSplit setting names and values.</summary>
    private static IEnumerable<(string, object)> LayoutValues(LayoutDocument doc, double scale, TimerComponent? timer)
    {
        var st = doc.Style;
        yield return ("TextColor", C(st.TextColor));
        yield return ("BackgroundColor", C(st.Background.Color1));
        yield return ("BackgroundColor2", C(st.Background.Color2));
        yield return ("PersonalBestColor", C(st.PersonalBestColor));
        yield return ("AheadGainingTimeColor", C(st.AheadColor));
        yield return ("AheadLosingTimeColor", C(st.AheadLosingColor));
        yield return ("BehindGainingTimeColor", C(st.BehindGainingColor));
        yield return ("BehindLosingTimeColor", C(st.BehindColor));
        yield return ("BestSegmentColor", C(st.GoldColor));
        yield return ("UseRainbowColor", B(st.UseRainbowColor));
        yield return ("NotRunningColor", C(st.NotRunningColor));
        yield return ("PausedColor", C(st.PausedColor));
        yield return ("ShadowsColor", C(st.ShadowColor));
        yield return ("ShowBestSegments", B(st.ShowBestSegments));
        yield return ("DropShadows", B(st.DropShadows));
        yield return ("TextOutlineColor", C(st.TextOutlineColor));
        yield return ("Opacity", N(Math.Clamp(st.Opacity, 0.1, 1)));
        if (st.Background.Kind == BackgroundKind.Image) yield return ("ImageOpacity", N(Math.Clamp(st.Background.ImageOpacity, 0, 1)));
        if (st.Background.Kind == BackgroundKind.Image) yield return ("ImageBlur", N(Math.Clamp(st.Background.ImageBlur, 0, 1)));
        yield return ("AlwaysOnTop", B(doc.AlwaysOnTop == WindowTopmost.Always));
        yield return ("MousePassThroughWhileRunning", B(doc.MousePassThroughWhileRunning));
        yield return ("BackgroundType", st.Background.Kind switch
        {
            BackgroundKind.VerticalGradient => "VerticalGradient", BackgroundKind.HorizontalGradient => "HorizontalGradient",
            BackgroundKind.Image => "Image", _ => "SolidColor",
        });
        if (st.FontFamily.Length > 0) yield return ("TextFont", new FontValue(st.FontFamily, Math.Round(st.FontSize / scale, 2), st.FontBold, st.FontItalic));
        string timesFamily = st.TimesFont.Family.Length > 0 ? st.TimesFont.Family : st.FontFamily;
        if (timesFamily.Length > 0)
            yield return ("TimesFont", new FontValue(timesFamily, Math.Round((st.TimesFont.Size > 0 ? st.TimesFont.Size : st.FontSize) / scale, 2), st.TimesFont.Bold, st.TimesFont.Italic));
        string timerFamily = st.TimerFont.Family.Length > 0 ? st.TimerFont.Family : st.FontFamily;
        if (timerFamily.Length > 0)
        {
            double timerSize = timer is not null ? TimerUnits(timer, doc, scale).FontSize : 43.75;
            yield return ("TimerFont", new FontValue(timerFamily, Math.Round(timerSize, 2), st.TimerFont.Bold, st.TimerFont.Italic));
        }
    }

    private static string? PathOf(LayoutComponent c, string? original) => c switch
    {
        TitleComponent => "LiveSplit.Title.dll",
        SplitsComponent => "LiveSplit.Splits.dll",
        SubsplitsComponent => "LiveSplit.Subsplits.dll",
        TimerComponent => original == "LiveSplit.DetailedTimer.dll" ? original : "LiveSplit.Timer.dll",
        ComparisonTimeComponent => "LiveSplit.ComparisonTime.dll",
        ManualGameTimeComponent => "LiveSplit.ManualGameTime.dll",
        PreviousSegmentComponent => "LiveSplit.PreviousSegment.dll",
        SumOfBestComponent => "LiveSplit.SumOfBest.dll",
        DeltaComponent => "LiveSplit.Delta.dll",
        TextComponent => original == "LiveSplit.BlankSpace.dll" ? original : "LiveSplit.Text.dll",
        SeparatorComponent => "",
        GraphComponent => "LiveSplit.Graph.dll",
        DetailedTimerComponent => "LiveSplit.DetailedTimer.dll",
        PossibleTimeSaveComponent => "LiveSplit.PossibleTimeSave.dll",
        RunPredictionComponent => "LiveSplit.RunPrediction.dll",
        TotalPlaytimeComponent => "LiveSplit.TotalPlaytime.dll",
        CurrentComparisonComponent => "LiveSplit.CurrentComparison.dll",
        BlankSpaceComponent => "LiveSplit.BlankSpace.dll",
        CounterComponent => "LiveSplit.Counter.dll",
        HotkeyIndicatorComponent => "LiveSplit.HotkeyIndicator.dll",
        SoundComponent => "LiveSplit.Sound.dll",
        _ => null,
    };

    /// <summary>The component values LinuXSplit manages, as LiveSplit setting names and values.</summary>
    private static IEnumerable<(string, object)> ComponentValues(LayoutComponent c, LayoutDocument doc, double scale, string path)
    {
        switch (c)
        {
            case TitleComponent t:
                yield return ("ShowGameName", B(t.ShowGame));
                yield return ("ShowCategoryName", B(t.ShowCategory));
                yield return ("ShowAttemptCount", B(t.ShowAttemptCount));
                yield return ("ShowFinishedRunsCount", B(t.ShowFinishedRunsCount));
                yield return ("DisplayGameIcon", B(t.ShowGameIcon));
                yield return ("SingleLine", B(t.SingleLine));
                yield return ("TextAlignment", ((int)t.Alignment).ToString(CultureInfo.InvariantCulture));
                yield return ("ShowVariables", B(t.ShowVariables));
                yield return ("ShowPlatform", B(t.ShowPlatform));
                yield return ("ShowRegion", B(t.ShowRegion));
                yield return ("OverrideTitleColor", B(t.TextColor.Length > 0));
                if (t.TextColor.Length > 0) yield return ("TitleColor", C(t.TextColor));
                yield return ("OverrideTitleFont", B(t.Font is not null));
                if (t.Font is { } tf)
                    yield return ("TitleFont", new FontValue(tf.Family.Length > 0 ? tf.Family : doc.Style.FontFamily,
                        Math.Round((tf.Size > 0 ? tf.Size : doc.Style.FontSize) / scale, 2), tf.Bold, tf.Italic));
                break;
            case SplitsComponent sp:
                yield return ("CurrentSplitTopColor", C(sp.CurrentSplitColor));
                yield return ("CurrentSplitBottomColor", C(sp.CurrentSplitColor2.Length > 0 ? sp.CurrentSplitColor2 : sp.CurrentSplitColor));
                yield return ("CurrentSplitGradient", sp.CurrentSplitColor2.Length > 0 ? "Vertical" : "Plain");
                yield return ("VisualSplitCount", sp.VisibleSplits.ToString(CultureInfo.InvariantCulture));
                yield return ("SplitPreviewCount", sp.UpcomingSplits.ToString(CultureInfo.InvariantCulture));
                yield return ("AlwaysShowLastSplit", B(sp.AlwaysShowLastSplit));
                yield return ("DisplayIcons", B(sp.ShowIcons));
                yield return ("IconSize", N(sp.IconSize / scale));
                if (sp.RowHeight > 0) yield return ("SplitHeight", N(Math.Max(0, sp.RowHeight / scale - 25)));
                yield return ("ShowColumnLabels", B(sp.ShowColumnLabels));
                foreach (var v in SplitDisplayValues(sp, doc)) yield return v;
                break;
            case SubsplitsComponent ss:
                yield return ("CurrentSplitTopColor", C(ss.CurrentSplitColor));
                yield return ("CurrentSplitBottomColor", C(ss.CurrentSplitColor2.Length > 0 ? ss.CurrentSplitColor2 : ss.CurrentSplitColor));
                yield return ("CurrentSplitGradient", ss.CurrentSplitColor2.Length > 0 ? "Vertical" : "Plain");
                yield return ("VisualSplitCount", ss.VisibleSplits.ToString(CultureInfo.InvariantCulture));
                yield return ("SplitPreviewCount", ss.UpcomingSplits.ToString(CultureInfo.InvariantCulture));
                yield return ("AlwaysShowLastSplit", B(ss.AlwaysShowLastSplit));
                yield return ("ShowSubsplits", B(ss.AlwaysShowSubsplits));
                yield return ("CurrentSectionOnly", B(ss.OnlyCurrentSection));
                yield return ("ShowThinSeparators", B(ss.SectionSeparators));
                yield return ("ShowHeader", B(ss.ShowHeader));
                yield return ("HeaderTimes", B(ss.HeaderTimes));
                yield return ("IndentSubsplits", B(ss.Indent > 0));
                yield return ("HideSubsplits", B(false));
                yield return ("HeaderTopColor", C(ss.HeaderColor));
                yield return ("HeaderBottomColor", C(ss.HeaderColor2.Length > 0 ? ss.HeaderColor2 : ss.HeaderColor));
                yield return ("HeaderGradient", ss.HeaderColor2.Length > 0 ? "Vertical" : "Plain");
                yield return ("OverrideHeaderColor", B(ss.HeaderTextColor.Length > 0 || ss.HeaderTimesColor.Length > 0));
                if (ss.HeaderTextColor.Length > 0) yield return ("HeaderTextColor", C(ss.HeaderTextColor));
                if (ss.HeaderTimesColor.Length > 0) yield return ("HeaderTimesColor", C(ss.HeaderTimesColor));
                yield return ("HeaderAccuracy", AccuracyName(ss.HeaderDecimals));
                yield return ("HeaderText", B(ss.HeaderText));
                yield return ("HeaderComparison", ss.HeaderComparison.Length > 0 ? ss.HeaderComparison : "Current Comparison");
                yield return ("HeaderTimingMethod", ss.HeaderTimingMethod switch { TimerSource.RealTime => "Real Time", TimerSource.GameTime => "Game Time", _ => "Current Timing Method" });
                yield return ("OverrideSubsplitColor", B(ss.SubsplitColor.Length > 0));
                if (ss.SubsplitColor.Length > 0)
                {
                    yield return ("SubsplitTopColor", C(ss.SubsplitColor));
                    yield return ("SubsplitBottomColor", C(ss.SubsplitColor2.Length > 0 ? ss.SubsplitColor2 : ss.SubsplitColor));
                    yield return ("SubsplitGradient", ss.SubsplitColor2.Length > 0 ? "Vertical" : "Plain");
                }
                yield return ("SectionTimer", B(ss.SectionTimer));
                yield return ("SectionTimerColor", C(ss.SectionTimerColor));
                yield return ("SectionTimerGradient", B(ss.SectionTimerGradient));
                yield return ("SectionTimerAccuracy", AccuracyName(ss.SectionTimerDecimals));
                yield return ("DisplayIcons", B(ss.ShowIcons));
                yield return ("ShowSectionIcon", B(ss.ShowSectionIcon));
                yield return ("ShowIconSectionSplit", B(ss.ShowIconSectionSplit));
                yield return ("IconSize", N(ss.IconSize / scale));
                if (ss.RowHeight > 0) yield return ("SplitHeight", N(Math.Max(0, ss.RowHeight / scale - 25)));
                yield return ("ShowColumnLabels", B(ss.ShowColumnLabels));
                foreach (var v in SplitDisplayValues(ss, doc)) yield return v;
                break;
            case TimerComponent tm:
                yield return (path == "LiveSplit.DetailedTimer.dll" ? "Height" : "TimerHeight", N(TimerUnits(tm, doc, scale).Height));
                yield return (path == "LiveSplit.DetailedTimer.dll" ? "DigitsFormat" : "TimerFormat",
                    tm.Format switch { TimeDigits.Hours => "0:00:01", TimeDigits.Minutes => "0:01", _ => "1" } + (tm.Decimals <= 0 ? "" : "." + "234"[..Math.Clamp(tm.Decimals, 1, 3)]));
                yield return ("TimingMethod", tm.Source switch { TimerSource.RealTime => "Real Time", TimerSource.GameTime => "Game Time", _ => "Current Timing Method" });
                yield return ("DecimalsSize", N(tm.SmallDecimals ? tm.EffectiveDecimalsScale * 50 : 50));
                yield return ("CenterTimer", B(tm.Center));
                yield return ("ShowGradient", B(tm.ShowGradient));
                yield return ("OverrideSplitColors", B(tm.OverrideColor));
                yield return ("TimerColor", C(tm.Color));
                break;
            case ComparisonTimeComponent ct:
                yield return ("Comparison", ct.Comparison);
                yield return ("Accuracy", AccuracyName(ct.Decimals));
                yield return ("Type", ct.TimeType.ToString());
                yield return ("TimingMethod", ct.TimingMethod switch { TimerSource.RealTime => "Real Time", TimerSource.GameTime => "Game Time", _ => "Current Timing Method" });
                yield return ("OverrideTextColor", B(ct.TextColor.Length > 0));
                if (ct.TextColor.Length > 0) yield return ("TextColor", C(ct.TextColor));
                yield return ("Display2Rows", B(ct.TwoRows));
                break;
            case ManualGameTimeComponent mg:
                yield return ("UseSegmentTimes", B(mg.UseSegmentTimes));
                break;
            case TextComponent tx when path == "LiveSplit.BlankSpace.dll":
                yield return ("SpaceHeight", N(tx.Padding * 2 / scale));
                yield break;
            case TextComponent tx:
                yield return ("Text1", tx.Left);
                yield return ("Text2", tx.Right);
                // The left text's own font for LiveSplit before 1.8 (1.8 reads FontOverrides, written too).
                yield return ("OverrideFont1", B(tx.Font is not null));
                if (tx.Font is { } f1)
                    yield return ("Font1", new FontValue(f1.Family.Length > 0 ? f1.Family : doc.Style.FontFamily,
                        Math.Round((f1.Size > 0 ? f1.Size : doc.Style.FontSize) / scale, 2), f1.Bold, f1.Italic));
                yield return ("OverrideFont2", B(tx.Font2 is not null));
                if (tx.Font2 is { } f2)
                    yield return ("Font2", new FontValue(f2.Family.Length > 0 ? f2.Family : doc.Style.FontFamily,
                        Math.Round((f2.Size > 0 ? f2.Size : doc.Style.FontSize) / scale, 2), f2.Bold, f2.Italic));
                foreach (var v in InfoColors(tx)) yield return v;
                break;
            case PreviousSegmentComponent or SumOfBestComponent:
                foreach (var v in InfoColors(c)) yield return v;
                break;
            case SeparatorComponent:
                yield break;
            case DetailedTimerComponent dt:
            {
                static string Format(TimeDigits digits, int decimals) =>
                    digits switch { TimeDigits.Hours => "0:00:01", TimeDigits.Minutes => "0:01", _ => "1" } + (decimals <= 0 ? "" : "." + "234"[..Math.Clamp(decimals, 1, 3)]);
                FontValue Font(FontSpec f) => new(f.Family.Length > 0 ? f.Family : doc.Style.FontFamily, Math.Round((f.Size > 0 ? f.Size : doc.Style.FontSize) / scale, 2), f.Bold, f.Italic);
                yield return ("Height", N(dt.Height / scale));
                yield return ("SegmentTimerSizeRatio", N(dt.SegmentTimerRatio));
                yield return ("TimerShowGradient", B(dt.ShowGradient));
                yield return ("OverrideTimerColors", B(dt.OverrideColor));
                yield return ("SegmentTimerShowGradient", B(dt.SegmentTimerShowGradient));
                yield return ("TimerFormat", Format(dt.Format, dt.Decimals));
                yield return ("SegmentTimerFormat", Format(dt.SegmentFormat, dt.SegmentDecimals));
                yield return ("SegmentTimesAccuracy", AccuracyName(dt.SegmentTimesDecimals));
                yield return ("TimerColor", C(dt.Color));
                yield return ("SegmentTimerColor", C(dt.SegmentTimerColor));
                yield return ("SegmentLabelsColor", C(dt.SegmentLabelsColor));
                yield return ("SegmentTimesColor", C(dt.SegmentTimesColor));
                yield return ("SegmentLabelsFont", Font(dt.SegmentLabelsFont));
                yield return ("SegmentTimesFont", Font(dt.SegmentTimesFont));
                yield return ("SplitNameFont", Font(dt.SplitNameFont));
                yield return ("ShowSplitName", B(dt.ShowSplitName));
                yield return ("SplitNameColor", C(dt.SplitNameColor));
                yield return ("Comparison", dt.Comparison);
                yield return ("Comparison2", dt.Comparison2);
                yield return ("HideComparison1", B(dt.HideComparison1));
                yield return ("HideComparison", B(dt.HideComparison2));
                yield return ("TimingMethod", dt.Source switch { TimerSource.RealTime => "Real Time", TimerSource.GameTime => "Game Time", _ => "Current Timing Method" });
                yield return ("DecimalsSize", N(dt.DecimalsScale * 50));
                yield return ("SegmentTimerDecimalsSize", N(dt.SegmentDecimalsScale * 50));
                break;
            }
            case BlankSpaceComponent bs:
                yield return ("SpaceHeight", N(bs.Height / scale));
                break;
            case PossibleTimeSaveComponent pts:
                yield return ("Accuracy", AccuracyName(pts.Decimals));
                yield return ("DropDecimals", B(pts.DropDecimals));
                yield return ("Comparison", pts.Comparison);
                yield return ("TotalTimeSave", B(pts.Total));
                foreach (var v in InfoColors(pts)) yield return v;
                break;
            case RunPredictionComponent rp:
                yield return ("Accuracy", AccuracyName(rp.Decimals));
                yield return ("Comparison", rp.Comparison);
                foreach (var v in InfoColors(rp)) yield return v;
                break;
            case TotalPlaytimeComponent tp:
                yield return ("ShowTotalHours", B(tp.ShowTotalHours));
                foreach (var v in InfoColors(tp)) yield return v;
                break;
            case HotkeyIndicatorComponent hi:
                yield return ("HotkeysOnColor", C(hi.OnColor));
                yield return ("HotkeysOffColor", C(hi.OffColor));
                yield return ("IndicatorHeight", N(hi.Height / scale));
                yield return ("IndicatorWidth", N(hi.Width / scale));
                yield break; // no background setting
            case CounterComponent ct:
                yield return ("CounterText", ct.Label);
                yield return ("InitialValue", ct.InitialValue.ToString(CultureInfo.InvariantCulture));
                yield return ("Increment", ct.Increment.ToString(CultureInfo.InvariantCulture));
                yield return ("OverrideTextColor", B(ct.TextColor.Length > 0));
                if (ct.TextColor.Length > 0)
                {
                    yield return ("CounterTextColor", C(ct.TextColor));
                    yield return ("CounterValueColor", C(ct.TextColor));
                }
                break;
            case CurrentComparisonComponent cc:
                foreach (var v in InfoColors(cc)) yield return v;
                break;
            case SoundComponent snd:
                yield return ("OutputDevice", snd.OutputDevice.ToString(CultureInfo.InvariantCulture));
                yield return ("GeneralVolume", snd.GeneralVolume.ToString(CultureInfo.InvariantCulture));
                foreach (var e in Enum.GetValues<SoundEvent>())
                {
                    var setting = snd.Of(e);
                    yield return (e.ToString(), new PathListValue(string.Join("\n", setting.Files)) { Paths = setting.Files });
                    yield return (e + "Volume", setting.Volume.ToString(CultureInfo.InvariantCulture));
                }
                yield break; // no background setting
            case DeltaComponent dl:
                yield return ("OverrideTextColor", B(dl.TextColor.Length > 0));
                if (dl.TextColor.Length > 0) yield return ("TextColor", C(dl.TextColor));
                yield return ("Display2Rows", B(dl.TwoRows));
                break;
            case GraphComponent g:
                yield return ("Height", N(g.Height / scale));
                yield return ("Width", N(g.Width / scale));
                yield return ("BehindGraphColor", C(g.BehindGraphColor));
                yield return ("AheadGraphColor", C(g.AheadGraphColor));
                // LiveSplit always draws gridlines; hidden ones are exported as fully transparent.
                yield return ("GridlinesColor", g.ShowGridlines ? C(g.GridlinesColor) : "00000000");
                yield return ("PartialFillColorBehind", C(g.PartialFillColorBehind));
                yield return ("CompleteFillColorBehind", C(g.CompleteFillColorBehind));
                yield return ("PartialFillColorAhead", C(g.PartialFillColorAhead));
                yield return ("CompleteFillColorAhead", C(g.CompleteFillColorAhead));
                yield return ("GraphColor", C(g.GraphColor));
                yield return ("ShadowsColor", C(g.ShadowsColor));
                yield return ("GraphLinesColor", C(g.GraphLinesColor));
                yield return ("LiveGraph", B(g.IsLiveGraph));
                yield return ("FlipGraph", B(g.FlipGraph));
                yield return ("Comparison", g.Comparison);
                yield return ("ShowBestSegments", B(g.ShowBestSegments));
                yield return ("GraphGoldColor", C(g.GraphGoldColor));
                yield break; // LiveSplit's Graph has no component background
        }
        if (c is not SeparatorComponent) foreach (var v in BackgroundValues(c.Background)) yield return v;
    }

    /// <summary>The label and value colour overrides of a LiveSplit info component.</summary>
    private static IEnumerable<(string, object)> InfoColors(LayoutComponent c)
    {
        yield return ("OverrideTextColor", B(c.TextColor.Length > 0));
        if (c.TextColor.Length > 0) yield return ("TextColor", C(c.TextColor));
        yield return ("OverrideTimeColor", B(c.ValueColor.Length > 0));
        if (c.ValueColor.Length > 0) yield return ("TimeColor", C(c.ValueColor));
        if (c is LabelValueComponent lv) yield return ("Display2Rows", B(lv.TwoRows));
    }

    /// <summary>The column and time display values shared by Splits and Subsplits.</summary>
    private static IEnumerable<(string, object)> SplitDisplayValues<T>(T sp, LayoutDocument doc) where T : LayoutComponent, ISplitList
    {
        yield return ("Columns", sp.Columns is { Count: > 0 } custom ? CustomColumnsValue.Of(custom) : new ColumnsValue(sp.ShowDelta, sp.ShowSegmentTime, sp.DeltaRightmost));
        yield return ("SplitTimesAccuracy", AccuracyName(Math.Clamp(sp.SplitTimeDecimals, 0, 3)));
        yield return ("DeltasAccuracy", AccuracyName(Math.Clamp(sp.DeltaDecimals, 0, 3)));
        yield return ("DropDecimals", B(sp.DeltaDropDecimals));
        yield return ("Display2Rows", B(sp.TwoRows));
        bool timesColors = sp.BeforeTimesColor.Length > 0 || sp.CurrentTimesColor.Length > 0 || sp.AfterTimesColor.Length > 0;
        yield return ("OverrideTimesColor", B(timesColors));
        if (timesColors)
        {
            string text = sp.TextColor.Length > 0 ? sp.TextColor : doc.Style.TextColor;
            yield return ("BeforeTimesColor", C(sp.BeforeTimesColor.Length > 0 ? sp.BeforeTimesColor : text));
            yield return ("CurrentTimesColor", C(sp.CurrentTimesColor.Length > 0 ? sp.CurrentTimesColor : text));
            yield return ("AfterTimesColor", C(sp.AfterTimesColor.Length > 0 ? sp.AfterTimesColor : text));
        }
        yield return ("OverrideDeltasColor", B(sp.DeltasColor.Length > 0));
        if (sp.DeltasColor.Length > 0) yield return ("DeltasColor", C(sp.DeltasColor));
    }

    private static string? Version(LayoutComponent c) => c switch
    {
        TitleComponent => "1.7.3", SplitsComponent => "1.6", SubsplitsComponent => "1.7", TimerComponent => "1.5", ComparisonTimeComponent => "1.4",
        ManualGameTimeComponent => "1.4", PreviousSegmentComponent => "1.6", SumOfBestComponent => "1.4", DeltaComponent => "1.4", TextComponent => "1.4",
        GraphComponent => "1.5", PossibleTimeSaveComponent => "1.5", RunPredictionComponent => "1.4", TotalPlaytimeComponent => "1.6",
        CurrentComparisonComponent => "1.4", DetailedTimerComponent => "1.5", CounterComponent => "1.0", SoundComponent => "1.6", _ => null, // Blank Space: no version (not checked against its source)
    };

    /// <summary>
    /// LiveSplit 1.8's FontOverrides element for a component's own text, times and timer fonts. Left as it is when the
    /// fonts equal what the original file gives (so an unchanged export stays identical); otherwise written anew.
    /// </summary>
    private static void MergeFontOverrides(XElement element, LayoutComponent c, LayoutComponent? baseline, LayoutDocument doc, double scale)
    {
        static bool Same(FontSpec? a, FontSpec? b) => a is null ? b is null : b is not null && a.Family == b.Family && Math.Abs(a.Size - b.Size) < 0.01 && a.Bold == b.Bold && a.Italic == b.Italic;
        bool hadElement = element.Element("FontOverrides") is not null;
        var timerFont = OwnTimerFont(c);
        if (baseline is not null
                ? Same(c.Font, baseline.Font) && Same(c.TimesFont, baseline.TimesFont) && Same(timerFont, OwnTimerFont(baseline)) && SameTimerSize(c, baseline, doc, scale)
                : c.Font is null && c.TimesFont is null && timerFont is null) return;
        XElement? Font(string name, FontSpec? f, string fallbackFamily, double fallbackSize) => f is null ? null
            : new XElement(name, new XCData(FontBlob(f.Family.Length > 0 ? f.Family : fallbackFamily, (float)Math.Round((f.Size > 0 ? f.Size : fallbackSize) / scale, 2), f.Bold, f.Italic)));
        var st = doc.Style;
        string timerFamily = timerFont is { Family.Length: > 0 } ? timerFont.Family : st.TimerFont.Family.Length > 0 ? st.TimerFont.Family : st.FontFamily;
        var fresh = new XElement("FontOverrides",
            new XElement("OverrideTimerFont", B(timerFont is not null)),
            timerFont is null ? null : new XElement("TimerFont", new XCData(FontBlob(timerFamily, (float)Math.Round(OwnTimerEm(c, doc, scale), 2), timerFont.Bold, timerFont.Italic))),
            new XElement("OverrideTimesFont", B(c.TimesFont is not null)), Font("TimesFont", c.TimesFont, st.TimesFont.Family.Length > 0 ? st.TimesFont.Family : st.FontFamily, st.TimesFont.Size > 0 ? st.TimesFont.Size : st.FontSize),
            new XElement("OverrideTextFont", B(c.Font is not null)), Font("TextFont", c.Font, st.FontFamily, st.FontSize));
        if (hadElement) element.Element("FontOverrides")!.ReplaceWith(fresh);
        else element.Element("Settings")!.AddAfterSelf(fresh);
    }

    private static FontSpec? OwnTimerFont(LayoutComponent c) => c switch
    {
        TimerComponent t => t.TimerFont, DetailedTimerComponent dt => dt.TimerFont, _ => null,
    };

    /// <summary>
    /// The size of a component's own LiveSplit timer font: LiveSplit sizes the timer from it (and the height), so it
    /// stands for the timer's text size.
    /// </summary>
    private static double OwnTimerEm(LayoutComponent c, LayoutDocument doc, double scale) => c switch
    {
        TimerComponent t => TimerUnits(t, doc, scale).FontSize,
        DetailedTimerComponent { TimerFontSize: > 0 } dt => dt.TimerFontSize / scale * 45 / Math.Max(1, dt.Height / scale * (100 - dt.SegmentTimerRatio) / 100),
        _ => 43.75,
    };

    private static bool SameTimerSize(LayoutComponent c, LayoutComponent baseline, LayoutDocument doc, double scale) =>
        OwnTimerFont(c) is null || Math.Abs(OwnTimerEm(c, doc, scale) - OwnTimerEm(baseline, doc, scale)) < 0.01;

    /// <summary>
    /// Writes the managed values into <paramref name="settings"/>: a value equal to the original file's (its
    /// <paramref name="baseline"/>) is left exactly as it was; everything else is set. Unknown elements are never touched.
    /// </summary>
    private static void Merge(XElement settings, IEnumerable<(string Name, object Value)> values, IEnumerable<(string Name, object Value)>? baseline)
    {
        var before = baseline?.GroupBy(v => v.Name).ToDictionary(g => g.Key, g => g.First().Value);
        foreach (var (name, value) in values)
        {
            // Equal to what the original file converts to: unchanged, so the original (or its absence) is kept.
            if (before is not null && before.TryGetValue(name, out var old) && (Equals(old, value) || old is CustomColumnsValue oc && Equals(oc.Legacy, value))) continue;
            XNode content = value switch
            {
                FontValue f => new XCData(FontBlob(f.Family, (float)f.Size, f.Bold, f.Italic)),
                _ => new XText(value.ToString() ?? ""),
            };
            if (value is CustomColumnsValue custom)
            {
                var element = new XElement("Columns", custom.Columns.Select(x => new XElement("Settings", new XElement("Version", "1.5"),
                    new XElement("Name", x.Variable.Length > 0 ? x.Variable : x.Name), new XElement("Type", x.LiveSplitType),
                    new XElement("Comparison", ComparisonName(x)), new XElement("TimingMethod", MethodName(x)))));
                if (settings.Element("Columns") is { } existing) existing.ReplaceWith(element); else settings.Add(element);
                continue;
            }
            if (value is PathListValue list)
            {
                var element = new XElement(name, list.Paths.Select(x => new XElement("path", x)));
                if (settings.Element(name) is { } existing) existing.ReplaceWith(element); else settings.Add(element);
                continue;
            }
            if (value is ColumnsValue cols)
            {
                var order = new[] { ("+/-", "Delta", cols.Delta), ("Segment", "SegmentTime", cols.Segment), ("Time", "SplitTime", true) };
                if (!cols.DeltaRightmost) Array.Reverse(order); // LiveSplit's first column is the rightmost
                var element = new XElement("Columns", order
                    .Where(x => x.Item3).Select(x => new XElement("Settings", new XElement("Version", "1.5"), new XElement("Name", x.Item1),
                        new XElement("Type", x.Item2), new XElement("Comparison", "Current Comparison"), new XElement("TimingMethod", "Current Timing Method"))));
                if (settings.Element("Columns") is { } existing) existing.ReplaceWith(element); else settings.Add(element);
                continue;
            }
            if (settings.Element(name) is { } e) e.ReplaceNodes(content);
            else settings.Add(new XElement(name, content));
        }
    }

    /// <summary>
    /// Exports a layout as LiveSplit .lsl 1.6.1. An imported layout is merged into its original XML (unchanged and
    /// unknown settings, fonts and images are kept exactly); unsupported placeholders are written back with their
    /// original XML. Sizes are divided by the import scale, so LiveSplit shows the layout as LinuXSplit does.
    /// </summary>
    public static (string Xml, IReadOnlyList<string> Limitations) Export(LayoutDocument doc)
    {
        var limits = new List<string> { "Padding and per-component font sizes of components without a LiveSplit font setting are not exported." };
        if (doc.Components.OfType<TimerComponent>().Any(t => t.OverrideDecimalsColor))
            limits.Add("LiveSplit has no separate decimals colour; the timer colour is used there.");
        double scale = doc.LiveSplitScale is > 0.05 and < 20 ? doc.LiveSplitScale : 1;
        XElement? original = null;
        if (doc.LiveSplitXml.Length > 0)
            try { original = XElement.Parse(doc.LiveSplitXml); } catch (System.Xml.XmlException) { original = null; }
        bool horizontal = doc.Direction == LayoutDirection.Horizontal;
        var root = original is null
            ? new XElement("Layout", new XAttribute("version", "1.6.1"),
                new XElement("Mode", "Vertical"), new XElement("X", 0), new XElement("Y", 0),
                new XElement("VerticalWidth", -1), new XElement("VerticalHeight", -1),
                new XElement("HorizontalWidth", -1), new XElement("HorizontalHeight", -1), new XElement("Settings"), new XElement("Components"))
            : new XElement(original);
        root.SetAttributeValue("version", "1.6.1");
        var baselineConverter = original is null ? null : new Converter(original, null, scale);
        var baselineDoc = baselineConverter?.Convert(doc.Name);
        var settings = root.Element("Settings") ?? new XElement("Settings");
        if (root.Element("Settings") is null) root.Add(settings);
        // The timer font size comes from the first timer (LiveSplit sizes the timer font by the timer's height).
        var timer = doc.Components.OfType<TimerComponent>().FirstOrDefault(t => t.TimerFont is null); // one with its own timer font sizes itself
        TimerComponent? baselineTimer = null;
        if (baselineConverter is not null && timer is { LiveSplitXml.Length: > 0 })
            try
            {
                var t = XElement.Parse(timer.LiveSplitXml);
                baselineTimer = baselineConverter.ConvertWithTimerFont((string?)t.Element("Path") ?? "", t.Element("Settings") ?? new XElement("Settings"), t) as TimerComponent;
            }
            catch (System.Xml.XmlException) { }
        // A layout older than 1.6.1 is written as 1.6.1: the settings whose names or meaning changed are always written.
        var originalVersion = original is null ? new Version(1, 6, 1)
            : System.Version.TryParse((string?)original.Attribute("version"), out var parsedVersion) ? parsedVersion : new Version(1, 0);
        var versioned = new HashSet<string>();
        if (originalVersion < new Version(1, 6, 1)) versioned.UnionWith(["BackgroundType", "BackgroundGradient"]); // was BackgroundGradient
        if (originalVersion < new Version(1, 3)) versioned.UnionWith(["TextFont", "TimesFont", "BackgroundColor", "BackgroundColor2"]); // were MainFont/SplitNamesFont, one colour
        Merge(settings, LayoutValues(doc, scale, timer), baselineDoc is null ? null
            : LayoutValues(baselineDoc, scale, baselineTimer ?? (timer is null ? null : new TimerComponent())).Where(v => !versioned.Contains(v.Item1)));
        var rootValues = new List<(string, object)> { ("Mode", horizontal ? "Horizontal" : "Vertical"), (horizontal ? "HorizontalWidth" : "VerticalWidth", N(doc.Width)) };
        var rootBaseline = baselineDoc is null ? null : new List<(string, object)>
            { ("Mode", baselineDoc.Direction == LayoutDirection.Horizontal ? "Horizontal" : "Vertical"), (horizontal ? "HorizontalWidth" : "VerticalWidth", N(baselineDoc.Width)) };
        Merge(root, rootValues, rootBaseline);
        if (doc.Style.Background.Kind == BackgroundKind.Image && settings.Element("BackgroundImage") is not { Value.Length: > 0 })
            limits.Add("The background image is not exported (a solid colour is used).");

        var components = root.Element("Components") ?? new XElement("Components");
        if (root.Element("Components") is null) root.Add(components);
        components.RemoveNodes();
        foreach (var c in doc.Components)
        {
            if (!c.Enabled)
            {
                limits.Add($"{c.DisplayName} is hidden in LinuXSplit and is not exported (LiveSplit has no hidden components).");
                continue;
            }
            if (c is UnsupportedComponent u)
            {
                components.Add(new XElement("Component", new XElement("Path", u.OriginalPath),
                    u.OriginalSettingsXml.Length > 0 ? XElement.Parse(u.OriginalSettingsXml, LoadOptions.PreserveWhitespace) : new XElement("Settings")));
                continue;
            }
            XElement? source = null;
            if (c.LiveSplitXml.Length > 0)
                try { source = XElement.Parse(c.LiveSplitXml); } catch (System.Xml.XmlException) { source = null; }
            string? originalPath = (string?)source?.Element("Path");
            if (PathOf(c, originalPath) is not { } path)
            {
                if (c is AutosplitterStatusComponent) limits.Add("Autosplitter Status has no LiveSplit equivalent and is not exported.");
                continue;
            }
            if (originalPath is not null && originalPath != path) source = null; // the component changed type
            if (c is GraphComponent { LineWidth: var lw } && Math.Abs(lw - 1.75) > 0.01)
                limits.Add("Graph line thickness is not exported (LiveSplit always uses 1.75 px).");
            var element = source ?? new XElement("Component", new XElement("Path", path), new XElement("Settings", Version(c) is { } v ? new XElement("Version", v) : null));
            var componentSettings = element.Element("Settings") ?? new XElement("Settings");
            if (element.Element("Settings") is null) element.Add(componentSettings);
            var baseline = source is not null && baselineConverter is not null ? baselineConverter.ConvertWithTimerFont(path, componentSettings, source!) : null;
            if (baseline is not null) baselineConverter!.ApplyFontOverrides(baseline, source!);
            Merge(componentSettings, ComponentValues(c, doc, scale, path), baseline is null ? null : ComponentValues(baseline, baselineDoc!, scale, path));
            if (c is not TitleComponent) MergeFontOverrides(element, c, baseline, doc, scale);
            components.Add(element);
        }
        // LiveSplit scales the components to the window height: keep LinuXSplit's scale by sizing the window to match.
        if (!horizontal)
        {
            double total = new Converter(root, null, scale).NaturalTotal;
            double height = Math.Round(total * scale);
            bool changed = original is null || (Math.Abs(total - doc.LiveSplitHeightUnits) > 0.01 && Num(root, "VerticalHeight", -1) > 0);
            if (changed && height > 0 && Math.Abs(Num(root, "VerticalHeight", -1) - height) > 0.5) root.SetElementValue("VerticalHeight", N(height));
        }
        return ("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + root, limits.Distinct().ToList());
    }
}
