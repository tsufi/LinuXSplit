using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LinuxSplit.Configuration;

namespace LinuxSplit.Desktop;

public static partial class GuiTest
{
    /// <summary>
    /// Run History on the real windowing backend: opens it from the timer menu with synthetic splits, checks that the
    /// tables and buttons stay inside the window at the default and minimum sizes, switches to the Segments tab, opens
    /// Clean Sum of Best and saves pictures. Closes without applying.
    /// </summary>
    internal static async Task HistoryGui(AppController app, MainWindow main, string? shots, List<string> failures)
    {
        string file = Path.Combine(app.Store.Root, "gui-test-splits", "History Test.lss");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        LssFile.Save(DesktopSelfTest.ComparisonsFixture(), file);
        if (app.OpenSplits(file).Error is { } error) { failures.Add("history: " + error); return; }
        main.TimerMenu.Items["splits.history"].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Wait(800);
        if (main.OwnedWindows.OfType<HistoryWindow>().FirstOrDefault() is not { } w) { failures.Add("Run History did not open from the menu"); return; }
        try
        {
            void Fits(string state)
            {
                var client = new Rect(w.ClientSize);
                foreach (var (name, control) in new (string, Control)[] { ("attempts", w.AttemptsTable), ("search", w.SearchBox), ("Apply", w.ApplyButton) })
                {
                    if (control.TranslatePoint(new Point(0, 0), w) is not { } p) { failures.Add($"history ({state}): {name} is not shown"); continue; }
                    var bounds = new Rect(p, control.Bounds.Size);
                    if (bounds.Width < 1 || !client.Contains(bounds.Inflate(-0.5))) failures.Add($"history ({state}): {name} {bounds} is outside the window {client}");
                }
                if (w.AttemptsTable.Bounds.Height < 120) failures.Add($"history ({state}): the attempt table is only {w.AttemptsTable.Bounds.Height:0} px high");
            }
            Fits("default size");
            if (w.AttemptsTable.Rows.Count != 12) failures.Add($"history: {w.AttemptsTable.Rows.Count} attempts shown, expected 12");
            Shot(w, shots, "history");
            w.Tabs.SelectedIndex = 1;
            w.SegmentList.SelectedIndex = 2;
            await Wait(300);
            Shot(w, shots, "history-segments");
            w.Tabs.SelectedIndex = 0;
            w.Width = w.MinWidth;
            w.Height = w.MinHeight;
            await Wait(500);
            Fits("minimum size");
            Shot(w, shots, "history-minimum");
            var clean = new CleanSumOfBestWindow(w.Editor);
            clean.Show(w);
            await Wait(500);
            if (clean.Found.Count == 0) failures.Add("history: Clean Sum of Best found nothing in the fixture");
            Shot(clean, shots, "clean-sum-of-best");
            clean.Close();
            await Wait(200);
        }
        finally
        {
            w.Close();
            await Wait(300);
        }
        if (main.OwnedWindows.OfType<HistoryWindow>().Any()) failures.Add("history: the window did not close");
    }
}
