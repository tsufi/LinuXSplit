using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LinuxSplit.Community;
using LinuxSplit.Layout;
using LinuxSplit.Visual;

namespace LinuxSplit.Desktop;

public static partial class DesktopSelfTest
{
    /// <summary>
    /// Phase 12 in the app: menu entry, off-by-default empty state, sources, offline-first loading, filters, install with
    /// approval (theme, layout, visual autosplitter), cancel, failure, nothing activated, offline cache. Uses a local
    /// index in the test folder only.
    /// </summary>
    private static void CommunityContent(MainWindow window, AppController app, string root, Action<bool, string> check, string[] args)
    {
        check(window.TimerMenu.Items.TryGetValue("community.content", out var cc) && (string?)cc.Header == "Community Content…", "the timer menu has Community Content…");

        // A local index with a theme, a layout and a visual autosplitter.
        string dir = Path.Combine(root, "community-index");
        Directory.CreateDirectory(Path.Combine(dir, "p"));
        string theme = Path.Combine(dir, "p", "theme.zip");
        using (var zip = ZipFile.Open(theme, ZipArchiveMode.Create))
            foreach (var (n, t) in new[] { ("manifest.json", "{ \"lxsTheme\": 1, \"name\": \"Desk Theme\", \"version\": \"1.0.0\", \"entry\": \"index.html\" }"), ("index.html", "<p>x</p>") })
            { using var s = zip.CreateEntry(n).Open(); s.Write(Encoding.UTF8.GetBytes(t)); }
        var layout = LayoutDocument.CreateDefault(); layout.Name = "x"; layout.Width = 310;
        string layoutFile = Path.Combine(dir, "p", "compact.layout.json");
        File.WriteAllText(layoutFile, layout.ToJson());
        var author = new VisualProfileStore(Path.Combine(root, "community-author"));
        var vp = author.Create("Desk visual", "Test Game", "Any%");
        var img = author.AddAsset(vp, RgbaImage.Solid(40, 20, 10, 200, 30), "Mark");
        vp.Rules.Rules.Add(new VisualRule { Id = "rule-start", Name = "Start", Action = VisualAction.Start, Condition = new Condition { Kind = ConditionKind.Image, Assets = [img.Id], Region = new(0.1, 0.1, 0.2, 0.1) } });
        author.Save(vp);
        string lx = Path.Combine(dir, "p", "desk.lxsva");
        Lxsva.Export(author, vp, lx, new PackageInfo("Desk visual", "Tester", "1.0.0", "Test", "CC0-1.0"));
        JsonObject E(string id, string type, string name, string file, string game = "") => new()
        {
            ["id"] = id, ["type"] = type, ["name"] = name, ["version"] = "1.0.0", ["author"] = "Tester", ["license"] = "CC0-1.0",
            ["games"] = game.Length > 0 ? new JsonArray(game) : new JsonArray(), ["categories"] = game.Length > 0 ? new JsonArray("Any%") : new JsonArray(),
            ["download"] = new JsonObject { ["url"] = Path.GetRelativePath(dir, file), ["sha256"] = CommunityIndex.Sha256Hex(File.ReadAllBytes(file)), ["size"] = new FileInfo(file).Length },
        };
        File.WriteAllText(Path.Combine(dir, "index.json"), new JsonObject
        {
            ["lxsCommunityIndex"] = 1, ["name"] = "Desktop test index",
            ["entries"] = new JsonArray(E("desk-theme", "theme", "Desk Theme", theme), E("desk-compact", "layout", "Desk Compact", layoutFile),
                E("desk-visual", "lxsva", "Desk visual", lx, "Test Game"), E("desk-missing", "theme", "Missing file", theme)),
        }.ToJsonString());
        // "Missing file" lists a checksum for a file that is then removed from the index folder.
        var missing = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "index.json")))!;
        missing["entries"]![3]!["download"]!["url"] = "p/gone.zip";
        File.WriteAllText(Path.Combine(dir, "index.json"), missing.ToJsonString());

        string activeLayout = app.Settings.ActiveLayout;
        string? pinned = app.PinnedVisualProfile();
        try
        {
            // Off by default: no sources, an explanation and no network.
            var w = new CommunityWindow(app);
            w.Show();
            Pump(w.LoadAsync(refresh: false));
            check(w.Shown.Count == 0 && w.Status.Text!.Contains("off"), "without sources, community content is off and explained");
            string Rejected(string location) { try { app.AddCommunitySource(location); return ""; } catch (CommunityException ex) { return ex.Message; } }
            check(Rejected("http://example.org/index.json").Contains("https") && app.Settings.CommunitySources.Count == 0, "plain http sources are refused");
            app.AddCommunitySource(dir);
            Pump(w.LoadAsync(refresh: false));
            check(w.Shown.Count == 0 && w.Banner.IsVisible && w.BannerText.Text!.Contains("Refresh"), "a new source is not downloaded until Refresh");
            Pump(w.LoadAsync(refresh: true));
            check(w.Shown.Count == 4 && w.Shown.All(i => i.State == EntryState.Available), $"Refresh loads the index ({w.Shown.Count} items)");

            // Filters.
            w.TypeFilter.SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            check(w.Shown.Count == 2 && w.Shown.All(i => i.Entry.Type == ContentType.WebTheme), "type filter");
            w.TypeFilter.SelectedIndex = 0;
            w.Search.Text = "compact";
            Dispatcher.UIThread.RunJobs();
            check(w.Shown.Count == 1 && w.Shown[0].Entry.Id == "desk-compact", "search");
            w.Search.Text = "";
            w.GameFilter.SelectedItem = "Test Game";
            Dispatcher.UIThread.RunJobs();
            check(w.Shown.Count == 1 && w.Shown[0].Entry.Id == "desk-visual", "game filter");
            w.GameFilter.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();

            CatalogItem Item(string id) => w.Shown.First(i => i.Entry.Id == id);
            // Cancelling the approval installs nothing.
            CommunityWindow.AutoApprove = _ => null;
            check(Pump(w.InstallAsync(Item("desk-theme"))) == "cancelled" && app.Themes.List().Count == 0, "cancelling the approval installs nothing");
            // Approve: theme, layout and visual autosplitter.
            CommunityWindow.AutoApprove = plan => plan.Lxsva is not null ? "copy" : "install";
            check(Pump(w.InstallAsync(Item("desk-theme"))) is null && app.Themes.List().Any(t => t.Name == "Desk Theme") && Item("desk-theme").State == EntryState.Installed,
                $"installing a theme ({w.ActionStatus.Text})");
            check(Pump(w.InstallAsync(Item("desk-compact"))) is null && app.Store.ListLayouts().Contains("Desk Compact") && app.Settings.ActiveLayout == activeLayout,
                "installing a layout does not switch to it");
            check(Pump(w.InstallAsync(Item("desk-visual"))) is null && Item("desk-visual").Record is { } rec && app.VisualProfiles.Exists(rec.LocalId) &&
                  app.PinnedVisualProfile() == pinned && app.LiveVisual is null && app.VisualProfiles.Load(rec.LocalId).Local.CaptureConsent is null,
                "installing a visual autosplitter activates nothing");
            check(Pump(w.InstallAsync(Item("desk-missing"))) is not null && w.ActionStatus.Text!.StartsWith("Not installed"), $"a failed download is reported ({w.ActionStatus.Text})");

            w.Select("desk-theme");
            Dispatcher.UIThread.RunJobs();
            if (args is ["--screenshot", var shot])
            {
                using var file = File.Create(Path.ChangeExtension(shot, null) + "-community.png");
                w.CaptureRenderedFrame()?.Save(file, new PngBitmapEncoderOptions());
            }

            // Offline: the index disappears; the cached copy stays browsable and installed states remain.
            File.Move(Path.Combine(dir, "index.json"), Path.Combine(dir, "index.json.off"));
            Pump(w.LoadAsync(refresh: true));
            check(w.Shown.Count == 4 && w.Banner.IsVisible && w.BannerText.Text!.Contains("cached") && Item("desk-theme").State == EntryState.Installed,
                $"offline, the cached index is shown with an explanation ({w.BannerText.Text})");
            w.Close();
        }
        finally
        {
            CommunityWindow.AutoApprove = null;
            foreach (var s in app.Settings.CommunitySources.ToList()) app.RemoveCommunitySource(s);
        }
    }
}
