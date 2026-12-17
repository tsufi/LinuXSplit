using Avalonia.Headless;
using Avalonia.Media.Imaging;
using LinuxSplit.Visual;

namespace LinuxSplit.Desktop;

public static partial class DesktopSelfTest
{
    /// <summary>Phase 11 in the app: export from the Profile Manager, import as a copy and as an update, refusal, no activation.</summary>
    private static void VisualPackages(AppController app, string root, Action<bool, string> check, string[] args)
    {
        string dir = Path.Combine(root, "packages");
        Directory.CreateDirectory(dir);
        var store = app.VisualProfiles;
        var p = store.Create("Package test", "Package Game", "Any%");
        var logo = store.AddAsset(p, RgbaImage.Solid(40, 20, 200, 30, 40), "Title");
        p.Rules.Rules.Add(new VisualRule { Id = "rule-start", Name = "Start", Action = VisualAction.Start, Condition = new Condition { Kind = ConditionKind.Image, Assets = [logo.Id], Region = new(0.1, 0.1, 0.2, 0.1) } });
        store.Save(p);
        string pkg = Path.Combine(dir, "package-test.lxsva");
        VisualProfilesWindow.AutoExportInfo = () => new PackageInfo("Package test", "Tester", "1.0.0", "Test package", "CC0-1.0");
        VisualProfilesWindow.AutoExportPath = pkg;
        Dialogs.AutoAnswer = (_, _) => true;
        try
        {
            var w = new VisualProfilesWindow(app, p.Id);
            w.Show();
            check(Pump(w.ExportPackageAsync()) == pkg && File.Exists(pkg), "Export… writes a .lxsva package");
            int before = store.List().Count;
            PackageDialogs.AutoChoice = _ => "copy";
            var copy = Pump(w.ImportPackageAsync(pkg));
            check(copy is not null && copy.Id != p.Id && store.List().Count == before + 1 && w.Current?.Id == copy.Id &&
                  copy.Local.CaptureConsent is null && copy.Local.Capture is null && app.PinnedVisualProfile() != copy.Id && app.LiveVisual is null,
                "importing installs a separate copy, selects it and activates nothing");
            PackageLinuxSplit_Preview(store, pkg, check, args);
            PackageDialogs.AutoChoice = pv => pv.Installed.Count > 0 ? "update" : null;
            int backups = store.ListBackups().Count;
            var updated = Pump(w.ImportPackageAsync(pkg));
            check(updated is not null && store.List().Count == before + 1 && store.ListBackups().Count == backups + 1, "importing again can update the installed one (with a backup)");
            string bad = Path.Combine(dir, "broken.lxsva");
            File.WriteAllText(bad, "not a zip");
            check(Pump(w.ImportPackageAsync(bad)) is null && w.Problems.Text?.Contains("refused") == true && store.List().Count == before + 1, "a broken package is refused and changes nothing");
            w.Close();
        }
        finally
        {
            PackageDialogs.AutoChoice = null;
            VisualProfilesWindow.AutoExportInfo = null;
            VisualProfilesWindow.AutoExportPath = null;
            Dialogs.AutoAnswer = null;
        }
    }

    private static void PackageLinuxSplit_Preview(VisualProfileStore store, string pkg, Action<bool, string> check, string[] args)
    {
        var preview = Lxsva.Read(pkg, store);
        var win = PackageDialogs.ImportWindow(preview, _ => { });
        win.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        check(win.IsVisible, "the import preview window opens");
        if (args is ["--screenshot", var shot])
        {
            using var file = File.Create(Path.ChangeExtension(shot, null) + "-lxsva-import.png");
            win.CaptureRenderedFrame()?.Save(file, new PngBitmapEncoderOptions());
        }
        win.Close();
    }
}
