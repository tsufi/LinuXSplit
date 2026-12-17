using System.Text;
using System.Text.Json.Nodes;
using Wasmtime;

namespace LinuxSplit.Wasm;

/// <summary>Resource limits and permissions for one WebAssembly autosplitter.</summary>
public sealed record WasmLimits
{
    /// <summary>Maximum linear memory per memory (bytes).</summary>
    public long MemoryBytes { get; init; } = 256L * 1024 * 1024;
    public uint TableElements { get; init; } = 100_000;
    /// <summary>Maximum wall time of one update (or initialize) call before it is interrupted.</summary>
    public TimeSpan CallTime { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Maximum live handles of each kind (processes, maps, lists, values).</summary>
    public int Handles { get; init; } = 100_000;
    /// <summary>Maximum stderr output buffered between ticks (bytes); more is dropped.</summary>
    public int StdErrBytes { get; init; } = 1 << 20;
    /// <summary>Messages forwarded per second (print_message and stderr lines); the rest are counted and dropped.</summary>
    public int MessagesPerSecond { get; init; } = 50;
    /// <summary>Read-only access to the whole filesystem at /mnt (upstream default). Off unless the user enables it.</summary>
    public bool FileAccess { get; init; }
    /// <summary>Directories made readable (read-only) even without <see cref="FileAccess"/>, e.g. of chosen files.</summary>
    public IReadOnlyList<string> ReadableDirectories { get; init; } = [];
}

public enum WasmTimerState { NotRunning = 0, Running = 1, Paused = 2, Ended = 3 }

/// <summary>
/// The host's copy of the authoritative timer, updated from the engine snapshot before every tick. Module commands
/// are checked with the engine's acceptance rules and recorded as host commands, so a module sees the state its
/// own commands produce within the same update, as with livesplit-core's synchronous timer.
/// </summary>
public sealed class WasmTimerMirror
{
    public WasmTimerState State { get; private set; }
    public int SplitIndex { get; private set; } = -1;
    public int Segments { get; private set; } = 1;
    public bool GameTimePaused { get; private set; }
    public bool GameTimeInitialized { get; private set; }
    public bool AutomaticSplitting { get; set; } = true;
    public double? RealMs { get; private set; }
    private readonly List<bool> _splitted = [];
    public List<(string Command, double? Value)> Commands { get; } = [];

    public void SetSegments(int count) => Segments = Math.Max(1, count);

    /// <summary>Applies the <c>timer</c> object of a tick request (same fields as the ASL host, plus <c>splitted</c>).</summary>
    public void Sync(JsonObject t)
    {
        State = (string?)t["phase"] switch
        {
            "Running" => WasmTimerState.Running, "Paused" => WasmTimerState.Paused, "Ended" => WasmTimerState.Ended,
            _ => WasmTimerState.NotRunning,
        };
        SplitIndex = (int?)t["splitIndex"] ?? -1;
        Segments = Math.Max(1, (int?)t["segments"] ?? 1);
        GameTimePaused = (bool?)t["gameTimePaused"] ?? false;
        GameTimeInitialized = (bool?)t["gameTimeInitialized"] ?? false;
        RealMs = (double?)t["realMs"];
        AutomaticSplitting = (bool?)t["automaticSplitting"] ?? true;
        _splitted.Clear();
        foreach (var n in t["splitted"]?.AsArray() ?? []) _splitted.Add((bool?)n ?? false);
    }

    /// <summary>timer_segment_splitted: true/false for segments before the current index, else null.</summary>
    public bool? SegmentSplitted(ulong index) =>
        SplitIndex < 0 || index >= (ulong)SplitIndex ? null : index < (ulong)_splitted.Count && _splitted[(int)index];

    private bool Active => State != WasmTimerState.NotRunning;

    public void Start()
    {
        if (!AutomaticSplitting || State != WasmTimerState.NotRunning) return;
        State = WasmTimerState.Running;
        SplitIndex = 0;
        GameTimeInitialized = false;
        GameTimePaused = false;
        _splitted.Clear();
        Commands.Add(("start", null));
    }

    public void Split()
    {
        if (!AutomaticSplitting || State != WasmTimerState.Running || RealMs is <= 0) return;
        Mark(SplitIndex, true);
        SplitIndex++;
        if (SplitIndex >= Segments) State = WasmTimerState.Ended;
        Commands.Add(("split", null));
    }

    public void SkipSplit()
    {
        if (!AutomaticSplitting || State is not (WasmTimerState.Running or WasmTimerState.Paused) || SplitIndex >= Segments - 1) return;
        Mark(SplitIndex, false);
        SplitIndex++;
        Commands.Add(("skip-split", null));
    }

    public void UndoSplit()
    {
        if (!AutomaticSplitting || !Active || SplitIndex <= 0) return;
        if (State == WasmTimerState.Ended) State = WasmTimerState.Running;
        SplitIndex--;
        Commands.Add(("undo-split", null));
    }

    public void Reset()
    {
        if (!AutomaticSplitting || !Active) return;
        State = WasmTimerState.NotRunning;
        SplitIndex = -1;
        GameTimePaused = false;
        _splitted.Clear();
        Commands.Add(("reset", null));
    }

    private bool InitGameTime()
    {
        if (!Active) return false;
        if (!GameTimeInitialized)
        {
            GameTimeInitialized = true;
            Commands.Add(("init-game-time", null));
        }
        return true;
    }

    public void SetGameTime(TimeSpan time)
    {
        if (State is not (WasmTimerState.Running or WasmTimerState.Paused) || !InitGameTime()) return;
        Commands.Add(("set-game-time", time.TotalMilliseconds));
    }

    public void PauseGameTime()
    {
        if (GameTimePaused || !InitGameTime()) return;
        GameTimePaused = true;
        Commands.Add(("pause-game-time", null));
    }

    public void ResumeGameTime()
    {
        if (!GameTimePaused || !InitGameTime()) return;
        GameTimePaused = false;
        Commands.Add(("resume-game-time", null));
    }

    private void Mark(int index, bool split)
    {
        while (_splitted.Count <= index) _splitted.Add(false);
        if (index >= 0) _splitted[index] = split;
    }
}

/// <summary>A module broke an ABI rule (bad pointer, invalid handle, invalid UTF-8…); becomes a trap.</summary>
public sealed class WasmAbiException(string message) : Exception(message);

public sealed class WasmLoadException(string message) : Exception(message);

public sealed record WasmTickResult(
    bool Attached, int? Pid, string? ProcessName,
    IReadOnlyList<string> Events, IReadOnlyList<(string Command, double? Value)> Commands,
    IReadOnlyList<string> Errors, IReadOnlyDictionary<string, string> Variables, bool Trapped);

/// <summary>
/// Runs one LiveSplit WebAssembly auto splitter: the livesplit-auto-splitting ABI (env.*, optional WASI preview 1)
/// on Wasmtime, with resource limits (<see cref="WasmLimits"/>). Not thread-safe: the host calls it from its single
/// request loop.
/// </summary>
public sealed class WasmRuntime : IDisposable
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Imports this runtime provides in module "env".</summary>
    public static readonly IReadOnlySet<string> EnvFunctions = new HashSet<string>
    {
        "timer_get_state", "timer_current_split_index", "timer_segment_splitted", "timer_start", "timer_split",
        "timer_skip_split", "timer_undo_split", "timer_reset", "timer_set_variable", "timer_set_game_time",
        "timer_pause_game_time", "timer_resume_game_time",
        "process_attach", "process_attach_by_pid", "process_detach", "process_list_by_name", "process_is_open",
        "process_read", "process_get_module_address", "process_get_module_size", "process_get_module_path",
        "process_get_path", "process_get_memory_range_count", "process_get_memory_range_address",
        "process_get_memory_range_size", "process_get_memory_range_flags",
        "runtime_set_tick_rate", "runtime_print_message", "runtime_get_os", "runtime_get_arch",
        "user_settings_add_bool", "user_settings_add_title", "user_settings_add_choice", "user_settings_add_choice_option",
        "user_settings_add_file_select", "user_settings_add_file_select_name_filter",
        "user_settings_add_file_select_mime_filter", "user_settings_add_text_input", "user_settings_set_tooltip",
        "settings_map_new", "settings_map_free", "settings_map_load", "settings_map_store",
        "settings_map_store_if_unchanged", "settings_map_copy", "settings_map_insert", "settings_map_get",
        "settings_map_len", "settings_map_get_key_by_index", "settings_map_get_value_by_index",
        "settings_list_new", "settings_list_free", "settings_list_copy", "settings_list_len", "settings_list_get",
        "settings_list_push", "settings_list_insert",
        "setting_value_new_map", "setting_value_new_list", "setting_value_new_bool", "setting_value_new_i64",
        "setting_value_new_f64", "setting_value_new_string", "setting_value_free", "setting_value_copy",
        "setting_value_get_type", "setting_value_get_map", "setting_value_get_list", "setting_value_get_bool",
        "setting_value_get_i64", "setting_value_get_f64", "setting_value_get_string",
    };

    private sealed class Handles<T>(string kind, int limit) where T : class
    {
        private readonly Dictionary<long, T> _items = [];
        private long _next;
        public int Count => _items.Count;
        public IEnumerable<T> Values => _items.Values;

        public long Insert(T item)
        {
            if (_items.Count >= limit) throw new WasmAbiException($"Too many {kind} handles (limit {limit}).");
            _items[++_next] = item;
            return _next;
        }

        public T Get(long handle, string? what = null) =>
            _items.GetValueOrDefault(handle) ?? throw new WasmAbiException($"Invalid {what ?? kind} handle: {(ulong)handle}");

        public T Remove(long handle) =>
            _items.Remove(handle, out var item) ? item : throw new WasmAbiException($"Invalid {kind} handle {(ulong)handle}");

        public void Clear() => _items.Clear();
    }

    private sealed class MapBox(WasmSettingsMap map) { public WasmSettingsMap Map = map; }
    private sealed class ListBox(WasmSettingsList list) { public WasmSettingsList List = list; }

    private readonly WasmLimits _limits;
    private readonly Engine _engine;
    private readonly Module _module;
    private readonly Store _store;
    private readonly Linker _linker;
    private readonly Instance _instance;
    private readonly Wasmtime.Memory _memory;
    private readonly Action _update;
    private Action? _initialize;
    private readonly System.Threading.Timer _epoch;
    private readonly Handles<WasmProcess> _processes;
    private readonly Handles<MapBox> _maps;
    private readonly Handles<ListBox> _lists;
    private readonly Handles<WasmSettingValue> _values;
    private readonly Action<string> _log;
    private readonly List<string> _events = [];
    private readonly Dictionary<string, string> _variables = [];
    private readonly Dictionary<string, string> _changedVariables = [];
    private readonly MemoryStream _stderr = new();
    private bool _stderrOverflow;
    private List<WasmProcess.Entry>? _processList;
    private DateTime _processListTime;
    private DateTime _messageWindow;
    private int _messages, _suppressed;
    private bool _disposed;
    private const int EpochMs = 10;

    public WasmTimerMirror Timer { get; } = new();
    public List<WasmWidget> Widgets { get; } = [];

    /// <summary>The global settings map (user values and whatever the module stores).</summary>
    public WasmSettingsMap Settings { get; private set; }

    /// <summary>Ticks per second requested by the module (default 120).</summary>
    public double TickRate { get; private set; } = 120;

    public bool Trapped { get; private set; }
    public bool UsesWasi { get; }
    public bool OpensFiles { get; }
    public string? TrapMessage { get; private set; }
    public IReadOnlyDictionary<string, string> Variables => _variables;
    public IEnumerable<WasmProcess> AttachedProcesses => _processes.Values;
    public int HandleCount => _processes.Count + _maps.Count + _lists.Count + _values.Count;
    public long MemoryBytes => _memory.GetLength();
    public WasmLimits Limits => _limits;

    /// <summary>Compiles and instantiates the module. Throws <see cref="WasmLoadException"/> with a readable reason.</summary>
    public WasmRuntime(byte[] wasm, string name, WasmSettingsMap? settings, WasmLimits? limits = null, Action<string>? log = null)
    {
        _limits = limits ?? new WasmLimits();
        _log = log ?? (_ => { });
        Settings = settings ?? new WasmSettingsMap();
        _processes = new("process", _limits.Handles);
        _maps = new("settings map", _limits.Handles);
        _lists = new("settings list", _limits.Handles);
        _values = new("setting value", _limits.Handles);
        using var config = new Config()
            .WithEpochInterruption(true)
            .WithGc(true)
            .WithFunctionReferences(true)
            .WithReferenceTypes(true)
            .WithOptimizationLevel(OptimizationLevel.Speed)
            .WithWasmThreads(false);
        _engine = new Engine(config);
        _epoch = new System.Threading.Timer(_ => { if (!_disposed) _engine.IncrementEpoch(); }, null, EpochMs, EpochMs);
        try
        {
            try { _module = Module.FromBytes(_engine, name, wasm); }
            catch (WasmtimeException ex) { throw new WasmLoadException("Failed loading the WebAssembly module: " + FirstLine(ex.Message)); }

            UsesWasi = _module.Imports.Any(i => i.ModuleName == "wasi_snapshot_preview1");
            OpensFiles = _module.Imports.Any(i => i.ModuleName == "wasi_snapshot_preview1" && i.Name == "path_open");
            var unsupported = _module.Imports
                .Where(i => !(i.ModuleName == "env" && EnvFunctions.Contains(i.Name)) && i.ModuleName != "wasi_snapshot_preview1")
                .Select(i => $"{i.ModuleName}.{i.Name}").ToList();
            if (unsupported.Count > 0)
                throw new WasmLoadException("The module needs functions this runtime does not provide: " + string.Join(", ", unsupported.Take(10)) +
                                            (unsupported.Count > 10 ? $" (+{unsupported.Count - 10} more)" : ""));
            if (!_module.Exports.Any(e => e.Name == "memory"))
                throw new WasmLoadException("The WebAssembly module has no exported memory called `memory`, which is a requirement.");
            if (!_module.Exports.Any(e => e.Name == "update"))
                throw new WasmLoadException("The WebAssembly module has no exported function called `update`, which is a required function.");

            _store = new Store(_engine);
            _store.SetLimits(memorySize: _limits.MemoryBytes, tableElements: _limits.TableElements, instances: 1, tables: 16, memories: 1);
            _store.SetEpochDeadline((ulong)Math.Max(1, _limits.CallTime.TotalMilliseconds / EpochMs));
            _linker = new Linker(_engine);
            Bind(_linker);
            if (UsesWasi)
            {
                _linker.DefineWasi();
                _store.SetWasiConfiguration(Wasi());
            }
            try { _instance = _linker.Instantiate(_store, _module); }
            catch (WasmtimeException ex) { throw new WasmLoadException("Failed instantiating the WebAssembly module: " + FirstLine(ex.Message)); }
            _memory = _instance.GetMemory("memory") ?? throw new WasmLoadException("The WebAssembly module has no exported memory called `memory`, which is a requirement.");
            _update = _instance.GetAction("update") ?? throw new WasmLoadException("The exported `update` must take no parameters and return nothing.");
            _initialize = _instance.GetAction("_initialize") ?? _instance.GetAction("_start");
            if (UsesWasi || _initialize is not null)
                _events.Add("This auto splitter uses WASI. The API is subject to change, because WASI is still in preview. Auto splitters using WASI may need to be recompiled in the future.");
            if (OpensFiles && !_limits.FileAccess)
                _events.Add("This auto splitter can open files, but file access is off. If it does not work, allow read-only file access for it.");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static string FirstLine(string s) => s.Split('\n', 2)[0].Trim();

    private WasiConfiguration Wasi()
    {
        // No arguments, environment or stdin; stdout is discarded; stderr is forwarded as log lines (upstream).
        var wasi = new WasiConfiguration().WithStandardErrorCallback(bytes =>
        {
            if (_stderr.Length + bytes.Length > _limits.StdErrBytes) { _stderrOverflow = true; return; }
            _stderr.Write(bytes);
        });
        if (_limits.FileAccess)
            wasi = wasi.WithPreopenedDirectory("/", WasiPath.Mount, false);
        else
            foreach (string dir in _limits.ReadableDirectories.Where(Directory.Exists).Distinct())
                wasi = wasi.WithPreopenedDirectory(dir, WasiPath.FromNative(Path.GetFullPath(dir))!, false);
        return wasi;
    }

    // ---- Lifecycle ----

    /// <summary>
    /// Runs one update (the first runs _initialize/_start before it). After a trap the module is not run again, as
    /// upstream. Commands go to <see cref="Timer"/>.Commands, which this clears first.
    /// </summary>
    public WasmTickResult Tick()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Timer.Commands.Clear();
        var errors = new List<string>();
        if (!Trapped)
        {
            try
            {
                _store.SetEpochDeadline((ulong)Math.Max(1, _limits.CallTime.TotalMilliseconds / EpochMs));
                if (_initialize is { } init)
                {
                    _initialize = null;
                    try { init(); }
                    catch (WasmtimeException ex) when (ex.ExitCode == 0) { } // _start ending with proc_exit(0)
                }
                _update();
            }
            catch (WasmtimeException ex)
            {
                Trapped = true;
                TrapMessage = Describe(ex);
                errors.Add("The auto splitter stopped: " + TrapMessage);
            }
        }
        FlushStdErr();
        var events = _events.ToList();
        _events.Clear();
        var changed = new Dictionary<string, string>(_changedVariables);
        _changedVariables.Clear();
        var first = _processes.Values.FirstOrDefault();
        return new WasmTickResult(first is not null, first?.Pid, first?.Name, events, [.. Timer.Commands], errors, changed, Trapped);
    }

    private string Describe(WasmtimeException ex)
    {
        if (ex is TrapException { Type: TrapCode.Interrupt })
            return $"an update took longer than {_limits.CallTime.TotalSeconds:0.#} s and was interrupted";
        if (ex.ExitCode is { } code) return $"the module exited with code {code}";
        string message;
        if (ex.InnerException is { } inner) message = FirstLine(inner.Message); // an ABI rule the module broke
        else
        {
            // Wasmtime puts the backtrace first and the reason ("wasm trap: …") last.
            var lines = ex.Message.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            message = lines.LastOrDefault(l => l.Contains("trap", StringComparison.OrdinalIgnoreCase) && !l.StartsWith("error while", StringComparison.Ordinal))
                      ?? (ex is TrapException t ? $"trap: {t.Type}" : lines.FirstOrDefault() ?? "unknown error");
        }
        if (ex.Frames is { Count: > 0 } frames)
            message += " (in " + string.Join(" ← ", frames.Take(3).Select(f => f.FunctionName ?? $"#{f.FunctionOffset}")) + ")";
        return message;
    }

    private void FlushStdErr()
    {
        if (_stderr.Length > 0)
        {
            string text = Encoding.UTF8.GetString(_stderr.GetBuffer(), 0, (int)_stderr.Length);
            int end = text.LastIndexOf('\n');
            if (end >= 0 || _stderrOverflow)
            {
                string complete = end >= 0 ? text[..end] : text;
                foreach (string line in complete.Split('\n')) if (line.Trim().Length > 0) Message(line.TrimEnd());
                byte[] rest = Encoding.UTF8.GetBytes(end >= 0 ? text[(end + 1)..] : "");
                _stderr.SetLength(0);
                _stderr.Write(rest);
            }
        }
        if (_stderrOverflow)
        {
            _stderrOverflow = false;
            Message($"(stderr output over {_limits.StdErrBytes} bytes between ticks was dropped)");
        }
    }

    private void Message(string text)
    {
        var now = DateTime.UtcNow;
        if (now - _messageWindow >= TimeSpan.FromSeconds(1))
        {
            if (_suppressed > 0) _log($"({_suppressed} messages suppressed)");
            _messageWindow = now;
            _messages = 0;
            _suppressed = 0;
        }
        if (++_messages > _limits.MessagesPerSecond) { _suppressed++; return; }
        _log(text);
    }

    /// <summary>Changes one user setting (a new global map, which the module notices via settings_map_load).</summary>
    public void SetSetting(string key, WasmSettingValue value)
    {
        var map = Settings.Copy();
        map.Insert(key, value);
        Settings = map;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_epoch is not null)
        {
            using var stopped = new ManualResetEvent(false);
            if (_epoch.Dispose(stopped)) stopped.WaitOne(TimeSpan.FromSeconds(1)); // no epoch tick after the engine is gone
        }
        _processes?.Clear();
        _maps?.Clear();
        _lists?.Clear();
        _values?.Clear();
        _linker?.Dispose();
        _store?.Dispose();
        _module?.Dispose();
        _engine?.Dispose();
    }

    // ---- Memory helpers (api/mod.rs) ----

    private Wasmtime.Memory Mem(Caller caller) => _memory ?? caller.GetMemory("memory") ?? throw new WasmAbiException("The module has no memory.");

    private Span<byte> Slice(Caller caller, int ptr, int len)
    {
        var memory = Mem(caller);
        ulong p = (uint)ptr, l = (uint)len;
        if (p + l > (ulong)memory.GetLength()) throw new WasmAbiException("Out of bounds pointer and length pair.");
        return l == 0 ? [] : memory.GetSpan((long)p, (int)l);
    }

    private string Str(Caller caller, int ptr, int len)
    {
        try { return StrictUtf8.GetString(Slice(caller, ptr, len)); }
        catch (DecoderFallbackException) { throw new WasmAbiException("Invalid UTF-8 text."); }
    }

    private uint ReadU32(Caller caller, int ptr) => BitConverter.ToUInt32(Slice(caller, ptr, 4));
    private void WriteU32(Caller caller, int ptr, uint value) => BitConverter.TryWriteBytes(Slice(caller, ptr, 4), value);

    /// <summary>The buffer protocol: the length pointer gets the required size; false if the buffer is too small.</summary>
    private int WriteBuffer(Caller caller, int bufPtr, int lenPtr, string? text)
    {
        if (text is null)
        {
            WriteU32(caller, lenPtr, 0);
            return 0;
        }
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        uint capacity = ReadU32(caller, lenPtr);
        WriteU32(caller, lenPtr, (uint)bytes.Length);
        if (capacity < bytes.Length) return 0;
        bytes.CopyTo(Slice(caller, bufPtr, bytes.Length));
        return 1;
    }

    private List<WasmProcess.Entry> ProcessList()
    {
        var now = DateTime.UtcNow;
        if (_processList is null || now - _processListTime >= TimeSpan.FromSeconds(1))
        {
            _processList = WasmProcess.List();
            _processListTime = now;
        }
        return _processList;
    }

    private static int B(bool b) => b ? 1 : 0;

    // ---- The ABI ----

    private void Bind(Linker l)
    {
        const string env = "env";

        // timer.rs
        l.DefineFunction(env, "timer_get_state", (Caller c) => (int)Timer.State);
        l.DefineFunction(env, "timer_current_split_index", (Caller c) => Timer.State == WasmTimerState.NotRunning ? -1L : Timer.SplitIndex);
        l.DefineFunction(env, "timer_segment_splitted", (Caller c, long index) => Timer.SegmentSplitted((ulong)index) is { } b ? B(b) : -1);
        l.DefineFunction(env, "timer_start", (Caller c) => Timer.Start());
        l.DefineFunction(env, "timer_split", (Caller c) => Timer.Split());
        l.DefineFunction(env, "timer_skip_split", (Caller c) => Timer.SkipSplit());
        l.DefineFunction(env, "timer_undo_split", (Caller c) => Timer.UndoSplit());
        l.DefineFunction(env, "timer_reset", (Caller c) => Timer.Reset());
        l.DefineFunction(env, "timer_set_variable", (Caller c, int keyPtr, int keyLen, int valuePtr, int valueLen) =>
        {
            string key = Str(c, keyPtr, keyLen), value = Str(c, valuePtr, valueLen);
            if (_variables.GetValueOrDefault(key) == value) return;
            if (!_variables.ContainsKey(key) && _variables.Count >= 1000) throw new WasmAbiException("Too many timer variables (limit 1000).");
            _variables[key] = value;
            _changedVariables[key] = value;
        });
        l.DefineFunction(env, "timer_set_game_time", (Caller c, long secs, int nanos) =>
            Timer.SetGameTime(TimeSpan.FromSeconds(secs) + TimeSpan.FromTicks(nanos / 100)));
        l.DefineFunction(env, "timer_pause_game_time", (Caller c) => Timer.PauseGameTime());
        l.DefineFunction(env, "timer_resume_game_time", (Caller c) => Timer.ResumeGameTime());

        // runtime.rs
        l.DefineFunction(env, "runtime_set_tick_rate", (Caller c, double rate) =>
        {
            if (!(rate > 0)) throw new WasmAbiException("The tick rate needs to be larger than 0.");
            if (1 / rate >= ulong.MaxValue) throw new WasmAbiException("The tick rate is too small.");
            if (rate != TickRate) _events.Add($"New tick rate: {rate:0.###}");
            TickRate = rate;
        });
        l.DefineFunction(env, "runtime_print_message", (Caller c, int ptr, int len) => Message(Str(c, ptr, len)));
        l.DefineFunction(env, "runtime_get_os", (Caller c, int ptr, int lenPtr) =>
            WriteBuffer(c, ptr, lenPtr, OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux"));
        l.DefineFunction(env, "runtime_get_arch", (Caller c, int ptr, int lenPtr) =>
            WriteBuffer(c, ptr, lenPtr, System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
            {
                System.Runtime.InteropServices.Architecture.X64 => "x86_64",
                System.Runtime.InteropServices.Architecture.X86 => "x86",
                System.Runtime.InteropServices.Architecture.Arm64 => "aarch64",
                System.Runtime.InteropServices.Architecture.Arm => "arm",
                var other => other.ToString().ToLowerInvariant(),
            }));

        // process.rs
        l.DefineFunction(env, "process_attach", (Caller c, int ptr, int len) =>
        {
            string name = Str(c, ptr, len);
            return Attached(WasmProcess.AttachByName(name, ProcessList()));
        });
        l.DefineFunction(env, "process_attach_by_pid", (Caller c, long pid) =>
            Attached(pid is > 0 and <= int.MaxValue ? WasmProcess.Open((int)pid) : null));
        l.DefineFunction(env, "process_detach", (Caller c, long process) =>
        {
            var p = _processes.Remove(process);
            _events.Add($"Detached from {p.Name} (pid {p.Pid}).");
        });
        l.DefineFunction(env, "process_list_by_name", (Caller c, int namePtr, int nameLen, int listPtr, int listLenPtr) =>
        {
            uint capacity = ReadU32(c, listLenPtr);
            if ((ulong)capacity * 8 > uint.MaxValue) throw new WasmAbiException("The list length overflows the size of the address space.");
            string name = Str(c, namePtr, nameLen);
            var list = Slice(c, listPtr, (int)(capacity * 8));
            uint count = 0;
            foreach (var e in ProcessList().Where(e => WasmProcess.Matches(e, name)))
            {
                if (count < capacity) BitConverter.TryWriteBytes(list[(int)(count * 8)..], (ulong)e.Pid);
                count++;
            }
            WriteU32(c, listLenPtr, count);
            return 1;
        });
        l.DefineFunction(env, "process_is_open", (Caller c, long process) => B(_processes.Get(process).IsOpen()));
        l.DefineFunction(env, "process_read", (Caller c, long process, long address, int bufPtr, int bufLen) =>
        {
            var p = _processes.Get(process);
            return B(p.Read((ulong)address, Slice(c, bufPtr, bufLen)));
        });
        l.DefineFunction(env, "process_get_module_address", (Caller c, long process, int ptr, int len) =>
        {
            string module = Str(c, ptr, len);
            return (long)(_processes.Get(process).ModuleAddress(module) ?? 0);
        });
        l.DefineFunction(env, "process_get_module_size", (Caller c, long process, int ptr, int len) =>
        {
            string module = Str(c, ptr, len);
            return (long)(_processes.Get(process).ModuleSize(module) ?? 0);
        });
        l.DefineFunction(env, "process_get_module_path", (Caller c, long process, int namePtr, int nameLen, int bufPtr, int lenPtr) =>
        {
            string module = Str(c, namePtr, nameLen);
            return WriteBuffer(c, bufPtr, lenPtr, _processes.Get(process).ModulePath(module));
        });
        l.DefineFunction(env, "process_get_path", (Caller c, long process, int bufPtr, int lenPtr) =>
            WriteBuffer(c, bufPtr, lenPtr, WasiPath.FromNative(_processes.Get(process).Path)));
        l.DefineFunction(env, "process_get_memory_range_count", (Caller c, long process) => (long)(_processes.Get(process).RangeCount() ?? 0));
        l.DefineFunction(env, "process_get_memory_range_address", (Caller c, long process, long index) =>
            (long)(_processes.Get(process).Range((ulong)index)?.Start ?? 0));
        l.DefineFunction(env, "process_get_memory_range_size", (Caller c, long process, long index) =>
            (long)(_processes.Get(process).Range((ulong)index)?.Size ?? 0));
        l.DefineFunction(env, "process_get_memory_range_flags", (Caller c, long process, long index) =>
            _processes.Get(process).Range((ulong)index) is { } r ? (long)WasmProcess.Flags(r) : 0L);

        // user_settings.rs
        l.DefineFunction(env, "user_settings_add_bool", (Caller c, int keyPtr, int keyLen, int descPtr, int descLen, int defaultValue) =>
        {
            string key = Str(c, keyPtr, keyLen), desc = Str(c, descPtr, descLen);
            AddWidget(new WasmWidget(key, desc, WasmWidgetKind.Bool) { DefaultBool = defaultValue != 0 });
            return B(Settings.Get(key) is WasmSettingValue.Bool b ? b.Value : defaultValue != 0);
        });
        l.DefineFunction(env, "user_settings_add_title", (Caller c, int keyPtr, int keyLen, int descPtr, int descLen, int level) =>
            AddWidget(new WasmWidget(Str(c, keyPtr, keyLen), Str(c, descPtr, descLen), WasmWidgetKind.Title) { HeadingLevel = (uint)level }));
        l.DefineFunction(env, "user_settings_add_choice", (Caller c, int keyPtr, int keyLen, int descPtr, int descLen, int defPtr, int defLen) =>
            AddWidget(new WasmWidget(Str(c, keyPtr, keyLen), Str(c, descPtr, descLen), WasmWidgetKind.Choice) { DefaultString = Str(c, defPtr, defLen) }));
        l.DefineFunction(env, "user_settings_add_choice_option", (Caller c, int keyPtr, int keyLen, int optPtr, int optLen, int descPtr, int descLen) =>
        {
            string key = Str(c, keyPtr, keyLen), option = Str(c, optPtr, optLen), desc = Str(c, descPtr, descLen);
            var widget = Widget(key);
            if (widget.Kind != WasmWidgetKind.Choice) throw new WasmAbiException("The setting is not a choice.");
            if (widget.Options.Count >= 10_000) throw new WasmAbiException("Too many choice options.");
            widget.Options.Add(new WasmChoiceOption(option, desc));
            // Chosen: the stored value if there is one, else the default option.
            return B(Settings.Get(key) is WasmSettingValue.String s ? s.Value == option : widget.DefaultString == option);
        });
        l.DefineFunction(env, "user_settings_add_file_select", (Caller c, int keyPtr, int keyLen, int descPtr, int descLen) =>
            AddWidget(new WasmWidget(Str(c, keyPtr, keyLen), Str(c, descPtr, descLen), WasmWidgetKind.FileSelect)));
        l.DefineFunction(env, "user_settings_add_file_select_name_filter", (Caller c, int keyPtr, int keyLen, int descPtr, int descLen, int patPtr, int patLen) =>
        {
            string key = Str(c, keyPtr, keyLen);
            string? desc = descPtr != 0 ? Str(c, descPtr, descLen) : null;
            string pattern = Str(c, patPtr, patLen);
            var widget = Widget(key);
            if (widget.Kind != WasmWidgetKind.FileSelect) throw new WasmAbiException("The setting is not a file select.");
            widget.Filters.Add(new WasmFileFilter(desc, pattern, null));
        });
        l.DefineFunction(env, "user_settings_add_file_select_mime_filter", (Caller c, int keyPtr, int keyLen, int mimePtr, int mimeLen) =>
        {
            string key = Str(c, keyPtr, keyLen), mime = Str(c, mimePtr, mimeLen);
            var widget = Widget(key);
            if (widget.Kind != WasmWidgetKind.FileSelect) throw new WasmAbiException("The setting is not a file select.");
            widget.Filters.Add(new WasmFileFilter(null, null, mime));
        });
        l.DefineFunction(env, "user_settings_add_text_input", (Caller c, int keyPtr, int keyLen, int descPtr, int descLen, int defPtr, int defLen) =>
            AddWidget(new WasmWidget(Str(c, keyPtr, keyLen), Str(c, descPtr, descLen), WasmWidgetKind.TextInput) { DefaultString = Str(c, defPtr, defLen) }));
        l.DefineFunction(env, "user_settings_set_tooltip", (Caller c, int keyPtr, int keyLen, int tipPtr, int tipLen) =>
        {
            string key = Str(c, keyPtr, keyLen), tooltip = Str(c, tipPtr, tipLen);
            Widget(key).Tooltip = tooltip;
        });

        // settings_map.rs
        l.DefineFunction(env, "settings_map_new", (Caller c) => _maps.Insert(new MapBox(new WasmSettingsMap())));
        l.DefineFunction(env, "settings_map_free", (Caller c, long map) => { _maps.Remove(map); });
        l.DefineFunction(env, "settings_map_load", (Caller c) => _maps.Insert(new MapBox(Settings.Copy())));
        l.DefineFunction(env, "settings_map_store", (Caller c, long map) => { Settings = _maps.Get(map).Map.Copy(); });
        l.DefineFunction(env, "settings_map_store_if_unchanged", (Caller c, long oldMap, long newMap) =>
        {
            var old = _maps.Get(oldMap, "old settings map").Map;
            var updated = _maps.Get(newMap, "new settings map").Map;
            if (!Settings.IsUnchanged(old)) return 0;
            Settings = updated.Copy();
            return 1;
        });
        l.DefineFunction(env, "settings_map_copy", (Caller c, long map) => _maps.Insert(new MapBox(_maps.Get(map).Map.Copy())));
        l.DefineFunction(env, "settings_map_insert", (Caller c, long map, int keyPtr, int keyLen, long value) =>
        {
            var box = _maps.Get(map);
            var v = _values.Get(value);
            box.Map.Insert(Str(c, keyPtr, keyLen), v);
        });
        l.DefineFunction(env, "settings_map_get", (Caller c, long map, int keyPtr, int keyLen) =>
        {
            var box = _maps.Get(map);
            return box.Map.Get(Str(c, keyPtr, keyLen)) is { } v ? _values.Insert(v) : 0L;
        });
        l.DefineFunction(env, "settings_map_len", (Caller c, long map) => (long)_maps.Get(map).Map.Count);
        l.DefineFunction(env, "settings_map_get_key_by_index", (Caller c, long map, long index, int bufPtr, int lenPtr) =>
            WriteBuffer(c, bufPtr, lenPtr, _maps.Get(map).Map.GetByIndex((ulong)index)?.Key));
        l.DefineFunction(env, "settings_map_get_value_by_index", (Caller c, long map, long index) =>
            _maps.Get(map).Map.GetByIndex((ulong)index) is { } e ? _values.Insert(e.Value) : 0L);

        // settings_list.rs
        l.DefineFunction(env, "settings_list_new", (Caller c) => _lists.Insert(new ListBox(new WasmSettingsList())));
        l.DefineFunction(env, "settings_list_free", (Caller c, long list) => { _lists.Remove(list); });
        l.DefineFunction(env, "settings_list_copy", (Caller c, long list) => _lists.Insert(new ListBox(_lists.Get(list).List.Copy())));
        l.DefineFunction(env, "settings_list_len", (Caller c, long list) => (long)_lists.Get(list).List.Items.Count);
        l.DefineFunction(env, "settings_list_get", (Caller c, long list, long index) =>
        {
            var items = _lists.Get(list).List.Items;
            return (ulong)index < (ulong)items.Count ? _values.Insert(items[(int)index]) : 0L;
        });
        l.DefineFunction(env, "settings_list_push", (Caller c, long list, long value) =>
        {
            var box = _lists.Get(list);
            box.List.Push(_values.Get(value));
        });
        l.DefineFunction(env, "settings_list_insert", (Caller c, long list, long index, long value) =>
        {
            var box = _lists.Get(list);
            return B(box.List.Insert((ulong)index, _values.Get(value)));
        });

        // setting_value.rs
        l.DefineFunction(env, "setting_value_new_map", (Caller c, long map) =>
            _values.Insert(new WasmSettingValue.Map(_maps.Get(map).Map.Copy())));
        l.DefineFunction(env, "setting_value_new_list", (Caller c, long list) =>
            _values.Insert(new WasmSettingValue.List(_lists.Get(list).List.Copy())));
        l.DefineFunction(env, "setting_value_new_bool", (Caller c, int value) => _values.Insert(new WasmSettingValue.Bool(value != 0)));
        l.DefineFunction(env, "setting_value_new_i64", (Caller c, long value) => _values.Insert(new WasmSettingValue.I64(value)));
        l.DefineFunction(env, "setting_value_new_f64", (Caller c, double value) => _values.Insert(new WasmSettingValue.F64(value)));
        l.DefineFunction(env, "setting_value_new_string", (Caller c, int ptr, int len) => _values.Insert(new WasmSettingValue.String(Str(c, ptr, len))));
        l.DefineFunction(env, "setting_value_free", (Caller c, long value) => { _values.Remove(value); });
        l.DefineFunction(env, "setting_value_copy", (Caller c, long value) => _values.Insert(_values.Get(value)));
        l.DefineFunction(env, "setting_value_get_type", (Caller c, long value) => _values.Get(value).TypeCode);
        l.DefineFunction(env, "setting_value_get_map", (Caller c, long value, int outPtr) =>
        {
            var v = _values.Get(value);
            _ = Slice(c, outPtr, 8);
            if (v is not WasmSettingValue.Map m) return 0;
            BitConverter.TryWriteBytes(Slice(c, outPtr, 8), _maps.Insert(new MapBox(m.Value.Copy())));
            return 1;
        });
        l.DefineFunction(env, "setting_value_get_list", (Caller c, long value, int outPtr) =>
        {
            var v = _values.Get(value);
            _ = Slice(c, outPtr, 8);
            if (v is not WasmSettingValue.List list) return 0;
            BitConverter.TryWriteBytes(Slice(c, outPtr, 8), _lists.Insert(new ListBox(list.Value.Copy())));
            return 1;
        });
        l.DefineFunction(env, "setting_value_get_bool", (Caller c, long value, int outPtr) =>
        {
            var v = _values.Get(value);
            var slot = Slice(c, outPtr, 1);
            if (v is not WasmSettingValue.Bool b) return 0;
            slot[0] = (byte)B(b.Value);
            return 1;
        });
        l.DefineFunction(env, "setting_value_get_i64", (Caller c, long value, int outPtr) =>
        {
            var v = _values.Get(value);
            var slot = Slice(c, outPtr, 8);
            if (v is not WasmSettingValue.I64 i) return 0;
            BitConverter.TryWriteBytes(slot, i.Value);
            return 1;
        });
        l.DefineFunction(env, "setting_value_get_f64", (Caller c, long value, int outPtr) =>
        {
            var v = _values.Get(value);
            var slot = Slice(c, outPtr, 8);
            if (v is not WasmSettingValue.F64 f) return 0;
            BitConverter.TryWriteBytes(slot, f.Value);
            return 1;
        });
        l.DefineFunction(env, "setting_value_get_string", (Caller c, long value, int bufPtr, int lenPtr) =>
            WriteBuffer(c, bufPtr, lenPtr, _values.Get(value) is WasmSettingValue.String s ? s.Value : null));
    }

    private long Attached(WasmProcess? process)
    {
        if (process is null) return 0;
        long handle = _processes.Insert(process);
        _events.Add($"Attached to {process.Name} (pid {process.Pid}).");
        return handle;
    }

    private void AddWidget(WasmWidget widget)
    {
        if (Widgets.Count >= 10_000) throw new WasmAbiException("Too many settings (limit 10000).");
        Widgets.Add(widget);
    }

    private WasmWidget Widget(string key) =>
        Widgets.LastOrDefault(w => w.Key == key) ?? throw new WasmAbiException("There is no setting with the provided key.");
}
