namespace LinuxSplit.Asl;

/// <summary>Dependency-free parser tests run by the <c>self-test</c> command (and therefore by CI).</summary>
internal static class AslParserTests
{
    private static readonly List<string> Failures = [];

    internal static int SelfTest()
    {
        Failures.Clear();
        FullGrammar();
        BodiesArePreservedExactly();
        TrickyCSharpBodies();
        EmptyAndMinimalScripts();
        LineAndColumnMapping();
        Errors();
        Warnings();

        if (Failures.Count > 0)
        {
            foreach (var failure in Failures) Console.Error.WriteLine($"FAIL: ASL parser: {failure}");
            return 3;
        }
        Console.WriteLine("PASS: ASL parser grammar, state descriptors, all lifecycle actions, C# body scanning " +
            "(strings, comments, interpolation, raw strings, preprocessor) and diagnostics.");
        return 0;
    }

    private static void FullGrammar()
    {
        const string source = """
            // Leading comment with state("fake") { int x : 1; }
            /* block comment */ state("Game") { }
            state("game", "v1.0")
            {
                int level : 0x1234;
                string256 name : "engine.dll", 0x10, -8, +4, 0xFFFFFFF8, 0x00000000FFFFFFA0;
                byte16 blob : 0x20, 0x30 ; ; // empty entries are allowed
                bool flag : "mono.dll" , 2147483647, -2147483648
            }
            state(@"other""game", "v2")
            {
                double ratio : 0; float f : 1; ulong u : 2; long l : 3; uint ui : 4; ushort us : 5;
                short s : 6; sbyte sb : 7; byte b : 8;
            }
            startup { a(); } shutdown { b(); } init { c(); } exit { d(); } update { e(); }
            start { return true; } split { return false; } reset { return false; }
            isLoading { return true; } gameTime { return null; }
            onStart { f(); } onSplit { g(); } onReset { h(); }
            """;
        var result = Expect(source, "full grammar");
        if (result.Script is not { } script) return;

        Check(script.States.Count == 3, "three states");
        Check(script.ProcessNames.Count() == 2, "process names grouped case-insensitively");
        Check(script.StatesFor("GAME").Count() == 2, "StatesFor is case-insensitive");
        Check(script.States[0].Descriptors.Count == 0 && script.States[0].Version == "", "empty state");

        var v1 = script.States[1];
        Check(v1.Version == "v1.0" && v1.Descriptors.Count == 4, "versioned state descriptors");
        var level = v1.Descriptors[0];
        Check(level is { Identifier: "level", Module: "", BaseOffset: 0x1234, Type.Kind: AslValueKind.Int } &&
              level.Offsets.Count == 0, "main-module descriptor");
        var name = v1.Descriptors[1];
        Check(name is { Module: "engine.dll", BaseOffset: 0x10, Type: { Kind: AslValueKind.String, Length: 256 } } &&
              name.Offsets.SequenceEqual([-8, 4, -8, -96]), "signed decimal and 32-bit hex offsets (LiveSplit semantics)");
        Check(v1.Descriptors[2].Type is { Kind: AslValueKind.ByteArray, Length: 16 }, "byteN descriptor");
        Check(v1.Descriptors[3] is { Module: "mono.dll", BaseOffset: int.MaxValue } &&
              v1.Descriptors[3].Offsets.SequenceEqual([int.MinValue]), "int32 range boundaries");

        var other = script.States[2];
        Check(other.ProcessName == "other\"game" && other.Version == "v2", "verbatim and escaped strings decoded");
        Check(other.Descriptors.Select(d => d.Type.Kind).SequenceEqual([
            AslValueKind.Double, AslValueKind.Float, AslValueKind.ULong, AslValueKind.Long, AslValueKind.UInt,
            AslValueKind.UShort, AslValueKind.Short, AslValueKind.SByte, AslValueKind.Byte]), "all scalar types");

        Check(script.Actions.Count == 13 && Enum.GetValues<AslActionKind>().All(script.Actions.ContainsKey),
            "all 13 lifecycle actions");
        Check(script.GetAction(AslActionKind.IsLoading)?.Body == " return true; ", "isLoading body");
        Check(script.GetAction(AslActionKind.OnReset)?.Name == "onReset", "action name preserved");
    }

    private static void BodiesArePreservedExactly()
    {
        string body = "\r\n\t// comment }\r\n\tvars.x = \"}\";  \r\n\tif (a) { if (b) { } }\r\n";
        var result = Expect("state(\"g\"){}\r\nupdate\r\n{" + body + "}\r\n", "CRLF body");
        Check(result.Script?.GetAction(AslActionKind.Update)?.Body == body, "body text is byte-for-byte unchanged");
    }

    private static void TrickyCSharpBodies()
    {
        // Every line below contains braces that a naive brace counter would mis-handle.
        const string body = """"

                var a = "}"; var b = "\"}\\"; var c = @"}""{";
                var d = '}'; var e = '\''; var f = '{';
                var g = $"{{}} {x} {y:X8} {(cond ? "}" : "{")} {list.Count,5}";
                var h = $@"{x}
                    }}"; var i = @$"{{";
                var j = $"{new { A = 1 }.A} {global::System.Math.PI:F2} {s ?? "}"} {o?.ToString()}";
                var k = $"outer {$"inner {"}"} done"}";
                var raw = """ } " "" { """;
                var raw2 = $$"""{ {{x}} }{{y:X}} """;
                var raw3 = $"""{x} " "" """;
                var ml = """
                    }
                    """;
                /* } */ // }
                #region Player's }} state
                #endregion
                Func<int, int> fn = n => { return n + 1; };
                char q = '"';
            """";
        var result = Expect("state(\"g\"){}\nsplit {" + body + "}\nreset { return false; }\n", "tricky C# body");
        Check(result.Script?.GetAction(AslActionKind.Split)?.Body == body, "tricky body extracted exactly");
        Check(result.Script?.GetAction(AslActionKind.Reset)?.Body == " return false; ", "action after tricky body");
    }

    private static void EmptyAndMinimalScripts()
    {
        Check(Expect("", "empty file").Script is { States.Count: 0, Actions.Count: 0 }, "empty file");
        Check(Expect("\uFEFF// only a comment\n", "comment-only").Script is { Actions.Count: 0 }, "BOM and comment");
        var startupOnly = Expect("startup{}", "startup only").Script;
        Check(startupOnly?.GetAction(AslActionKind.Startup) is { IsEmpty: true, Body: "" }, "empty action body");
        Check(Expect("state(\"g\"){;}", "semicolon-only state").Script?.States[0].Descriptors.Count == 0,
            "semicolon-only state body");
    }

    private static void LineAndColumnMapping()
    {
        var script = Expect("state(\"g\") {}\n\n  init\n  {\n    x();\n  }\n", "locations").Script;
        var init = script?.GetAction(AslActionKind.Init);
        Check(init?.KeywordLocation is { Line: 3, Column: 3 }, "action keyword location");
        Check(init?.BodyLocation is { Line: 4, Column: 4 }, "body starts after the opening brace");
        Check(script?.States[0].Location is { Line: 1, Column: 1 }, "state location");
    }

    private static void Errors()
    {
        ExpectError("state(\"g\"){}\nsplit {\n  if (x) {\n    return true;\n}\nreset { }\n", "ASL041", 2, 7,
            "unterminated action body", mention: "line 6");
        ExpectError("split {\n  /* never closed }\n", "ASL050", 2, 3, "unterminated comment in body");
        ExpectError("split { var s = @\"abc; }\n", "ASL052", 1, 17, "unterminated verbatim string");
        ExpectError("split { var c = '}; }\n", "ASL041", 1, 7, "char literal recovery leaves the brace open");
        ExpectError("split { var s = $@\"{x", "ASL053", 1, 20, "unterminated interpolation hole");
        ExpectError("split { var s = $\"{x\"; }\n", "ASL053", 1, 19, "string swallowed by an open hole");
        ExpectError("state(\"g\"){}\nSplit { }\n", "ASL011", 2, 1, "case-sensitive action", mention: "'split'");
        ExpectError("state(\"g\"){}\nfoo { }\n", "ASL011", 2, 1, "unknown action");
        ExpectError("init { }\nstate(\"g\") { }\n", "ASL010", 2, 1, "state after action");
        ExpectError("state(\"g\") {\n  int a : 1\n  int b : 2;\n}\n", "ASL023", 3, 3, "missing semicolon");
        ExpectError("state(\"g\") { int a : 2147483648; }", "ASL035", 1, 22, "decimal offset outside int32");
        ExpectError("state(\"g\") { int a : 0x100000000; }", "ASL035", 1, 22, "hex offset above 32 bits");
        ExpectError("state(\"g\") { int a : -0x8; }", "ASL036", 1, 22, "signed hex offset");
        ExpectError("state(\"g\") { int a : 1.5; }", "ASL034", 1, 22, "float offset");
        ExpectError("state(\"g\") { int a : 0x10L; }", "ASL034", 1, 22, "suffixed offset");
        ExpectError("state(\"g\") { integer a : 1; }", "ASL031", 1, 14, "unknown type");
        ExpectError("state(\"g\") { string a : 1; }", "ASL031", 1, 14, "string without length");
        ExpectError("state(\"g\") { int a : ; }", "ASL033", 1, 22, "missing offset");
        ExpectError("state(\"g\") { int a : \"m.dll\"; }", "ASL006", 1, 29, "module without offset");
        ExpectError("state(g) { }", "ASL020", 1, 7, "unquoted process name");
        ExpectError("state(\"g\", ) { }", "ASL021", 1, 12, "missing version string");
        ExpectError("state(\"g\" { }", "ASL006", 1, 11, "missing ')'");
        ExpectError("state(\"g\") { int a : 1;", "ASL022", 1, 12, "unterminated state block");
        ExpectError("state(\"g) {}", "ASL002", 1, 7, "unterminated top-level string");
        ExpectError("/* open", "ASL004", 1, 1, "unterminated top-level comment");
        ExpectError("split return true;", "ASL040", 1, 7, "missing '{' after action");
        ExpectError("state(\"g\\q\") {}", "ASL005", 1, 9, "invalid escape");
    }

    private static void Warnings()
    {
        // An unterminated regular string is invalid C#, but LiveSplit only rejects it at compile time. Recover at the
        // line break as Roslyn does, warn, and keep the structure identical to the official parser.
        var typo = Expect("split {\n  return settings[\"a] || x;\n}\nreset { }\n", "string typo");
        Check(typo.Warnings.Any(w => w.Code == "ASL052" && w.Location is { Line: 2, Column: 19 }) &&
              typo.Script?.GetAction(AslActionKind.Split)?.Body == "\n  return settings[\"a] || x;\n" &&
              typo.Script?.GetAction(AslActionKind.Reset) is not null, "unterminated string recovers at line end");
        var dup = Expect("split { a(); }\nsplit { b(); }\n", "duplicate action");
        Check(dup.Script?.GetAction(AslActionKind.Split)?.Body == " b(); " && dup.Warnings.Any(w => w.Code == "ASL101"),
            "duplicate action keeps last with warning");
        Check(Expect("state(\"re9.exe\") {}", ".exe").Warnings.Any(w => w.Code == "ASL103"), ".exe process warning");
        Check(Expect("state(\"g\") { int a : 1; int a : 2; }", "dup descriptor").Warnings.Any(w => w.Code == "ASL104"),
            "duplicate descriptor warning");
    }

    // ---------------------------------------------------------------- helpers

    private static AslParseResult Expect(string source, string name)
    {
        var result = AslParser.Parse(source);
        if (!result.Success)
            Failures.Add($"{name}: unexpected errors: {string.Join("; ", result.Errors)}");
        return result;
    }

    private static void ExpectError(string source, string code, int line, int column, string name, string? mention = null)
    {
        var result = AslParser.Parse(source);
        var error = result.Errors.FirstOrDefault();
        if (result.Success || error is null)
            Failures.Add($"{name}: expected {code} but parsing succeeded");
        else if (error.Code != code || error.Location.Line != line || error.Location.Column != column)
            Failures.Add($"{name}: expected {code} at {line}:{column}, got {error}");
        else if (mention is not null && !error.Message.Contains(mention, StringComparison.Ordinal))
            Failures.Add($"{name}: message should mention {mention}: {error.Message}");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) Failures.Add(name);
    }
}
