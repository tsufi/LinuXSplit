using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using LinuxSplit.Configuration;
using LinuxSplit.Visual;
using LinuxSplit.Web;

/// <summary>
/// Regression (OBS transparency): the real served display page — including the sandboxed theme iframe on its
/// separate origin — rendered by a headless Chromium-based browser with a transparent default background (as OBS's
/// browser source), checking PNG alpha in opaque, half-transparent and empty regions, with Transparent on and off,
/// plus live timer updates and reconnection after a server restart. Skipped when no such browser is installed.
/// </summary>
internal static class WebTransparencyTests
{
    private static int _failures;

    private static void Check(bool ok, string what)
    {
        if (ok) return;
        _failures++;
        Console.Error.WriteLine("FAIL: web-transparency: " + what);
    }

    internal static string? FixtureDir(string name = "alpha-test")
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "docs", "web-themes", name))) return Path.Combine(d.FullName, "docs", "web-themes", name);
        var cwd = Path.Combine(Environment.CurrentDirectory, "docs", "web-themes", name);
        return Directory.Exists(cwd) ? cwd : null;
    }

    internal static int FreePortPair()
    {
        for (int i = 0; i < 50; i++)
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            if (port > 60000) continue;
            try { var n = new TcpListener(IPAddress.Loopback, port + 1); n.Start(); n.Stop(); return port; }
            catch (SocketException) { }
        }
        throw new InvalidOperationException("no free port pair");
    }

    private static (byte R, byte G, byte B, byte A) Px(RgbaImage img, int x, int y)
    {
        int i = (y * img.Width + x) * 4;
        return (img.Pixels[i], img.Pixels[i + 1], img.Pixels[i + 2], img.Pixels[i + 3]);
    }

    /// <summary>Pixels of the theme's timer text area (they change while the timer runs).</summary>
    private static byte[] TimerArea(RgbaImage img) => img.Crop(0, 220, 360, 50).Pixels;

    internal static int SelfTest()
    {
        _failures = 0;
        if (BrowserShot.FindBrowser() is null) { Console.WriteLine("SKIP: web transparency in a real browser (no Chromium-based browser installed)"); return 0; }
        if (FixtureDir() is not { } fixture) { Console.Error.WriteLine("FAIL: web-transparency: docs/web-themes/alpha-test not found"); return 3; }
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-web-alpha-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try { Run(dir, fixture).GetAwaiter().GetResult(); }
        catch (Exception ex) { _failures++; Console.Error.WriteLine("FAIL: web-transparency: unexpected " + ex); }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        if (_failures > 0) return 3;
        Console.WriteLine("PASS: web transparency in a real browser (built-in and sandboxed theme displays: opaque, 50% and empty regions keep their alpha with Transparent on; opaque background with it off; live timer updates and reconnection).");
        return 0;
    }

    private static async Task Run(string dir, string fixture)
    {
        string zip = Path.Combine(dir, "alpha.zip");
        ZipFile.CreateFromDirectory(fixture, zip);
        var run = LinuxSplit.Timing.Run.Create("Alpha", "Any%", "One", "Two");
        var engine = new LinuxSplit.Timing.TimerEngine(run);
        var themes = new ThemeStore(Path.Combine(dir, "themes"));
        string themeId = themes.Import(zip).Id;
        var settings = new WebServerSettings { Port = FreePortPair() };
        var builtin = new WebDisplay { Name = "OBS", Layout = "builtin:obs-timer", Transparent = true };
        var themed = new WebDisplay { Name = "Theme", Layout = "theme:" + themeId, Transparent = true };
        var opaque = new WebDisplay { Name = "Theme opaque", Layout = "theme:" + themeId, Transparent = false };
        settings.Displays.AddRange([builtin, themed, opaque]);
        var server = new DisplayServer(new DemoSource(engine), () => settings, themes);
        server.Start();
        try
        {
            engine.Execute(LinuxSplit.Timing.TimerCommand.Start);

            // Built-in transparent layout: everything outside the timer text is fully transparent, the text is visible.
            var b = RgbaImage.DecodePng((await BrowserShot.Capture(server.DisplayUrl(builtin), 640, 300, [2000]))[0]);
            int clear = 0, visible = 0;
            for (int y = 0; y < b.Height; y += 4) for (int x = 0; x < b.Width; x += 4) { var a = Px(b, x, y).A; if (a == 0) clear++; else if (a == 255) visible++; }
            Check(Px(b, 630, 290).A == 0 && clear > visible && visible > 0, $"built-in transparent layout: empty areas alpha 0, timer visible ({clear} clear / {visible} opaque samples, corner {Px(b, 630, 290)})");

            // Theme with Transparent on: alpha preserved through the sandboxed iframe; timer updates; reconnection.
            var shots = await BrowserShot.Capture(server.DisplayUrl(themed), 640, 300, [2000, 1200, 6000], async i =>
            {
                if (i == 1) { server.Stop(); await Task.Delay(1500); server.Start(); } // LinuXSplit restarts while OBS keeps the page
            });
            var t0 = RgbaImage.DecodePng(shots[0]);
            var red = Px(t0, 100, 100); var half = Px(t0, 300, 100); var empty = Px(t0, 500, 100);
            Check(red == (255, 0, 0, 255), $"theme: opaque region stays opaque ({red})");
            Check(half.A is >= 120 and <= 136 && half.G > 240 && half.R < 10, $"theme: 50% region keeps its alpha ({half})");
            Check(empty.A == 0 && Px(t0, 630, 290).A == 0, $"theme: empty region is fully transparent ({empty}) — not the browser's dark-scheme backdrop");
            var t1 = RgbaImage.DecodePng(shots[1]);
            Check(!TimerArea(t0).SequenceEqual(TimerArea(t1)), "theme receives live timer updates (the timer text changes)");
            var t2 = RgbaImage.DecodePng(shots[2]);
            var t3 = RgbaImage.DecodePng((await BrowserShot.Capture(server.DisplayUrl(themed), 640, 300, [2500]))[0]);
            Check(Px(t2, 500, 100).A == 0 && Px(t2, 100, 100) == (255, 0, 0, 255) && !TimerArea(t1).SequenceEqual(TimerArea(t2)),
                "after a server restart the display reconnects, keeps transparency and the timer runs on");
            Check(Px(t3, 500, 100).A == 0, "a freshly opened page is transparent too");

            // Transparent off: the page background is opaque; the theme's own alpha blends onto it.
            var o = RgbaImage.DecodePng((await BrowserShot.Capture(server.DisplayUrl(opaque), 640, 300, [2000]))[0]);
            Check(Px(o, 500, 100) == (5, 5, 6, 255) && Px(o, 100, 100) == (255, 0, 0, 255) && Px(o, 300, 100).A == 255,
                $"Transparent off: opaque background (empty {Px(o, 500, 100)}, half {Px(o, 300, 100)})");
        }
        finally { server.Dispose(); }
    }
}
