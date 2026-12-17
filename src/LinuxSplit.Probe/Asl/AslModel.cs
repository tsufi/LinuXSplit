namespace LinuxSplit.Asl;

/// <summary>1-based line and column plus the 0-based character offset into the source text.</summary>
public readonly record struct SourceLocation(int Offset, int Line, int Column)
{
    public override string ToString() => $"{Line}:{Column}";
}

public enum AslSeverity { Warning, Error }

public sealed record AslDiagnostic(AslSeverity Severity, string Code, string Message, SourceLocation Location)
{
    public override string ToString() =>
        $"{Location.Line}:{Location.Column}: {(Severity == AslSeverity.Error ? "error" : "warning")} {Code}: {Message}";
}

/// <summary>The lifecycle actions recognised by LiveSplit's ASL grammar (case-sensitive keywords).</summary>
public enum AslActionKind
{
    Startup, Shutdown, Init, Exit, Update, Start, Split, Reset, IsLoading, GameTime, OnStart, OnSplit, OnReset,
}

public enum AslValueKind
{
    Bool, Byte, SByte, Short, UShort, Int, UInt, Long, ULong, Float, Double,
    /// <summary><c>stringN</c>: a string of at most N bytes.</summary>
    String,
    /// <summary><c>byteN</c>: a byte array of N bytes.</summary>
    ByteArray,
}

/// <summary>A state descriptor value type. <see cref="Length"/> is only used by String and ByteArray.</summary>
public sealed record AslValueType(AslValueKind Kind, int Length = 0);

/// <summary>
/// One <c>type name : "module", base, offset...;</c> entry. An empty <see cref="Module"/> means the main module.
/// </summary>
public sealed record AslStateDescriptor(
    string TypeName,
    AslValueType Type,
    string Identifier,
    string Module,
    int BaseOffset,
    IReadOnlyList<int> Offsets,
    SourceLocation Location);

/// <summary>A <c>state("process", "version") { ... }</c> block. An empty <see cref="Version"/> means no version.</summary>
public sealed record AslStateDeclaration(
    string ProcessName,
    string Version,
    IReadOnlyList<AslStateDescriptor> Descriptors,
    SourceLocation Location);

/// <summary>
/// A lifecycle action. <see cref="Body"/> is the exact original C# text between the braces; it is never rewritten.
/// <see cref="BodyLocation"/> is the first character after the opening brace and maps compiler diagnostics back to
/// the script (LiveSplit emits <c>#line</c> with this line).
/// </summary>
public sealed record AslAction(
    AslActionKind Kind,
    string Name,
    string Body,
    SourceLocation KeywordLocation,
    SourceLocation BodyLocation)
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(Body);
}

public sealed class AslScript
{
    public AslScript(IReadOnlyList<AslStateDeclaration> states, IReadOnlyDictionary<AslActionKind, AslAction> actions)
    {
        States = states;
        Actions = actions;
    }

    /// <summary>State declarations in source order.</summary>
    public IReadOnlyList<AslStateDeclaration> States { get; }

    /// <summary>Actions by kind. When a script repeats an action, the last one wins (as in LiveSplit).</summary>
    public IReadOnlyDictionary<AslActionKind, AslAction> Actions { get; }

    public AslAction? GetAction(AslActionKind kind) => Actions.GetValueOrDefault(kind);

    /// <summary>Distinct process names, compared case-insensitively as LiveSplit does.</summary>
    public IEnumerable<string> ProcessNames =>
        States.Select(s => s.ProcessName).Distinct(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<AslStateDeclaration> StatesFor(string processName) =>
        States.Where(s => string.Equals(s.ProcessName, processName, StringComparison.OrdinalIgnoreCase));
}

public sealed record AslParseResult(AslScript? Script, IReadOnlyList<AslDiagnostic> Diagnostics)
{
    public bool Success => Script is not null;
    public IEnumerable<AslDiagnostic> Errors => Diagnostics.Where(d => d.Severity == AslSeverity.Error);
    public IEnumerable<AslDiagnostic> Warnings => Diagnostics.Where(d => d.Severity == AslSeverity.Warning);
}
