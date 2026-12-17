using System.Buffers.Binary;
using System.IO.Compression;
using LinuxSplit.Timing;
using LinuxSplit.Visual;

/// <summary>Phase 8: PNG codec, visual autosplitter profiles, managed reference images, backups, recovery, validation.</summary>
internal static class VisualProfileTests
{
    private static int _failures;

    private static void Check(bool ok, string what)
    {
        if (ok) return;
        _failures++;
        Console.Error.WriteLine("FAIL: visual-profiles: " + what);
    }

    private static bool Throws<T>(Action a) where T : Exception
    {
        try { a(); return false; }
        catch (T) { return true; }
    }

    internal static int SelfTest()
    {
        _failures = 0;
        string root = Path.Combine(Path.GetTempPath(), $"lxs-visual-test-{Environment.ProcessId}-{Guid.NewGuid():N}");
        try
        {
            Png();
            Profiles(root);
            ValidationRules();
            Selection();
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        Console.WriteLine(_failures == 0 ? "PASS: visual profiles (PNG codec, managed images, usage, delete protection, undo/redo, duplicates, backups, recovery, path guards, validation, selection)." : $"FAIL: visual profiles: {_failures} check(s)");
        return _failures == 0 ? 0 : 1;
    }

    internal static RgbaImage Pattern(int w, int h, int seed = 0)
    {
        var img = new RgbaImage(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                img.Pixels[i] = (byte)(x * 7 + seed); img.Pixels[i + 1] = (byte)(y * 13 + seed * 3); img.Pixels[i + 2] = (byte)((x ^ y) * 5); img.Pixels[i + 3] = (byte)(255 - (x + y) % 7);
            }
        return img;
    }

    /// <summary>Builds a PNG with the given header and raw (already filtered) scanline data.</summary>
    internal static byte[] RawPng(int w, int h, int depth, int colorType, byte[] scanlines, int interlace = 0, byte[]? plte = null, byte[]? trns = null)
    {
        using var ms = new MemoryStream();
        ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        void Chunk(string type, byte[] data)
        {
            var b = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(b, data.Length); ms.Write(b);
            var t = System.Text.Encoding.ASCII.GetBytes(type); ms.Write(t); ms.Write(data);
            BinaryPrimitives.WriteUInt32BigEndian(b, Crc([.. t, .. data])); ms.Write(b);
        }
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, w); BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
        ihdr[8] = (byte)depth; ihdr[9] = (byte)colorType; ihdr[12] = (byte)interlace;
        Chunk("IHDR", ihdr);
        if (plte is not null) Chunk("PLTE", plte);
        if (trns is not null) Chunk("tRNS", trns);
        using var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Fastest, true)) zs.Write(scanlines);
        Chunk("IDAT", z.ToArray());
        Chunk("IEND", []);
        return ms.ToArray();
    }

    private static uint Crc(byte[] data)
    {
        uint c = 0xFFFFFFFF;
        foreach (byte b in data) { c ^= b; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; }
        return c ^ 0xFFFFFFFF;
    }

    private static void Png()
    {
        var img = Pattern(37, 23);
        var back = RgbaImage.DecodePng(img.EncodePng());
        Check(back.Width == 37 && back.Height == 23 && back.Pixels.SequenceEqual(img.Pixels), "RGBA PNG round trip is lossless");

        // 1-bit greyscale, 2 rows: 10110000, 01000000 (3 pixels wide), filter none
        var g1 = RgbaImage.DecodePng(RawPng(3, 2, 1, 0, [0, 0b10100000, 0, 0b01000000]));
        Check(g1.Pixels[0] == 255 && g1.Pixels[4] == 0 && g1.Pixels[8] == 255 && g1.Pixels[12] == 0 && g1.Pixels[16] == 255, "1-bit greyscale");
        // Palette with transparency, 2-bit indices
        var pal = RgbaImage.DecodePng(RawPng(2, 1, 2, 3, [0, 0b00010000], plte: [255, 0, 0, 0, 255, 0], trns: [128]));
        Check(pal.Pixels[0] == 255 && pal.Pixels[3] == 128 && pal.Pixels[5] == 255 && pal.Pixels[7] == 255, "palette + tRNS");
        // 16-bit RGB with Sub and Paeth filters
        byte[] rgb16 =
        [
            1, 0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, // Sub: pixel 2 = pixel 1 + 1 per byte
            4, 0x01, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, // Paeth from the row above
        ];
        var c16 = RgbaImage.DecodePng(RawPng(2, 2, 16, 2, rgb16));
        Check(c16.Pixels[0] == 0x12 && c16.Pixels[1] == 0x56 && c16.Pixels[2] == 0x9A && c16.Pixels[4] == 0x13 && c16.Pixels[5] == 0x57 && c16.Pixels[8] == 0x13,
            $"16-bit RGB with Sub/Paeth filters ({c16.Pixels[0]:X2} {c16.Pixels[4]:X2} {c16.Pixels[8]:X2})");
        // Adam7 interlaced 8-bit RGBA 5x5
        var src = Pattern(5, 5, 3);
        var passes = new[] { (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2) };
        var data = new List<byte>();
        foreach (var (x0, y0, dx, dy) in passes)
            for (int y = y0; y < 5; y += dy)
            {
                if (x0 >= 5) break;
                data.Add(0);
                for (int x = x0; x < 5; x += dx) data.AddRange(src.Pixels.AsSpan((y * 5 + x) * 4, 4).ToArray());
            }
        Check(RgbaImage.DecodePng(RawPng(5, 5, 8, 6, [.. data], interlace: 1)).Pixels.SequenceEqual(src.Pixels), "Adam7 interlaced");

        Check(Throws<ImageFormatException>(() => RgbaImage.DecodePng([1, 2, 3, 4, 5, 6, 7, 8, 9])), "non-PNG rejected");
        var good = img.EncodePng();
        Check(Throws<Exception>(() => RgbaImage.DecodePng(good[..(good.Length / 2)])), "truncated PNG rejected");
        Check(Throws<ImageFormatException>(() => RgbaImage.DecodePng(RawPng(2, 1, 8, 6, [9, 1, 2, 3, 4, 5, 6, 7, 8]))), "invalid filter type rejected");
        Check(Throws<ImageFormatException>(() => RgbaImage.DecodePng(RawPng(100000, 100000, 8, 6, [0]))), "huge dimensions rejected before allocating");
        Check(Throws<ImageFormatException>(() => VisualProfileStore.CheckPng(RawPng(5000, 10, 8, 0, [0]), "big")), "reference images limited to 4096 px");

        var crop = img.Crop(new NormRect(0.5, 0.5, 0.5, 0.5));
        Check(crop.Width == 19 && crop.Height == 12 && crop.Pixels[0] == img.Pixels[(11 * 37 + 18) * 4], $"normalized crop ({crop.Width}×{crop.Height})");
        var small = RgbaImage.Solid(8, 8, 10, 20, 30).Resize(2, 2);
        Check(small.Width == 2 && small.Pixels[0] == 10 && small.Pixels[2] == 30, "box resize");
    }

    private static void Profiles(string root)
    {
        var store = new VisualProfileStore(Path.Combine(root, "store"));
        var p = store.Create("Any% visual", "Demo Game", "Any%", SetupKind.Emulator);
        Check(Storage.IsValidId(p.Id) && File.Exists(Path.Combine(p.Directory, "manifest.json")) && File.Exists(Path.Combine(p.Directory, "rules.json")) &&
              File.Exists(Path.Combine(p.Directory, "settings.json")) && Directory.Exists(Path.Combine(p.Directory, "references")) &&
              File.Exists(Path.Combine(p.Directory, "local", "local.json")), "create writes manifest/rules/settings/references/local");
        var p2 = store.Create("Any% visual", "Demo Game", "Any%");
        Check(p2.Id != p.Id && store.List().Count == 2, "display names may repeat; IDs are unique");

        // Import: copied in, original untouched, unique IDs and relative file names.
        string original = Path.Combine(root, "user-image.png");
        File.WriteAllBytes(original, Pattern(40, 30).EncodePng());
        var originalHash = Storage.Sha256(File.ReadAllBytes(original));
        var a1 = store.ImportAsset(p, original);
        var a2 = store.ImportAsset(p, original, "Same file again");
        Check(File.Exists(original) && Storage.Sha256(File.ReadAllBytes(original)) == originalHash, "the original image is left untouched");
        Check(a1.Id != a2.Id && a1.File != a2.File && !a1.File.Contains('/') && File.Exists(store.AssetPath(p, a1)) && a1.Name == "user-image",
            "imports get unique IDs and relative file names inside references/");
        Check(File.ReadAllBytes(store.AssetPath(p, a1)).SequenceEqual(File.ReadAllBytes(original)), "PNG bytes are preserved exactly (no re-encoding)");
        string bogus = Path.Combine(root, "bogus.png");
        File.WriteAllText(bogus, "not an image");
        Check(Throws<ImageFormatException>(() => store.ImportAsset(p, bogus)) && p.Manifest.Assets.Count == 2, "invalid images are rejected and nothing is added");

        // A rule uses a1.
        p.Rules.Rules.Add(new VisualRule { Id = "rule-start", Name = "Start", Action = VisualAction.Start, Condition = new Condition { Kind = ConditionKind.Image, Assets = [a1.Id], Region = new(0.1, 0.1, 0.3, 0.3) } });
        store.Save(p);
        Check(p.RulesUsing(a1.Id).Count == 1 && store.UnusedAssets(p).Select(a => a.Id).SequenceEqual([a2.Id]), "usage information and unused detection");

        store.RenameAsset(p, a1.Id, "Title screen");
        p = store.Load(p.Id);
        Check(p.Asset(a1.Id)!.Name == "Title screen" && p.RulesUsing(a1.Id).Count == 1, "rename keeps rule references valid");

        // Delete protection.
        Check(Throws<AssetInUseException>(() => store.DeleteAsset(p, a1.Id)) && p.Asset(a1.Id) is not null && File.Exists(store.AssetPath(p, p.Asset(a1.Id)!)),
            "deleting an image a rule uses is blocked");

        // Replace: rules follow (same ID, new file) vs. separate asset.
        string fileBefore = p.Asset(a1.Id)!.File;
        var replaced = store.ReplaceAsset(p, a1.Id, Pattern(20, 10, 9).EncodePng(), rulesFollow: true);
        Check(replaced.Id == a1.Id && replaced.File != fileBefore && replaced.Width == 20 && !File.Exists(Path.Combine(p.Directory, "references", fileBefore)) &&
              p.RulesUsing(a1.Id).Count == 1, "replace (rules follow) swaps the image under the same ID");
        var separate = store.ReplaceAsset(p, a1.Id, Pattern(8, 8, 4).EncodePng(), rulesFollow: false);
        Check(separate.Id != a1.Id && p.Asset(a1.Id)!.Width == 20 && p.RulesUsing(separate.Id).Count == 0, "replace (rules stay) adds a separate image");

        // Undo/redo of the replacement brings the earlier file back.
        Check(store.Undo(p) && p.Asset(separate.Id) is null, "undo removes the separate image");
        Check(store.Undo(p) && p.Asset(a1.Id)!.File == fileBefore && File.Exists(store.AssetPath(p, p.Asset(a1.Id)!)) && store.LoadAsset(p, a1.Id).Width == 40,
            "undo restores the replaced image file");
        Check(store.Redo(p) && p.Asset(a1.Id)!.Width == 20 && File.Exists(store.AssetPath(p, p.Asset(a1.Id)!)), "redo re-applies the replacement");

        var dup = store.DuplicateAsset(p, a1.Id);
        Check(dup.Id != a1.Id && File.ReadAllBytes(store.AssetPath(p, dup)).SequenceEqual(File.ReadAllBytes(store.AssetPath(p, p.Asset(a1.Id)!))), "duplicate image");
        var crop = store.CropAsset(p, a1.Id, 2, 1, 10, 5);
        Check(crop.Width == 10 && crop.Height == 5 && crop.Source == "crop" && store.LoadAsset(p, crop.Id).Pixels.AsSpan(0, 4).SequenceEqual(store.LoadAsset(p, a1.Id).Pixels.AsSpan((1 * 20 + 2) * 4, 4)),
            "crop saves a new image straight into managed storage");

        // Forced delete removes references; undo brings both back.
        store.DeleteAsset(p, a1.Id, removeReferences: true);
        Check(p.Asset(a1.Id) is null && p.Rules.Rules[0].Condition.Assets.Count == 0, "confirmed delete also removes the rule references");
        Check(store.Undo(p) && p.Asset(a1.Id) is not null && p.RulesUsing(a1.Id).Count == 1 && File.Exists(store.AssetPath(p, p.Asset(a1.Id)!)), "undo restores a deleted image and its references");

        int removed = store.CleanupUnused(p);
        Check(removed == 3 && p.Manifest.Assets.Count == 1 && Directory.GetFiles(Path.Combine(p.Directory, "references")).Length == 1, $"unused cleanup ({removed})");

        // Missing/damaged detection.
        Check(store.MissingAssets(p).Count == 0, "no missing images");
        File.AppendAllText(store.AssetPath(p, p.Asset(a1.Id)!), "x");
        Check(store.MissingAssets(p).Any(m => m.Contains("changed or damaged")), "damaged image detected");
        File.Delete(store.AssetPath(p, p.Asset(a1.Id)!));
        Check(store.MissingAssets(p).Any(m => m.Contains("missing")), "missing image detected");
        store.Undo(p); // back to before cleanup: restores files from the trash, the damaged one is still missing
        p.Rules.Rules[0].Condition.Assets.Add("img-doesnotexist");
        Check(store.MissingAssets(p).Any(m => m.Contains("img-doesnotexist")), "rule references to unknown images detected");
        p.Rules.Rules[0].Condition.Assets.Remove("img-doesnotexist");

        // Duplicated profiles are independent.
        var fresh = store.Create("Independent", "Demo Game");
        var img = store.ImportAsset(fresh, original);
        fresh.Local.CaptureConsent = DateTime.UtcNow;
        store.Save(fresh);
        var copy = store.Duplicate(fresh.Id);
        Check(copy.Id != fresh.Id && copy.Manifest.Name == "Independent (copy)" && copy.Asset(img.Id) is not null && copy.Local.CaptureConsent is null &&
              store.AssetPath(copy, copy.Asset(img.Id)!) != store.AssetPath(fresh, img), "duplicate has its own directory, assets and no consent");
        store.ReplaceAsset(copy, img.Id, Pattern(5, 5, 1).EncodePng());
        store.RenameAsset(copy, img.Id, "changed in copy");
        var reloaded = store.Load(fresh.Id);
        Check(reloaded.Asset(img.Id)!.Name == "user-image" && store.LoadAsset(reloaded, img.Id).Width == 40, "editing the copy never changes the original");

        // Backups, delete and restore.
        var del = store.Delete(fresh.Id);
        Check(!store.Exists(fresh.Id) && File.Exists(del.Path) && store.ListBackups(fresh.Id).Count == 1, "delete backs up first");
        var restored = store.RestoreBackup(del);
        Check(restored.Id == fresh.Id && restored.Asset(img.Id) is not null && store.MissingAssets(restored).Count == 0, "restore brings it back with its images");
        var asCopy = store.RestoreBackup(del, asCopy: true);
        Check(asCopy.Id != fresh.Id && asCopy.Manifest.Name.EndsWith("(restored)"), "restore as a copy");

        // Recovery after interruption.
        string dir = store.ProfileDir(fresh.Id);
        File.WriteAllText(Path.Combine(dir, "rules.json.tmp-1-abc"), "partial");
        string old = Path.Combine(store.Root, ".staging", fresh.Id + ".old-123");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        Directory.Move(dir, old); // crashed between moving the old version out and the new one in
        Directory.CreateDirectory(Path.Combine(store.Root, ".staging", "va-zzz.partial-1"));
        var store2 = new VisualProfileStore(store.Root);
        Check(store2.Exists(fresh.Id) && !File.Exists(Path.Combine(dir, "rules.json.tmp-1-abc")) && Directory.GetDirectories(Path.Combine(store.Root, ".staging")).Length == 0,
            "recovery restores an interrupted replacement and removes temporary/partial files");

        // Path safety.
        Check(Throws<ArgumentException>(() => store.ProfileDir("../etc")) && Throws<ArgumentException>(() => store.ProfileDir("A B")), "invalid profile IDs are refused");
        Check(Throws<InvalidDataException>(() => Storage.SafeCombine(root, "../x")) && Throws<InvalidDataException>(() => Storage.SafeCombine(root, "/etc/passwd")) &&
              Throws<InvalidDataException>(() => Storage.SafeCombine(root, "a\\b")), "path traversal is refused");
        string linkDir = Path.Combine(root, "linktest");
        Directory.CreateDirectory(linkDir);
        File.CreateSymbolicLink(Path.Combine(linkDir, "evil.png"), "/etc/hostname");
        Check(Throws<InvalidDataException>(() => Storage.SafeCombine(linkDir, "evil.png")), "symbolic links are refused");
        var hostile = store.Load(restored.Id);
        hostile.Manifest.Assets[0].File = "../../outside.png";
        Check(ProfileValidator.Validate(hostile).Any(i => i.IsError && i.Message.Contains("file name")), "manifest file names outside references/ are invalid");

        // Data directory location.
        string? saved = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(root, "xdg"));
        Check(VisualProfileStore.DefaultRoot() == Path.Combine(root, "xdg", "linuxsplit", "visual-autosplitters"), "profiles live under $XDG_DATA_HOME/linuxsplit");
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", saved);
        Check(!VisualProfileStore.DefaultRoot().StartsWith(AppContext.BaseDirectory, StringComparison.Ordinal), "never inside the installation directory");
    }

    private static void ValidationRules()
    {
        var p = new VisualProfile { Manifest = new ProfileManifest { Id = "va-test0000001", Name = "T" } };
        VisualRule R(string id, VisualAction action, Condition c) => new() { Id = id, Name = id, Action = action, Condition = c };
        var black = new Condition { Kind = ConditionKind.Black };
        p.Rules.Rules.Add(R("rule-a", VisualAction.Start, black));
        Check(!ProfileValidator.Validate(p).Any(i => i.IsError), "a simple profile is valid: " + string.Join("; ", ProfileValidator.Validate(p)));

        p.Rules.Rules.Add(R("rule-b", VisualAction.Split, new Condition { Kind = ConditionKind.All, Children = [black, new Condition { Kind = ConditionKind.Not, Children = [new Condition { Kind = ConditionKind.Black }] }] }));
        Check(ProfileValidator.Validate(p).Any(i => i.IsError && i.RuleId == "rule-b" && i.Message.Contains("opposite")), "X AND NOT X is reported as impossible");
        p.Rules.Rules[1] = R("rule-b", VisualAction.Split, new Condition { Kind = ConditionKind.Not });
        Check(ProfileValidator.Validate(p).Any(i => i.IsError && i.Message.Contains("NOT needs exactly one")), "NOT without a condition");
        p.Rules.Rules[1] = R("rule-b", VisualAction.Start, black);
        p.Rules.Rules[1].Phases = [RunPhase.Running];
        Check(ProfileValidator.Validate(p).Any(i => i.IsError && i.Message.Contains("never run")), "Start restricted to Running can never run");
        p.Rules.Rules[1] = R("rule-b", VisualAction.Split, black);
        p.Rules.Rules[1].Edge = TriggerEdge.While;
        p.Rules.Rules[1].CooldownMs = 0;
        Check(ProfileValidator.Validate(p).Any(i => i.IsError && i.Message.Contains("cooldown")), "'while visible' without cooldown would split every frame");
        p.Rules.Rules[1] = R("rule-b", VisualAction.Split, black);
        p.Rules.Rules[0].After = ["rule-b"];
        p.Rules.Rules[1].After = ["rule-a"];
        Check(ProfileValidator.Validate(p).Any(i => i.IsError && i.Message.Contains("cycle")), "required-rule cycles");
        p.Rules.Rules[0].After = []; p.Rules.Rules[1].After = [];
        p.Rules.Rules[1].Segments = [5];
        Check(ProfileValidator.Validate(p, segmentCount: 3).Any(i => i.IsError && i.Message.Contains("split that does not exist")), "segment out of range");
        p.Rules.Rules[1] = R("rule-b", VisualAction.Split, new Condition { Kind = ConditionKind.Image, Assets = ["img-missing0001"], Region = new(0.5, 0.5, 0.8, 0.2) });
        var issues = ProfileValidator.Validate(p);
        Check(issues.Any(i => i.Message.Contains("missing")) && issues.Any(i => i.Message.Contains("region")), "missing reference image and region outside the frame");
        p.Rules.Rules[1] = R("rule-b", VisualAction.Split, new Condition { Kind = ConditionKind.Text, Text = "([", TextMatch = TextMatch.Regex });
        Check(ProfileValidator.Validate(p).Any(i => i.Message.Contains("regular expression")), "invalid text pattern");
        p.Manifest.FormatVersion = 99;
        Check(ProfileValidator.Validate(p).Any(i => i.IsError && i.Message.Contains("version")), "newer format versions are refused");
    }

    private static void Selection()
    {
        var now = DateTime.UtcNow;
        ProfileSummary S(string id, string game, string cat, SetupKind setup = SetupKind.Pc, int age = 0) => new(id, id, game, cat, "", setup, "", "1", 1, 1, now.AddMinutes(-age));
        var list = new[] { S("va-any", "Demo Game", ""), S("va-100", "demo game", "100%"), S("va-emu", "Demo Game", "100%", SetupKind.Emulator, 5), S("va-other", "Other", "") };
        Check(VisualProfileSelector.Select(list, "Demo: Game", "100%")?.Id == "va-100", "category match, newest first");
        Check(VisualProfileSelector.Select(list, "Demo Game", "100%", setup: SetupKind.Emulator)?.Id == "va-emu", "preferred setup (emulator vs console)");
        Check(VisualProfileSelector.Select(list, "Demo Game", "Low%")?.Id == "va-any", "falls back to the game's general profile");
        Check(VisualProfileSelector.Select(list, "Demo Game", "100%", pinnedId: "va-other")?.Id == "va-other", "a pinned profile wins");
        Check(VisualProfileSelector.Select(list, "Unknown", "") is null && VisualProfileSelector.Select(list, "", "") is null, "no match: none");
    }
}
