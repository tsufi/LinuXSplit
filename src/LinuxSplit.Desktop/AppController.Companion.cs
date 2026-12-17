using LinuxSplit.Configuration;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// Run companions (notes, goals, the profile used when splits open, practice profiles): LinuXSplit's own data about a
/// set of splits, kept next to the configuration (runs/), never inside the splits files.
/// </summary>
public sealed partial class AppController
{
    private RunCompanionStore? _companions;

    public RunCompanionStore Companions => _companions ??= new RunCompanionStore(Store.Root);

    /// <summary>The identity of the splits in use ("" for new splits not saved yet).</summary>
    public string SplitsIdentity
    {
        get { lock (_saveLock) return RunCompanionStore.Identity(Settings.Storage.CurrentEntry, Settings.CurrentSplitsPath); }
    }

    /// <summary>The companion of the splits in use (empty when there is none or the splits have no place yet).</summary>
    public RunCompanion LoadCompanion(out string? problem)
    {
        var c = Companions.Load(SplitsIdentity, out problem);
        if (c.Game.Length == 0) { c.Game = Engine.Run.GameName; c.Category = Engine.Run.CategoryName; }
        if (problem is not null) AddLog("notes and goals: " + problem);
        return c;
    }

    /// <summary>Saves a companion; returns an error message, or null.</summary>
    public string? SaveCompanion(RunCompanion companion)
    {
        try
        {
            companion.Game = Engine.Run.GameName;
            companion.Category = Engine.Run.CategoryName;
            Companions.Save(companion);
            CompanionChanged?.Invoke();
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return ex.Message;
        }
    }

    /// <summary>Raised after notes, goals or profiles of the splits in use were saved.</summary>
    public event Action? CompanionChanged;

    /// <summary>
    /// After splits were opened: the profile's timing method and comparison, when set and available. A comparison
    /// that no longer exists is reported and left alone. Never during an attempt (opening requires a stopped timer).
    /// </summary>
    private void ApplyProfile()
    {
        if (SplitsIdentity.Length == 0) return;
        var profile = Companions.Load(SplitsIdentity, out _).Profile;
        if (profile.TimingMethod is { } m && Enum.TryParse<TimingMethod>(m, out var method) && method != Engine.TimingMethod) SetTimingMethod(method);
        if (profile.Comparison is { } comparison && comparison != Engine.Comparison)
        {
            if (Engine.Comparisons.Contains(comparison)) SelectComparison(comparison);
            else AddLog($"profile: the comparison \"{comparison}\" is not available for these splits; kept {Engine.Comparison}");
        }
    }

    /// <summary>The splits moved (Save As, first save into the library): the new place gets a copy of the notes and goals.</summary>
    private void CarryCompanion(string before)
    {
        string after = SplitsIdentity;
        if (before.Length == 0 || before == after) return;
        try
        {
            if (Companions.CopyTo(before, after)) AddLog("notes and goals copied to the splits' new place");
            if (PracticeHistory.CopyTo(before, after)) AddLog("practice history copied to the splits' new place");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AddLog("notes and goals could not be copied to the splits' new place: " + ex.Message);
        }
    }
}
