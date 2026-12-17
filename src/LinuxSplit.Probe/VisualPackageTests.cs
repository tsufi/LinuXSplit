using System.IO.Compression;
using System.Text;
using System.Text.Json;
using LinuxSplit.Visual;

/// <summary>Phase 11: .lxsva export/import round trip between isolated installations, conflicts, updates, malicious packages.</summary>
internal static class VisualPackageTests
{
    private static int _failures;

    private static void Check(bool ok, string what)
    {
        if (ok) return;
        _failures++;
        Console.Error.WriteLine("FAIL: lxsva: " + what);
    }

    private static string? Rejects(string path, VisualProfileStore store)
    {
        try { Lxsva.Read(path, store); return null; }
        catch (PackageException ex) { return ex.Message; }
    }

    internal static int SelfTest()
    {
        _failures = 0;
        string root = Path.Combine(Path.GetTempPath(), $"lxs-lxsva-{Environment.ProcessId}-{Guid.NewGuid():N}");
        try { Run(root); }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        Console.WriteLine(_failures == 0
            ? "PASS: .lxsva packages (export preview and privacy, round trip between installations, duplicates and versions, update with backup keeping calibration, copy install, no activation, 14 malicious/invalid package kinds, transactional install)."
            : $"FAIL: .lxsva packages: {_failures} check(s)");
        return _failures == 0 ? 0 : 1;
    }

    private static void Run(string root)
    {
        // Installation A: an autosplitter with rules, a mask, an unused image and machine-specific settings.
        var a = new VisualProfileStore(Path.Combine(root, "install-a"));
        var p = a.Create("Demo visual", "Demo Game", "Any%", SetupKind.Emulator);
        var logo = a.AddAsset(p, VisualRecognitionTests.Frame(logo: true).Crop(new NormRect(0.1, 0.1, 0.3, 0.2)), "Logo");
        var mask = a.AddAsset(p, RgbaImage.Solid(96, 36, 255, 255, 255), "Logo mask");
        var unused = a.AddAsset(p, RgbaImage.Solid(10, 10, 1, 2, 3), "Private screenshot");
        p.Rules.Rules.Add(new VisualRule { Id = "rule-start", Name = "Start on logo", Action = VisualAction.Start, Condition = new Condition { Kind = ConditionKind.Image, Assets = [logo.Id], Mask = mask.Id, Region = new(0.1, 0.1, 0.3, 0.2) } });
        p.Rules.Rules.Add(new VisualRule
        {
            Id = "rule-load", Name = "Loading", Action = VisualAction.PauseGameTime,
            Condition = new Condition { Kind = ConditionKind.Sequence, WithinMs = 500, Children = [new Condition { Kind = ConditionKind.Fade, Fade = FadeDirection.Out }, new Condition { Kind = ConditionKind.Black }] },
        });
        p.Settings.DetectionFps = 20;
        string secretPath = Path.Combine(root, "private", "my-recording.mkv");
        p.Local.Capture = new CaptureSelection { Kind = CaptureKind.Recording, Target = secretPath, RestoreToken = "secret-token" };
        p.Local.CaptureConsent = DateTime.UtcNow;
        p.Local.Calibration = new Calibration { Smoothing = 2, Brightness = 10 };
        p.Local.CalibrationPresets["Capture card"] = new Calibration { Contrast = 1.2 };
        a.Save(p);

        var preview = Lxsva.PreviewExport(a, p);
        Check(preview.CanExport && preview.Files.Count(f => f.StartsWith("references/")) == 2 && preview.Excluded.Any(e => e.Contains("1 image(s) no rule uses")) && preview.Excluded.Any(e => e.Contains("Calibration")),
            "export preview lists the files and what is excluded (unused images, calibration, capture source)");
        string pkg1 = Path.Combine(root, "demo-1.0.lxsva");
        Lxsva.Export(a, p, pkg1, new PackageInfo("Demo visual", "Runner A", "1.0.0", "Splits on the logo.", "CC-BY-4.0"));
        p = a.Load(p.Id);
        Check(p.Manifest.PackageId is { } pid && Storage.IsValidId(pid) && p.Manifest.PackageVersion == "1.0.0", "export assigns a stable package ID");

        using (var zip = ZipFile.OpenRead(pkg1))
        {
            var names = zip.Entries.Select(e => e.FullName).ToList();
            Check(names.All(Lxsva.AllowedName) && names.Count == 6 && !names.Any(n => n.Contains(unused.File)) && !names.Any(n => n.StartsWith("local")),
                $"the package holds only declarative files and used images ({string.Join(", ", names)})");
            string text = string.Join("\n", zip.Entries.Where(e => !e.FullName.EndsWith(".png")).Select(e => new StreamReader(e.Open()).ReadToEnd()));
            Check(!text.Contains(root) && !text.Contains(secretPath) && !text.Contains("secret-token") && !text.Contains("/home/") && !text.Contains("calibration", StringComparison.OrdinalIgnoreCase) &&
                  (Environment.UserName.Length < 3 || !text.Contains(Environment.UserName)), "no paths, tokens, user name or calibration in the package");
        }

        // Installation B (isolated): import and compare.
        var b = new VisualProfileStore(Path.Combine(root, "install-b"));
        var read = Lxsva.Read(pkg1, b);
        Check(read.Relation == PackageRelation.New && read.Manifest.License == "CC-BY-4.0" && read.Manifest.Author == "Runner A" && read.Rules == 2 && read.Images == 2 &&
              read.Describe().Contains("Licence: CC-BY-4.0") && read.Readme.Contains("# Demo visual"), "preview shows metadata, licence, contents and that it is new");
        var installed = Lxsva.Install(b, read);
        Check(JsonSerializer.Serialize(installed.Rules, VisualFormat.Json) == JsonSerializer.Serialize(p.Rules, VisualFormat.Json) && installed.Settings.DetectionFps == 20,
            "rules (incl. logic, masks, sequences) and recognition settings survive the round trip");
        Check(installed.Manifest.Assets.Count == 2 && installed.Manifest.Assets.All(x =>
                  File.ReadAllBytes(b.AssetPath(installed, x)).SequenceEqual(File.ReadAllBytes(a.AssetPath(p, p.Asset(x.Id)!)))) && b.MissingAssets(installed).Count == 0,
            "reference images and masks arrive byte-for-byte");
        Check(installed.Local.Capture is null && installed.Local.CaptureConsent is null && installed.Local.Calibration.IsIdentity && installed.Local.CalibrationPresets.Count == 0,
            "only capture source and calibration need setting up; nothing is activated");
        Check(installed.Manifest.Game == "Demo Game" && installed.Manifest.Category == "Any%" && installed.Manifest.Setup == SetupKind.Emulator && installed.Manifest.Attribution == "" && installed.Manifest.PackageId == p.Manifest.PackageId,
            "metadata preserved");

        // Duplicates and versions.
        var again = Lxsva.Read(pkg1, b);
        Check(again.Relation == PackageRelation.SameVersion && again.Installed.Single().Id == installed.Id, "the same package is detected as installed");
        var copy = Lxsva.Install(b, again);
        Check(copy.Id != installed.Id && b.List().Count == 2, "install as a separate copy");
        b.Delete(copy.Id);

        installed.Local.Calibration = new Calibration { Smoothing = 1 };
        installed.Local.RuleOverrides["rule-load"] = false;
        b.SaveLocal(installed);
        p.Rules.Rules[0].ConsecutiveFrames = 4;
        a.Save(p);
        string pkg2 = Path.Combine(root, "demo-1.1.lxsva");
        Lxsva.Export(a, p, pkg2, new PackageInfo("Demo visual", "Runner A", "1.1.0", "Better start.", "CC-BY-4.0"));
        var newer = Lxsva.Read(pkg2, b);
        Check(newer.Relation == PackageRelation.NewerThanInstalled, "a newer version is detected");
        int backups = b.ListBackups(installed.Id).Count;
        var updated = Lxsva.Install(b, newer, installed.Id);
        Check(updated.Id == installed.Id && updated.Manifest.Version == "1.1.0" && updated.Rules.Rules[0].ConsecutiveFrames == 4 &&
              updated.Local.Calibration.Smoothing == 1 && updated.Local.RuleOverrides["rule-load"] == false && b.ListBackups(installed.Id).Count == backups + 1,
            "update replaces the rules, keeps this computer's calibration and overrides, and backs up first");
        var older = Lxsva.Read(pkg1, b);
        Check(older.Relation == PackageRelation.OlderThanInstalled, "an older version is detected (rollback possible with confirmation)");
        Check(Lxsva.CompareVersions("1.10.0", "1.9") > 0 && Lxsva.CompareVersions("2.0", "2.0.0") == 0, "version comparison");

        // Never replace an unrelated profile.
        var unrelated = b.Create("Mine", "Other Game");
        string unrelatedRules = File.ReadAllText(Path.Combine(unrelated.Directory, "rules.json"));
        try { Lxsva.Install(b, newer, unrelated.Id); Check(false, "updating an unrelated autosplitter must fail"); }
        catch (PackageException) { }
        Check(File.ReadAllText(Path.Combine(unrelated.Directory, "rules.json")) == unrelatedRules && b.Exists(unrelated.Id), "an unrelated autosplitter is left untouched");

        Malicious(root, b, pkg1);
    }

    private static Dictionary<string, byte[]> Entries(string pkg)
    {
        using var zip = ZipFile.OpenRead(pkg);
        return zip.Entries.ToDictionary(e => e.FullName, e => { using var s = e.Open(); using var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray(); });
    }

    private static string Build(string root, string name, IEnumerable<(string Name, byte[] Data, int Attributes)> entries)
    {
        string path = Path.Combine(root, name + ".lxsva");
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (n, data, attributes) in entries)
        {
            var e = zip.CreateEntry(n, CompressionLevel.Optimal);
            if (attributes != 0) e.ExternalAttributes = attributes;
            using var s = e.Open();
            s.Write(data);
        }
        return path;
    }

    private static void Malicious(string root, VisualProfileStore b, string good)
    {
        var valid = Entries(good);
        IEnumerable<(string, byte[], int)> With(params (string, byte[], int)[] extra) => valid.Select(kv => (kv.Key, kv.Value, 0)).Concat(extra);
        IEnumerable<(string, byte[], int)> Replace(string name, byte[] data) => valid.Select(kv => (kv.Key, kv.Key == name ? data : kv.Value, 0));
        byte[] Manifest(Action<System.Text.Json.Nodes.JsonObject> edit)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(valid["manifest.json"])!.AsObject();
            edit(node);
            return Encoding.UTF8.GetBytes(node.ToJsonString());
        }
        string firstImage = valid.Keys.First(k => k.StartsWith("references/"));
        int before = b.List().Count;
        var cases = new (string Name, string Path, string Expect)[]
        {
            ("traversal", Build(root, "traversal", With(("../escape.png", [1], 0))), "Unsafe"),
            ("absolute", Build(root, "absolute", With(("/tmp/abs.png", [1], 0))), "Unsafe"),
            ("symlink", Build(root, "symlink", With(("references/img-link000001.png", Encoding.UTF8.GetBytes("/etc/passwd"), unchecked((int)0xA1FF0000)))), "symbolic link"),
            ("zip bomb", Build(root, "bomb", With(("references/img-bomb000001.png", new byte[30 * 1024 * 1024], 0))), "too large"),
            ("too many files", Build(root, "many", With(Enumerable.Range(0, 1001).Select(i => ($"references/img-many{i:000000}.png", new byte[] { 1 }, 0)).ToArray())), "Too many"),
            ("script", Build(root, "script", With(("install.sh", Encoding.UTF8.GetBytes("rm -rf ~"), 0))), "Unexpected file"),
            ("native library", Build(root, "native", With(("references/evil.so", [0x7F, 0x45], 0))), "Unexpected file"),
            ("executable", Build(root, "exe", With(("autosplitter.exe", [0x4D, 0x5A], 0))), "Unexpected file"),
            ("local settings", Build(root, "local", With(("local/local.json", Encoding.UTF8.GetBytes("{}"), 0))), "Unexpected file"),
            ("invalid manifest", Build(root, "badjson", Replace("manifest.json", Encoding.UTF8.GetBytes("{ not json"))), "invalid data"),
            ("unsupported version", Build(root, "future", Replace("manifest.json", Manifest(m => m["formatVersion"] = 99))), "newer LinuXSplit"),
            ("invalid rule", Build(root, "badrule", Replace("rules.json", Encoding.UTF8.GetBytes("""{"rules":[{"id":"rule-x","name":"x","condition":{"kind":"black","threshold":5}}]}"""))), "Invalid autosplitter"),
            ("missing image", Build(root, "missing", valid.Where(kv => kv.Key != firstImage).Select(kv => (kv.Key, kv.Value, 0))), "missing"),
            ("invalid image", Build(root, "badpng", Replace(firstImage, Encoding.UTF8.GetBytes("not a png at all"))), "invalid"),
            ("unlisted image", Build(root, "unlisted", With(("references/img-extra000001.png", RgbaImage.Solid(2, 2, 0, 0, 0).EncodePng(), 0))), "not listed"),
            ("duplicate entries", Build(root, "dupe", With(("rules.json", valid["rules.json"], 0))), "twice"),
        };
        foreach (var (name, path, expect) in cases)
        {
            string? why = Rejects(path, b);
            Check(why is not null && why.Contains(expect, StringComparison.OrdinalIgnoreCase), $"{name} package is rejected ({why ?? "accepted!"})");
        }
        string wrongExt = Path.Combine(root, "demo.zip");
        File.Copy(good, wrongExt);
        Check(Rejects(wrongExt, b) is not null, "only .lxsva files are read");
        Check(b.List().Count == before && (!Directory.Exists(Path.Combine(b.Root, ".staging")) || !Directory.EnumerateFileSystemEntries(Path.Combine(b.Root, ".staging")).Any()) && !File.Exists(Path.Combine(root, "escape.png")),
            "rejected packages leave nothing behind and change no autosplitter");
    }
}
