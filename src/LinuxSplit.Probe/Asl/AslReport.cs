namespace LinuxSplit.Asl;

/// <summary>Human-readable summary for the <c>parse-asl</c> command. Parsing only; nothing is compiled or run.</summary>
internal static class AslReport
{
    internal static int ParseFiles(IEnumerable<string> paths)
    {
        int failed = 0;
        foreach (string path in paths)
        {
            Console.WriteLine($"== {path}");
            AslParseResult result;
            try
            {
                result = AslParser.ParseFile(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"{path}: {ex.Message}");
                failed++;
                continue;
            }

            foreach (var diagnostic in result.Diagnostics)
                (diagnostic.Severity == AslSeverity.Error ? Console.Error : Console.Out).WriteLine($"{path}:{diagnostic}");

            if (result.Script is not { } script)
            {
                Console.Error.WriteLine($"FAIL: {result.Errors.Count()} error(s).");
                failed++;
                continue;
            }

            foreach (var state in script.States)
            {
                string version = state.Version.Length > 0 ? $", \"{state.Version}\"" : "";
                Console.WriteLine($"state(\"{state.ProcessName}\"{version}) at line {state.Location.Line}: " +
                    $"{state.Descriptors.Count} descriptor(s)");
                foreach (var d in state.Descriptors)
                {
                    string module = d.Module.Length > 0 ? $"\"{d.Module}\", " : "";
                    string offsets = string.Join(", ", new[] { d.BaseOffset }.Concat(d.Offsets).Select(Hex));
                    Console.WriteLine($"  {d.TypeName} {d.Identifier} : {module}{offsets}");
                }
            }
            foreach (var action in script.Actions.Values.OrderBy(a => a.KeywordLocation.Offset))
            {
                int lines = action.Body.Count(c => c == '\n') + 1;
                Console.WriteLine($"{action.Name,-10} line {action.KeywordLocation.Line,4}, body {lines,4} line(s), " +
                    $"{action.Body.Length,6} chars{(action.IsEmpty ? " (empty)" : "")}");
            }
            Console.WriteLine($"PASS: {script.States.Count} state(s), {script.Actions.Count} action(s), " +
                $"{result.Warnings.Count()} warning(s).");
        }
        return failed == 0 ? 0 : 3;
    }

    private static string Hex(int value) => value < 0 ? $"-0x{-(long)value:X}" : $"0x{value:X}";
}
