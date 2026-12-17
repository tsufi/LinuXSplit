using LinuxSplit.Timing;

/// <summary>
/// <c>timer</c>: console test mode for the authoritative timer engine, without the GUI.
/// Interactive keys:
/// <list type="bullet">
/// <item>space/s split or start, r reset, u undo, k skip, p pause/resume</item>
/// <item>l load removal on/off, i initialise game time, t timing method, c comparison</item>
/// <item>j print the display state JSON, q quit</item>
/// </list>
/// With redirected input, one command per line is read instead:
/// start, split, reset, undo, skip, pause, resume, load, unload, init, method, comparison, json, wait &lt;ms&gt;, quit.
/// </summary>
internal static class TimerConsoleCommand
{
    internal static int Run(string[] args)
    {
        var names = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--segments" && i + 1 < args.Length) names.AddRange(args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries));
            else
            {
                Console.Error.WriteLine("usage: timer [--segments a,b,c]");
                return 1;
            }
        }
        if (names.Count == 0) names.AddRange(["Split 1", "Split 2", "Split 3"]);
        var engine = new TimerEngine(LinuxSplit.Timing.Run.Create("Console", "Test", [.. names]));
        engine.EventRaised += e => Console.WriteLine(
            $"event #{e.Sequence} {e.Kind} ({e.Source}) segment {e.SegmentIndex} real {Format(e.Time.RealTime)} game {Format(e.Time.GameTime)}");

        void Do(TimerCommand command, TimingMethod? method = null)
        {
            var result = engine.Execute(command, method: method);
            if (!result.WasApplied) Console.WriteLine($"{command}: {result.Outcome} ({result.Reason})");
        }
        bool Handle(string command)
        {
            switch (command)
            {
                case "start": Do(TimerCommand.Start); break;
                case "split" or "s" or " ": Do(TimerCommand.SplitOrStart); break;
                case "reset" or "r": Do(TimerCommand.Reset); break;
                case "undo" or "u": Do(TimerCommand.UndoSplit); break;
                case "skip" or "k": Do(TimerCommand.SkipSplit); break;
                case "pause" or "p": Do(TimerCommand.TogglePause); break;
                case "resume": Do(TimerCommand.Resume); break;
                case "load" or "l" when !engine.IsGameTimePaused: Do(TimerCommand.PauseGameTime); break;
                case "unload" or "l": Do(TimerCommand.ResumeGameTime); break;
                case "init" or "i": Do(TimerCommand.InitializeGameTime); break;
                case "method" or "t":
                    Do(TimerCommand.SetTimingMethod, engine.TimingMethod == TimingMethod.RealTime ? TimingMethod.GameTime : TimingMethod.RealTime);
                    break;
                case "comparison" or "c": Do(TimerCommand.SwitchComparisonNext); break;
                case "json" or "j": Console.WriteLine(engine.Snapshot().ToJson()); break;
                case "quit" or "q": return false;
                default:
                    if (command.StartsWith("wait ") && int.TryParse(command[5..], out int ms)) Thread.Sleep(ms);
                    else if (command.Length > 0) Console.WriteLine($"unknown command '{command}'");
                    break;
            }
            return true;
        }

        if (Console.IsInputRedirected)
        {
            string? line;
            while ((line = Console.ReadLine()) is not null && Handle(line.Trim())) { }
            Console.WriteLine(Status(engine));
            return 0;
        }

        Console.WriteLine("keys: space/s split, r reset, u undo, k skip, p pause, l load, i init game time, t method, c comparison, j json, q quit");
        while (true)
        {
            if (Console.KeyAvailable && !Handle(Console.ReadKey(intercept: true).KeyChar.ToString())) break;
            Console.Write("\r" + Status(engine).PadRight(Console.WindowWidth > 1 ? Console.WindowWidth - 1 : 79));
            Thread.Sleep(50);
        }
        Console.WriteLine();
        return 0;
    }

    private static string Status(TimerEngine e)
    {
        var t = e.CurrentTime;
        return $"{e.Phase} {Math.Max(0, e.CurrentSplitIndex)}/{e.Run.Segments.Count} real {Format(t.RealTime)} game {Format(t.GameTime)}" +
               $"{(e.IsGameTimePaused ? " [loading]" : "")} [{e.TimingMethod}, {e.Comparison}]";
    }

    private static string Format(TimeSpan? t) => t is { } v ? v.ToString(@"h\:mm\:ss\.fff") : "-";
}
