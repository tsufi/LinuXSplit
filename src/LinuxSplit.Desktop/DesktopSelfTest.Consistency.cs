using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;
using LinuxSplit.Visual;

namespace LinuxSplit.Desktop;

/// <summary>
/// Stage F.3: the timer window and a browser display ("Active layout") show the same layout the same way. The same
/// run and layout are drawn by the native renderer (headless) and by display.js in a real headless Chromium; compared
/// are the components' heights (±2 px), their texts, and each component's average colour (fonts are rasterised
/// differently, so pixels are compared with a tolerance, not exactly). Skipped without a Chromium-based browser.
/// Uses its own configuration folder only.
/// </summary>
public static partial class DesktopSelfTest
{
    private static void DisplayConsistency(string root, Action<bool, string> check)
    {
        if (BrowserShot.FindBrowser() is null) { Console.WriteLine("SKIP: desktop/browser consistency (no Chromium-based browser installed)"); return; }
        var config = new ConfigStore(Path.Combine(root, "consistency"));
        var pre = config.LoadSettings();
        pre.Web.Port = WebTransparencyTests.FreePortPair();
        pre.Run = new RunDefinition { Game = "Consistency", Category = "Any%", Segments = ["Alpha", "Beta", "Gamma", "Delta"] };
        config.SaveSettings(pre);
        using var app = new AppController(config);
        var doc = new LayoutDocument
        {
            Name = "Consistency", Width = 300,
            Components =
            [
                new TitleComponent { Background = new Background { Kind = BackgroundKind.Image, ImagePath = TestImage(root), ImageBlur = 0.4, Color1 = "#FF101010" } },
                new SplitsComponent { AutoFill = false, VisibleSplits = 4, ShowIcons = false, Background = new Background { Kind = BackgroundKind.Alternating, Color1 = "#FF202838", Color2 = "#FF182030" } },
                new TimerComponent { Background = new Background { Color1 = "#FF0A3A1A" } },
                new PreviousSegmentComponent(),
                new SumOfBestComponent { TwoRows = true, Background = new Background { Color1 = "#FF3A1A0A" } },
                new TextComponent { Left = "Notes", Right = "Consistency" },
            ],
        };
        doc.Style.Background = new Background { Color1 = "#FF101010" };
        app.SaveLayout(doc);
        var display = app.AddDisplay("Consistency", "active");
        T Await<T>(Task<T> task)
        {
            PumpUntil(() => task.IsCompleted, 30000);
            return task.GetAwaiter().GetResult();
        }
        void AwaitTask(Task task)
        {
            PumpUntil(() => task.IsCompleted, 30000);
            task.GetAwaiter().GetResult();
        }
        void Wait(int ms) => PumpUntil(() => false, ms);

        var view = new LayoutView(app);
        var w = new Window { Width = doc.Width, Height = 600, Content = view, Background = Avalonia.Media.Brushes.Black };
        w.Show();
        BrowserShot? browser = null;
        try
        {
            check(app.StartWebServer() is null, "consistency: the display server starts");
            view.Refresh();
            Dispatcher.UIThread.RunJobs();
            using var ms = new MemoryStream();
            w.CaptureRenderedFrame()?.Save(ms, new PngBitmapEncoderOptions());
            var native = RgbaImage.DecodePng(ms.ToArray());
            var evaluated = view.Evaluated;

            browser = Await(BrowserShot.Open((int)doc.Width, 600));
            AwaitTask(browser.Navigate(app.WebServer.DisplayUrl(app.Settings.Web.Displays.First(d => d.Id == display.Id))));
            Wait(2000);
            var json = Await(browser.Evaluate("""
                JSON.stringify([...document.querySelectorAll(".lxs-comp")].map(c => { const r = c.getBoundingClientRect(); return { top: r.top, height: r.height, text: c.innerText }; }))
                """));
            var web = RgbaImage.DecodePng(Await(browser.Screenshot()));
            var layer = (string?)Await(browser.Evaluate("(() => { const s = getComputedStyle(document.querySelector('.lxs-comp'), '::before'); return s.filter + ' | ' + s.backgroundImage; })()"));
            check(layer is not null && !System.Text.RegularExpressions.Regex.IsMatch(layer, @"blur\([1-9]") && layer.Contains("/img/", StringComparison.Ordinal) && app.BlurredFiles.Builds == 1,
                $"consistency: the browser shows the app's blurred copy of a blurred background image (no CSS blur; {layer}; {app.BlurredFiles.Builds} made)");
            var comps = JsonNode.Parse((string)json!)!.AsArray();

            check(comps.Count == evaluated.Count, $"consistency: the browser shows the same components ({comps.Count} vs {evaluated.Count})");
            var heightDiffs = new List<string>();
            var textDiffs = new List<string>();
            var colourDiffs = new List<string>();
            for (int i = 0; i < Math.Min(comps.Count, evaluated.Count); i++)
            {
                var e = evaluated[i];
                double top = (double)comps[i]!["top"]!, height = (double)comps[i]!["height"]!;
                double nativeHeight = LayoutMetrics.ContentHeight(e);
                if (Math.Abs(height - nativeHeight) > 2) heightDiffs.Add($"{e.Component.GetType().Name} {nativeHeight:0.#}/{height:0.#}");

                string webText = Normal((string?)comps[i]!["text"]);
                foreach (var cell in e.Rows.SelectMany(r => r.Cells).Where(c => c.Text.Trim().Length > 0))
                    if (!webText.Contains(Normal(cell.Text), StringComparison.Ordinal)) textDiffs.Add($"{e.Component.GetType().Name} '{cell.Text}'");

                // The band of the component, a little inside its edges, in both pictures.
                int y0 = (int)Math.Ceiling(top) + 2, y1 = (int)Math.Floor(top + height) - 2;
                if (y1 <= y0) continue;
                var a = Mean(native, y0, y1, (int)doc.Width);
                var b = Mean(web, y0, y1, (int)doc.Width);
                double diff = Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
                if (diff > 16) colourDiffs.Add($"{e.Component.GetType().Name} ({a.R:0},{a.G:0},{a.B:0}) vs ({b.R:0},{b.G:0},{b.B:0})");
            }
            check(heightDiffs.Count == 0, $"consistency: component heights match within 2 px (native/browser: {string.Join("; ", heightDiffs)})");
            check(textDiffs.Count == 0, $"consistency: the browser shows the same texts (missing: {string.Join("; ", textDiffs)})");
            check(colourDiffs.Count == 0, $"consistency: each component's average colour matches within 16/255 (native vs browser: {string.Join("; ", colourDiffs)})");
        }
        finally
        {
            if (browser is not null)
            {
                var closing = browser.DisposeAsync().AsTask();
                PumpUntil(() => closing.IsCompleted, 10000);
            }
            w.Close();
            app.StopWebServer();
        }

        static string TestImage(string root)
        {
            string file = Path.Combine(root, "consistency-image.png");
            var image = new Avalonia.Media.Imaging.WriteableBitmap(new Avalonia.PixelSize(64, 32), new Avalonia.Vector(96, 96), Avalonia.Platform.PixelFormats.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
            using (var fb = image.Lock())
            {
                var row = new byte[64 * 4];
                for (int y = 0; y < 32; y++)
                {
                    for (int x = 0; x < 64; x++) { bool on = (x / 8 + y / 8) % 2 == 0; row[x * 4] = on ? (byte)200 : (byte)30; row[x * 4 + 1] = 60; row[x * 4 + 2] = on ? (byte)30 : (byte)160; row[x * 4 + 3] = 255; }
                    System.Runtime.InteropServices.Marshal.Copy(row, 0, fb.Address + y * fb.RowBytes, row.Length);
                }
            }
            image.Save(file, new PngBitmapEncoderOptions());
            return file;
        }

        static string Normal(string? s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        static (double R, double G, double B) Mean(RgbaImage img, int y0, int y1, int width)
        {
            double r = 0, g = 0, b = 0; long n = 0;
            for (int y = Math.Max(0, y0); y < Math.Min(img.Height, y1); y++)
                for (int x = 2; x < Math.Min(img.Width, width) - 2; x++)
                {
                    int i = (y * img.Width + x) * 4;
                    r += img.Pixels[i]; g += img.Pixels[i + 1]; b += img.Pixels[i + 2]; n++;
                }
            return n == 0 ? (0, 0, 0) : (r / n, g / n, b / n);
        }
    }
}
