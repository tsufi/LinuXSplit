using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using LinuxSplit.Community;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;
using LinuxSplit.Visual;
using LinuxSplit.Web;

/// <summary>
/// Phase 12 community content: index format and policy, search and filters, offline cache, downloads (progress,
/// failures, wrong hashes, oversize, redirects), installation, updates and rollback of visual autosplitters, web
/// themes and layouts through the existing validators, preservation of local data, malicious packages, previews,
/// and the committed example index. Everything runs in temporary directories with a local HTTP server
/// (127.0.0.1 only); the user's data is never touched.
/// </summary>
internal static class CommunityTests
{
    private static int _failures;

    private static void Check(bool ok, string what)
    {
        if (ok) return;
        _failures++;
        Console.Error.WriteLine("FAIL: community: " + what);
    }

    internal static int SelfTest()
    {
        _failures = 0;
        string root = Path.Combine(Path.GetTempPath(), $"lxs-community-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try { Run(root).GetAwaiter().GetResult(); }
        catch (Exception ex) { _failures++; Console.Error.WriteLine("FAIL: community: unexpected " + ex); }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        if (_failures > 0) return 3;
        Console.WriteLine("PASS: community content (index format/policy, search and filters, offline cache, download progress/failures/hash/size/redirect checks, install/update/rollback of visual autosplitters, themes and layouts with backups and local data kept, never activated, malicious packages, previews, example index).");
        return 0;
    }

    // ---------------- Fixtures ----------------

    /// <summary>A minimal local web server (127.0.0.1) serving byte arrays, status codes and redirects.</summary>
    private sealed class TestServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        public readonly Dictionary<string, Func<HttpListenerResponse, byte[]?>> Routes = [];
        public int Requests;
        public string Base { get; }

        public TestServer()
        {
            int port = WebTransparencyTests.FreePortPair();
            Base = $"http://127.0.0.1:{port}/";
            _listener.Prefixes.Add(Base);
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = await _listener.GetContextAsync(); } catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
                    Interlocked.Increment(ref Requests);
                    try
                    {
                        var res = ctx.Response;
                        byte[]? body = Routes.TryGetValue(ctx.Request.Url!.AbsolutePath, out var route) ? route(res) : null;
                        if (body is null && res.StatusCode == 200) res.StatusCode = 404;
                        if (body is not null) { res.ContentLength64 = body.Length; await res.OutputStream.WriteAsync(body); }
                        res.Close();
                    }
                    catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException) { }
                }
            });
        }

        public void File(string path, byte[] data) => Routes[path] = _ => data;
        public void Dispose() { if (_listener.IsListening) { _listener.Stop(); _listener.Close(); } }
    }

    private static string Zip(string path, params (string Name, string Text)[] files)
    {
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (n, t) in files) { using var s = zip.CreateEntry(n).Open(); s.Write(Encoding.UTF8.GetBytes(t)); }
        return path;
    }

    private static string ThemeManifest(string version) => $$"""{ "lxsTheme": 1, "name": "Community Clock", "version": "{{version}}", "author": "Tester", "entry": "index.html" }""";

    /// <summary>A visual autosplitter package (rules and one reference image).</summary>
    private static string LxsvaPackage(string dir, string version, out byte[] referencePng)
    {
        var store = new VisualProfileStore(Path.Combine(dir, "author-" + version));
        var p = store.Create("Demo visual", "Demo Game", "Any%", SetupKind.Emulator);
        var logo = store.AddAsset(p, VisualRecognitionTests.Frame(logo: true).Crop(new NormRect(0.1, 0.1, 0.3, 0.2)), "Logo");
        p.Rules.Rules.Add(new VisualRule { Id = "rule-start", Name = "Start on logo", Action = VisualAction.Start, Condition = new Condition { Kind = ConditionKind.Image, Assets = [logo.Id], Region = new(0.1, 0.1, 0.3, 0.2) } });
        p.Manifest.PackageId = "pkg-demo-visual-community";
        store.Save(p);
        string pkg = Path.Combine(dir, $"demo-{version}.lxsva");
        Lxsva.Export(store, p, pkg, new PackageInfo("Demo visual", "Runner A", version, "Splits on the logo.", "CC-BY-4.0"));
        referencePng = File.ReadAllBytes(Path.Combine(p.Directory, "references", logo.File));
        return pkg;
    }

    private static JsonObject Entry(string id, string type, string name, string version, string url, byte[] data, string license = "MIT") => new()
    {
        ["id"] = id, ["type"] = type, ["name"] = name, ["version"] = version, ["author"] = "Tester", ["license"] = license,
        ["description"] = "Test entry " + name, ["games"] = new JsonArray("Demo Game"), ["categories"] = new JsonArray("Any%"),
        ["requires"] = new JsonObject { ["linuxsplit"] = "0.1.0", ["format"] = 1 },
        ["download"] = new JsonObject { ["url"] = url, ["sha256"] = CommunityIndex.Sha256Hex(data), ["size"] = data.Length },
    };

    private static byte[] Index(params JsonObject[] entries) =>
        Encoding.UTF8.GetBytes(new JsonObject { ["lxsCommunityIndex"] = 1, ["name"] = "Test index", ["entries"] = new JsonArray([.. entries]) }.ToJsonString());

    // ---------------- Tests ----------------

    private static async Task Run(string root)
    {
        IndexFormat(root);
        await Workflow(root);
        await ExampleIndex(root);
    }

    /// <summary>Index parsing, URL policy, compatibility and filters (no network).</summary>
    private static void IndexFormat(string root)
    {
        // Sources: https anywhere, http only on this computer, local folders; nothing else.
        string Error(string loc) { try { CommunitySource.Parse(loc); return ""; } catch (CommunityException ex) { return ex.Message; } }
        Check(Error("https://example.org/index.json") == "" && Error("http://127.0.0.1:9/index.json") == "" && Error("http://localhost:9/i.json") == "" && Error(root) == "",
            "https, loopback http and local folders are accepted as sources");
        Check(Error("http://example.org/index.json").Contains("https") && Error("ftp://example.org/x").Length > 0 && Error("relative/folder").Length > 0 &&
              Error("https://user:pw@example.org/i.json").Length > 0 && Error("").Length > 0,
            "plain http, other schemes, relative paths, credentials and empty sources are rejected");
        Check(CommunitySource.Parse(root).IndexUri.LocalPath == Path.Combine(root, "index.json"), "a folder source means its index.json");

        var remote = CommunitySource.Parse("https://example.org/lxs/index.json");
        byte[] data = Encoding.UTF8.GetBytes("x");
        CommunityIndex Parse(byte[] json) => CommunityIndex.Parse(json, remote);
        string ParseError(string json) { try { Parse(Encoding.UTF8.GetBytes(json)); return ""; } catch (CommunityException ex) { return ex.Message; } }
        Check(ParseError("not json").Contains("not valid JSON") && ParseError("[]").Length > 0 && ParseError("{\"entries\":[]}").Contains("lxsCommunityIndex") &&
              ParseError("{\"lxsCommunityIndex\":2,\"entries\":[]}").Contains("Update LinuXSplit") && ParseError("{\"lxsCommunityIndex\":1}").Contains("entries"),
            "invalid indexes and newer index formats are refused with clear messages");

        var good = Entry("good-theme", "theme", "Good", "1.0.0", "packages/good.zip", data);
        var badId = Entry("Bad ID", "theme", "Bad", "1.0.0", "a.zip", data);
        var noLicense = Entry("no-license", "theme", "NoLicense", "1.0.0", "a.zip", data); noLicense.Remove("license");
        var badSha = Entry("bad-sha", "theme", "BadSha", "1.0.0", "a.zip", data); badSha["download"]!["sha256"] = "1234";
        var plainHttp = Entry("plain-http", "theme", "Http", "1.0.0", "http://example.org/a.zip", data);
        var fileUrl = Entry("file-url", "theme", "File", "1.0.0", "file:///etc/passwd", data);
        var dup = Entry("good-theme", "layout", "Dup", "1.0.0", "a.json", data);
        var future = Entry("future-type", "splits-v9", "Future", "1.0.0", "a.bin", data);
        var newerApp = Entry("newer-app", "theme", "Newer", "1.0.0", "a.zip", data); newerApp["requires"]!["linuxsplit"] = "99.0";
        var newerFormat = Entry("newer-format", "lxsva", "NewerFormat", "1.0.0", "a.lxsva", data); newerFormat["requires"]!["format"] = 5;
        var huge = Entry("huge", "layout", "Huge", "1.0.0", "a.json", data); huge["download"]!["size"] = 50L << 20;
        var index = Parse(Index(good, badId, noLicense, badSha, plainHttp, fileUrl, dup, future, newerApp, newerFormat, huge));
        Check(index.Entries.Select(e => e.Id).SequenceEqual(["good-theme", "future-type", "newer-app", "newer-format", "huge"]) && index.Warnings.Count == 6,
            $"invalid entries are skipped with a warning each (ids, licence, checksum, plain http, local file, duplicate): {string.Join(" | ", index.Warnings)}");
        Check(index.Entries[0].Download.Url.AbsoluteUri == "https://example.org/lxs/packages/good.zip", "relative URLs resolve against the index");
        Check(index.Entries.Where(e => e.Id != "good-theme").All(e => e.IncompatibleReason is not null) && index.Entries[0].IncompatibleReason is null &&
              index.Entries[2].IncompatibleReason!.Contains(CommunityCompatibility.AppVersion) && index.Entries[1].IncompatibleReason!.Contains("Unsupported"),
            "unknown types, newer LinuXSplit or format requirements and oversize packages are incompatible (and explained)");

        // A local index may only use files inside its own folder.
        var local = CommunitySource.Parse(root);
        Check(local.Resolve("packages/x.zip").LocalPath == Path.Combine(root, "packages", "x.zip"), "local indexes resolve files inside their folder");
        try { local.Resolve("../outside.zip"); Check(false, "a local index cannot reach outside its folder"); } catch (CommunityException) { }

        // Search and filters.
        CommunityEntry E(string id, string type, string game, string cat, string name, string tags = "") => new()
        {
            Id = id, TypeName = type, Name = name, Version = "1.0", License = "MIT", Games = game.Length > 0 ? [game] : [], Categories = cat.Length > 0 ? [cat] : [], Tags = tags.Length > 0 ? [tags] : [],
            Download = new CommunityFile(new Uri("https://example.org/x"), new string('0', 64), 10),
        };
        var items = new List<CatalogItem>
        {
            new(remote, E("re2-any", "lxsva", "Resident Evil 2", "Any%", "RE2 loads"), EntryState.Available, null),
            new(remote, E("re2-100", "lxsva", "Resident Evil 2", "100%", "RE2 full"), EntryState.Installed, null),
            new(remote, E("neon", "theme", "", "", "Neon timer", "obs"), EntryState.UpdateAvailable, null),
            new(remote, E("compact", "layout", "Celeste", "Any%", "Compact"), EntryState.Incompatible, null),
        };
        IReadOnlyList<string> Ids(CatalogFilter f) => [.. CommunityCatalog.Filter(items, f).Select(i => i.Entry.Id)];
        Check(Ids(new() { Query = "re2 loads" }).SequenceEqual(["re2-any"]) && Ids(new() { Query = "obs" }).SequenceEqual(["neon"]),
            "search matches all words in names and tags");
        Check(Ids(new() { Type = ContentType.VisualAutosplitter }).Count == 2 && Ids(new() { Game = "resident evil 2", Category = "any%" }).SequenceEqual(["re2-any"]) &&
              Ids(new() { InstalledAny = true }).Count == 2 && Ids(new() { State = EntryState.Incompatible }).SequenceEqual(["compact"]),
            "type, game, category and state filters work");
        Check(CommunityCatalog.Games(items).SequenceEqual(["Celeste", "Resident Evil 2"]) && CommunityCatalog.Categories(items, "Resident Evil 2").SequenceEqual(["100%", "Any%"]) &&
              CommunityCatalog.Filter(items, new())[^1].Entry.Id == "compact", "game and category lists; incompatible entries sort last");
    }

    /// <summary>Online/offline loading, downloads and installation against a local web server.</summary>
    private static async Task Workflow(string root)
    {
        using var server = new TestServer();
        string scratch = Path.Combine(root, "work");
        Directory.CreateDirectory(scratch);

        // Packages: a visual autosplitter (1.0.0 and 1.1.0), a theme (1.0.0, 1.1.0) and a layout (1.0.0, 1.1.0).
        byte[] lx1 = File.ReadAllBytes(LxsvaPackage(scratch, "1.0.0", out var refPng)), lx2 = File.ReadAllBytes(LxsvaPackage(scratch, "1.1.0", out _));
        byte[] th1 = File.ReadAllBytes(Zip(Path.Combine(scratch, "t1.zip"), ("manifest.json", ThemeManifest("1.0.0")), ("index.html", "<p id=\"time\">v1</p><script src=\"/api/v1/lxs.js\"></script>")));
        byte[] th2 = File.ReadAllBytes(Zip(Path.Combine(scratch, "t2.zip"), ("manifest.json", ThemeManifest("1.1.0")), ("index.html", "<p id=\"time\">v2</p><script src=\"/api/v1/lxs.js\"></script>")));
        var layoutDoc = LayoutDocument.CreateDefault(); layoutDoc.Name = "Ignored"; layoutDoc.Width = 333;
        byte[] la1 = Encoding.UTF8.GetBytes(layoutDoc.ToJson());
        layoutDoc.Width = 444;
        layoutDoc.Style.Background = new Background { Kind = BackgroundKind.Image, ImagePath = "/home/someone/private.png" };
        byte[] la2 = Encoding.UTF8.GetBytes(layoutDoc.ToJson());
        server.File("/pkg/demo-1.0.0.lxsva", lx1); server.File("/pkg/demo-1.1.0.lxsva", lx2);
        server.File("/pkg/theme-1.0.0.zip", th1); server.File("/pkg/theme-1.1.0.zip", th2);
        server.File("/pkg/compact-1.0.0.layout.json", la1); server.File("/pkg/compact-1.1.0.layout.json", la2);
        server.File("/img/logo.png", refPng);
        var lxEntry = Entry("demo-visual", "lxsva", "Demo visual", "1.0.0", "pkg/demo-1.0.0.lxsva", lx1, "CC-BY-4.0");
        lxEntry["previews"] = new JsonArray(new JsonObject { ["url"] = "img/logo.png", ["sha256"] = CommunityIndex.Sha256Hex(refPng), ["size"] = refPng.Length });
        var v1 = Index(lxEntry, Entry("community-clock", "theme", "Community Clock", "1.0.0", "pkg/theme-1.0.0.zip", th1),
            Entry("compact", "layout", "Compact", "1.0.0", "pkg/compact-1.0.0.layout.json", la1),
            Entry("broken", "theme", "Broken", "1.0.0", "pkg/missing.zip", th1),
            Entry("tampered", "theme", "Tampered", "1.0.0", "pkg/tampered.zip", th1),
            Entry("too-big", "theme", "TooBig", "1.0.0", "pkg/big.zip", th1),
            Entry("redirect", "theme", "Redirect", "1.0.0", "pkg/redirect.zip", th1),
            Entry("wrong-type", "theme", "Wrong type", "1.0.0", "pkg/demo-1.0.0.lxsva", lx1));
        server.File("/index.json", v1);
        byte[] tampered = [.. th1]; tampered[^30] ^= 0xff; // same size, different content
        server.File("/pkg/tampered.zip", tampered);
        server.Routes["/pkg/big.zip"] = _ => [.. th1, .. new byte[100_000]];
        server.Routes["/pkg/redirect.zip"] = r => { r.StatusCode = 302; r.RedirectLocation = "http://example.invalid/evil.zip"; return []; };

        // The user's existing data: settings, a layout with the same name as the community one, a visual autosplitter.
        var config = new ConfigStore(Path.Combine(scratch, "config"));
        var settings = config.LoadSettings();
        settings.ActiveLayout = "Compact";
        settings.CommunitySources = [server.Base + "index.json"];
        config.SaveSettings(settings);
        var mine = LayoutDocument.CreateDefault(); mine.Name = "Compact"; mine.Width = 222;
        config.SaveLayout(mine, backup: false);
        byte[] settingsBefore = File.ReadAllBytes(config.SettingsPath), myLayoutBefore = File.ReadAllBytes(config.LayoutPath("Compact"));
        var visual = new VisualProfileStore(Path.Combine(scratch, "visual"));
        var own = visual.Create("My own", "Demo Game", "Any%", SetupKind.Pc);
        var themes = new ThemeStore(Path.Combine(scratch, "themes"));
        var installer = new CommunityInstaller(visual, themes, config, Path.Combine(scratch, "config", "community-installed.json"));
        var client = new CommunityClient(Path.Combine(scratch, "cache"));
        var source = CommunitySource.Parse(server.Base + "index.json");

        // Not refreshed yet: no network access, a clear empty state.
        var first = await client.LoadAsync(source, refresh: false);
        Check(first.Index is null && first.Error!.Contains("Refresh") && server.Requests == 0, "opening the browser does not access the network");
        var online = await client.LoadAsync(source, refresh: true);
        Check(online.Index?.Entries.Count == 8 && !online.FromCache && online.Error is null, $"index loads online ({online.Error})");
        var entries = online.Index!.Entries.ToDictionary(e => e.Id);
        CatalogItem Item(string id) { var (st, rec) = installer.StateOf(source, entries[id]); return new(source, entries[id], st, rec); }
        Check(entries.Keys.All(k => Item(k).State == EntryState.Available), "everything starts as available");

        // Download progress, then install the visual autosplitter (new copy; never activated).
        var progress = new List<TransferProgress>();
        string file = await client.DownloadAsync(entries["demo-visual"], new Progress<TransferProgress>(progress.Add));
        await Task.Delay(100);
        Check(progress.Count > 0 && progress[^1].Bytes == lx1.Length && progress[^1].Total == lx1.Length, "download progress reports bytes and total");
        using (var plan = installer.Inspect(source, entries["demo-visual"], file))
        {
            Check(plan.Lxsva is not null && plan.Replaces is null && plan.Summary.Length > 0, "the visual package is validated before installation");
            var rec = installer.Install(plan, update: false);
            Check(visual.Exists(rec.LocalId) && rec.Version == "1.0.0", "visual autosplitter installs");
            var installed = visual.Load(rec.LocalId);
            Check(installed.Local.CaptureConsent is null && installed.Local.Capture is null, "an installed visual autosplitter is not activated (no capture consent or source)");
        }
        Check(!File.Exists(file), "the temporary download is deleted after installation");
        Check(Item("demo-visual").State == EntryState.Installed, "state: installed");

        // Theme and layout.
        async Task<InstallRecord> InstallEntry(string id, bool update = false)
        {
            string f = await client.DownloadAsync(entries[id]);
            using var plan = installer.Inspect(source, entries[id], f);
            return installer.Install(plan, update);
        }
        var themeRec = await InstallEntry("community-clock");
        Check(themes.Get(themeRec.LocalId) is { Version: "1.0.0" }, "web theme installs");
        string layoutFile = await client.DownloadAsync(entries["compact"]);
        using (var plan = installer.Inspect(source, entries["compact"], layoutFile))
        {
            Check(plan.Layout!.Name == "Compact (2)" && plan.Warnings.Any(w => w.Contains("not changed")), "a community layout never overwrites the user's layout of the same name");
            installer.Install(plan, update: false);
        }
        Check(config.LoadLayout("Compact (2)").Width == 333 && File.ReadAllBytes(config.LayoutPath("Compact")).SequenceEqual(myLayoutBefore), "layout installs under a free name");

        // The installed theme is served through the sandboxed display server.
        var web = new WebServerSettings { Port = WebTransparencyTests.FreePortPair() };
        var display = new WebDisplay { Name = "Community", Layout = "theme:" + themeRec.LocalId };
        web.Displays.Add(display);
        var engine = new LinuxSplit.Timing.TimerEngine(LinuxSplit.Timing.Run.Create("Demo", "Any%", "One"));
        using (var displayServer = new DisplayServer(new DemoSource(engine), () => web, themes))
        {
            displayServer.Start();
            using var http = new HttpClient();
            var page = await http.GetAsync(displayServer.DisplayUrl(display));
            var entry = await http.GetAsync($"http://127.0.0.1:{web.ThemePort}/t/{display.Token}/{themeRec.LocalId}/index.html");
            string csp = entry.Headers.TryGetValues("Content-Security-Policy", out var v) ? string.Join("", v) : "";
            Check(page.IsSuccessStatusCode && entry.IsSuccessStatusCode && (await entry.Content.ReadAsStringAsync()).Contains("v1") && csp.Contains("sandbox allow-scripts") && csp.Contains("connect-src 'none'"),
                "an installed community theme is displayed, sandboxed (CSP) on the theme origin");
        }

        // Failures: missing file, wrong checksum, oversize, redirect to plain http, wrong content type. Nothing is installed or left behind.
        string Fails(Func<Task> act) { try { act().GetAwaiter().GetResult(); return ""; } catch (CommunityException ex) { return ex.Message; } catch (HttpRequestException ex) { return ex.Message; } }
        int themesBefore = themes.List().Count;
        Check(Fails(() => client.DownloadAsync(entries["broken"])).Contains("404"), "a failed download reports the server's answer");
        Check(Fails(() => client.DownloadAsync(entries["tampered"])).Contains("checksum"), "a wrong SHA-256 is rejected");
        Check(Fails(() => client.DownloadAsync(entries["too-big"])).Contains("larger"), "a download larger than declared is rejected while downloading");
        Check(Fails(() => client.DownloadAsync(entries["redirect"])).Contains("Refusing"), "redirects are re-checked against the https policy");
        Check(Fails(async () => { string f = await client.DownloadAsync(entries["wrong-type"]); installer.Inspect(source, entries["wrong-type"], f).Dispose(); }).Contains("invalid"),
            "a package of the wrong type is rejected by its type's validator");
        string downloads = Path.Combine(client.CacheRoot, "downloads");
        Check(themes.List().Count == themesBefore && (!Directory.Exists(downloads) || !Directory.EnumerateFiles(downloads).Any()), "failed downloads leave nothing installed and no files behind");

        // Previews: verified, cached, then available offline only from the cache.
        var preview = await client.PreviewAsync(entries["demo-visual"].Previews[0], allowNetwork: true);
        int requests = server.Requests;
        var cachedPreview = await client.PreviewAsync(entries["demo-visual"].Previews[0], allowNetwork: false);
        Check(preview is not null && cachedPreview is not null && server.Requests == requests, "previews are verified and cached for offline use");
        var bad = new CommunityFile(new Uri(server.Base + "img/logo.png"), new string('a', 64), refPng.Length);
        Check(Fails(() => client.PreviewAsync(bad, true)).Contains("checksum"), "a preview with a wrong checksum is rejected");
        byte[] bomb = [.. refPng]; bomb[16] = 0x7f; // IHDR width 2^31-ish
        server.File("/img/bomb.png", bomb);
        Check(Fails(() => client.PreviewAsync(new CommunityFile(new Uri(server.Base + "img/bomb.png"), CommunityIndex.Sha256Hex(bomb), bomb.Length), true)).Contains("4096"),
            "a preview declaring huge dimensions is rejected before decoding");

        // Update to version 2: local calibration and the user's data are kept; backups make rollback possible.
        var p = visual.Load(Item("demo-visual").Record!.LocalId);
        p.Local.Calibration = new Calibration { Brightness = 17 };
        visual.SaveLocal(p);
        var v2Entries = new[]
        {
            Entry("demo-visual", "lxsva", "Demo visual", "1.1.0", "pkg/demo-1.1.0.lxsva", lx2, "CC-BY-4.0"),
            Entry("community-clock", "theme", "Community Clock", "1.1.0", "pkg/theme-1.1.0.zip", th2),
            Entry("compact", "layout", "Compact", "1.1.0", "pkg/compact-1.1.0.layout.json", la2),
        };
        server.File("/index.json", Index(v2Entries));
        online = await client.LoadAsync(source, refresh: true);
        entries = online.Index!.Entries.ToDictionary(e => e.Id);
        Check(entries.Keys.All(k => Item(k).State == EntryState.UpdateAvailable), "newer index versions show as updates");
        string f2 = await client.DownloadAsync(entries["demo-visual"]);
        using (var plan = installer.Inspect(source, entries["demo-visual"], f2))
        {
            Check(plan.ReplacesLocalId == p.Id && plan.Replaces!.Contains("1.0.0"), "the update plan names what it replaces");
            installer.Install(plan, update: true);
        }
        var updated = visual.Load(p.Id);
        Check(updated.Manifest.Version == "1.1.0" && updated.Local.Calibration.Brightness == 17 && visual.ListBackups(p.Id).Any(b => b.Reason.Contains("package update")),
            "visual autosplitter update keeps local calibration and makes a backup");
        await InstallEntry("community-clock", update: true);
        await InstallEntry("compact", update: true);
        Check(themes.Get(themeRec.LocalId) is { Version: "1.1.0" } && themes.ListBackups(themeRec.LocalId).Count == 1, "theme update makes a backup");
        var updatedLayout = config.LoadLayout("Compact (2)");
        Check(updatedLayout.Width == 444 && !updatedLayout.ToJson().Contains("private.png") && config.ListBackups("Compact (2)").Count >= 1,
            "layout update replaces only the community layout, makes a backup and drops absolute image paths");
        Check(entries.Keys.All(k => Item(k).State == EntryState.Installed), "after updating: installed");
        Check(visual.Exists(own.Id) && File.ReadAllBytes(config.SettingsPath).SequenceEqual(settingsBefore) && File.ReadAllBytes(config.LayoutPath("Compact")).SequenceEqual(myLayoutBefore),
            "existing settings (active layout, sources), the user's own layout and autosplitters are unchanged");

        // Rollback to the previous versions.
        foreach (var id in entries.Keys) installer.Rollback(Item(id).Record!);
        Check(visual.Load(p.Id).Manifest.Version == "1.0.0" && visual.Load(p.Id).Local.Calibration.Brightness == 17 && themes.Get(themeRec.LocalId)!.Version == "1.0.0" &&
              config.LoadLayout("Compact (2)").Width == 333 && entries.Keys.All(k => Item(k).State == EntryState.UpdateAvailable),
            "rollback restores the previous version of each type (and the update is offered again)");
        Check(Fails(() => Task.FromResult(installer.Rollback(Item("compact").Record!))).Contains("no earlier"), "rollback stops at the first installed version");

        // Offline: the server is gone; the cached index is used and the error is explained.
        server.Dispose();
        var offline = await client.LoadAsync(source, refresh: true);
        Check(offline.Index?.Entries.Count == 3 && offline.FromCache && offline.Error is not null && offline.FetchedUtc is not null, $"offline: the cached index is shown with the reason ({offline.Error})");

        // Malicious packages through a local index (theme traversal, executable, invalid layout, lxsva with traversal).
        string mal = Path.Combine(root, "malicious");
        Directory.CreateDirectory(Path.Combine(mal, "p"));
        byte[] trav = File.ReadAllBytes(Zip(Path.Combine(mal, "p", "trav.zip"), ("manifest.json", ThemeManifest("1")), ("index.html", "x"), ("../evil.html", "x")));
        byte[] exe = File.ReadAllBytes(Zip(Path.Combine(mal, "p", "exe.zip"), ("manifest.json", ThemeManifest("1")), ("index.html", "x"), ("run.sh", "rm -rf ~")));
        byte[] layoutBad = Encoding.UTF8.GetBytes("{\"name\":\"x\",\"width\":99999}");
        File.WriteAllBytes(Path.Combine(mal, "p", "bad.layout.json"), layoutBad);
        byte[] lxTrav = File.ReadAllBytes(Zip(Path.Combine(mal, "p", "trav.lxsva"), ("manifest.json", "{}"), ("../../evil.txt", "x")));
        File.WriteAllBytes(Path.Combine(mal, "index.json"), Index(Entry("trav", "theme", "Trav", "1.0.0", "p/trav.zip", trav), Entry("exe", "theme", "Exe", "1.0.0", "p/exe.zip", exe),
            Entry("bad-layout", "layout", "Bad", "1.0.0", "p/bad.layout.json", layoutBad), Entry("lx-trav", "lxsva", "LxTrav", "1.0.0", "p/trav.lxsva", lxTrav)));
        var malSource = CommunitySource.Parse(mal);
        var malIndex = (await client.LoadAsync(malSource, refresh: true)).Index!;
        foreach (var e in malIndex.Entries)
        {
            string msg = Fails(async () => { string f = await client.DownloadAsync(e); installer.Inspect(malSource, e, f).Dispose(); });
            Check(msg.Contains("invalid") || msg.Contains("Unsafe") || msg.Contains("not allowed"), $"malicious package '{e.Id}' is rejected ({msg})");
        }
        Check(themes.List().Count == 1 && visual.List().Count == 2 && !Directory.EnumerateFiles(downloads).Any(), "rejected packages install nothing and leave no files");

        // Incompatible entries are never downloaded.
        var incompatible = Entry("future", "theme", "Future", "1.0.0", "p/exe.zip", exe); incompatible["requires"]!["linuxsplit"] = "99.0.0";
        File.WriteAllBytes(Path.Combine(mal, "index.json"), Index(incompatible));
        var fut = (await client.LoadAsync(malSource, refresh: true)).Index!.Entries[0];
        Check(installer.StateOf(malSource, fut).State == EntryState.Incompatible && Fails(() => client.DownloadAsync(fut)).Contains("99.0.0"), "incompatible entries are not downloaded");
    }

    /// <summary>The committed example index (docs/community/example-index) validates completely.</summary>
    private static async Task ExampleIndex(string root)
    {
        string? dir = null;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null && dir is null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "docs", "community", "example-index"))) dir = Path.Combine(d.FullName, "docs", "community", "example-index");
        if (dir is null && Directory.Exists(Path.Combine(Environment.CurrentDirectory, "docs", "community", "example-index"))) dir = Path.Combine(Environment.CurrentDirectory, "docs", "community", "example-index");
        if (dir is null) { Check(false, "docs/community/example-index not found"); return; }
        var (valid, problems) = await CommunityValidator.ValidateAsync(CommunitySource.Parse(dir), new CommunityClient(Path.Combine(root, "example-cache")), Path.Combine(root, "example-scratch"));
        Check(valid == 3 && problems.Count == 0, $"the example index validates ({valid} valid; {string.Join(" | ", problems)})");
    }

    // ---------------- Example index (developer command) ----------------

    /// <summary>Builds docs/community/example-index: an example theme, layout and visual autosplitter with checksums.</summary>
    internal static int BuildExample(string outDir, string repoRoot)
    {
        Directory.CreateDirectory(Path.Combine(outDir, "packages"));
        Directory.CreateDirectory(Path.Combine(outDir, "previews"));
        string tmp = Path.Combine(Path.GetTempPath(), $"lxs-community-example-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmp);
        try
        {
            string themeDir = Path.Combine(repoRoot, "docs", "web-themes", "example");
            string themeVersion = (string)JsonNode.Parse(File.ReadAllText(Path.Combine(themeDir, "manifest.json")))!["version"]!;
            foreach (var old in Directory.GetFiles(Path.Combine(outDir, "packages"), "split-ring-example-theme-*.zip")) File.Delete(old);
            string theme = Path.Combine(outDir, "packages", $"split-ring-example-theme-{themeVersion}.zip");
            ZipFile.CreateFromDirectory(themeDir, theme);
            var layout = LayoutDocument.CreateDefault();
            layout.Name = "Split Ring Compact";
            layout.Width = 320;
            string layoutFile = Path.Combine(outDir, "packages", "split-ring-compact-1.0.0.layout.json");
            File.WriteAllText(layoutFile, layout.ToJson());
            string lx = LxsvaPackage(tmp, "1.0.0", out var png);
            string lxFile = Path.Combine(outDir, "packages", "demo-visual-1.0.0.lxsva");
            File.Copy(lx, lxFile, overwrite: true);
            string previewFile = Path.Combine(outDir, "previews", "demo-visual-logo.png");
            File.WriteAllBytes(previewFile, png);
            JsonObject Download(string path) { byte[] d = File.ReadAllBytes(path); return new() { ["url"] = Path.GetRelativePath(outDir, path).Replace('\\', '/'), ["sha256"] = CommunityIndex.Sha256Hex(d), ["size"] = d.Length }; }
            var index = new JsonObject
            {
                ["lxsCommunityIndex"] = 1,
                ["name"] = "LinuXSplit example index",
                ["description"] = "A local example of the community index format. Not a public service.",
                ["updated"] = "2026-12-02T00:00:00Z",
                ["entries"] = new JsonArray(
                    new JsonObject
                    {
                        ["id"] = "split-ring-example-theme", ["type"] = "theme", ["name"] = "Split Ring example theme", ["version"] = themeVersion,
                        ["author"] = "LinuXSplit", ["license"] = "MIT", ["tags"] = new JsonArray("obs", "minimal", "fps-aware"),
                        ["description"] = "Timer and current split for OBS. Uses LinuXSplit.onFrame, so it follows the display's update rate.",
                        ["requires"] = new JsonObject { ["linuxsplit"] = "0.1.0", ["format"] = 1 }, ["download"] = Download(theme),
                    },
                    new JsonObject
                    {
                        ["id"] = "split-ring-compact", ["type"] = "layout", ["name"] = "Split Ring Compact", ["version"] = "1.0.0",
                        ["author"] = "LinuXSplit", ["license"] = "MIT", ["tags"] = new JsonArray("compact"),
                        ["description"] = "A narrow timer layout.", ["requires"] = new JsonObject { ["linuxsplit"] = "0.1.0", ["format"] = LayoutDocument.CurrentSchemaVersion },
                        ["download"] = Download(layoutFile),
                    },
                    new JsonObject
                    {
                        ["id"] = "demo-visual", ["type"] = "lxsva", ["name"] = "Demo visual", ["version"] = "1.0.0", ["author"] = "Runner A", ["license"] = "CC-BY-4.0",
                        ["description"] = "Example visual autosplitter: starts when the logo appears.", ["setup"] = "Capture the game window; calibrate once.",
                        ["games"] = new JsonArray("Demo Game"), ["categories"] = new JsonArray("Any%"), ["platforms"] = new JsonArray("PC"),
                        ["captureMethods"] = new JsonArray("window", "capture card"),
                        ["requires"] = new JsonObject { ["linuxsplit"] = "0.1.0", ["format"] = VisualFormat.Version },
                        ["download"] = Download(lxFile), ["previews"] = new JsonArray(Download(previewFile)),
                    }),
            };
            File.WriteAllText(Path.Combine(outDir, "index.json"), index.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n");
            Console.WriteLine("Wrote " + Path.Combine(outDir, "index.json"));
            return 0;
        }
        finally { Directory.Delete(tmp, true); }
    }
}
