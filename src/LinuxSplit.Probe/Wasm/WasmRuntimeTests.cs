using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using LinuxSplit.Asl;
using LinuxSplit.Timing;

namespace LinuxSplit.Wasm;

/// <summary>
/// Regression tests for the WebAssembly auto-splitting runtime. Fixtures are WebAssembly text written here (no
/// third-party modules); results are reported through runtime_set_tick_rate or timer commands.
/// </summary>
internal static class WasmRuntimeTests
{
    private static int _failures;

    private static void Check(bool condition, string what)
    {
        if (!condition)
        {
            _failures++;
            Console.Error.WriteLine("FAIL: WASM: " + what);
        }
    }

    /// <summary>Lays out UTF-8 strings in a data segment; <see cref="this[string]"/> gives "(i32.const ptr) (i32.const len)".</summary>
    private sealed class Strings(int baseOffset = 4096)
    {
        private readonly Dictionary<string, (int Ptr, int Len)> _at = [];
        private readonly StringBuilder _data = new();
        private int _next = baseOffset;

        public string this[string s]
        {
            get
            {
                if (!_at.TryGetValue(s, out var at))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(s);
                    at = (_next, bytes.Length);
                    _at[s] = at;
                    _data.Append($"(data (i32.const {_next}) \"{string.Concat(bytes.Select(b => $"\\{b:x2}"))}\")\n");
                    _next += bytes.Length + 8;
                }
                return $"(i32.const {at.Ptr}) (i32.const {at.Len})";
            }
        }

        public string Data => _data.ToString();
    }

    private const string Rate = """(import "env" "runtime_set_tick_rate" (func $rate (param f64)))""";

    private static WasmRuntime Load(string wat, WasmSettingsMap? settings = null, WasmLimits? limits = null, List<string>? log = null) =>
        new(Compile(wat), "fixture.wasm", settings, limits, m => log?.Add(m));

    /// <summary>Compiles a fixture; <see cref="Strings.Data"/> lines written after the module are moved inside it.</summary>
    private static byte[] Compile(string wat)
    {
        if (!wat.StartsWith('(')) return Encoding.UTF8.GetBytes(wat); // deliberately invalid input
        var lines = wat.Split('\n');
        var data = lines.Where(l => l.StartsWith("(data ", StringComparison.Ordinal)).ToList();
        string module = string.Join('\n', lines.Where(l => !l.StartsWith("(data ", StringComparison.Ordinal))).TrimEnd();
        if (data.Count > 0) module = module[..^1] + "\n" + string.Join('\n', data) + ")";
        return Wasmtime.Module.ConvertText(module);
    }

    private static JsonObject Snapshot(string phase, int index, double realMs = 1000, bool gameTimeInitialized = false, bool[]? splitted = null) => new()
    {
        ["phase"] = phase, ["splitIndex"] = index, ["segments"] = 3, ["gameTimePaused"] = false,
        ["gameTimeInitialized"] = gameTimeInitialized, ["realMs"] = realMs, ["automaticSplitting"] = true,
        ["splitted"] = new JsonArray([.. (splitted ?? []).Select(b => (JsonNode)b)]),
    };

    internal static int SelfTest()
    {
        _failures = 0;
        Helpers();
        TimerAndSettings();
        SettingsAbi();
        Sandbox();
        Wasi();
        ProcessAbi();
        HostIntegration();
        if (_failures > 0) return 3;
        Console.WriteLine("PASS: WebAssembly autosplitters (ABI: timer, settings maps/lists/values, widgets, processes; " +
                          "limits: time, memory, handles; traps; WASI without files, read-only dirs; isolated host + engine, release).");
        return 0;
    }

    private static void Helpers()
    {
        Check(WasmProcess.PathEndsWith("/g/Game/re9.exe", "re9.exe") && !WasmProcess.PathEndsWith("/g/Game/re9.exe", "9.exe") &&
              WasmProcess.PathEndsWith("/g/Game/re9.exe", "Game/re9.exe") && !WasmProcess.PathEndsWith("", "x") &&
              WasmProcess.PathEndsWith("/a/b", "/a/b") && !WasmProcess.PathEndsWith("/a/b", "/b"),
            "module lookup compares whole path components (Path::ends_with)");
        var maps = WasmProcess.ParseMaps([
            "140000000-140001000 r--p 00000000 08:01 42 /games/x/Game.exe",
            "140001000-140005000 r-xp 00001000 08:01 42 /games/x/Game.exe",
            "7f00-8f00 rw-p 00000000 00:00 0 ",
            "7ffd000-7ffe000 rw-p 00000000 00:00 0 [stack]",
            "garbage",
        ]);
        Check(maps.Count == 4 && maps[1].Execute && !maps[1].Write && maps[2].Path == "" &&
              WasmProcess.Flags(maps[0]) == (1 | 2 | 16) && WasmProcess.Flags(maps[2]) == (1 | 2 | 4) && WasmProcess.Flags(maps[3]) == (1 | 2 | 4 | 16),
            "/proc maps parsing and MemoryRangeFlags (valid | read | write | execute | path)");
        // A PE32+ header with SizeOfImage 0x12000 at 0x1000; a broken one falls back.
        var image = new byte[0x200];
        image[0] = (byte)'M'; image[1] = (byte)'Z';
        BitConverter.TryWriteBytes(image.AsSpan(0x3C), 0x80);
        "PE\0\0"u8.CopyTo(image.AsSpan(0x80));
        BitConverter.TryWriteBytes(image.AsSpan(0x86), (ushort)3);
        BitConverter.TryWriteBytes(image.AsSpan(0x94), (ushort)0xF0);
        BitConverter.TryWriteBytes(image.AsSpan(0x98), (ushort)0x20B);
        BitConverter.TryWriteBytes(image.AsSpan(0x98 + 0x20), 0x1000u);
        BitConverter.TryWriteBytes(image.AsSpan(0x98 + 0x38), 0x12000u);
        BitConverter.TryWriteBytes(image.AsSpan(0x98 + 0x3C), 0x400u);
        bool Read(ulong a, Span<byte> b)
        {
            if (a < 0x1000 || a - 0x1000 + (ulong)b.Length > (ulong)image.Length) return false;
            image.AsSpan((int)(a - 0x1000), b.Length).CopyTo(b);
            return true;
        }
        ulong? good = WasmProcess.PeSizeOfImage(0x1000, Read);
        image[0x98] = 0x0C; // bad optional header magic
        Check(good == 0x12000 && WasmProcess.PeSizeOfImage(0x1000, Read) is null, "module size uses a validated PE SizeOfImage");
        Check(WasiPath.FromNative("/home/u/game") == "/mnt/home/u/game" && WasiPath.FromNative("/") == "/mnt/" &&
              WasiPath.FromNative("rel") is null && WasiPath.ToNative("/mnt/home/u") == "/home/u" && WasiPath.ToNative("/etc") is null,
            "WASI paths (/x ↔ /mnt/x)");
        var proton = new WasmProcess.Entry(1, "SomeLongGameNam", @"Z:\games\SomeLongGameName.exe", 0);
        Check(WasmProcess.Matches(proton, "SomeLongGameName.exe") && WasmProcess.Matches(proton, "SomeLongGameNam") &&
              WasmProcess.Matches(new WasmProcess.Entry(2, "re9.exe", "", 0), "re9.exe") &&
              !WasmProcess.Matches(new WasmProcess.Entry(3, "re9.exe", "", 0), "RE9.exe") &&
              !WasmProcess.Matches(new WasmProcess.Entry(4, "x", "", 0), ""),
            "process names: comm vs the name truncated to 15 bytes, or argv[0]'s file name (Proton)");
        var map = WasmSettingsMap.FromJson(JsonNode.Parse("""{"b":true,"i":7,"f":1.5,"s":"x","m":{"n":[1,"y"]}}""")!.AsObject());
        Check(map.Get("b") is WasmSettingValue.Bool { Value: true } && map.Get("i") is WasmSettingValue.I64 { Value: 7 } &&
              map.Get("f") is WasmSettingValue.F64 { Value: 1.5 } && map.Get("s") is WasmSettingValue.String { Value: "x" } &&
              map.Get("m") is WasmSettingValue.Map { Value: var inner } && inner.Get("n") is WasmSettingValue.List { Value.Items.Count: 2 } &&
              map.ToJson().ToJsonString() == """{"b":true,"i":7,"f":1.5,"s":"x","m":{"n":[1,"y"]}}""",
            "settings map JSON round trip keeps types and order");
        var copy = map.Copy();
        Check(copy.IsUnchanged(map), "a copy is the same version");
        copy.Insert("b", new WasmSettingValue.Bool(false));
        Check(!copy.IsUnchanged(map) && map.Get("b") is WasmSettingValue.Bool { Value: true } && copy.GetByIndex(0)?.Key == "b",
            "inserting changes only the copy and keeps the key's position");
    }

    private static string TimerFixture(Strings s) => $$"""
        (module
          (import "env" "timer_get_state" (func $state (result i32)))
          (import "env" "timer_start" (func $start))
          (import "env" "timer_split" (func $split))
          (import "env" "timer_skip_split" (func $skip))
          (import "env" "timer_undo_split" (func $undo))
          (import "env" "timer_reset" (func $reset))
          (import "env" "timer_current_split_index" (func $index (result i64)))
          (import "env" "timer_segment_splitted" (func $splitted (param i64) (result i32)))
          (import "env" "timer_set_game_time" (func $sgt (param i64 i32)))
          (import "env" "timer_pause_game_time" (func $pause))
          (import "env" "timer_resume_game_time" (func $resume))
          (import "env" "timer_set_variable" (func $var (param i32 i32 i32 i32)))
          {{Rate}}
          (import "env" "runtime_print_message" (func $print (param i32 i32)))
          (import "env" "runtime_get_os" (func $os (param i32 i32) (result i32)))
          (import "env" "user_settings_add_bool" (func $bool (param i32 i32 i32 i32 i32) (result i32)))
          (import "env" "user_settings_add_title" (func $title (param i32 i32 i32 i32 i32)))
          (import "env" "user_settings_add_choice" (func $choice (param i32 i32 i32 i32 i32 i32)))
          (import "env" "user_settings_add_choice_option" (func $option (param i32 i32 i32 i32 i32 i32) (result i32)))
          (import "env" "user_settings_set_tooltip" (func $tip (param i32 i32 i32 i32)))
          (import "env" "user_settings_add_text_input" (func $text (param i32 i32 i32 i32 i32 i32)))
          (import "env" "user_settings_add_file_select" (func $file (param i32 i32 i32 i32)))
          (import "env" "user_settings_add_file_select_name_filter" (func $filter (param i32 i32 i32 i32 i32 i32)))
          (memory (export "memory") 1)
          (global $init (mut i32) (i32.const 0))
          (global $auto (mut i32) (i32.const 0))
          (global $tick (mut i32) (i32.const 0))
          (func (export "update")
            (local $chosen i32)
            (global.set $tick (i32.add (global.get $tick) (i32.const 1)))
            (if (i32.eqz (global.get $init)) (then
              (call $title {{s["head"]}} {{s["General"]}} (i32.const 0))
              (global.set $auto (call $bool {{s["auto"]}} {{s["Start automatically"]}} (i32.const 1)))
              (call $tip {{s["auto"]}} {{s["Starts when the game starts"]}})
              (call $choice {{s["mode"]}} {{s["Mode"]}} {{s["a"]}})
              (drop (call $option {{s["mode"]}} {{s["a"]}} {{s["Mode A"]}}))
              (local.set $chosen (call $option {{s["mode"]}} {{s["b"]}} {{s["Mode B"]}}))
              (call $text {{s["name"]}} {{s["Name"]}} {{s["x"]}})
              (call $file {{s["file"]}} {{s["Save file"]}})
              (call $filter {{s["file"]}} (i32.const 0) (i32.const 0) {{s["*.sav"]}})
              ;; runtime_get_os: a 2-byte buffer is too small (returns 0, length 5), then it fits.
              (i32.store (i32.const 64) (i32.const 2))
              (if (i32.eqz (call $os (i32.const 32) (i32.const 64))) (then
                (if (i32.eq (i32.load (i32.const 64)) (i32.const 5)) (then
                  (if (call $os (i32.const 32) (i32.const 64)) (then
                    (call $rate (f64.add (f64.const 60) (f64.convert_i32_u (local.get $chosen))))))))))
              (call $print {{s["hello from wasm"]}})
              (call $var {{s["phase"]}} {{s["ready"]}})
              (global.set $init (i32.const 1))))
            (if (i32.eqz (call $state))
              (then (if (global.get $auto) (then (call $start) (call $start))))
              (else
                (if (i32.eq (call $state) (i32.const 1)) (then
                  (if (i32.eq (global.get $tick) (i32.const 2)) (then
                    (call $split)
                    (call $sgt (i64.const 5) (i32.const 250000000))
                    (call $pause) (call $pause)
                    (call $var {{s["phase"]}} {{s["running"]}})))
                  (if (i32.eq (global.get $tick) (i32.const 3)) (then
                    ;; index 1: segment 0 was split; skip, undo, then the last split ends the run
                    (if (i64.eq (call $index) (i64.const 1)) (then
                      (if (i32.eq (call $splitted (i64.const 0)) (i32.const 1)) (then
                        (if (i32.eq (call $splitted (i64.const 1)) (i32.const -1)) (then
                          (call $skip) (call $undo) (call $resume) (call $split) (call $split)))))))))))))
            (if (i32.eq (global.get $tick) (i32.const 4)) (then
              (if (i32.eq (call $state) (i32.const 3)) (then (call $reset) (call $reset)))))))
        {{s.Data}}
        """;

    private static void TimerAndSettings()
    {
        var s = new Strings();
        string wat = TimerFixture(s);
        var log = new List<string>();
        using var rt = Load(wat, WasmSettingsMap.FromJson(new JsonObject { ["mode"] = "b" }), log: log);
        var t1 = rt.Tick();
        Check(t1.Commands.Select(c => c.Command).SequenceEqual(["start"]) && rt.Timer.State == WasmTimerState.Running,
            $"start is applied once and the module sees Running ({string.Join(",", t1.Commands)})");
        Check(rt.TickRate == 61, $"user settings: the stored choice \"b\" is reported chosen; runtime_get_os buffer protocol (rate {rt.TickRate})");
        Check(log.Contains("hello from wasm") && t1.Variables.GetValueOrDefault("phase") == "ready", "print_message is logged; timer variables are reported");
        var w = rt.Widgets;
        Check(w.Count == 5 && w[0].Kind == WasmWidgetKind.Title && w[1] is { Kind: WasmWidgetKind.Bool, DefaultBool: true, Tooltip: "Starts when the game starts" } &&
              w[2] is { Kind: WasmWidgetKind.Choice, DefaultString: "a", Options.Count: 2 } && w[3] is { Kind: WasmWidgetKind.TextInput, DefaultString: "x" } &&
              w[4] is { Kind: WasmWidgetKind.FileSelect, Filters: [{ Pattern: "*.sav", Description: null }] },
            $"widgets: title, bool + tooltip, choice + options, text, file + filter ({w.Count})");
        var json = w[2].ToJson(rt.Settings);
        Check((string?)json["value"] == "b" && (string?)w[1].ToJson(rt.Settings)["kind"] == "bool" && (bool?)w[1].ToJson(rt.Settings)["value"] == true,
            "widget JSON carries current values");

        rt.Timer.Sync(Snapshot("Running", 0));
        var t2 = rt.Tick();
        Check(t2.Commands.Select(c => c.Command).SequenceEqual(["split", "init-game-time", "set-game-time", "pause-game-time"]) &&
              t2.Commands[2].Value == 5250 && t2.Variables.Count == 1,
            $"split, game time (initialised once, 5.25 s), pause once ({string.Join(",", t2.Commands)})");

        rt.Timer.Sync(Snapshot("Running", 1, gameTimeInitialized: true, splitted: [true]));
        var t3 = rt.Tick();
        Check(t3.Commands.Select(c => c.Command).SequenceEqual(["skip-split", "undo-split", "split", "split"]) && rt.Timer.State == WasmTimerState.Ended,
            $"segment_splitted/current_split_index, skip, undo, resume only when paused, the last split ends the run ({string.Join(",", t3.Commands)})");

        rt.Timer.Sync(Snapshot("Ended", 3, gameTimeInitialized: true, splitted: [true, true, true]));
        var t4 = rt.Tick();
        Check(t4.Commands.Select(c => c.Command).SequenceEqual(["reset"]) && rt.Timer.State == WasmTimerState.NotRunning,
            $"reset once ({string.Join(",", t4.Commands)})");

        // Saved settings: auto off → no start. Manual override: automatic splitting off → refused.
        using var off = Load(wat, WasmSettingsMap.FromJson(new JsonObject { ["auto"] = false }));
        Check(off.Tick().Commands.Count == 0, "a saved bool setting is returned by user_settings_add_bool");
        using var manual = Load(wat);
        manual.Timer.Sync(new JsonObject { ["phase"] = "NotRunning", ["splitIndex"] = -1, ["automaticSplitting"] = false });
        Check(manual.Tick().Commands.Count == 0, "automatic splitting disabled: timer commands are refused");
    }

    private static void SettingsAbi()
    {
        var s = new Strings();
        string wat = $$"""
            (module
              {{Rate}}
              (import "env" "settings_map_load" (func $load (result i64)))
              (import "env" "settings_map_new" (func $new (result i64)))
              (import "env" "settings_map_free" (func $free (param i64)))
              (import "env" "settings_map_copy" (func $copy (param i64) (result i64)))
              (import "env" "settings_map_len" (func $len (param i64) (result i64)))
              (import "env" "settings_map_get" (func $get (param i64 i32 i32) (result i64)))
              (import "env" "settings_map_insert" (func $insert (param i64 i32 i32 i64)))
              (import "env" "settings_map_get_key_by_index" (func $key (param i64 i64 i32 i32) (result i32)))
              (import "env" "settings_map_get_value_by_index" (func $valueAt (param i64 i64) (result i64)))
              (import "env" "settings_map_store_if_unchanged" (func $cas (param i64 i64) (result i32)))
              (import "env" "settings_map_store" (func $store (param i64)))
              (import "env" "settings_list_new" (func $lnew (result i64)))
              (import "env" "settings_list_push" (func $push (param i64 i64)))
              (import "env" "settings_list_insert" (func $linsert (param i64 i64 i64) (result i32)))
              (import "env" "settings_list_len" (func $llen (param i64) (result i64)))
              (import "env" "settings_list_get" (func $lget (param i64 i64) (result i64)))
              (import "env" "setting_value_new_bool" (func $vbool (param i32) (result i64)))
              (import "env" "setting_value_new_i64" (func $vi64 (param i64) (result i64)))
              (import "env" "setting_value_new_string" (func $vstr (param i32 i32) (result i64)))
              (import "env" "setting_value_new_list" (func $vlist (param i64) (result i64)))
              (import "env" "setting_value_get_type" (func $type (param i64) (result i32)))
              (import "env" "setting_value_get_i64" (func $geti (param i64 i32) (result i32)))
              (import "env" "setting_value_get_bool" (func $getb (param i64 i32) (result i32)))
              (import "env" "setting_value_get_string" (func $gets (param i64 i32 i32) (result i32)))
              (import "env" "setting_value_get_list" (func $getl (param i64 i32) (result i32)))
              (import "env" "setting_value_free" (func $vfree (param i64)))
              (memory (export "memory") 1)
              (func (export "update")
                (local $m i64) (local $m2 i64) (local $v i64) (local $l i64) (local $code i32)
                (local.set $m (call $load))
                (if (i64.eq (call $len (local.get $m)) (i64.const 2)) (then (local.set $code (i32.or (local.get $code) (i32.const 1)))))
                (i32.store (i32.const 64) (i32.const 0))
                (if (i32.eqz (call $key (local.get $m) (i64.const 0) (i32.const 32) (i32.const 64))) (then
                  (if (i32.eq (i32.load (i32.const 64)) (i32.const 1)) (then (local.set $code (i32.or (local.get $code) (i32.const 2)))))))
                (if (call $key (local.get $m) (i64.const 0) (i32.const 32) (i32.const 64)) (then
                  (if (i32.eq (i32.load8_u (i32.const 32)) (i32.const 97)) (then (local.set $code (i32.or (local.get $code) (i32.const 4)))))))
                (local.set $v (call $get (local.get $m) {{s["n"]}}))
                (if (i32.eq (call $type (local.get $v)) (i32.const 4)) (then (local.set $code (i32.or (local.get $code) (i32.const 8)))))
                (if (call $geti (local.get $v) (i32.const 128)) (then
                  (if (i64.eq (i64.load (i32.const 128)) (i64.const 7)) (then (local.set $code (i32.or (local.get $code) (i32.const 16)))))))
                (local.set $m2 (call $copy (local.get $m)))
                (call $insert (local.get $m2) {{s["k"]}} (call $vbool (i32.const 1)))
                (if (i32.eq (call $cas (local.get $m) (local.get $m2)) (i32.const 1)) (then (local.set $code (i32.or (local.get $code) (i32.const 32)))))
                (if (i32.eqz (call $cas (local.get $m) (local.get $m2))) (then (local.set $code (i32.or (local.get $code) (i32.const 64)))))
                (local.set $l (call $lnew))
                (call $push (local.get $l) (call $vi64 (i64.const 3)))
                (if (i32.eqz (call $linsert (local.get $l) (i64.const 5) (local.get $v))) (then (local.set $code (i32.or (local.get $code) (i32.const 128)))))
                (if (i64.eq (call $llen (local.get $l)) (i64.const 1)) (then (local.set $code (i32.or (local.get $code) (i32.const 256)))))
                (if (i64.eqz (call $get (local.get $m) {{s["missing"]}})) (then (local.set $code (i32.or (local.get $code) (i32.const 512)))))
                (if (i32.eqz (call $getb (local.get $v) (i32.const 128))) (then (local.set $code (i32.or (local.get $code) (i32.const 1024)))))
                ;; strings: too small a buffer reports the length; a list value round-trips through a handle
                (i32.store (i32.const 64) (i32.const 0))
                (if (i32.eqz (call $gets (call $vstr {{s["héllo"]}}) (i32.const 32) (i32.const 64))) (then
                  (if (i32.eq (i32.load (i32.const 64)) (i32.const 6)) (then (local.set $code (i32.or (local.get $code) (i32.const 2048)))))))
                (if (call $getl (call $vlist (local.get $l)) (i32.const 136)) (then
                  (if (i64.eq (call $llen (i64.load (i32.const 136))) (i64.const 1)) (then (local.set $code (i32.or (local.get $code) (i32.const 4096)))))))
                (call $vfree (local.get $v))
                (call $free (local.get $m2))
                (call $free (local.get $m))
                (call $rate (f64.convert_i32_u (local.get $code)))))
            {{s.Data}}
            """;
        using var rt = Load(wat, WasmSettingsMap.FromJson(new JsonObject { ["a"] = true, ["n"] = 7 }));
        var t = rt.Tick();
        Check(!t.Trapped && rt.TickRate == 8191, $"settings maps, lists, values and buffers behave as upstream (bits {(int)rt.TickRate:b13}{(t.Trapped ? ", trapped: " + t.Errors[0] : "")})");
        Check(rt.Settings.Get("k") is WasmSettingValue.Bool { Value: true } && rt.Settings.Count == 3, "store_if_unchanged replaced the global map once");
        Check(rt.HandleCount == 6, $"freed handles are released, others stay until the module frees them ({rt.HandleCount})");
    }

    private static string Module(string body, string imports = "", string memory = "(memory (export \"memory\") 1)") =>
        $"(module {Rate} {imports} {memory} (func (export \"update\") {body}))";

    private static WasmTickResult TickOnce(string wat, WasmLimits? limits = null)
    {
        using var rt = Load(wat, limits: limits);
        return rt.Tick();
    }

    private static void Sandbox()
    {
        var limits = new WasmLimits { CallTime = TimeSpan.FromMilliseconds(300), Handles = 8 };
        var clock = Stopwatch.StartNew();
        using (var loop = Load(Module("(loop $l (br $l))"), limits: limits))
        {
            var t = loop.Tick();
            Check(t.Trapped && t.Errors.FirstOrDefault()?.Contains("interrupted") == true && clock.Elapsed < TimeSpan.FromSeconds(5),
                $"an endless update is interrupted after the time limit ({clock.ElapsedMilliseconds} ms; {t.Errors.FirstOrDefault()})");
            var again = loop.Tick();
            Check(again.Trapped && again.Errors.Count == 0 && again.Commands.Count == 0, "a trapped module is not run again");
        }
        using (var grow = Load(Module("""
            (call $rate (f64.convert_i32_s (memory.grow (i32.const 8192))))
            """)))
        {
            grow.Tick();
            Check(grow.TickRate == 120, "memory.grow beyond 256 MiB fails (-1 is not a valid tick rate: it traps)");
        }
        using (var grow = Load(Module("""
            (if (i32.eq (memory.grow (i32.const 8192)) (i32.const -1)) (then (call $rate (f64.const 1))) (else (call $rate (f64.const 2))))
            (if (i32.ne (memory.grow (i32.const 16)) (i32.const -1)) (then (call $rate (f64.add (f64.const 10) (f64.const 1)))))
            """)))
        {
            var t = grow.Tick();
            Check(!t.Trapped && grow.TickRate == 11 && grow.MemoryBytes == 17 * 65536, $"memory limit: growing to 512 MiB returns -1, small growth works (rate {grow.TickRate})");
        }
        const string Print = """(import "env" "runtime_print_message" (func $print (param i32 i32)))""";
        var oob = TickOnce(Module("(call $print (i32.const 65530) (i32.const 100))", Print));
        Check(oob.Trapped && oob.Errors[0].Contains("Out of bounds"), $"out-of-bounds pointers trap ({oob.Errors.FirstOrDefault()})");
        var utf8 = TickOnce(Module("(call $print (i32.const 0) (i32.const 2))", Print, "(memory (export \"memory\") 1) (data (i32.const 0) \"\\ff\\fe\")"));
        Check(utf8.Trapped && utf8.Errors[0].Contains("UTF-8"), $"invalid UTF-8 traps ({utf8.Errors.FirstOrDefault()})");
        var handle = TickOnce(Module("(call $detach (i64.const 777))", """(import "env" "process_detach" (func $detach (param i64)))"""));
        Check(handle.Trapped && handle.Errors[0].Contains("Invalid process handle"), $"invalid handles trap ({handle.Errors.FirstOrDefault()})");
        var many = TickOnce(Module("(local $i i32) (loop $l (drop (call $new)) (local.set $i (i32.add (local.get $i) (i32.const 1))) (br_if $l (i32.lt_u (local.get $i) (i32.const 20))))",
            """(import "env" "settings_map_new" (func $new (result i64)))"""), limits);
        Check(many.Trapped && many.Errors[0].Contains("Too many settings map handles"), $"handle limit ({many.Errors.FirstOrDefault()})");
        var zero = TickOnce(Module("(call $rate (f64.const 0))"));
        Check(zero.Trapped && zero.Errors[0].Contains("larger than 0"), "a tick rate of 0 traps (upstream)");

        string Fails(string wat)
        {
            try { using var _ = Load(wat); return ""; }
            catch (WasmLoadException ex) { return ex.Message; }
        }
        Check(Fails("(module (memory (export \"memory\") 1))").Contains("`update`"), "a module without update is rejected");
        Check(Fails("(module (func (export \"update\")))").Contains("`memory`"), "a module without memory is rejected");
        Check(Fails("(module (import \"env\" \"steal_cookies\" (func)) (import \"x\" \"y\" (func)) (memory (export \"memory\") 1) (func (export \"update\")))")
                  is var unknown && unknown.Contains("env.steal_cookies") && unknown.Contains("x.y"),
            "unknown imports are rejected by name before instantiation");
        Check(Fails("(module (import \"env\" \"timer_start\" (func (param i32))) (memory (export \"memory\") 1) (func (export \"update\")))").Contains("instantiating"),
            "an import with the wrong signature is rejected");
        Check(Fails("not wasm").Contains("loading"), "invalid modules are rejected");
    }

    private static void Wasi()
    {
        var s = new Strings();
        string wat = $$"""
            (module
              {{Rate}}
              (import "wasi_snapshot_preview1" "fd_prestat_get" (func $pre (param i32 i32) (result i32)))
              (import "wasi_snapshot_preview1" "path_open" (func $open (param i32 i32 i32 i32 i32 i64 i64 i32 i32) (result i32)))
              (import "wasi_snapshot_preview1" "fd_write" (func $write (param i32 i32 i32 i32) (result i32)))
              (import "wasi_snapshot_preview1" "environ_sizes_get" (func $envs (param i32 i32) (result i32)))
              (memory (export "memory") 1)
              (data (i32.const 0) "hello wasi\n")
              (func (export "update")
                (local $pre i32) (local $open i32)
                (i32.store (i32.const 100) (i32.const 0))
                (i32.store (i32.const 104) (i32.const 11))
                (drop (call $write (i32.const 2) (i32.const 100) (i32.const 1) (i32.const 200)))
                (local.set $pre (call $pre (i32.const 3) (i32.const 300)))
                ;; create "created.txt" (O_CREAT, write rights) in the first pre-opened directory
                (local.set $open (call $open (i32.const 3) (i32.const 0) {{s["created.txt"]}} (i32.const 1) (i64.const 64) (i64.const 0) (i32.const 0) (i32.const 400)))
                (drop (call $envs (i32.const 500) (i32.const 504)))
                (call $rate (f64.convert_i32_u (i32.add (i32.add (local.get $pre)
                  (select (i32.const 1000) (i32.const 2000) (i32.eqz (local.get $open))))
                  (i32.add (i32.const 1) (i32.mul (i32.load (i32.const 500)) (i32.const 10000))))))))
            {{s.Data}}
            """;
        string dir = Path.Combine(Path.GetTempPath(), $"linuxsplit-wasi-{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        try
        {
            var log = new List<string>();
            using (var none = Load(wat, log: log))
            {
                none.Tick();
                Check(none.TickRate == 8 + 2000 + 1 && log.Contains("hello wasi"),
                    $"WASI: no pre-opened directories (EBADF), no environment, stderr is logged (rate {none.TickRate})");
                Check(none.UsesWasi && none.OpensFiles, "modules that can open files are recognised");
            }
            using (var readable = Load(wat, limits: new WasmLimits { ReadableDirectories = [dir] }))
            {
                readable.Tick();
                Check(readable.TickRate == 0 + 2000 + 1 && !File.Exists(Path.Combine(dir, "created.txt")),
                    $"WASI: a readable directory is pre-opened read-only (creating a file fails; rate {readable.TickRate})");
            }
            using (var all = Load(wat, limits: new WasmLimits { FileAccess = true }))
            {
                all.Tick();
                Check(all.TickRate == 0 + 2000 + 1, $"WASI: file access mounts / read-only at /mnt (rate {all.TickRate})");
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void ProcessAbi()
    {
        var s = new Strings();
        long[] data = GC.AllocateArray<long>(2, pinned: true);
        data[0] = 0x1122334455667788;
        long address;
        unsafe { address = (long)System.Runtime.CompilerServices.Unsafe.AsPointer(ref data[0]); }
        string wat = $$"""
            (module
              {{Rate}}
              (import "env" "settings_map_load" (func $load (result i64)))
              (import "env" "settings_map_get" (func $get (param i64 i32 i32) (result i64)))
              (import "env" "setting_value_get_i64" (func $geti (param i64 i32) (result i32)))
              (import "env" "process_attach_by_pid" (func $attachPid (param i64) (result i64)))
              (import "env" "process_attach" (func $attach (param i32 i32) (result i64)))
              (import "env" "process_list_by_name" (func $list (param i32 i32 i32 i32) (result i32)))
              (import "env" "process_read" (func $read (param i64 i64 i32 i32) (result i32)))
              (import "env" "process_is_open" (func $open (param i64) (result i32)))
              (import "env" "process_get_memory_range_count" (func $count (param i64) (result i64)))
              (import "env" "process_get_memory_range_flags" (func $flags (param i64 i64) (result i64)))
              (import "env" "process_get_module_address" (func $module (param i64 i32 i32) (result i64)))
              (import "env" "process_get_module_size" (func $size (param i64 i32 i32) (result i64)))
              (import "env" "process_get_path" (func $path (param i64 i32 i32) (result i32)))
              (import "env" "process_detach" (func $detach (param i64)))
              (memory (export "memory") 1)
              (func (export "update")
                (local $m i64) (local $p i64) (local $code i32)
                (local.set $m (call $load))
                (drop (call $geti (call $get (local.get $m) {{s["pid"]}}) (i32.const 512)))
                (drop (call $geti (call $get (local.get $m) {{s["addr"]}}) (i32.const 520)))
                (local.set $p (call $attachPid (i64.load (i32.const 512))))
                (if (i64.eqz (local.get $p)) (then (call $rate (f64.const 1)) (return)))
                (if (call $read (local.get $p) (i64.load (i32.const 520)) (i32.const 600) (i32.const 8)) (then
                  (if (i64.eq (i64.load (i32.const 600)) (i64.const 0x1122334455667788)) (then (local.set $code (i32.or (local.get $code) (i32.const 1)))))))
                (if (call $open (local.get $p)) (then (local.set $code (i32.or (local.get $code) (i32.const 2)))))
                (if (i64.gt_u (call $count (local.get $p)) (i64.const 10)) (then
                  (if (i64.ne (i64.and (call $flags (local.get $p) (i64.const 0)) (i64.const 3)) (i64.const 0)) (then (local.set $code (i32.or (local.get $code) (i32.const 4)))))))
                (if (i64.ne (call $module (local.get $p) {{s["libc.so.6"]}}) (i64.const 0)) (then
                  (if (i64.gt_u (call $size (local.get $p) {{s["libc.so.6"]}}) (i64.const 4096)) (then (local.set $code (i32.or (local.get $code) (i32.const 8)))))))
                (if (i64.eqz (call $module (local.get $p) {{s["ibc.so.6"]}})) (then (local.set $code (i32.or (local.get $code) (i32.const 16)))))
                (i32.store (i32.const 64) (i32.const 4))
                (if (i32.eqz (call $path (local.get $p) (i32.const 700) (i32.const 64))) (then
                  (if (i32.gt_u (i32.load (i32.const 64)) (i32.const 5)) (then (local.set $code (i32.or (local.get $code) (i32.const 32)))))))
                (if (i32.eqz (call $read (local.get $p) (i64.const 0) (i32.const 600) (i32.const 8))) (then (local.set $code (i32.or (local.get $code) (i32.const 64)))))
                (call $detach (local.get $p))
                ;; attach by name: this test process ("LinuxSplit.Probe", comm truncated to 15 bytes) or another one
                (local.set $p (call $attach {{s["LinuxSplit.Probe"]}}))
                (if (i64.ne (local.get $p) (i64.const 0)) (then (call $detach (local.get $p)) (local.set $code (i32.or (local.get $code) (i32.const 128)))))
                (i32.store (i32.const 64) (i32.const 0))
                (if (call $list {{s["LinuxSplit.Probe"]}} (i32.const 800) (i32.const 64)) (then
                  (if (i32.ge_u (i32.load (i32.const 64)) (i32.const 1)) (then (local.set $code (i32.or (local.get $code) (i32.const 256)))))))
                (if (i64.eqz (call $attach {{s["no-such-process-xyz"]}})) (then (local.set $code (i32.or (local.get $code) (i32.const 512)))))
                (call $rate (f64.convert_i32_u (i32.add (local.get $code) (i32.const 1000))))))
            {{s.Data}}
            """;
        var settings = WasmSettingsMap.FromJson(new JsonObject { ["pid"] = Environment.ProcessId, ["addr"] = address });
        using var rt = Load(wat, settings);
        var t = rt.Tick();
        bool byName = Environment.ProcessPath?.EndsWith("/LinuxSplit.Probe", StringComparison.Ordinal) == true;
        int expected = 1000 + 1 + 2 + 4 + 8 + 16 + 32 + 64 + 512 + (byName ? 128 + 256 : (int)rt.TickRate & (128 + 256));
        Check(!t.Trapped && rt.TickRate == expected,
            $"processes: attach by PID, read-only memory reads (bad addresses fail), is_open, ranges + flags, module address/size " +
            $"(whole components), path buffer, attach/list by name, detach (got {(int)rt.TickRate - 1000:b10}, expected {expected - 1000:b10}" +
            $"{(t.Trapped ? "; " + t.Errors[0] : "")})");
        Check(t.Events.Any(e => e.StartsWith("Attached to", StringComparison.Ordinal)) && t.Events.Any(e => e.StartsWith("Detached", StringComparison.Ordinal)) &&
              rt.AttachedProcesses.Count() == 0 && !t.Attached, "attach/detach events; no process stays attached");
        GC.KeepAlive(data);
    }

    private static void HostIntegration()
    {
        // The same fixture through the isolated host and the authoritative engine.
        var s = new Strings();
        string path = Path.Combine(Path.GetTempPath(), $"linuxsplit-wasm-{Environment.ProcessId}.wasm");
        File.WriteAllBytes(path, Compile(TimerFixture(s)));
        try
        {
            var engine = new TimerEngine(Run.Create("g", "c", "1", "2", "3")) { ActiveAutoSplitter = CommandSource.Wasm };
            var messages = new List<string>();
            int hostPid;
            using (var session = new AslSession(engine, m => { lock (messages) messages.Add(m); }, AslSession.SourceFor(path)))
            {
                hostPid = session.Client.ProcessId;
                var load = session.LoadWasm(path, new JsonObject { ["mode"] = "b" }, fileAccess: false);
                Check((bool?)load["ok"] == true && (string?)load["kind"] == "wasm" && session.IsWasm, $"the host loads .wasm modules ({load.ToJsonString()})");
                var start = session.Start();
                Check((bool?)start["ok"] == true, "runtime-start");
                var t1 = session.Tick();
                Check(engine.Phase == RunPhase.Running && t1.Applied.Count == 1 && t1.Applied[0].Result.WasApplied && session.RefreshRate == 61,
                    $"module commands reach the engine as Wasm commands ({string.Join(",", t1.Applied.Select(a => a.Command + ":" + a.Result.Outcome))}); tick rate {session.RefreshRate}");
                Thread.Sleep(30);
                var t2 = session.Tick();
                Check(engine.CurrentSplitIndex == 1 && engine.IsGameTimePaused && engine.IsGameTimeInitialized && t2.Variables.Any(v => v.Value == "running"),
                    $"split, game time and pause applied to the engine ({string.Join(",", t2.Applied.Select(a => a.Command + ":" + a.Result.Outcome))})");
                var widgets = session.Settings()["widgets"]!.AsArray();
                Check(widgets.Count == 5 && (string?)widgets[2]!["value"] == "b", "host settings op lists widgets with values");
                var set = session.SetWasmSetting("auto", false);
                var bad = session.SetWasmSetting("mode", "zzz");
                var file = session.SetWasmSetting("file", "/home/x/save.sav", nativePath: true);
                Check((bool?)set["ok"] == true && (bool?)bad["ok"] == false && (string?)file["value"] == "/mnt/home/x/save.sav" &&
                      (bool?)session.Settings()["values"]!["auto"] == false,
                    "set-setting validates the kind and options and converts file paths to WASI");
                var status = session.Status();
                Check((string?)status["kind"] == "wasm" && (int?)status["handles"] == 0 && (bool?)status["fileAccess"] == false &&
                      (long?)status["memoryLimit"] == 256L * 1024 * 1024, $"status diagnostics ({status.ToJsonString()})");
                var sandbox = session.Client.Request(new JsonObject { ["op"] = "sandbox" }, TimeSpan.FromSeconds(10));
                Check((string?)sandbox["applied"] is { } applied && applied.Contains("seccomp"), $"the WASM host runs under the same seccomp sandbox ({sandbox["applied"]})");
                Check(messages.Contains("hello from wasm"), "module messages reach the client log");
                Check(session.Stop() is null, "runtime-stop releases the module");
            }
            bool exited = WaitExited(hostPid);
            Check(exited, "disposing the session ends the host process (all runtime resources released)");

            // Commands from a module are rejected while ASL is the active autosplitter.
            var other = new TimerEngine(Run.Create("g", "c", "1")) { ActiveAutoSplitter = CommandSource.Asl };
            using (var session = new AslSession(other, _ => { }, CommandSource.Wasm))
            {
                session.LoadWasm(path, null, false);
                session.Start();
                var t = session.Tick();
                Check(other.Phase == RunPhase.NotRunning && t.Applied.All(a => !a.Result.WasApplied), "a module is not obeyed when it is not the active autosplitter");
            }

            // A trapping module stops the loop and reports why.
            string trap = Path.Combine(Path.GetTempPath(), $"linuxsplit-wasm-trap-{Environment.ProcessId}.wasm");
            File.WriteAllBytes(trap, Wasmtime.Module.ConvertText("(module (memory (export \"memory\") 1) (func (export \"update\") unreachable))"));
            try
            {
                using var session = new AslSession(engine, _ => { }, CommandSource.Wasm);
                session.LoadWasm(trap, null, false);
                session.Start();
                Exception? failure = null;
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                session.RunLoop(cts.Token, _ => { }, ex => failure = ex);
                Check(failure?.Message.Contains("unreachable") == true && !cts.IsCancellationRequested,
                    $"a trap ends the tick loop with the reason ({failure?.Message})");
            }
            finally { File.Delete(trap); }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static bool WaitExited(int pid)
    {
        for (int i = 0; i < 100; i++)
        {
            if (!Directory.Exists($"/proc/{pid}") || File.ReadAllText($"/proc/{pid}/stat").Contains(") Z ")) return true;
            Thread.Sleep(50);
        }
        return false;
    }
}
