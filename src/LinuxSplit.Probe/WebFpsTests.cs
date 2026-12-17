using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Nodes;
using LinuxSplit.Configuration;
using LinuxSplit.Web;

/// <summary>
/// Web display update rates, measured in a real headless browser: how often the timer text actually changes on the
/// served page (built-in layout) and inside the sandboxed theme frame (the documented example theme), at 60, 30 and
/// 15 FPS and Seconds only — switched live on the open page, as OBS keeps it open. Also checks that Seconds only shows
/// no decimals and redraws right after each displayed second (not on an unrelated clock), that the displayed time
/// advances at real speed at every rate, that the 60 FPS loop does not multiply (animation-frame callbacks per
/// second), and that a stopped timer causes no redraws. Skipped when no Chromium-based browser is installed.
/// </summary>
internal static class WebFpsTests
{
    private static int _failures;

    private static void Check(bool ok, string what)
    {
        if (ok) Console.WriteLine("  ok: " + what);
        else { _failures++; Console.Error.WriteLine("FAIL: web-fps: " + what); }
    }

    /// <summary>Counts animation-frame callbacks of the display page (installed before its scripts run).</summary>
    private const string RafCounter =
        "(() => { const raf = window.requestAnimationFrame.bind(window); window.__lxsRaf = 0;" +
        " window.requestAnimationFrame = cb => raf(ts => { window.__lxsRaf++; cb(ts); }); })();";

    /// <summary>Records every DOM update of the element <paramref name="selector"/> for <paramref name="ms"/> ms: time and text.</summary>
    private static string Measure(string selector, int ms) =>
        "new Promise(done => { const t = [], v = []; const el = () => document.querySelector(" + JsonValue.Create(selector).ToJsonString() + ");" +
        " const raf0 = window.__lxsRaf || 0;" +
        " const mo = new MutationObserver(() => { const e = el(); if (e) { t.push(performance.now()); v.push(e.textContent); } });" +
        " mo.observe(document.documentElement, { subtree: true, childList: true, characterData: true });" +
        " setTimeout(() => { mo.disconnect(); done({ t, v, raf: (window.__lxsRaf || 0) - raf0 }); }, " + ms + "); })";

    private sealed record Sample(double[] T, string[] V, int Raf, double Seconds)
    {
        public double Rate => T.Length < 2 ? 0 : (T.Length - 1) * 1000.0 / (T[^1] - T[0]);
        public double RafRate => Raf / Seconds;
        /// <summary>Displayed milliseconds per real millisecond between the first and last redraw.</summary>
        public double Speed => T.Length < 2 ? 0 : (Ms(V[^1]) - Ms(V[0])) / (T[^1] - T[0]);
    }

    /// <summary>Parses "1:02:03.45", "2:03.4", "3" (as LinuxSplit.Layout.TimeFormat writes them) to milliseconds.</summary>
    private static double Ms(string text)
    {
        text = text.Trim().Replace('−', '-');
        bool neg = text.StartsWith('-');
        double total = 0;
        foreach (var part in text.TrimStart('-').Split(':')) total = total * 60 + double.Parse(part, CultureInfo.InvariantCulture);
        return (neg ? -total : total) * 1000;
    }

    private static Sample ToSample(JsonNode? r, int ms) =>
        new([.. r!["t"]!.AsArray().Select(x => (double)x!)], [.. r["v"]!.AsArray().Select(x => (string)x!)], (int)r["raf"]!, ms / 1000.0);

    internal static int SelfTest()
    {
        _failures = 0;
        if (BrowserShot.FindBrowser() is null) { Console.WriteLine("SKIP: web display update rates in a real browser (no Chromium-based browser installed)"); return 0; }
        if (WebTransparencyTests.FixtureDir("example") is not { } fixture) { Console.Error.WriteLine("FAIL: web-fps: docs/web-themes/example not found"); return 3; }
        string dir = Path.Combine(Path.GetTempPath(), $"lxs-web-fps-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try { Run(dir, fixture).GetAwaiter().GetResult(); }
        catch (Exception ex) { _failures++; Console.Error.WriteLine("FAIL: web-fps: unexpected " + ex); }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        if (_failures > 0) return 3;
        Console.WriteLine("PASS: web display update rates measured in a real browser (built-in layout and sandboxed theme: 60/30/15 FPS and Seconds only applied live, aligned seconds without decimals, real-speed time, no duplicate frame loops, no redraws while stopped).");
        return 0;
    }

    private static async Task Run(string dir, string fixture)
    {
        string zip = Path.Combine(dir, "example.zip");
        ZipFile.CreateFromDirectory(fixture, zip);
        var engine = new LinuxSplit.Timing.TimerEngine(LinuxSplit.Timing.Run.Create("Fps", "Any%", "One", "Two"));
        var themes = new ThemeStore(Path.Combine(dir, "themes"));
        string themeId = themes.Import(zip).Id;
        var settings = new WebServerSettings { Port = WebTransparencyTests.FreePortPair() };
        var builtin = new WebDisplay { Name = "OBS", Layout = "builtin:obs-timer", Transparent = true, Fps = 60 };
        var themed = new WebDisplay { Name = "Theme", Layout = "theme:" + themeId, Transparent = true, Fps = 60 };
        settings.Displays.AddRange([builtin, themed]);
        var server = new DisplayServer(new DemoSource(engine), () => settings, themes);
        server.Start();
        try
        {
            engine.Execute(LinuxSplit.Timing.TimerCommand.Start);
            string themeOrigin = $"http://127.0.0.1:{settings.Port + 1}/";
            await Measure(server, engine, builtin, "built-in", (b, ms) => b.Evaluate(Measure(".lxs-cell.timer", ms)));
            engine.Execute(LinuxSplit.Timing.TimerCommand.Resume);
            server.NotifyChanged();
            await Measure(server, engine, themed, "theme", (b, ms) => b.EvaluateInFrame(themeOrigin, Measure("#time", ms)));
        }
        finally { server.Dispose(); }
    }

    private static async Task Measure(DisplayServer server, LinuxSplit.Timing.TimerEngine engine, WebDisplay display, string kind, Func<BrowserShot, int, Task<JsonNode?>> measure)
    {
        await using var b = await BrowserShot.Open(480, 200);
        await b.AddInitScript(RafCounter);
        display.Fps = 60;
        await b.Navigate(server.DisplayUrl(display));
        await Task.Delay(2000); // page, theme frame and a few heartbeats

        async Task<Sample> At(int fps, int ms)
        {
            if (display.Fps != fps) { display.Fps = fps; server.NotifyChanged(); await Task.Delay(600); } // live, page stays open
            return ToSample(await measure(b, ms), ms);
        }

        // 60 FPS over several heartbeats and snapshots: one frame loop, capped at 60 redraws a second.
        var s60 = await At(60, 3000);
        Check(s60.Rate is >= 45 and <= 66, $"{kind}: 60 FPS redraws {s60.Rate:0.0}/s");
        if (kind == "built-in") Check(s60.RafRate <= 75, $"{kind}: 60 FPS uses a single frame loop ({s60.RafRate:0} animation-frame callbacks/s)");
        Check(Math.Abs(s60.Speed - 1) < 0.02, $"{kind}: 60 FPS time advances at real speed ({s60.Speed:0.000})");
        // Displayed value minus page time: the run time is page time + this (the display truncates, so take the largest).
        double phase = s60.T.Zip(s60.V, (t, v) => Ms(v) - t).Max();

        var s30 = await At(30, 2500);
        Check(s30.Rate is >= 25 and <= 32, $"{kind}: 30 FPS redraws {s30.Rate:0.0}/s (applied live)");
        Check(Math.Abs(s30.Speed - 1) < 0.02, $"{kind}: 30 FPS time advances at real speed ({s30.Speed:0.000})");
        var s15 = await At(15, 2500);
        Check(s15.Rate is >= 12.5 and <= 16, $"{kind}: 15 FPS redraws {s15.Rate:0.0}/s (applied live)");
        Check(Math.Abs(s15.Speed - 1) < 0.03, $"{kind}: 15 FPS time advances at real speed ({s15.Speed:0.000})");

        var s1 = await At(1, 3600);
        Check(s1.T.Length is >= 3 and <= 4, $"{kind}: Seconds only redraws once a second ({s1.T.Length} in 3.6 s)");
        Check(s1.V.Length > 0 && s1.V.All(v => !v.Contains('.')), $"{kind}: Seconds only shows no decimals ({string.Join(", ", s1.V)})");
        // Each redraw comes right after the displayed second begins (not up to a second late).
        var late = s1.T.Zip(s1.V, (t, v) => t + phase - Ms(v)).ToArray();
        Check(late.Length > 0 && late.All(l => l is >= -15 and <= 120), $"{kind}: Seconds only redraws right after each second ({string.Join(", ", late.Select(l => l.ToString("0")))} ms after it)");

        // Back to 60 FPS live, then stopped: no redraws and no frame loop at all.
        var again = await At(60, 1500);
        Check(again.Rate is >= 45 and <= 66 && again.V.All(v => v.Contains('.')), $"{kind}: back to 60 FPS live ({again.Rate:0.0}/s, decimals again)");
        if (kind == "built-in")
        {
            // A hidden page (background tab, minimised browser) draws nothing; shown again, it resumes at once.
            const string Hide = "(h => { Object.defineProperty(document, 'hidden', { get: () => h, configurable: true }); document.dispatchEvent(new Event('visibilitychange')); return 1; })";
            await At(30, 300);
            await b.Evaluate(Hide + "(true)");
            await Task.Delay(200);
            var hidden = await At(30, 1500);
            await b.Evaluate(Hide + "(false)");
            await Task.Delay(100);
            var shown = await At(30, 1500);
            Check(hidden.T.Length <= 1 && hidden.Raf == 0, $"{kind}: a hidden page does not redraw ({hidden.T.Length} redraws, {hidden.Raf} animation frames in 1.5 s)");
            Check(shown.Rate is >= 25 and <= 32 && Math.Abs(shown.Speed - 1) < 0.03, $"{kind}: shown again it redraws at 30 FPS at real speed ({shown.Rate:0.0}/s, {shown.Speed:0.000})");
        }
        engine.Execute(LinuxSplit.Timing.TimerCommand.Pause);
        server.NotifyChanged(); // as the desktop app does on every timer event
        await Task.Delay(800);
        var idle = await At(60, 2000);
        Check(idle.T.Length <= 1 && (kind != "built-in" || idle.Raf == 0), $"{kind}: a paused timer causes no redraws ({idle.T.Length} redraws, {idle.Raf} animation frames in 2 s)");
    }
}
