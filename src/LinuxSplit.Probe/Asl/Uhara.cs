using System.Globalization;
using System.Reflection;
using System.Xml;
using LinuxSplit.Compat;
using LiveSplit.ComponentUtil;

namespace LinuxSplit.Asl;

// Probe has a global ReadStringType; scripts pass LiveSplit's.
using ReadStringType = LiveSplit.ComponentUtil.ReadStringType;
using StringWatcher = LiveSplit.ComponentUtil.StringWatcher;

/// <summary>
/// Native reimplementation of the parts of the Uhara 10 helper (by Rumii; closed binary, no licence) that RE9112.asl
/// and RE9.asl use. Behaviour was derived from static inspection of the IL only; the binary is never loaded.
/// <para>When a script runs <c>Assembly.Load(File.ReadAllBytes("Components/uhara10")).CreateInstance("Main")</c>,
/// <see cref="HelperAssemblies"/> asks <see cref="Resolve"/>, which returns <see cref="UharaAssembly"/>. Its
/// <c>CreateInstance("Main")</c> builds <see cref="UharaMain"/>, which (like Uhara's constructor) sets
/// <c>vars.Uhara</c> and <c>vars.Resolver</c> on the running script.</para>
/// </summary>
public static class UharaHelper
{
    public static Assembly? Resolve(HelperAssemblyInfo info)
    {
        if (!string.Equals(info.Name, "Uhara", StringComparison.Ordinal)) return null;
        if (info.Version.Major != 10)
            throw new AslHelperNotSupportedException(
                $"Uhara {info.Version} is not supported; LinuxSplit reimplements Uhara 10 only.");
        return new UharaAssembly(info.Version);
    }
}

/// <summary>Stands in for the loaded uhara10 assembly. Only <c>CreateInstance("Main")</c> is meaningful.</summary>
public sealed class UharaAssembly(Version version) : Assembly
{
    public override string FullName => $"Uhara, Version={version}, Culture=neutral, PublicKeyToken=null (LinuxSplit native)";

    public override object? CreateInstance(string typeName, bool ignoreCase, BindingFlags bindingAttr, Binder? binder,
        object?[]? args, CultureInfo? culture, object?[]? activationAttributes)
    {
        if (!string.Equals(typeName, "Main", ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return null;
        var script = AslCompiledScript.Active
            ?? throw new InvalidOperationException("Uhara can only be created from a running ASL script.");
        return new UharaMain(script);
    }
}

/// <summary>Uhara's <c>Main</c> (<c>vars.Uhara</c>).</summary>
public sealed class UharaMain
{
    private readonly AslCompiledScript _script;
    internal readonly List<LiveSplit.ComponentUtil.MemoryWatcher> MemoryWatchers = [];
    internal readonly List<StringWatcher> StringWatchers = [];

    internal UharaMain(AslCompiledScript script)
    {
        _script = script;
        Settings = new UharaScriptSettings(script);
        var vars = (IDictionary<string, object?>)script.Vars;
        vars["Uhara"] = this;
        vars["Resolver"] = new UharaPtrResolver(this);
    }

    /// <summary>Uhara's script settings helper (<c>vars.Uhara.Settings</c>).</summary>
    public UharaScriptSettings Settings { get; }

    internal GameProcess Process => _script.Game
        ?? throw new InvalidOperationException("Uhara needs the game process, but the script is not attached to one.");

    internal IDictionary<string, object?> Current => _script.Current;
    internal IDictionary<string, object?> Old => _script.Old;


    /// <summary>The first watcher with this name (memory watchers first, then string watchers), or null.</summary>
    public object? this[string key] =>
        (object?)MemoryWatchers.FirstOrDefault(w => w.Name == key) ?? StringWatchers.FirstOrDefault(w => w.Name == key);

    /// <summary>
    /// For each watcher: <c>old[name] = Current</c>, update, <c>current[name] = Current</c>. Like Uhara there is no
    /// exception handling: a watcher that throws (e.g. a failed <c>SetZeroOrNull</c> string read, which LiveSplit's
    /// StringWatcher turns into a NullReferenceException) aborts the update.
    /// </summary>
    public void Update()
    {
        var process = Process;
        foreach (var watcher in MemoryWatchers)
        {
            Old[watcher.Name] = watcher.Current;
            UpdateWatcher(watcher, process);
            Current[watcher.Name] = watcher.Current;
        }
        foreach (var watcher in StringWatchers)
        {
            Old[watcher.Name] = watcher.Current;
            UpdateWatcher(watcher, process);
            Current[watcher.Name] = watcher.Current;
        }
    }

    /// <summary>
    /// Updates one watcher. An exception still aborts Update exactly as in Uhara; LinuxSplit only adds which watcher
    /// failed and where its pointer chain stops, so the cause is visible (LiveSplit hides it in a trace log).
    /// </summary>
    private static void UpdateWatcher(LiveSplit.ComponentUtil.MemoryWatcher watcher, GameProcess process)
    {
        try
        {
            watcher.Update(process);
        }
        catch (Exception ex) when (ex is not UharaWatcherException)
        {
            throw new UharaWatcherException(watcher, ex, watcher.DescribeSource(process));
        }
    }

    /// <summary>
    /// <c>match + rel32 + offset + 4</c> for the first match in the main module's PE sections. Errors give
    /// <see cref="IntPtr.Zero"/> like Uhara; LinuxSplit also logs why (and does not guess on an unreadable operand).
    /// </summary>
    public IntPtr ScanRel(int offset, string signature)
    {
        try
        {
            var process = Process;
            var module = process.MainModule ?? throw new InvalidOperationException("The game has no main module.");
            var result = RelativeScan.ScanRel(process.Id, (ulong)(long)module.BaseAddress, offset, SignaturePattern.Parse(signature));
            if (result.Success) return (IntPtr)(long)result.Address;
            Log($"ScanRel({offset}, \"{signature}\") failed: {result.Error}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or IOException)
        {
            Log($"ScanRel({offset}, \"{signature}\") failed: {ex.Message}");
        }
        return IntPtr.Zero;
    }

    public bool Is64Bit() => Process.Is64Bit();

    public void Log(string message) =>
        ScriptEnvironment.LogSink(string.IsNullOrEmpty(message) ? "[UHARA] Trying to print null" : "[UHARA] " + message);
}

/// <summary>
/// Uhara's <c>ScriptSettings</c>. <see cref="CreateFromXml"/> follows Uhara 10:
/// <list type="bullet">
/// <item>The path is relative to the working directory (the LiveSplit directory; the host's base dir).</item>
/// <item>Every <c>Setting</c> element in document order becomes
/// <c>ASLSettings.AddSetting(Id, State, Label, parentId)</c>, then its <c>ToolTip</c> is applied if not empty.</item>
/// <item>The parent is the enclosing element's <c>Id</c> when that element is a <c>Setting</c>. The builder's
/// <c>CurrentDefaultParent</c> is not applied. An empty <c>Label</c> stays empty.</item>
/// <item>A missing file adds nothing.</item>
/// </list>
/// Deliberate differences from Uhara (which silently stops at the first exception):
/// <list type="bullet">
/// <item>Problems are logged.</item>
/// <item>Entries with an invalid <c>State</c> default to false.</item>
/// <item>Duplicate ids and entries with unknown parents are skipped, and processing continues.</item>
/// <item><c>State</c> also accepts 1/0, yes/no and on/off. Like Boolean.Parse, true/false are case-insensitive and
/// surrounding whitespace is ignored.</item>
/// <item>DTDs (and therefore external entities) are prohibited, no resolver is used, and files over
/// <see cref="MaxXmlBytes"/> are refused.</item>
/// </list>
/// </summary>
/// <summary>A watcher threw during <c>Uhara.Update</c> (the update action stops for this tick, as with Uhara).</summary>
public sealed class UharaWatcherException(LiveSplit.ComponentUtil.MemoryWatcher watcher, Exception inner, string pointer)
    : Exception(Describe(watcher, inner, pointer), inner)
{
    public string WatcherName { get; } = watcher.Name;
    public string Pointer { get; } = pointer;

    private static string Describe(LiveSplit.ComponentUtil.MemoryWatcher w, Exception inner, string pointer)
    {
        string kind = w is StringWatcher ? "string" : w.GetType().IsGenericType ? w.GetType().GetGenericArguments()[0].Name : w.GetType().Name;
        string cause = w is StringWatcher && w.FailAction == LiveSplit.ComponentUtil.MemoryWatcher.ReadFailAction.SetZeroOrNull &&
                       inner is NullReferenceException
            ? "Its read failed, FailAction SetZeroOrNull set Current to null, and LiveSplit's StringWatcher then compares " +
              "null (Current.Equals(Old)). LiveSplit with Uhara 10 throws here too and skips the rest of the action for this tick"
            : $"{inner.GetType().Name}: {inner.Message}";
        return $"Uhara watcher \"{w.Name}\" ({kind}, FailAction {w.FailAction}) failed. {cause}. Pointer: {pointer}";
    }
}

public sealed class UharaScriptSettings
{
    public const int MaxXmlBytes = 4 << 20;
    private readonly AslCompiledScript _script;

    internal UharaScriptSettings(AslCompiledScript script) => _script = script;

    private static void Log(string message) => ScriptEnvironment.LogSink("[UHARA] Settings: " + message);

    public void CreateFromXml(string path)
    {
        if (!File.Exists(path))
        {
            // LinuxSplit extension: scripts kept outside a LiveSplit folder often have the XML next to them.
            string? beside = _script.ScriptPath.Length > 0 ? Path.Combine(Path.GetDirectoryName(_script.ScriptPath)!, Path.GetFileName(path)) : null;
            if (beside is null || !File.Exists(beside))
            {
                Log($"\"{path}\" not found in the LiveSplit directory {Directory.GetCurrentDirectory()}" +
                    (beside is null ? "" : $" or next to the script ({beside})") +
                    "; no settings were added. Set the LiveSplit directory to the folder that contains Components/.");
                return;
            }
            Log($"\"{path}\" not found in {Directory.GetCurrentDirectory()}; using {beside} (next to the script).");
            path = beside;
        }
        if (new FileInfo(path).Length > MaxXmlBytes)
        {
            Log($"\"{path}\" is larger than {MaxXmlBytes} bytes; no settings were added.");
            return;
        }

        var document = new XmlDocument { XmlResolver = null };
        var readerSettings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxXmlBytes,
        };
        try
        {
            using var reader = XmlReader.Create(path, readerSettings);
            document.Load(reader);
        }
        catch (XmlException ex)
        {
            Log($"\"{path}\" is not valid or allowed XML ({ex.Message}); no settings were added.");
            return;
        }

        var settings = _script.Settings;
        foreach (var element in document.SelectNodes("//Setting")!.OfType<XmlElement>())
        {
            string id = element.GetAttribute("Id");
            string label = element.GetAttribute("Label");
            string toolTip = element.GetAttribute("ToolTip");
            string? parent = element.ParentNode is XmlElement { Name: "Setting" } p ? p.GetAttribute("Id") : null;
            if (!TryParseState(element.GetAttribute("State"), out bool state))
                Log($"setting \"{id}\" has State=\"{element.GetAttribute("State")}\", which is not a boolean; using false.");
            try
            {
                settings.AddSetting(id, state, label, parent);
                if (!string.IsNullOrEmpty(toolTip)) settings.Settings[id].ToolTip = toolTip;
            }
            catch (ArgumentException ex)
            {
                Log($"{ex.Message}; skipped.");
            }
        }
    }

    /// <summary>Boolean.Parse semantics plus 1/0, yes/no, on/off. Unknown or missing values give false.</summary>
    public static bool TryParseState(string text, out bool value)
    {
        if (bool.TryParse(text, out value)) return true;
        switch (text.Trim().ToLowerInvariant())
        {
            case "1" or "yes" or "on": value = true; return true;
            case "0" or "no" or "off": value = false; return true;
            default: value = false; return false;
        }
    }
}

/// <summary>
/// Uhara's <c>PtrResolver</c> (<c>vars.Resolver</c>). A base that is an <c>int</c> is relative to the main module
/// (or <c>moduleName</c>); an IntPtr is absolute; anything else goes through <c>Convert.ToInt64</c>. Offsets follow
/// LiveSplit's DeepPointer: <c>Read&lt;T&gt;(p)</c> reads at p, <c>Read&lt;T&gt;(p, a, b)</c> reads at
/// <c>*(*p + a) + b</c>. Failed reads give <c>default(T)</c> / null, never an exception.
/// Only the overloads without <c>System.Reflection.Module</c> or value-tuple bases are provided.
/// </summary>
public sealed class UharaPtrResolver
{
    private readonly UharaMain _main;

    internal UharaPtrResolver(UharaMain main) => _main = main;

    public object? this[string key] => _main[key];

    internal static DeepPointer Pointer(object @base, string? moduleName, int[] offsets) => @base switch
    {
        int relative when string.IsNullOrEmpty(moduleName) => new DeepPointer(relative, offsets),
        int relative => new DeepPointer(moduleName, relative, offsets),
        IntPtr absolute => new DeepPointer(absolute, offsets),
        _ => new DeepPointer((IntPtr)Convert.ToInt64(@base, CultureInfo.InvariantCulture), offsets),
    };

    public T Read<T>(object _base, params int[] offsets) where T : struct => ReadCore<T>(_base, null, offsets);
    public T Read<T>(string moduleName, object _base, params int[] offsets) where T : struct => ReadCore<T>(_base, moduleName, offsets);

    private T ReadCore<T>(object @base, string? moduleName, int[] offsets) where T : struct
    {
        try { return Pointer(@base, moduleName, offsets).Deref<T>(_main.Process, default); }
        catch (Exception) { return default; }
    }

    public bool TryRead<T>(ref T result, object _base, params int[] offsets) where T : struct
    {
        try { return Pointer(_base, null, offsets).Deref(_main.Process, out result); }
        catch (Exception) { result = default; return false; }
    }

    /// <summary>The address at the end of the chain: the last offset is added to the pointer read before it.</summary>
    public IntPtr Deref(object _base, params int[] offsets)
    {
        try
        {
            if (offsets.Length == 0) return Pointer(_base, null, []).Deref<IntPtr>(_main.Process, default);
            IntPtr value = Pointer(_base, null, offsets[..^1]).Deref<IntPtr>(_main.Process, default);
            return value != IntPtr.Zero ? value + offsets[^1] : IntPtr.Zero;
        }
        catch (Exception) { return IntPtr.Zero; }
    }

    public string? ReadString(object _base, params int[] offsets) => ReadStringCore(_base, 128, ReadStringType.AutoDetect, null, offsets);
    public string? ReadString(int length, object _base, params int[] offsets) => ReadStringCore(_base, length, ReadStringType.AutoDetect, null, offsets);
    public string? ReadString(ReadStringType readStringType, object _base, params int[] offsets) => ReadStringCore(_base, 128, readStringType, null, offsets);
    public string? ReadString(int length, ReadStringType readStringType, object _base, params int[] offsets) => ReadStringCore(_base, length, readStringType, null, offsets);
    public string? ReadString(string moduleName, object _base, params int[] offsets) => ReadStringCore(_base, 128, ReadStringType.AutoDetect, moduleName, offsets);

    private string? ReadStringCore(object @base, int length, ReadStringType type, string? moduleName, int[] offsets)
    {
        try { return Pointer(@base, moduleName, offsets).DerefString(_main.Process, type, length, null); }
        catch (Exception) { return null; }
    }

    public byte[]? ReadBytes(object _base, int size, params int[] offsets)
    {
        try { return Pointer(_base, null, offsets).DerefBytes(_main.Process, size); }
        catch (Exception) { return null; }
    }

    /// <summary>Replaces any watcher of the same name; Current starts at <c>default(T)</c> and is published to current.</summary>
    public void Watch<T>(string name, object _base, params int[] offsets) where T : struct => WatchCore<T>(name, _base, null, offsets);
    public void Watch<T>(string name, string moduleName, object _base, params int[] offsets) where T : struct => WatchCore<T>(name, _base, moduleName, offsets);

    private void WatchCore<T>(string name, object @base, string? moduleName, int[] offsets) where T : struct
    {
        if (string.IsNullOrEmpty(name)) return;
        _main.MemoryWatchers.RemoveAll(w => w.Name == name);
        var watcher = new LiveSplit.ComponentUtil.MemoryWatcher<T>(Pointer(@base, moduleName, offsets)) { Name = name, Current = default };
        _main.MemoryWatchers.Add(watcher);
        _main.Current[name] = default(T);
    }

    public void WatchString(string name, object _base, params int[] offsets) => WatchStringCore(name, _base, 128, ReadStringType.AutoDetect, null, offsets);
    public void WatchString(string name, int length, object _base, params int[] offsets) => WatchStringCore(name, _base, length, ReadStringType.AutoDetect, null, offsets);
    public void WatchString(string name, ReadStringType readStringType, object _base, params int[] offsets) => WatchStringCore(name, _base, 128, readStringType, null, offsets);
    public void WatchString(string name, int length, ReadStringType readStringType, object _base, params int[] offsets) => WatchStringCore(name, _base, length, readStringType, null, offsets);
    public void WatchString(string name, string moduleName, object _base, params int[] offsets) => WatchStringCore(name, _base, 128, ReadStringType.AutoDetect, moduleName, offsets);

    /// <summary>Replaces any string watcher of the same name; Current starts as null and is published to current.</summary>
    private void WatchStringCore(string name, object @base, int length, ReadStringType type, string? moduleName, int[] offsets)
    {
        if (string.IsNullOrEmpty(name)) return;
        _main.StringWatchers.RemoveAll(w => w.Name == name);
        var watcher = new StringWatcher(Pointer(@base, moduleName, offsets), type, length) { Name = name, Current = null };
        _main.StringWatchers.Add(watcher);
        _main.Current[name] = null;
    }
}
