using System.Net.Http;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using LinuxSplit.Asl;
using LinuxSplit.Configuration;
using LinuxSplit.Library;
using LinuxSplit.Timing;
using LinuxSplit.Web;

namespace LinuxSplit.Desktop;

/// <summary>
/// <c>linuxsplit --smoke-test</c>: a quick check of an installed or packaged build, run anywhere (no source tree, no
/// SDK). Uses a temporary configuration only. Checks that the UI renders (Skia, fonts, icons), the settings and editor
/// windows open, the isolated ASL host starts with its sandbox, the WebAssembly runtime's native library loads, and
/// the display server and LiveSplit Server answer on localhost, and the splits library's SQLite works (with
/// <c>--library PATH</c>: a copy of that library opens and is upgraded if older). Exit code 0 = all fine.
/// </summary>
public static class SmokeTest
{
    public static int Run(string[] args)
    {
        var results = new List<(bool Ok, string What)>();
        void Check(bool ok, string what) => results.Add((ok, what));
        string root = Path.Combine(Path.GetTempPath(), $"linuxsplit-smoke-{Environment.ProcessId}");
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(root, "xdg-data"));
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", Path.Combine(root, "xdg-cache"));
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(root, "xdg-config"));
        GlobalHotkeyBackends.BlockedForTests = true;
        Console.WriteLine(AppInfo.Describe());
        try
        {
            AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            using var app = new AppController(new ConfigStore(Path.Combine(root, "config")));
            App.Controller = app;
            var window = new MainWindow(app);
            window.Show();
            window.Frame();
            Dispatcher.UIThread.RunJobs();
            var frame = window.CaptureRenderedFrame();
            Check(frame is { PixelSize.Width: > 100 }, $"timer window renders ({frame?.PixelSize})");
            Check(Branding.WindowIcon() is not null && Avalonia.Platform.AssetLoader.Exists(Branding.IconUri), "icons and branding assets load");
            Check(Branding.MonoFont.Name.Length > 0, "bundled fonts load");
            foreach (Window w in new Window[] { new SettingsWindow(app), new LayoutEditorWindow(app), new WebDisplayWindow(app), new CommunityWindow(app) })
            {
                w.Show();
                Dispatcher.UIThread.RunJobs();
                w.Close();
            }
            Check(true, "settings, layout editor, web displays and community windows open");

            using (var host = new AslHostClient(_ => { }))
            {
                var sandbox = host.Request(new JsonObject { ["op"] = "sandbox" }, TimeSpan.FromSeconds(30));
                Check(((string?)sandbox["status"] ?? "").Length > 0, $"isolated ASL host starts ({(string?)sandbox["status"] ?? sandbox.ToJsonString()})");
            }
            try
            {
                using var engine = new Wasmtime.Engine();
                Check(true, "WebAssembly runtime (native libwasmtime) loads");
            }
            catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or BadImageFormatException)
            {
                Check(false, "WebAssembly runtime (native libwasmtime) loads: " + ex.Message);
            }

            // The experimental splits library: SQLite (the bundled native library) creates, writes and reads a library.
            // With --library PATH, a copy of that library opens (an older format is upgraded on the copy, after a
            // backup of the copy); the given file is only read.
            try
            {
                string dbPath = Path.Combine(root, "smoke-library.db");
                var run = new Run { GameName = "Smoke test", CategoryName = "Any%" };
                run.Segments.Add(new Segment("One"));
                long id;
                using (var lib = LibraryDatabase.Open(dbPath, create: true)) id = lib.Add(run);
                using (var lib = LibraryDatabase.Open(dbPath))
                    Check(lib.Open(id).Run.Segments.Count == 1 && lib.CheckIntegrity().Count == 0, $"splits library: create, write, read (SQLite {LibraryDatabase.SqliteVersion})");
                if (args.SkipWhile(a => a != "--library").Skip(1).FirstOrDefault() is { } given)
                {
                    string copy = Path.Combine(root, "library-copy.db");
                    foreach (string suffix in new[] { "", "-wal" })
                        if (File.Exists(given + suffix)) File.Copy(given + suffix, copy + suffix);
                    long before = LibraryDatabase.FileVersion(copy);
                    int entries;
                    bool ok;
                    using (var lib = LibraryDatabase.Open(copy, backupBeforeUpgrade: Path.Combine(root, "library-copy-before-upgrade.db")))
                    {
                        var runs = lib.ListRuns();
                        entries = runs.Count;
                        ok = lib.CheckIntegrity().Count == 0 && runs.All(r => lib.Open(r.Id).Run.Segments.Count == r.Segments);
                    }
                    Check(ok, $"a copy of the given library opens: format {before} -> {LibraryDatabase.FileVersion(copy)}, {entries} entries");
                }
            }
            catch (Exception ex) when (ex is LibraryException or Microsoft.Data.Sqlite.SqliteException or IOException or DllNotFoundException or TypeInitializationException)
            {
                Check(false, "splits library: " + ex.Message);
            }

            app.Settings.Web.Port = FreePortPair();
            string? webError = app.StartWebServer();
            var display = app.Settings.Web.Displays.FirstOrDefault() ?? new WebDisplay { Name = "Smoke", Layout = "builtin:classic" };
            if (!app.Settings.Web.Displays.Contains(display)) app.Settings.Web.Displays.Add(display);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            string page = webError is null ? http.GetStringAsync(app.WebServer.DisplayUrl(display)).GetAwaiter().GetResult() : "";
            Check(webError is null && page.Contains("lxs-root"), $"display server serves a display page ({webError})");
            app.StopWebServer();

            app.Settings.LiveSplitServer.Port = FreePortPair();
            app.Settings.LiveSplitServer.Enabled = true;
            app.ApplyLiveSplitServer();
            string? pong = null;
            using (var tcp = new System.Net.Sockets.TcpClient("127.0.0.1", app.Settings.LiveSplitServer.Port))
            {
                var stream = tcp.GetStream();
                stream.ReadTimeout = 3000;
                stream.Write("ping\r\n"u8);
                var buf = new byte[16];
                pong = System.Text.Encoding.UTF8.GetString(buf, 0, stream.Read(buf)).Trim();
            }
            Check(pong == "pong", "LiveSplit Server answers on localhost");
            app.Settings.LiveSplitServer.Enabled = false;
            app.ApplyLiveSplitServer();
            window.Close();
        }
        catch (Exception ex) { Check(false, "unexpected " + ex.GetType().Name + ": " + ex.Message); }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        foreach (var (ok, what) in results) Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
        bool pass = results.All(r => r.Ok) && results.Count >= 8;
        Console.WriteLine(pass ? "SMOKE TEST PASSED" : "SMOKE TEST FAILED");
        return pass ? 0 : 1;
    }

    private static int FreePortPair()
    {
        for (int i = 0; i < 50; i++)
        {
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            l.Start();
            int port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            try
            {
                var second = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port + 1);
                second.Start();
                second.Stop();
                if (port < 65000) return port;
            }
            catch (System.Net.Sockets.SocketException) { }
        }
        return 47455;
    }
}
