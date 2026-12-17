using LinuxSplit.Configuration;
using LinuxSplit.Integration;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// Practice Mode. A <see cref="PracticeSession"/> times a range of segments from a copy of the splits' names and
/// target times. While it is active the official engine is held (<see cref="TimerEngine.Hold"/>): no hotkey,
/// autosplitter, LiveSplit Server or API command can start, split or reset the official timer. The timer hotkeys
/// drive practice instead. Results go to the practice history and the practice counters of the run statistics only;
/// the PB, golds, attempt counter, attempt and segment history, comparisons and official statistics are not touched.
/// </summary>
public sealed partial class AppController
{
    public const string PracticeHoldReason = "Practice Mode is active";

    private PracticeHistoryStore? _practiceHistory;

    public PracticeHistoryStore PracticeHistory => _practiceHistory ??= new PracticeHistoryStore(Store.Root);

    /// <summary>The running practice, or null.</summary>
    public PracticeSession? Practice { get; private set; }

    /// <summary>The splits identity practice results are stored under ("" for unsaved splits: results are not kept).</summary>
    public string PracticeIdentity { get; private set; } = "";

    /// <summary>For tests: the clock practice uses (the system's high-resolution clock otherwise).</summary>
    internal ITimerClock PracticeClock { get; set; } = new SystemTimerClock();

    /// <summary>Raised when practice starts or ends (any thread).</summary>
    public event Action? PracticeChanged;

    /// <summary>Raised after a practice attempt was stored (any thread).</summary>
    public event Action<PracticeAttempt>? PracticeRecorded;

    /// <summary>Starts Practice Mode with this plan; returns an error message, or null.</summary>
    public string? BeginPractice(PracticePlan plan)
    {
        if (Practice is not null) return "Practice is already running.";
        if (Engine.Phase != RunPhase.NotRunning) return "Reset or finish the attempt first.";
        try { Engine.Hold = PracticeHoldReason; }
        catch (InvalidOperationException) { return "Reset or finish the attempt first."; }
        var session = new PracticeSession(PracticeClock, plan);
        string identity = SplitsIdentity;
        session.AttemptEnded += attempt => StorePractice(identity, plan.Game, plan.Category, attempt);
        PracticeIdentity = identity;
        Practice = session;
        AddLog($"practice started: segments {plan.First + 1}–{plan.Last + 1} ({plan.Names[plan.First]} – {plan.Names[plan.Last]}); official timer held" +
               (identity.Length == 0 ? "; the splits are not saved, so results are not kept" : ""));
        PracticeChanged?.Invoke();
        Notify();
        return null;
    }

    /// <summary>Ends Practice Mode (a running practice attempt is recorded as not finished) and releases the official timer.</summary>
    public void EndPractice()
    {
        var session = Practice;
        if (session is null) return;
        session.Reset();
        Practice = null;
        Engine.Hold = null;
        AddLog("practice ended; official timer released");
        PracticeChanged?.Invoke();
        Notify();
    }

    private void StorePractice(string identity, string game, string category, PracticeAttempt attempt)
    {
        if (identity.Length > 0)
        {
            try { PracticeHistory.Append(identity, attempt); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                AddLog("practice result not stored: " + ex.Message);
            }
        }
        Statistics.RecordPractice(game, category, attempt.Completed, TimeSpan.FromTicks(attempt.ElapsedTicks));
        PracticeRecorded?.Invoke(attempt);
    }

    internal bool RunPracticeHotkeyForTest(HotkeyAction action) => RunPracticeHotkey(action);

    /// <summary>Timer hotkeys while practising: they drive practice. Returns false when practice is not active.</summary>
    private bool RunPracticeHotkey(HotkeyAction action)
    {
        var p = Practice;
        if (p is null) return false;
        switch (action)
        {
            case HotkeyAction.SplitOrStart: p.Split(); break;
            case HotkeyAction.Reset: p.Reset(); break;
            case HotkeyAction.UndoSplit: p.Undo(); break;
            case HotkeyAction.SkipSplit: p.Skip(); break;
            case HotkeyAction.TogglePause: p.TogglePause(); break;
            case HotkeyAction.PracticeRestart: p.Restart(); break;
            case HotkeyAction.PracticeNextSection: p.MoveSection(+1); break;
            case HotkeyAction.PracticePreviousSection: p.MoveSection(-1); break;
            case HotkeyAction.PracticeEnd: EndPractice(); break;
            default: return false;
        }
        return true;
    }
}
