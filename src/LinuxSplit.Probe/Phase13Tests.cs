using LinuxSplit.Configuration;
using LinuxSplit.Integration;
using LinuxSplit.Timing;

/// <summary>Phase 13: global hotkeys, desktop integration settings, LiveSplit Server, integration API, statistics, LAN help.</summary>
internal static partial class Phase13Tests
{
    private static readonly List<string> Failures = [];
    private static void Check(bool ok, string what) { if (!ok) Failures.Add(what); }

    internal static int SelfTest()
    {
        Failures.Clear();
        string root = Path.Combine(Path.GetTempPath(), $"lxs-phase13-{Environment.ProcessId}");
        var passed = new List<string>();
        try
        {
            Directory.CreateDirectory(root);
            foreach (var (name, test) in Sections(root))
            {
                int before = Failures.Count;
                test();
                if (Failures.Count == before) passed.Add(name);
            }
        }
        catch (Exception ex) { Failures.Add("unexpected " + ex); }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        if (Failures.Count > 0)
        {
            foreach (var f in Failures) Console.Error.WriteLine($"FAIL: phase13: {f}");
            return 3;
        }
        Console.WriteLine($"PASS: Phase 13 integration ({string.Join("; ", passed)}).");
        return 0;
    }

    private static partial IEnumerable<(string, Action)> Sections(string root);

    private static void Hotkeys()
    {
        bool P(string s, out HotkeyBinding b) => HotkeyBinding.TryParse(s, out b);
        Check(P("Ctrl+Shift+NumPad1", out var a) && a == new HotkeyBinding(HotkeyModifiers.Ctrl | HotkeyModifiers.Shift, "NumPad1") &&
              a.ToString() == "Ctrl+Shift+NumPad1" && a.Keysym == "KP_1" && a.IsNumPad && a.PortalTrigger == "CTRL+SHIFT+KP_1", "modifiers and numpad keys");
        Check(P("shift+ctrl+num5", out var b) && b.ToString() == "Ctrl+Shift+NumPad5" && P("kp_add", out var c) && c.Keysym == "KP_Add" &&
              P("F12", out var f) && f.PortalTrigger == "F12" && P("Alt+Super+r", out var r) && r.PortalTrigger == "ALT+LOGO+r" && r.ToString() == "Alt+Super+R" &&
              P("7", out var d) && d.Key == "D7" && P("Return", out var e) && e.Keysym == "Return" && P("PgDn", out var pg) && pg.Keysym == "Next",
            "aliases, order-independent modifiers, letters and digits");
        Check(!P("", out _) && !P("Ctrl+", out _) && !P("Ctrl+Ctrl+A", out _) && !P("Hyper+A", out _) && !P("Banana", out _) && !P("Ctrl++", out _),
            "invalid bindings are rejected");

        var (bindings, problems) = HotkeyBindings.Parse(new Dictionary<string, string>
        {
            ["SplitOrStart"] = "NumPad1", ["Reset"] = "numpad1", ["UndoSplit"] = "NumPad8", ["SkipSplit"] = "Ctrl+Banana", ["TogglePause"] = "", ["Dance"] = "F1",
        });
        Check(bindings.Count == 1 && bindings.ContainsKey(HotkeyAction.UndoSplit) &&
              problems.Any(p => p.Actions.SequenceEqual([HotkeyAction.SplitOrStart, HotkeyAction.Reset]) && p.Message.Contains("NumPad1")) &&
              problems.Any(p => p.Message.Contains("Ctrl+Banana")) && problems.Any(p => p.Message.Contains("Dance")),
            "conflicting bindings are reported and neither is registered; invalid keys and unknown actions are reported");
        var defaults = HotkeyBindings.Parse(new GlobalHotkeySettings().Bindings);
        Check(defaults.Problems.Count == 0 && defaults.Bindings[HotkeyAction.SplitOrStart].Key == "NumPad1" && !defaults.Bindings.ContainsKey(HotkeyAction.ToggleGlobalHotkeys) &&
              HotkeyBindings.Parse(new AppSettings().Hotkeys).Problems.Count == 0, "LiveSplit's global defaults and the in-window defaults parse cleanly");

        var t = TimeSpan.Zero;
        var dispatcher = new HotkeyDispatcher(() => t);
        bool first = dispatcher.Press("k1", HotkeyAction.SplitOrStart);
        t += TimeSpan.FromMilliseconds(600);
        bool held = dispatcher.Press("k1", HotkeyAction.SplitOrStart); // auto-repeat while held
        dispatcher.Release("k1");
        t += TimeSpan.FromMilliseconds(10);
        bool again1 = dispatcher.Press("k1", HotkeyAction.SplitOrStart); // a new press after release
        dispatcher.Release("k1");
        t += TimeSpan.FromMilliseconds(50);
        bool tooSoon = dispatcher.Press("k1", HotkeyAction.SplitOrStart); // 50 ms after the last action
        dispatcher.Release("k1");
        t += TimeSpan.FromMilliseconds(200);
        bool again = dispatcher.Press("k1", HotkeyAction.SplitOrStart);
        dispatcher.Release("k1");
        bool other = dispatcher.Press("k2", HotkeyAction.Reset);
        Check(first && !held && again1 && !tooSoon && again && other, "held keys act once; presses closer than 150 ms are ignored; other actions are independent");
        t += TimeSpan.FromSeconds(1);
        Check(dispatcher.Trigger("p", HotkeyAction.UndoSplit) && !dispatcher.Trigger("p", HotkeyAction.UndoSplit), "activation-only backends are rate-limited");
    }

    /// <summary>A backend that registers everything and lets the test press keys.</summary>
    private sealed class FakeBackend(GlobalHotkeyStatus? result = null, bool releases = true) : IGlobalHotkeyBackend
    {
        public HotkeyEvent? OnKey;
        public IReadOnlyDictionary<HotkeyAction, HotkeyBinding>? Bound;
        public bool Disposed;
        public string Name => "test backend";
        public bool ReportsReleases => releases;
        public Task<GlobalHotkeyStatus> StartAsync(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> bindings, HotkeyEvent onKey, CancellationToken ct)
        {
            Bound = bindings;
            OnKey = onKey;
            return Task.FromResult(result ?? new GlobalHotkeyStatus(GlobalHotkeyState.Active, "ok", Name));
        }
        public void Dispose() => Disposed = true;
    }

    private static void HotkeyService()
    {
        var settings = new GlobalHotkeySettings();
        var ran = new List<HotkeyAction>();
        FakeBackend? backend = null;
        var service = new GlobalHotkeyService(() => settings, () => backend = new FakeBackend(), ran.Add);
        service.ApplyAsync().GetAwaiter().GetResult();
        Check(service.Status.State == GlobalHotkeyState.Off && backend is null, "disabled: nothing is registered");
        settings.Enabled = true;
        int changes = 0;
        service.StatusChanged += () => changes++;
        service.ApplyAsync().GetAwaiter().GetResult();
        Check(service.Status.State == GlobalHotkeyState.Active && backend!.Bound!.Count == 6 && changes >= 2 &&
              service.Handles(new HotkeyBinding(HotkeyModifiers.None, "NumPad1")) && !service.Handles(new HotkeyBinding(HotkeyModifiers.None, "NumPad9")),
            $"enabled: the bound actions are registered ({service.Status.Message})");
        backend!.OnKey!(HotkeyAction.SplitOrStart, "k", true);
        backend.OnKey!(HotkeyAction.SplitOrStart, "k", true); // auto-repeat
        backend.OnKey!(HotkeyAction.SplitOrStart, "k", false);
        Check(ran.SequenceEqual([HotkeyAction.SplitOrStart]), "one action per physical press");
        settings.Active = false;
        service.Dispatcher.MinInterval = TimeSpan.Zero;
        backend.OnKey!(HotkeyAction.Reset, "r", true);
        backend.OnKey!(HotkeyAction.Reset, "r", false);
        settings.Bindings["ToggleGlobalHotkeys"] = "F9";
        Check(ran.Count == 1, "toggled off: actions are ignored");
        backend.OnKey!(HotkeyAction.ToggleGlobalHotkeys, "t", true);
        Check(ran.Last() == HotkeyAction.ToggleGlobalHotkeys, "toggled off: Toggle Global Hotkeys still works");

        settings.Bindings["Reset"] = "NumPad1"; // now conflicts with SplitOrStart
        var old = backend;
        service.ApplyAsync().GetAwaiter().GetResult();
        Check(old.Disposed && service.Status.State == GlobalHotkeyState.Partial && service.Status.Problems!.Any(p => p.Contains("NumPad1")) &&
              !backend.Bound!.ContainsKey(HotkeyAction.SplitOrStart) && !backend.Bound.ContainsKey(HotkeyAction.Reset),
            $"re-applying replaces the backend; a conflict is shown and skipped ({service.Status.Message})");
        var unavailable = new GlobalHotkeyService(() => settings, () => null, ran.Add);
        unavailable.ApplyAsync().GetAwaiter().GetResult();
        Check(unavailable.Status.State == GlobalHotkeyState.Unavailable && unavailable.Status.Message.Contains("focus"), "no mechanism: clear status, in-window hotkeys remain");
        var denied = new GlobalHotkeyService(() => settings, () => new FakeBackend(new(GlobalHotkeyState.Denied, "You declined", "portal")), ran.Add);
        denied.ApplyAsync().GetAwaiter().GetResult();
        Check(denied.Status.State == GlobalHotkeyState.Denied && !denied.Handles(new HotkeyBinding(HotkeyModifiers.None, "NumPad8")), "permission denied is reported; nothing is handled");
        var throwing = new GlobalHotkeyService(() => settings, () => new ThrowingBackend(), ran.Add);
        throwing.ApplyAsync().GetAwaiter().GetResult();
        Check(throwing.Status.State == GlobalHotkeyState.Failed && throwing.Status.Message.Contains("boom"), "backend errors are reported, not thrown");
        service.Dispose();
        Check(backend!.Disposed, "dispose releases the backend");
    }

    private sealed class ThrowingBackend : IGlobalHotkeyBackend
    {
        public string Name => "broken";
        public bool ReportsReleases => true;
        public Task<GlobalHotkeyStatus> StartAsync(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> b, HotkeyEvent k, CancellationToken ct) => throw new InvalidOperationException("boom");
        public void Dispose() { }
    }

    private static void RemoteCommands()
    {
        var clock = new ManualTimerClock();
        var engine = new TimerEngine(Run.Create("G", "C", "A", "B"), clock);
        Check(engine.Execute(TimerCommand.Start, CommandSource.Remote).WasApplied, "authorised remote tools can start the timer (not autosplitter-gated)");
        clock.Advance(TimeSpan.FromSeconds(1));
        var r1 = engine.Execute(TimerCommand.Split, CommandSource.Remote);
        var r2 = engine.Execute(TimerCommand.UndoSplit, CommandSource.Remote);
        var r3 = engine.Execute(TimerCommand.Split, CommandSource.Remote);
        Check(r1.WasApplied && r2.WasApplied && r3.Outcome == CommandOutcome.Ignored, $"remote commands have their own repeat guard ({r1.Outcome} {r2.Outcome} {r3.Outcome} {r3.Reason})");
        var m = engine.Execute(TimerCommand.Split, CommandSource.Manual);
        Check(m.WasApplied, $"manual and remote guards are separate ({m.Outcome} {m.Reason})");
        var a = engine.Execute(TimerCommand.Split, CommandSource.Visual); // ASL is the default active autosplitter
        Check(a.Outcome == CommandOutcome.Rejected, $"autosplitter sources still need to be the active autosplitter ({a.Outcome} {a.Reason})");
        Check(engine.RecentEvents.Any(e => e.Source == CommandSource.Remote && e.Kind == TimerEventKind.Start), "events record the remote source");
    }
}
