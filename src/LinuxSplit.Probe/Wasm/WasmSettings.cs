using System.Text.Json.Nodes;

namespace LinuxSplit.Wasm;

/// <summary>
/// A setting value of the auto-splitting runtime (livesplit-auto-splitting <c>settings::Value</c>): a map, list,
/// bool, 64-bit integer, 64-bit float or string. Values are immutable; maps and lists are copied on change.
/// </summary>
public abstract record WasmSettingValue
{
    public sealed record Map(WasmSettingsMap Value) : WasmSettingValue;
    public sealed record List(WasmSettingsList Value) : WasmSettingValue;
    public sealed record Bool(bool Value) : WasmSettingValue;
    public sealed record I64(long Value) : WasmSettingValue;
    public sealed record F64(double Value) : WasmSettingValue;
    public sealed record String(string Value) : WasmSettingValue;

    /// <summary>The ABI type code (SettingValueType): map 1, list 2, bool 3, i64 4, f64 5, string 6.</summary>
    public int TypeCode => this switch { Map => 1, List => 2, Bool => 3, I64 => 4, F64 => 5, _ => 6 };

    /// <summary>JSON form used for the host protocol and persistence: bool, number, string, object or array.</summary>
    public JsonNode ToJson() => this switch
    {
        Map m => m.Value.ToJson(),
        List l => new JsonArray([.. l.Value.Items.Select(i => i.ToJson())]),
        Bool b => JsonValue.Create(b.Value),
        I64 i => JsonValue.Create(i.Value),
        F64 f => JsonValue.Create(f.Value),
        String s => JsonValue.Create(s.Value),
        _ => throw new InvalidOperationException(),
    };

    /// <summary>JSON → value: integers become I64, other numbers F64, objects maps, arrays lists. Null for null.</summary>
    public static WasmSettingValue? FromJson(JsonNode? node, int depth = 0)
    {
        if (depth > 32) throw new FormatException("settings are nested too deeply");
        switch (node)
        {
            case JsonObject o: return new Map(WasmSettingsMap.FromJson(o, depth + 1));
            case JsonArray a: return new List(new WasmSettingsList([.. a.Select(n => FromJson(n, depth + 1)!).Where(v => v is not null)]));
            case JsonValue v:
                switch (v.GetValueKind())
                {
                    case System.Text.Json.JsonValueKind.True: return new Bool(true);
                    case System.Text.Json.JsonValueKind.False: return new Bool(false);
                    case System.Text.Json.JsonValueKind.String: return new String(v.GetValue<string>());
                    case System.Text.Json.JsonValueKind.Number:
                        // Works for parsed JSON and for values created in code (JsonValue<int> etc.).
                        string text = v.ToJsonString();
                        return long.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out long l)
                            ? new I64(l) : new F64(double.Parse(text, System.Globalization.CultureInfo.InvariantCulture));
                    default: return null;
                }
            default: return null;
        }
    }
}

/// <summary>
/// An ordered settings map with reference identity: <see cref="IsUnchanged"/> is true only for copies of the same
/// version, which is what <c>settings_map_store_if_unchanged</c> compares (Arc::ptr_eq upstream).
/// </summary>
public sealed class WasmSettingsMap
{
    private sealed class Data(List<string> keys, Dictionary<string, WasmSettingValue> values)
    {
        public readonly List<string> Keys = keys;
        public readonly Dictionary<string, WasmSettingValue> Values = values;
    }

    private Data _data;

    public WasmSettingsMap() => _data = new Data([], new(StringComparer.Ordinal));
    private WasmSettingsMap(Data data) => _data = data;

    /// <summary>A copy sharing this version (unchanged until either is modified).</summary>
    public WasmSettingsMap Copy() => new(_data);

    public int Count => _data.Keys.Count;
    public bool IsUnchanged(WasmSettingsMap other) => ReferenceEquals(_data, other._data);
    public WasmSettingValue? Get(string key) => _data.Values.GetValueOrDefault(key);
    public (string Key, WasmSettingValue Value)? GetByIndex(ulong index) =>
        index < (ulong)_data.Keys.Count ? (_data.Keys[(int)index], _data.Values[_data.Keys[(int)index]]) : null;
    public IEnumerable<(string Key, WasmSettingValue Value)> Entries => _data.Keys.Select(k => (k, _data.Values[k]));

    /// <summary>Inserts or replaces (an existing key keeps its position, as IndexMap::insert does).</summary>
    public void Insert(string key, WasmSettingValue value)
    {
        var keys = new List<string>(_data.Keys);
        var values = new Dictionary<string, WasmSettingValue>(_data.Values, StringComparer.Ordinal);
        if (!values.ContainsKey(key)) keys.Add(key);
        values[key] = value;
        _data = new Data(keys, values);
    }

    public JsonObject ToJson()
    {
        var o = new JsonObject();
        foreach (var (k, v) in Entries) o[k] = v.ToJson();
        return o;
    }

    public static WasmSettingsMap FromJson(JsonObject? o, int depth = 0)
    {
        var map = new WasmSettingsMap();
        foreach (var (k, v) in o ?? [])
            if (WasmSettingValue.FromJson(v, depth) is { } value) map.Insert(k, value);
        return map;
    }
}

/// <summary>An immutable settings list (copies on change).</summary>
public sealed class WasmSettingsList(IReadOnlyList<WasmSettingValue> items)
{
    public WasmSettingsList() : this([]) { }
    public IReadOnlyList<WasmSettingValue> Items { get; private set; } = items;
    public WasmSettingsList Copy() => new(Items);
    public void Push(WasmSettingValue value) => Items = [.. Items, value];

    /// <summary>Inserts at <paramref name="index"/> (≤ length); false if out of range.</summary>
    public bool Insert(ulong index, WasmSettingValue value)
    {
        if (index > (ulong)Items.Count) return false;
        var list = Items.ToList();
        list.Insert((int)index, value);
        Items = list;
        return true;
    }
}

public enum WasmWidgetKind { Title, Bool, Choice, FileSelect, TextInput }

public sealed record WasmChoiceOption(string Key, string Description);

/// <summary>A file filter: a name pattern (with optional description) or a MIME type.</summary>
public sealed record WasmFileFilter(string? Description, string? Pattern, string? MimeType);

/// <summary>A user setting declared by the module (livesplit-auto-splitting <c>settings::Widget</c>).</summary>
public sealed class WasmWidget(string key, string description, WasmWidgetKind kind)
{
    public string Key { get; } = key;
    public string Description { get; } = description;
    public WasmWidgetKind Kind { get; } = kind;
    public string? Tooltip { get; set; }
    public uint HeadingLevel { get; init; }
    public bool DefaultBool { get; init; }
    public string DefaultString { get; init; } = "";
    public List<WasmChoiceOption> Options { get; } = [];
    public List<WasmFileFilter> Filters { get; } = [];

    /// <summary>JSON for the Autosplitter window, with the value currently in <paramref name="map"/>.</summary>
    public JsonObject ToJson(WasmSettingsMap map)
    {
        var o = new JsonObject
        {
            ["key"] = Key, ["description"] = Description, ["tooltip"] = Tooltip,
            ["kind"] = Kind switch
            {
                WasmWidgetKind.Title => "title", WasmWidgetKind.Bool => "bool", WasmWidgetKind.Choice => "choice",
                WasmWidgetKind.FileSelect => "file", _ => "text",
            },
        };
        var current = map.Get(Key);
        switch (Kind)
        {
            case WasmWidgetKind.Title:
                o["headingLevel"] = HeadingLevel;
                break;
            case WasmWidgetKind.Bool:
                o["default"] = DefaultBool;
                o["value"] = current is WasmSettingValue.Bool b ? b.Value : DefaultBool;
                break;
            case WasmWidgetKind.Choice:
                o["default"] = DefaultString;
                o["value"] = current is WasmSettingValue.String s && Options.Any(x => x.Key == s.Value) ? s.Value : DefaultString;
                o["options"] = new JsonArray([.. Options.Select(x => (JsonNode)new JsonObject { ["key"] = x.Key, ["description"] = x.Description })]);
                break;
            case WasmWidgetKind.TextInput:
                o["default"] = DefaultString;
                o["value"] = current is WasmSettingValue.String t ? t.Value : DefaultString;
                break;
            case WasmWidgetKind.FileSelect:
                o["value"] = current is WasmSettingValue.String f ? f.Value : "";
                o["filters"] = new JsonArray([.. Filters.Select(x => (JsonNode)new JsonObject
                    { ["description"] = x.Description, ["pattern"] = x.Pattern, ["mime"] = x.MimeType })]);
                break;
        }
        return o;
    }
}

/// <summary>Paths as the WASI filesystem sees them: a native absolute path /x/y is /mnt/x/y (wasi_path::from_native).</summary>
public static class WasiPath
{
    public const string Mount = "/mnt";

    public static string? FromNative(string? native)
    {
        if (string.IsNullOrEmpty(native) || !native.StartsWith('/')) return null;
        var parts = native.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return Mount + "/" + string.Join('/', parts);
    }

    public static string? ToNative(string? wasi)
    {
        if (wasi is null || !(wasi == Mount || wasi.StartsWith(Mount + "/", StringComparison.Ordinal))) return null;
        string rest = wasi[Mount.Length..];
        return rest.Length == 0 ? "/" : rest;
    }
}
