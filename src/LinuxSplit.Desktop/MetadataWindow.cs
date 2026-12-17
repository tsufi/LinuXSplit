using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using LinuxSplit.Layout;

namespace LinuxSplit.Desktop;

/// <summary>
/// Edits the splits file's metadata (platform, emulator, region, run id, variables, custom variables) as plain text.
/// Unknown metadata is preserved by <see cref="RunMetadataValues.Apply"/>; nothing is looked up online.
/// </summary>
internal sealed class MetadataWindow : Window
{
    private readonly TextBox _platform = new() { PlaceholderText = "e.g. PC" }, _region = new() { PlaceholderText = "e.g. USA" }, _runId = new() { PlaceholderText = "Optional" };
    private readonly CheckBox _emulator = new() { Content = "Uses an emulator" };
    private readonly VariableList _variables, _custom;
    private readonly TextBlock _error = new() { Foreground = Ui.Accent, TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false };

    /// <summary>The confirmed values (null: cancelled).</summary>
    public RunMetadataValues? Result { get; private set; }
    internal TextBox PlatformBox => _platform;
    internal TextBox RegionBox => _region;
    internal VariableList Variables => _variables;
    internal VariableList CustomVariables => _custom;

    public MetadataWindow(RunMetadataValues values)
    {
        Title = "Splits metadata";
        Icon = Branding.WindowIcon();
        Width = 620;
        Height = 600;
        MinWidth = 440;
        MinHeight = 380;
        _platform.Text = values.Platform;
        _region.Text = values.Region;
        _runId.Text = values.RunId;
        _emulator.IsChecked = values.UsesEmulator;
        _variables = new VariableList("variable", values.Variables);
        _custom = new VariableList("custom variable", values.CustomVariables);
        ToolTip.SetTip(_runId, "Leaderboard run id, if the run was submitted somewhere. Stored as text only; nothing is looked up online.");
        ToolTip.SetTip(_variables, "Category variables (for example Difficulty = Normal). Text layouts can show them.");
        ToolTip.SetTip(_custom, "Custom variables saved with the splits (LiveSplit saves only permanent custom variables).");

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), ColumnSpacing = 10, RowSpacing = 10 };
        top.Children.Add(Ui.Field("Platform", _platform));
        top.Children.Add(Place(Ui.Field("Region", _region), 0, 1));
        top.Children.Add(Place(new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Children = { _emulator } }, 1, 0));
        top.Children.Add(Place(Ui.Field("Run id", _runId), 1, 1));

        var ok = Ui.Primary("OK");
        var cancel = Ui.SecondaryButton("Cancel");
        ok.Click += (_, _) => Confirm();
        cancel.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };

        Content = new DockPanel
        {
            Margin = new Thickness(14),
            Children =
            {
                Ui.Docked(top, Dock.Top),
                Ui.Docked(new Border { Child = DialogParts.Buttons(cancel, ok), Margin = new Thickness(0, 12, 0, 0) }, Dock.Bottom),
                Ui.Docked(_error, Dock.Bottom),
                new ScrollViewer
                {
                    Margin = new Thickness(0, 14, 0, 0),
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                    Content = new StackPanel { Spacing = 14, Children = { _variables, _custom } },
                },
            },
        };
    }

    private static Control Place(Control c, int row, int column) { Grid.SetRow(c, row); Grid.SetColumn(c, column); return c; }

    internal RunMetadataValues Current => new(_runId.Text ?? "", _platform.Text ?? "", _emulator.IsChecked == true, _region.Text ?? "", _variables.Values, _custom.Values);

    internal bool Confirm()
    {
        var values = Current;
        if (values.Validate() is { } error)
        {
            _error.Text = error;
            _error.IsVisible = true;
            return false;
        }
        Result = values;
        Close();
        return true;
    }

    /// <summary>An editable list of name/value pairs with add and remove buttons.</summary>
    internal sealed class VariableList : StackPanel
    {
        private readonly StackPanel _rows = new() { Spacing = 6 };
        private readonly string _what;

        public VariableList(string what, IEnumerable<MetadataVariable> values)
        {
            _what = what;
            Spacing = 6;
            var add = new Button { Content = "Add " + what }.Classes("tool");
            add.Click += (_, _) => Add("", "").Focus();
            Children.Add(new DockPanel
            {
                Children = { Ui.Docked(add, Dock.Right), Ui.Section(char.ToUpperInvariant(what[0]) + what[1..] + "s") },
            });
            Children.Add(_rows);
            foreach (var v in values) Add(v.Name, v.Value);
        }

        public IReadOnlyList<MetadataVariable> Values =>
            [.. _rows.Children.OfType<Grid>().Select(g => new MetadataVariable(((TextBox)g.Children[0]).Text ?? "", ((TextBox)g.Children[1]).Text ?? ""))];

        public int Count => _rows.Children.Count;

        internal TextBox Add(string name, string value)
        {
            var nameBox = new TextBox { Text = name, PlaceholderText = "Name" };
            var valueBox = new TextBox { Text = value, PlaceholderText = "Value" };
            var remove = new Button { Content = "✕" }.Classes("tool");
            ToolTip.SetTip(remove, "Remove this " + _what);
            Avalonia.Automation.AutomationProperties.SetName(nameBox, _what + " name");
            Avalonia.Automation.AutomationProperties.SetName(valueBox, _what + " value");
            Avalonia.Automation.AutomationProperties.SetName(remove, "Remove " + _what);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,1.4*,Auto"), ColumnSpacing = 6 };
            Grid.SetColumn(valueBox, 1);
            Grid.SetColumn(remove, 2);
            row.Children.AddRange([nameBox, valueBox, remove]);
            remove.Click += (_, _) => _rows.Children.Remove(row);
            _rows.Children.Add(row);
            return nameBox;
        }

        internal void RemoveAt(int index) => _rows.Children.RemoveAt(index);
    }
}
