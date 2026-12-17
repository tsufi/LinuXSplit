using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Timing;
using LinuxSplit.Web;

namespace LinuxSplit.Desktop;

/// <summary>
/// Phase 7: the embedded display server reads the authoritative engine through this controller (it never runs its
/// own timer). Display edits replace the display list atomically because the server reads it from other threads.
/// </summary>
public sealed partial class AppController : IDisplaySource
{
    private DisplayServer? _web;
    private readonly Dictionary<string, (DateTime Stamp, LayoutDocument Layout)> _layoutCache = [];

    public DisplayServer WebServer => _web ??= CreateWebServer();
    private ThemeStore? _themes;
    /// <summary>Installed web themes (shared by the display server, the Web Display Manager and community installs).</summary>
    public ThemeStore Themes => _themes ??= new ThemeStore(Path.Combine(Store.Root, "web-themes"));

    private DisplayServer CreateWebServer()
    {
        var server = new DisplayServer(this, () => Settings.Web, Themes, line => AddLog("web: " + line));
        Engine.EventRaised += _ => server.NotifyChanged();
        Changed += server.NotifyChanged;
        Statistics.Changed += server.NotifyChanged; // counted after the engine event: push the new numbers too
        return server;
    }

    // ---- IDisplaySource ----
    TimerDisplayState IDisplaySource.State() => Engine.Snapshot();
    double IDisplaySource.NowMs => Engine.Clock.Now.TotalMilliseconds;
    IReadOnlySet<int>? IDisplaySource.ToggledSections => ToggledSections;
    LayoutIcons? IDisplaySource.Icons => Icons;
    IReadOnlyList<int>? IDisplaySource.Counters(LayoutDocument layout) => ReferenceEquals(layout, AppliedLayout) ? CounterValues : null;
    bool IDisplaySource.GlobalHotkeysActive => GlobalHotkeysActive;
    private BlurredImageFiles? _blurredFiles;
    /// <summary>Blurred background images for browser displays (cache folder, bounded).</summary>
    internal BlurredImageFiles BlurredFiles => LazyInitializer.EnsureInitialized(ref _blurredFiles, () => new BlurredImageFiles(Path.Combine(Store.Root, "cache", "blurred-images")));
    BlurredImage? IDisplaySource.BlurredBackground(string path, double sigma) => BlurredFiles.Get(path, sigma);

    // Original images are watched for changes; the blurred copies get a new file name for every version anyway.
    long IDisplaySource.ImageVersion(string path)
    {
        if (path.StartsWith(Path.Combine(Store.Root, "cache") + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return 0;
        ImageFiles.Track(path);
        return ImageFiles.Version(path);
    }
    System.Text.Json.Nodes.JsonObject? IDisplaySource.Statistics =>
        Settings.Statistics.Enabled ? LinuxSplit.Integration.IntegrationModel.Stats(Statistics.Snapshot(Engine.Run.GameName, Engine.Run.CategoryName)) : null;

    LayoutDocument? IDisplaySource.Layout(string spec)
    {
        if (spec == "active") return AppliedLayout; // never unsaved Layout Editor changes
        if (!spec.StartsWith("layout:", StringComparison.Ordinal)) return null;
        string name = spec["layout:".Length..];
        if (!Store.ListLayouts().Contains(name)) return null;
        string path = Store.LayoutPath(name);
        var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
        lock (_layoutCache)
        {
            if (_layoutCache.TryGetValue(name, out var cached) && cached.Stamp == stamp) return cached.Layout;
            try
            {
                var layout = Store.LoadLayout(name);
                _layoutCache[name] = (stamp, layout);
                return layout;
            }
            catch (Exception ex) when (ex is IOException or LayoutFormatException) { return null; }
        }
    }

    // ---- Server and displays ----

    /// <summary>Starts the display server (and remembers it); returns a readable error.</summary>
    public string? StartWebServer()
    {
        try
        {
            WebServer.Start();
            lock (_saveLock) { Settings.Web.Enabled = true; Store.SaveSettings(Settings); }
            Notify();
            return null;
        }
        catch (DisplayServerException ex)
        {
            AddLog("web: " + ex.Message);
            return ex.Message;
        }
    }

    public void StopWebServer(bool remember = true)
    {
        _web?.Stop();
        if (remember) lock (_saveLock) { Settings.Web.Enabled = false; Store.SaveSettings(Settings); }
        Notify();
    }

    /// <summary>Changes port/LAN (restarts a running server so the new binding takes effect).</summary>
    public string? ConfigureWebServer(int port, bool allowLan)
    {
        bool running = _web?.Running == true;
        if (running) _web!.Stop();
        lock (_saveLock)
        {
            Settings.Web.Port = port;
            Settings.Web.AllowLan = allowLan;
            Store.SaveSettings(Settings);
        }
        return running ? StartWebServer() : null;
    }

    public WebDisplay AddDisplay(string name, string layout)
    {
        var display = new WebDisplay { Name = name, Layout = layout };
        lock (_saveLock)
        {
            Settings.Web.Displays = [.. Settings.Web.Displays, display];
            Store.SaveSettings(Settings);
        }
        Notify();
        return display;
    }

    /// <summary>Edits one display (only that display changes).</summary>
    public void UpdateDisplay(string id, Action<WebDisplay> edit)
    {
        lock (_saveLock)
        {
            var list = Settings.Web.Displays.Select(d => d.Id == id ? Clone(d) : d).ToList();
            if (list.FirstOrDefault(d => d.Id == id) is not { } target) return;
            edit(target);
            target.Fps = WebDisplay.FpsChoices.Contains(target.Fps) ? target.Fps : 30;
            target.Width = Math.Clamp(target.Width, 0, 7680);
            target.Height = Math.Clamp(target.Height, 0, 4320);
            target.Scale = Math.Clamp(target.Scale, 0.25, 4);
            Settings.Web.Displays = list;
            Store.SaveSettings(Settings);
        }
        Notify();
    }

    public void RemoveDisplay(string id)
    {
        lock (_saveLock)
        {
            Settings.Web.Displays = [.. Settings.Web.Displays.Where(d => d.Id != id)];
            Store.SaveSettings(Settings);
        }
        Notify();
    }

    private static WebDisplay Clone(WebDisplay d) => new()
    {
        Id = d.Id, Name = d.Name, Token = d.Token, Enabled = d.Enabled, Layout = d.Layout, Width = d.Width, Height = d.Height,
        Scale = d.Scale, Transparent = d.Transparent, Fps = d.Fps, FontFamily = d.FontFamily, ThemeOptions = new(d.ThemeOptions),
    };

    /// <summary>Saves a built-in web layout as a normal layout so it can be customised in the Layout Editor.</summary>
    public string? CopyBuiltinLayout(string builtinId)
    {
        if (BuiltinWebLayouts.Create(builtinId) is not { } layout) return null;
        string name = layout.Name;
        var existing = Store.ListLayouts();
        for (int i = 2; existing.Contains(name); i++) name = $"{layout.Name} ({i})";
        layout.Name = name;
        Store.SaveLayout(layout);
        return name;
    }

    /// <summary>Compatibility notes for a display's layout (empty when everything renders like the desktop).</summary>
    public IReadOnlyList<string> DisplayReport(WebDisplay display) =>
        WebServer.Resolve(display).Layout is { } layout ? WebCompatibility.Report(layout) : ["Custom theme: rendered by its own HTML/CSS/JS in a sandbox."];
}
