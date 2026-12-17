using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// Stage F.3: the native renderer's text, brush and outline caches. Unchanged frames shape no text again; the caches
/// stay within their bounds however many different texts are drawn; a changed colour, font or text is drawn with the
/// new value (no stale entry is reused), and drawing with a warm cache gives the same pixels as with an empty one.
/// Uses its own configuration folder only.
/// </summary>
public static partial class DesktopSelfTest
{
    private static void RenderCaches(string root, Action<bool, string> check)
    {
        // The cache itself: two generations of at most `capacity` entries each.
        var cache = new RenderCache<int, int>(4);
        for (int i = 0; i < 50; i++) cache.Add(i, i);
        check(cache.Count <= 8, $"render cache stays bounded (50 entries added, {cache.Count} kept, at most 8)");
        check(cache.TryGet(49, out int v) && v == 49 && !cache.TryGet(0, out _), "render cache keeps the newest entries and drops the oldest");
        // Now new = {48, 49}, old = {44..47}. A hit in the old generation moves the entry to the new one, so it survives
        // the next rotation while its former neighbours are dropped.
        check(cache.TryGet(45, out _), "an old-generation entry is found");
        cache.Add(100, 1); cache.Add(101, 1); // new = {48, 49, 45, 100}, then {101} with old = {48, 49, 45, 100}
        check(cache.TryGet(45, out _) && !cache.TryGet(44, out _), "an entry used again moves back to the new generation and survives");

        // Background images (Stage F.6): a layout switching through many image files keeps at most 2 × 8 decoded.
        string images = Path.Combine(root, "cache-images");
        Directory.CreateDirectory(images);
        for (int i = 0; i < 24; i++)
        {
            string file = Path.Combine(images, $"image-{i}.png");
            using (var bitmap = new WriteableBitmap(new Avalonia.PixelSize(8, 8), new Avalonia.Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul))
                bitmap.Save(file, new PngBitmapEncoderOptions());
            check(LayoutView.LoadImage(file) is not null, $"background image {i} loads");
        }
        check(LayoutView.CachedImages <= 16, $"decoded background images stay bounded (24 files, {LayoutView.CachedImages} kept, at most 16)");
        string newest = Path.Combine(images, "image-23.png");
        check(ReferenceEquals(LayoutView.LoadImage(newest), LayoutView.LoadImage(newest)), "a background image in use is decoded once");
        cache.Clear();
        check(cache.Count == 0, "render cache clears");

        using var app = new AppController(new ConfigStore(Path.Combine(root, "render-cache")));
        app.UpdateRun(new RunDefinition { Game = "Cache Test", Category = "Any%", Segments = ["One", "Two", "Three", "Four"] });
        var doc = app.Layout.Clone();
        var view = new LayoutView(app) { LayoutSource = () => doc };
        var w = new Window { Width = 320, Height = 420, Content = view };
        w.Show();
        byte[] Frame()
        {
            view.Refresh(); // re-evaluates the layout (as the timer window does every tick) and redraws
            Dispatcher.UIThread.RunJobs();
            using var ms = new MemoryStream();
            w.CaptureRenderedFrame()?.Save(ms, new PngBitmapEncoderOptions());
            return ms.ToArray();
        }
        try
        {
            var first = Frame();
            // Counted for this view only: other windows left open by earlier tests may draw in between.
            long before = view.OwnTextBuilds, rendersBefore = view.OwnRenders;
            var second = Frame();
            check(first.Length > 0 && view.OwnRenders > rendersBefore && view.OwnTextBuilds == before,
                $"an unchanged frame is drawn and shapes no text again ({view.OwnRenders - rendersBefore} frames, {view.OwnTextBuilds - before} new text layouts)");
            check(first.AsSpan().SequenceEqual(second), "a frame drawn from the cache is identical to the first frame");

            // Invalidation: the cache key holds text, font, size and colours, so a change is drawn at once.
            doc.Style.TextColor = "#FFFF00FF";
            var recoloured = Frame();
            check(!recoloured.AsSpan().SequenceEqual(first), "a changed text colour is drawn (no stale cached text)");
            doc.Style.TextColor = new LayoutDocument().Style.TextColor;
            check(Frame().AsSpan().SequenceEqual(first), "changing the colour back gives the original frame again");

            // Many different texts (a running timer for a while): the caches stay within their bounds.
            app.Execute(TimerCommand.Start);
            for (int i = 0; i < 300; i++) Frame(); // the timer text changes every frame
            app.Execute(TimerCommand.ResetWithoutSaving);
            var (texts, outlines, brushes) = LayoutView.CacheSizes;
            check(texts <= 2048 && outlines <= 1024 && brushes <= 512, $"render caches stay bounded while the timer runs ({texts} texts, {outlines} outlines, {brushes} brushes)");

            // Background image blur (Stage F.4): made once per image and blur (not every frame), timed on a 1920×1080 image,
            // the image's average colour kept, changed blur drawn at once.
            string imageFile = Path.Combine(root, "render-cache-image.png");
            var pattern = new Avalonia.Media.Imaging.WriteableBitmap(new Avalonia.PixelSize(1920, 1080), new Avalonia.Vector(96, 96), Avalonia.Platform.PixelFormats.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
            using (var fb = pattern.Lock())
            {
                var row = new byte[1920 * 4];
                for (int y = 0; y < 1080; y++)
                {
                    for (int x = 0; x < 1920; x++)
                    {
                        bool on = (x / 24 + y / 24) % 2 == 0;
                        row[x * 4] = on ? (byte)230 : (byte)20; row[x * 4 + 1] = (byte)(y * 255 / 1080); row[x * 4 + 2] = on ? (byte)40 : (byte)200; row[x * 4 + 3] = 255;
                    }
                    System.Runtime.InteropServices.Marshal.Copy(row, 0, fb.Address + y * fb.RowBytes, row.Length);
                }
            }
            pattern.Save(imageFile, new PngBitmapEncoderOptions());
            doc.Style.Background = new Background { Kind = BackgroundKind.Image, ImagePath = imageFile, Color1 = "#FF000000" };
            var sharp = Frame();
            long blurs = LayoutView.BlurBuilds;
            var timings = new List<string>();
            byte[] blurredFrame = [];
            foreach (double amount in new[] { 0.1, 0.5, 1.0 })
            {
                doc.Style.Background.ImageBlur = amount;
                blurredFrame = Frame();
                timings.Add($"{amount:0.0}: {LayoutView.LastBlurMs:0.0} ms");
            }
            check(LayoutView.BlurBuilds - blurs == 3, $"each blur amount is made once ({LayoutView.BlurBuilds - blurs})");
            for (int i = 0; i < 5; i++) Frame();
            check(LayoutView.BlurBuilds - blurs == 3, "later frames reuse the blurred image (no blur per frame)");
            Console.WriteLine($"INFO: background blur of a 1920×1080 image: {string.Join(", ", timings)}");
            check(LayoutView.LastBlurMs < 1000, $"blurring a 1920×1080 image takes less than a second ({string.Join(", ", timings)})");
            var sharpImage = LinuxSplit.Visual.RgbaImage.DecodePng(sharp);
            var softImage = LinuxSplit.Visual.RgbaImage.DecodePng(blurredFrame);
            static (double R, double G, double B, double Contrast) Stats(LinuxSplit.Visual.RgbaImage img)
            {
                double r = 0, g = 0, b = 0, contrast = 0; long n = 0;
                for (int y = 300; y < Math.Min(img.Height, 400); y++)
                    for (int x = 10; x < img.Width - 10; x++)
                    {
                        int i = (y * img.Width + x) * 4;
                        r += img.Pixels[i]; g += img.Pixels[i + 1]; b += img.Pixels[i + 2];
                        contrast += Math.Abs(img.Pixels[i] - img.Pixels[i + 4]);
                        n++;
                    }
                return (r / n, g / n, b / n, contrast / n);
            }
            var (sr, sg, sb, sc) = Stats(sharpImage);
            var (br, bg2, bb, bc) = Stats(softImage);
            check(bc < sc * 0.5 && Math.Abs(sr - br) < 12 && Math.Abs(sg - bg2) < 12 && Math.Abs(sb - bb) < 12,
                $"the blurred background is soft and keeps its colours (contrast {sc:0.0} → {bc:0.0}; mean {sr:0},{sg:0},{sb:0} → {br:0},{bg2:0},{bb:0})");
            doc.Style.Background.ImageBlur = 0;
            check(Frame().AsSpan().SequenceEqual(sharp), "blur 0 draws the image sharp again (identical to before)");

            // Stage G.4: an image file replaced or rewritten at the same path is drawn anew (the folder is watched; no
            // polling), with the blur made again from the new picture, and browser addresses get a new version.
            static void Solid(string path, byte r, byte g, byte b)
            {
                using var bmp = new WriteableBitmap(new Avalonia.PixelSize(64, 64), new Avalonia.Vector(96, 96), Avalonia.Platform.PixelFormats.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
                using (var fb = bmp.Lock())
                {
                    var px = new byte[64 * 4];
                    for (int x = 0; x < 64; x++) { px[x * 4] = b; px[x * 4 + 1] = g; px[x * 4 + 2] = r; px[x * 4 + 3] = 255; }
                    for (int y = 0; y < 64; y++) System.Runtime.InteropServices.Marshal.Copy(px, 0, fb.Address + y * fb.RowBytes, px.Length);
                }
                bmp.Save(path, new PngBitmapEncoderOptions());
            }
            (int R, int G, int B) Middle()
            {
                var img = LinuxSplit.Visual.RgbaImage.DecodePng(Frame());
                int i = (img.Height / 2 * img.Width + 5) * 4;
                return (img.Pixels[i], img.Pixels[i + 1], img.Pixels[i + 2]);
            }
            bool WaitFor(Func<(int R, int G, int B), bool> seen)
            {
                var until = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < until)
                {
                    Dispatcher.UIThread.RunJobs();
                    if (seen(Middle())) return true;
                    Thread.Sleep(50);
                }
                return seen(Middle());
            }
            string swapFile = Path.Combine(root, "render-cache-swap.png");
            Solid(swapFile, 220, 20, 20);
            doc.Style.Background = new Background { Kind = BackgroundKind.Image, ImagePath = swapFile, Color1 = "#FF000000", ImageFit = ImageFit.Fill };
            var red = Middle();
            check(red.R > 150 && red.G < 80, $"the first picture is drawn ({red})");
            // The folder's watcher is made on a pool thread (never while drawing): wait until it watches.
            for (var until = DateTime.UtcNow.AddSeconds(5); (app.ImageFiles.WatchedFolders == 0 || app.ImageFiles.Starting) && DateTime.UtcNow < until;) Thread.Sleep(20);
            long version = app.ImageFiles.Version(swapFile);
            string temp = swapFile + ".new.png";
            Solid(temp, 20, 200, 30);
            File.Move(temp, swapFile, overwrite: true); // how editors save: a new file renamed over the old one
            check(WaitFor(c => c.G > 150 && c.R < 80), $"a picture replaced at the same path is drawn ({Middle()})");
            check(app.ImageFiles.Version(swapFile) > version && ((LinuxSplit.Web.IDisplaySource)app).ImageVersion(swapFile) > version,
                "the replaced picture gets a new version for browser displays");
            Solid(swapFile, 30, 40, 210); // rewritten in place
            check(WaitFor(c => c.B > 150 && c.G < 90), $"a picture rewritten in place is drawn ({Middle()})");
            doc.Style.Background.ImageBlur = 0.5;
            var blurredBlue = Middle();
            Solid(swapFile, 230, 220, 20);
            check(blurredBlue.B > 120 && WaitFor(c => c.R > 150 && c.G > 150 && c.B < 100), $"the blurred background is made again from the new picture ({blurredBlue} → {Middle()})");
            check(app.ImageFiles.WatchedFolders >= 1, "the image's folder is watched");
            doc.Style.Background.ImageBlur = 0;

            // A warm cache draws the same pixels as an empty one.
            var warm = Frame();
            LayoutView.ClearRenderCaches();
            check(Frame().AsSpan().SequenceEqual(warm), "a frame drawn with an empty cache is identical to one drawn from the cache");
        }
        finally { w.Close(); }
    }
}
