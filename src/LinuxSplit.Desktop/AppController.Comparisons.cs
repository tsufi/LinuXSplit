using LinuxSplit.Configuration;
using LinuxSplit.Timing;

using LinuxSplit.Library;

namespace LinuxSplit.Desktop;

/// <summary>What to do with an attempt that beat best times, when the user is asked on reset (LiveSplit's "Update Times?").</summary>
public enum ResetChoice { Update, Discard, Cancel }

/// <summary>Comparison selection and the reset / saving policies.</summary>
public sealed partial class AppController
{
    private bool _replacingRun;
    private int _resetPrompt; // 1 while a reset question is open (no second question)
    private int _attemptsAtStart = -1;

    /// <summary>
    /// Asks the user about a reset that would update timing records (set by the main window). Without it, resets update
    /// the records as LiveSplit does without the warning.
    /// </summary>
    public Func<ResetReview, Task<ResetChoice>>? ResetQuestion { get; set; }

    private void ApplyComparisonSettings()
    {
        var c = Settings.Comparisons;
        Engine.QuickSwitch = c.QuickSwitch;
        Engine.QuickSwitchExcluded = [.. c.QuickSwitchExcluded];
        Engine.SimpleSumOfBest = c.SimpleSumOfBest;
        RestoreComparison();
    }

    /// <summary>Selects the remembered comparison when the current splits have it (otherwise the timer keeps Personal Best).</summary>
    private void RestoreComparison()
    {
        string wanted = Settings.Comparisons.Active;
        if (wanted.Length > 0 && Engine.Comparison != wanted && Engine.Comparisons.Contains(wanted))
        {
            _replacingRun = true;
            try { Engine.SelectComparison(wanted); }
            finally { _replacingRun = false; }
        }
    }

    /// <summary>Replaces the timer's run and restores the remembered comparison (an automatic fallback is not remembered).</summary>
    private void ReplaceEngineRun(Run run, LoadedRun? stored = null)
    {
        EndPractice(); // other splits: practice belongs to the splits it started with
        _replacingRun = true;
        try
        {
            if (stored is not null) Engine.ReplaceRun(run, stored.Maintained, stored.Cache);
            else Engine.ReplaceRun(run);
        }
        finally { _replacingRun = false; }
        RestoreComparison();
    }

    /// <summary>Selects a comparison (menus, LiveSplit Server); remembered for the next start.</summary>
    public CommandResult SelectComparison(string comparison)
    {
        var result = Engine.SelectComparison(comparison);
        if (result.Outcome != CommandOutcome.Rejected) RememberComparison();
        return result;
    }

    CommandResult Integration.ITimerHost.SelectComparison(string comparison) => SelectComparison(comparison);

    private void RememberComparison()
    {
        if (_replacingRun || Settings.Comparisons.Active == Engine.Comparison) return;
        Settings.Comparisons.Active = Engine.Comparison;
        SaveSettings();
    }

    /// <summary>Applies changed comparison settings (quick switching, Simple Sum of Best) to the timer and saves them.</summary>
    public void UpdateComparisonSettings(Action<ComparisonSettings> change)
    {
        change(Settings.Comparisons);
        ApplyComparisonSettings();
        SaveSettings();
        Notify();
    }

    private void OnComparisonEvent(TimerEvent e)
    {
        if (e.Kind == TimerEventKind.ComparisonChanged) RememberComparison();
        if (e.Kind == TimerEventKind.Start) _attemptsAtStart = Engine.Run.AttemptHistory.Count;
    }

    /// <summary>
    /// A reset from the user (menu, hotkey). With "ask before updating times" and a beaten best time, the user decides
    /// first: update the records, discard the attempt, or keep running. Only one question is open at a time; if the
    /// timer was reset meanwhile (autosplitter, another tool), the answer is ignored. Automatic sources reset directly,
    /// as in LiveSplit.
    /// </summary>
    public async Task<ResetChoice> RequestResetAsync()
    {
        if (Engine.Phase == RunPhase.NotRunning) return ResetChoice.Cancel;
        var review = Engine.ReviewReset();
        if (review is null || !review.ShouldAsk || !Settings.Splits.AskBeforeUpdatingTimes || ResetQuestion is not { } ask)
        {
            Execute(TimerCommand.Reset);
            return ResetChoice.Update;
        }
        if (Interlocked.Exchange(ref _resetPrompt, 1) == 1) return ResetChoice.Cancel;
        try
        {
            long attempt = Engine.Run.AttemptCount;
            var choice = await ask(review);
            if (Engine.Phase == RunPhase.NotRunning || Engine.Run.AttemptCount != attempt) return ResetChoice.Cancel; // already reset
            if (choice == ResetChoice.Update) Execute(TimerCommand.Reset);
            else if (choice == ResetChoice.Discard) Execute(TimerCommand.ResetWithoutSaving);
            return choice;
        }
        finally { Volatile.Write(ref _resetPrompt, 0); }
    }

    /// <summary>The automatic save started by the last reset (completed when none is running; tests wait for it).</summary>
    internal Task AutoSaveTask { get; private set; } = Task.CompletedTask;

    /// <summary>After a reset: with automatic saving on, a recorded attempt is written to the splits file.</summary>
    private void AutoSaveAfterReset()
    {
        bool recorded = _attemptsAtStart >= 0 && Engine.Run.AttemptHistory.Count > _attemptsAtStart;
        _attemptsAtStart = -1;
        if (!recorded || !Settings.Splits.AutoSave) return;
        string path = Settings.CurrentSplitsPath;
        bool libraryEntry = path.Length == 0 && Settings.Storage.CurrentEntry.Length > 0; // saved to the library before
        if (!libraryEntry && (path.Length == 0 || !Settings.ConfirmedSplitsFiles.Contains(Path.GetFullPath(path))))
        {
            AddLog("automatic saving skipped: the splits have no file LinuXSplit saved before (use Save Splits As… once)");
            return;
        }
        // In the background: a large history takes seconds to write, and the timer must stay responsive after a reset.
        AutoSaveTask = SaveSplitsAsync().ContinueWith(t =>
        {
            var (outcome, message) = t.IsFaulted ? (SaveOutcome.Failed, t.Exception?.GetBaseException().Message) : t.Result;
            if (outcome != SaveOutcome.Saved) AddLog("automatic saving failed: " + (message ?? outcome.ToString()));
        }, TaskScheduler.Default);
    }
}
