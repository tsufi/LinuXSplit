using System.Text.Json.Nodes;

namespace LinuxSplit.Asl;

/// <summary>
/// <c>compile-asl</c>: parses and compiles scripts in the isolated host and optionally runs actions that need no
/// game (e.g. startup). <c>--summary</c> only type-checks (nothing is loaded) and prints totals, for corpus runs.
/// </summary>
internal static class AslCompileCommand
{
    internal static int Run(string[] args)
    {
        string? baseDir = null;
        bool summary = false;
        var runs = new List<string>();
        var files = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--base-dir" when i + 1 < args.Length: baseDir = args[++i]; break;
                case "--run" when i + 1 < args.Length: runs.Add(args[++i]); break;
                case "--summary": summary = true; break;
                default: files.Add(args[i]); break;
            }
        }

        int failed = 0, parseFailed = 0;
        var codes = new Dictionary<string, (int Count, string Sample)>();
        var client = new AslHostClient(summary ? _ => { } : null);
        try
        {
            foreach (string file in files)
            {
                string full = Path.GetFullPath(file);
                string dir = Path.GetDirectoryName(full)!;
                string scriptBase = baseDir ?? (Path.GetFileName(dir).Equals("Components", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetDirectoryName(dir)! : dir);
                JsonObject response;
                try
                {
                    if (client.HasExited) client = new AslHostClient(summary ? _ => { } : null);
                    response = client.Request(new JsonObject { ["op"] = "load", ["path"] = full, ["baseDir"] = scriptBase, ["emit"] = !summary },
                        TimeSpan.FromSeconds(120));
                }
                catch (AslHostException ex)
                {
                    failed++;
                    Console.Error.WriteLine($"{file}: {ex.Message}");
                    continue;
                }
                bool ok = (bool?)response["ok"] == true;
                if (!ok) failed++;
                if ((string?)response["error"] == "parse failed") parseFailed++;
                var diagnostics = response["diagnostics"]?.AsArray() ?? [];
                foreach (var d in diagnostics.Where(d => (bool?)d!["error"] == true))
                {
                    string code = (string)d!["code"]!;
                    codes[code] = codes.TryGetValue(code, out var c) ? (c.Count + 1, c.Sample) : (1, (string)d["message"]!);
                }
                if (summary) continue;

                Console.WriteLine($"{file}: {(ok ? "compiled" : "FAILED")} in {response["milliseconds"]} ms; actions: " +
                    $"{string.Join(", ", response["actions"]?.AsArray().Select(a => (string?)a) ?? [])}; " +
                    $"helper loads redirected: {response["redirectedHelperLoads"]}");
                foreach (var p in response["parse"]?.AsArray() ?? []) Console.WriteLine($"  {file}:{p}");
                foreach (var d in diagnostics.Where(d => (bool?)d!["error"] == true))
                    Console.WriteLine($"  {file}:{d!["line"]}:{d["column"]}: error {d["code"]} [{d["action"]}]: {d["message"]}");
                int warnings = diagnostics.Count(d => (bool?)d!["error"] == false);
                if (warnings > 0) Console.WriteLine($"  {warnings} compiler warning(s) (LiveSplit does not show warnings either).");
                if (!ok) continue;
                foreach (string action in runs)
                {
                    try
                    {
                        var r = client.Request(new JsonObject { ["op"] = "run", ["action"] = action }, TimeSpan.FromSeconds(30));
                        Console.WriteLine((bool?)r["ok"] == true
                            ? $"  run {action}: returned {r["result"] ?? "null"}; version \"{r["version"]}\", refreshRate {r["refreshRate"]}"
                            : $"  run {action}: {r["error"]}{((int?)r["line"] is > 0 ? $" (script line {r["line"]})" : "")}");
                    }
                    catch (AslHostException ex)
                    {
                        Console.WriteLine($"  run {action}: {ex.Message}");
                        break;
                    }
                }
                if (runs.Count > 0 && !client.HasExited)
                {
                    var settings = client.Request(new JsonObject { ["op"] = "settings" }, TimeSpan.FromSeconds(30))["settings"]?.AsArray() ?? [];
                    Console.WriteLine($"  settings: {settings.Count} ({settings.Count(x => x!["parent"] is null)} top-level, " +
                        $"{settings.Count(x => (bool?)x!["default"] == true)} on by default, {settings.Count(x => x!["toolTip"] is not null)} with tooltips)");
                }
            }
        }
        finally
        {
            client.Dispose();
        }

        if (summary)
        {
            Console.WriteLine($"{files.Count} scripts: {files.Count - failed} compiled, {failed} failed ({parseFailed} at parse).");
            foreach (var (code, (count, sample)) in codes.OrderByDescending(kv => kv.Value.Count).Take(25))
                Console.WriteLine($"  {code} x{count}: {sample}");
        }
        return failed == 0 ? 0 : 2;
    }
}
