using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LinuxSplit.Configuration;
using LinuxSplit.Layout;

namespace LinuxSplit.Desktop;

public static partial class GuiTest
{
    /// <summary>
    /// Edit Splits on the real windowing backend: opens it from the timer menu with synthetic splits (in the temporary
    /// configuration), checks that the table, toolbar and buttons stay inside the window at the default and minimum
    /// sizes, edits a cell, switches the timing method and saves pictures. Closes without applying.
    /// </summary>
    internal static async Task EditSplitsGui(AppController app, MainWindow main, string? shots, List<string> failures)
    {
        string file = Path.Combine(app.Store.Root, "gui-test-splits", "Editor Test.lss");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        LssFile.Save(DesktopSelfTest.EditSplitsFixture(), file);
        if (app.OpenSplits(file).Error is { } error) { failures.Add("edit splits: " + error); return; }
        main.TimerMenu.Items["splits.edit"].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Wait(800);
        if (main.OwnedWindows.OfType<SplitsWindow>().FirstOrDefault() is not { } w) { failures.Add("Edit Splits did not open from the menu"); return; }
        try
        {
            void Fits(string state)
            {
                var client = new Rect(w.ClientSize);
                foreach (var (name, control) in new (string, Control)[] { ("table", w.Table), ("Save", w.SaveButton), ("Apply", w.ApplyButton), ("game", w.GameBox), ("attempts", w.AttemptsBox) })
                {
                    if (control.TranslatePoint(new Point(0, 0), w) is not { } p) { failures.Add($"edit splits ({state}): {name} is not shown"); continue; }
                    var bounds = new Rect(p, control.Bounds.Size);
                    if (bounds.Width < 1 || !client.Contains(bounds.Inflate(-0.5))) failures.Add($"edit splits ({state}): {name} {bounds} is outside the window {client}");
                }
                if (w.Table.Bounds.Height < 120) failures.Add($"edit splits ({state}): the table is only {w.Table.Bounds.Height:0} px high");
            }
            Fits("default size");
            Shot(w, shots, "edit-splits");
            w.Table.Select(1, 2);
            w.Table.BeginEdit(null);
            await Wait(200);
            if (w.Table.EditBox is not { IsFocused: true } box) failures.Add("edit splits: the cell editor did not get keyboard focus");
            else
            {
                box.Text = "2:29.5";
                Shot(w, shots, "edit-splits-editing");
                box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                await Wait(200);
                if (w.Editor.Get(1, EditorColumn.SplitTime) != TimeSpan.FromSeconds(149.5)) failures.Add("edit splits: Enter did not commit the edit");
            }
            w.SetMethod(LinuxSplit.Timing.TimingMethod.GameTime);
            await Wait(200);
            Shot(w, shots, "edit-splits-game-time");
            w.SetMethod(LinuxSplit.Timing.TimingMethod.RealTime);
            w.Width = w.MinWidth;
            w.Height = w.MinHeight;
            await Wait(500);
            Fits("minimum size");
            Shot(w, shots, "edit-splits-minimum");
            w.Width = 1280;
            w.Height = 860;
            await Wait(500);
            Fits("large");
            w.Editor.Undo();
            await Wait(100);
            if (w.Editor.IsDirty) failures.Add("edit splits: undo did not restore the opened splits");
        }
        finally
        {
            w.Close();
            await Wait(300);
        }
        if (main.OwnedWindows.OfType<SplitsWindow>().Any()) failures.Add("edit splits: the window did not close");
    }
}
