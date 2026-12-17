using System.Globalization;
using System.Text;

namespace LinuxSplit.Asl;

/// <summary>
/// Parser for LiveSplit Auto Split Language (.asl) files.
///
/// Mirrors the grammar of LiveSplit.ScriptableAutoSplit's ASLGrammar (Irony):
/// <code>
/// root       := stateDef* method*
/// stateDef   := "state" "(" string ("," string)? ")" "{" (var? (";" var?)*) "}"
/// var        := identifier identifier ":" (string ",")? number ("," number)*
/// method     := methodType "{" code "}"
/// </code>
/// with C#-style comments allowed between tokens. Differences from the official parser, all of which only accept
/// or diagnose input the official parser would mis-handle:
/// <list type="bullet">
/// <item>Action bodies are delimited with a C#-aware scanner (strings, verbatim/interpolated/raw strings, char
/// literals, comments and preprocessor lines), whereas LiveSplit counts every brace character.</item>
/// <item>Descriptor types and offsets are validated at parse time instead of failing at runtime.</item>
/// <item>Duplicate actions and descriptors produce warnings; LiveSplit silently keeps the last one, as we do.</item>
/// </list>
/// Action bodies are returned unchanged for later compilation. Nothing is executed.
/// </summary>
public sealed class AslParser
{
    internal static readonly IReadOnlyDictionary<string, AslActionKind> ActionNames =
        new Dictionary<string, AslActionKind>(StringComparer.Ordinal)
        {
            ["startup"] = AslActionKind.Startup,
            ["shutdown"] = AslActionKind.Shutdown,
            ["init"] = AslActionKind.Init,
            ["exit"] = AslActionKind.Exit,
            ["update"] = AslActionKind.Update,
            ["start"] = AslActionKind.Start,
            ["split"] = AslActionKind.Split,
            ["reset"] = AslActionKind.Reset,
            ["isLoading"] = AslActionKind.IsLoading,
            ["gameTime"] = AslActionKind.GameTime,
            ["onStart"] = AslActionKind.OnStart,
            ["onSplit"] = AslActionKind.OnSplit,
            ["onReset"] = AslActionKind.OnReset,
        };

    private readonly string _text;
    private readonly int[] _lineStarts;
    private readonly List<AslDiagnostic> _diagnostics = [];
    private int _pos;
    private Token? _peeked;

    private AslParser(string text)
    {
        _text = text;
        var starts = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            if (c is '\r' or '\n' or '\u2028' or '\u2029' or '\u0085') starts.Add(i + 1);
        }
        _lineStarts = [.. starts];
        if (text.Length > 0 && text[0] == '\uFEFF') _pos = 1;
    }

    public static AslParseResult Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new AslParser(text).ParseScript();
    }

    public static AslParseResult ParseFile(string path) => Parse(File.ReadAllText(path));

    // ---------------------------------------------------------------- top level

    private AslParseResult ParseScript()
    {
        var states = new List<AslStateDeclaration>();
        var actions = new Dictionary<AslActionKind, AslAction>();
        AslAction? firstAction = null;

        while (true)
        {
            Token token = Peek();
            if (token.Kind == TokenKind.End) break;
            if (token.Kind == TokenKind.Invalid) { Next(); continue; }

            if (token.Kind == TokenKind.Identifier && token.Text == "state")
            {
                if (firstAction is not null)
                    Error("ASL010", "State declarations must appear before all actions " +
                        $"(first action '{firstAction.Name}' is at {firstAction.KeywordLocation}).", token.Start);
                var state = ParseState();
                if (state is not null) states.Add(state);
                continue;
            }

            if (token.Kind == TokenKind.Identifier && ActionNames.TryGetValue(token.Text, out var kind))
            {
                var action = ParseAction(kind);
                if (action is null) continue;
                firstAction ??= action;
                if (actions.TryGetValue(kind, out var previous))
                    Warning("ASL101", $"Action '{action.Name}' is defined more than once; the definition at " +
                        $"{previous.KeywordLocation} is replaced by this one (LiveSplit behaviour).", action.KeywordLocation);
                actions[kind] = action;
                continue;
            }

            Next();
            if (token.Kind == TokenKind.Identifier)
            {
                string? hint = ActionNames.Keys.Concat(["state"])
                    .FirstOrDefault(n => string.Equals(n, token.Text, StringComparison.OrdinalIgnoreCase));
                Error("ASL011", hint is not null
                    ? $"Unknown action '{token.Text}'. ASL keywords are case-sensitive; did you mean '{hint}'?"
                    : $"Unknown action '{token.Text}'. Expected 'state' or one of: {string.Join(", ", ActionNames.Keys)}.",
                    token.Start);
            }
            else
            {
                Error("ASL012", $"Unexpected {Describe(token)}; expected a state declaration or an action.", token.Start);
            }

            // Recovery: skip a following code block so later actions are still checked.
            if (Peek().Kind == TokenKind.Punct && Peek().Text == "{")
            {
                Token open = Next();
                int end = ScanCodeBlock(open.End, open.Start, token.Text);
                if (end < 0) break;
                SetPosition(end + 1);
            }
        }

        bool failed = _diagnostics.Any(d => d.Severity == AslSeverity.Error);
        var script = failed ? null : new AslScript(states, actions);
        return new AslParseResult(script, _diagnostics);
    }

    // ---------------------------------------------------------------- state declarations

    private AslStateDeclaration? ParseState()
    {
        Token keyword = Next();
        if (!ExpectPunct("(", "after 'state'")) { SyncToStateEnd(); return null; }

        Token processToken = Peek();
        if (processToken.Kind != TokenKind.String)
        {
            Error("ASL020", $"Expected a process name string after 'state(', found {Describe(processToken)}.", processToken.Start);
            SyncToStateEnd();
            return null;
        }
        Next();
        string processName = DecodeString(processToken);
        if (processName.Length == 0)
            Warning("ASL102", "Empty process name; this state can never match a process.", processToken.Start);
        else if (processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            Warning("ASL103", $"Process name '{processName}' includes '.exe'. LiveSplit matches process names " +
                "without the extension, so the original LiveSplit would not attach to this state.", processToken.Start);

        string version = "";
        if (IsPunct(Peek(), ","))
        {
            Next();
            Token versionToken = Peek();
            if (versionToken.Kind != TokenKind.String)
            {
                Error("ASL021", $"Expected a version string after ',', found {Describe(versionToken)}.", versionToken.Start);
                SyncToStateEnd();
                return null;
            }
            Next();
            version = DecodeString(versionToken);
        }

        if (!ExpectPunct(")", "to close the state header")) { SyncToStateEnd(); return null; }
        Token open = Peek();
        if (!ExpectPunct("{", "to open the state body")) { SyncToStateEnd(); return null; }

        var descriptors = new List<AslStateDescriptor>();
        var seen = new Dictionary<string, SourceLocation>(StringComparer.Ordinal);
        bool ok = true;
        while (true)
        {
            Token token = Peek();
            if (token.Kind == TokenKind.End)
            {
                Error("ASL022", $"State block opened at {Loc(open.Start)} is not closed; expected '}}'.", open.Start);
                return null;
            }
            if (IsPunct(token, "}")) { Next(); break; }
            if (IsPunct(token, ";")) { Next(); continue; }

            var descriptor = ParseDescriptor();
            if (descriptor is null)
            {
                ok = false;
                SyncInState();
                continue;
            }
            if (seen.TryGetValue(descriptor.Identifier, out var previous))
                Warning("ASL104", $"State descriptor '{descriptor.Identifier}' is declared more than once in this state " +
                    $"(first at {previous}); the last value wins at runtime.", descriptor.Location.Offset);
            seen[descriptor.Identifier] = descriptor.Location;
            descriptors.Add(descriptor);

            Token after = Peek();
            if (!IsPunct(after, ";") && !IsPunct(after, "}"))
            {
                Error("ASL023", $"Expected ';' or '}}' after state descriptor '{descriptor.Identifier}', " +
                    $"found {Describe(after)}.", after.Start);
                ok = false;
                SyncInState();
            }
        }

        return ok ? new AslStateDeclaration(processName, version, descriptors, Loc(keyword.Start)) : null;
    }

    private AslStateDescriptor? ParseDescriptor()
    {
        Token typeToken = Next();
        if (typeToken.Kind != TokenKind.Identifier)
        {
            Error("ASL030", $"Expected a state descriptor type, found {Describe(typeToken)}.", typeToken.Start);
            return null;
        }
        AslValueType? type = ParseValueType(typeToken.Text);
        if (type is null)
            Error("ASL031", $"Unsupported state descriptor type '{typeToken.Text}'. Supported: bool, byte, sbyte, short, " +
                "ushort, int, uint, long, ulong, float, double, stringN and byteN (N > 0).", typeToken.Start);

        Token nameToken = Next();
        if (nameToken.Kind != TokenKind.Identifier)
        {
            Error("ASL032", $"Expected a descriptor name after type '{typeToken.Text}', found {Describe(nameToken)}.", nameToken.Start);
            return null;
        }
        if (!ExpectPunct(":", $"after descriptor name '{nameToken.Text}'")) return null;

        string module = "";
        if (Peek().Kind == TokenKind.String)
        {
            Token moduleToken = Next();
            module = DecodeString(moduleToken);
            if (!ExpectPunct(",", "after the module name")) return null;
        }

        var numbers = new List<int>();
        while (true)
        {
            Token numberToken = Peek();
            if (numberToken.Kind != TokenKind.Number)
            {
                Error("ASL033", $"Expected an integer offset, found {Describe(numberToken)}.", numberToken.Start);
                return null;
            }
            Next();
            if (!TryParseOffset(numberToken, out int value)) return null;
            numbers.Add(value);
            if (!IsPunct(Peek(), ",")) break;
            Next();
        }

        if (type is null) return null;
        return new AslStateDescriptor(typeToken.Text, type, nameToken.Text, module, numbers[0], numbers.Skip(1).ToArray(),
            Loc(typeToken.Start));
    }

    internal static AslValueType? ParseValueType(string name) => name switch
    {
        "bool" => new(AslValueKind.Bool),
        "byte" => new(AslValueKind.Byte),
        "sbyte" => new(AslValueKind.SByte),
        "short" => new(AslValueKind.Short),
        "ushort" => new(AslValueKind.UShort),
        "int" => new(AslValueKind.Int),
        "uint" => new(AslValueKind.UInt),
        "long" => new(AslValueKind.Long),
        "ulong" => new(AslValueKind.ULong),
        "float" => new(AslValueKind.Float),
        "double" => new(AslValueKind.Double),
        _ when TrySuffixLength(name, "string", out int n) => new(AslValueKind.String, n),
        _ when TrySuffixLength(name, "byte", out int n) => new(AslValueKind.ByteArray, n),
        _ => null,
    };

    private static bool TrySuffixLength(string name, string prefix, out int length)
    {
        length = 0;
        return name.StartsWith(prefix, StringComparison.Ordinal) &&
            int.TryParse(name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out length) &&
            length > 0;
    }

    /// <summary>
    /// Reproduces how LiveSplit's Irony number terminal plus its <c>(int)</c> cast treat offsets (verified against
    /// Irony 1.5.3): decimal values must fit in Int32; hexadecimal values up to 0xFFFFFFFF are reinterpreted as
    /// two's-complement Int32 (so 0xFFFFFFA0 is -96); a sign before a hexadecimal number and type suffixes are errors.
    /// </summary>
    private bool TryParseOffset(Token token, out int value)
    {
        value = 0;
        string text = token.Text;
        bool negative = false;
        int i = 0;
        if (text[0] is '+' or '-') { negative = text[0] == '-'; i = 1; }
        ReadOnlySpan<char> digits = text.AsSpan(i);
        bool hex = digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (hex) digits = digits[2..];

        bool valid = digits.Length > 0 && (hex
            ? digits.IndexOfAnyExcept("0123456789abcdefABCDEF") < 0
            : digits.IndexOfAnyExcept("0123456789") < 0);
        if (!valid)
        {
            string reason = text.Contains('.') || (!hex && text.AsSpan(i).IndexOfAny("eE") >= 0)
                ? "offsets must be integers"
                : "only decimal and 0x-prefixed hexadecimal integers without suffixes are supported";
            Error("ASL034", $"Invalid offset '{text}': {reason}.", token.Start);
            return false;
        }

        if (!System.Numerics.BigInteger.TryParse(hex ? "0" + digits.ToString() : digits.ToString(),
                hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out var magnitude))
        {
            Error("ASL034", $"Invalid offset '{text}'.", token.Start);
            return false;
        }
        if (hex)
        {
            if (i > 0)
            {
                Error("ASL036", $"Invalid offset '{text}': LiveSplit does not accept a sign before a hexadecimal " +
                    "offset. Use a decimal value or the 32-bit two's-complement form (e.g. 0xFFFFFFF8 for -8).", token.Start);
                return false;
            }
            if (magnitude > uint.MaxValue)
            {
                Error("ASL035", $"Offset '{text}' is larger than 0xFFFFFFFF; LiveSplit's ASL parser rejects " +
                    "offsets that do not fit in 32 bits.", token.Start);
                return false;
            }
            value = unchecked((int)(uint)magnitude);
            return true;
        }
        var signed = negative ? -magnitude : magnitude;
        if (signed < int.MinValue || signed > int.MaxValue)
        {
            Error("ASL035", $"Offset '{text}' does not fit in a 32-bit signed integer; LiveSplit's ASL parser rejects " +
                "such offsets.", token.Start);
            return false;
        }
        value = (int)signed;
        return true;
    }

    private void SyncInState()
    {
        while (true)
        {
            Token token = Peek();
            if (token.Kind == TokenKind.End || IsPunct(token, "}") || IsPunct(token, ";")) return;
            Next();
        }
    }

    private void SyncToStateEnd()
    {
        while (true)
        {
            Token token = Peek();
            if (token.Kind == TokenKind.End) return;
            if (token.Kind == TokenKind.Identifier && (token.Text == "state" || ActionNames.ContainsKey(token.Text))) return;
            Next();
            if (IsPunct(token, "}")) return;
        }
    }

    // ---------------------------------------------------------------- actions

    private AslAction? ParseAction(AslActionKind kind)
    {
        Token keyword = Next();
        Token open = Peek();
        if (!IsPunct(open, "{"))
        {
            Error("ASL040", $"Expected '{{' after action '{keyword.Text}', found {Describe(open)}.", open.Start);
            return null;
        }
        Next();
        int end = ScanCodeBlock(open.End, open.Start, keyword.Text);
        if (end < 0)
        {
            SetPosition(_text.Length);
            return null;
        }
        SetPosition(end + 1);
        return new AslAction(kind, keyword.Text, _text[open.End..end], Loc(keyword.Start), Loc(open.End));
    }

    /// <summary>
    /// Finds the brace closing a C# block whose opening brace precedes <paramref name="start"/>.
    /// Returns the index of that brace, or -1 after reporting a diagnostic.
    /// </summary>
    private int ScanCodeBlock(int start, int openOffset, string owner)
    {
        int result = ScanCode(start, hole: false, out int failure);
        if (result >= 0) return result;
        if (failure == 0)
        {
            string message = $"Action '{owner}' opened at {Loc(openOffset)} is missing its closing '}}'.";
            string? hint = FindSwallowedActionHint(start);
            Error("ASL041", hint is null ? message : $"{message} {hint}", openOffset);
        }
        return -1;
    }

    private string? FindSwallowedActionHint(int start)
    {
        int line = Loc(start).Line;
        for (int i = line; i < _lineStarts.Length; i++)
        {
            int s = _lineStarts[i];
            int e = i + 1 < _lineStarts.Length ? _lineStarts[i + 1] : _text.Length;
            string content = _text[s..e].TrimEnd();
            int length = 0;
            while (length < content.Length && char.IsLetter(content[length])) length++;
            if (length == 0 || !ActionNames.ContainsKey(content[..length])) continue;
            string rest = content[length..].TrimStart();
            if (rest.Length == 0 || rest[0] == '{' || rest.StartsWith("//", StringComparison.Ordinal))
                return $"The braces may be unbalanced before action '{content[..length]}' at line {i + 1}.";
        }
        return null;
    }

    /// <summary>
    /// Scans C# code from <paramref name="p"/>. In block mode, stops at the '}' that closes depth 0. In hole mode
    /// (interpolation holes), also stops at a top-level ':' format clause and returns the index of the closing '}'.
    /// Returns -1 on failure; <paramref name="failure"/> is 1 when a diagnostic was already reported and 0 when the
    /// text simply ended.
    /// </summary>
    private int ScanCode(int p, bool hole, out int failure)
    {
        failure = 0;
        int braces = 0, parens = 0;
        bool lineStart = !hole;
        string t = _text;
        while (p < t.Length)
        {
            char c = t[p];
            if (IsNewLine(c)) { lineStart = true; p++; continue; }
            if (c is ' ' or '\t' or '\v' or '\f' || (char.IsWhiteSpace(c) && !IsNewLine(c))) { p++; continue; }

            if (c == '#' && lineStart)
            {
                // Preprocessor directive (#region, #if, ...): the rest of the line is not code.
                while (p < t.Length && !IsNewLine(t[p])) p++;
                continue;
            }
            lineStart = false;

            if (c == '/' && p + 1 < t.Length && t[p + 1] == '/')
            {
                while (p < t.Length && !IsNewLine(t[p])) p++;
                continue;
            }
            if (c == '/' && p + 1 < t.Length && t[p + 1] == '*')
            {
                int close = t.IndexOf("*/", p + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    Error("ASL050", "Unterminated block comment.", p);
                    failure = 1;
                    return -1;
                }
                p = close + 2;
                continue;
            }
            if (c is '"' or '$' or '@')
            {
                int after = TryScanString(p, out bool isString);
                if (isString)
                {
                    if (after < 0) { failure = 1; return -1; }
                    p = after;
                    continue;
                }
                p++;
                continue;
            }
            if (c == '\'')
            {
                int after = ScanCharLiteral(p);
                if (after < 0) { failure = 1; return -1; }
                p = after;
                continue;
            }

            switch (c)
            {
                case '{': braces++; break;
                case '}':
                    if (braces == 0) return p;
                    braces--;
                    break;
                case '(' or '[': parens++; break;
                case ')' or ']': if (parens > 0) parens--; break;
                case ':' when hole && braces == 0 && parens == 0:
                    // "::" is the alias qualifier (global::X). Otherwise a top-level ':' starts the format clause;
                    // C# requires conditional expressions in holes to be parenthesised, so this is unambiguous.
                    if (p + 1 < t.Length && t[p + 1] == ':') { p += 2; continue; }
                    while (p < t.Length && t[p] != '}' && t[p] != '"' && !IsNewLine(t[p])) p++;
                    if (p < t.Length && t[p] == '}') return p;
                    return -1;
            }
            p++;
        }
        return -1;
    }

    private int ScanCharLiteral(int p)
    {
        int q = p + 1;
        string t = _text;
        while (q < t.Length && t[q] != '\'' && !IsNewLine(t[q]))
            q += t[q] == '\\' && q + 1 < t.Length && !IsNewLine(t[q + 1]) ? 2 : 1;
        if (q >= t.Length || t[q] != '\'')
        {
            // Like Roslyn, end the literal at the line break and keep going so the action's brace structure matches
            // what the C# compiler sees. The compiler will reject the action; the script is not silently "fixed".
            Warning("ASL051", "Unterminated character literal; C# compilation of this action will fail.", p);
            return q;
        }
        return q + 1;
    }

    /// <summary>
    /// If a C# string literal starts at <paramref name="p"/> (regular, verbatim, interpolated, raw or any
    /// combination), returns the index after it. Returns -1 after reporting an unterminated literal.
    /// </summary>
    private int TryScanString(int p, out bool isString)
    {
        string t = _text;
        int q = p;
        int dollars = 0;
        bool verbatim = false;
        // Accepted prefixes: "", "@", "$...$", "$...$@" and "@$...$".
        while (q < t.Length && t[q] == '$') { dollars++; q++; }
        if (q < t.Length && t[q] == '@') { verbatim = true; q++; }
        if (verbatim && dollars == 0)
            while (q < t.Length && t[q] == '$') { dollars++; q++; }
        isString = q < t.Length && t[q] == '"';
        if (!isString) return p + 1;
        int quotes = 0;
        while (q + quotes < t.Length && t[q + quotes] == '"') quotes++;

        if (!verbatim && quotes >= 3) return ScanRawString(p, q, quotes, dollars);
        if (quotes == 2 && !(verbatim && q + 2 < t.Length && t[q + 2] == '"'))
            return q + 2; // empty string (also @"" and $"")

        int i = q + 1;
        while (i < t.Length)
        {
            char c = t[i];
            if (verbatim)
            {
                if (c == '"')
                {
                    if (i + 1 < t.Length && t[i + 1] == '"') { i += 2; continue; }
                    return i + 1;
                }
            }
            else
            {
                if (c == '\\' && i + 1 < t.Length && !IsNewLine(t[i + 1])) { i += 2; continue; }
                if (c == '"') return i + 1;
                if (IsNewLine(c))
                {
                    // Roslyn-style recovery (see ScanCharLiteral). Holes cannot hide this: they end the string here.
                    Warning("ASL052", "Unterminated string literal (regular string literals cannot span lines); " +
                        "C# compilation of this action will fail.", p);
                    return i;
                }
            }
            if (dollars > 0 && c == '{')
            {
                if (i + 1 < t.Length && t[i + 1] == '{') { i += 2; continue; }
                int close = ScanCode(i + 1, hole: true, out int failure);
                if (close < 0)
                {
                    if (failure == 0) Error("ASL053", "Unterminated interpolation hole in string literal.", i);
                    return -1;
                }
                i = close + 1;
                continue;
            }
            i++;
        }
        Error("ASL052", verbatim ? "Unterminated verbatim string literal." : "Unterminated string literal.", p);
        return -1;
    }

    private int ScanRawString(int p, int quoteStart, int quoteCount, int dollars)
    {
        string t = _text;
        int i = quoteStart + quoteCount;
        while (i < t.Length)
        {
            char c = t[i];
            if (c == '"')
            {
                int run = 0;
                while (i + run < t.Length && t[i + run] == '"') run++;
                if (run >= quoteCount) return i + quoteCount;
                i += run;
                continue;
            }
            if (dollars > 0 && c == '{')
            {
                int run = 0;
                while (i + run < t.Length && t[i + run] == '{') run++;
                if (run < dollars) { i += run; continue; }
                // The last `dollars` braces open the hole; any before them are literal content.
                int close = ScanCode(i + run, hole: true, out int failure);
                if (close < 0)
                {
                    if (failure == 0) Error("ASL053", "Unterminated interpolation hole in raw string literal.", i);
                    return -1;
                }
                i = close;
                int closing = 0;
                while (i < t.Length && t[i] == '}' && closing < dollars) { i++; closing++; }
                continue;
            }
            i++;
        }
        Error("ASL052", "Unterminated raw string literal.", p);
        return -1;
    }

    // ---------------------------------------------------------------- top-level lexer

    private enum TokenKind { Identifier, String, Number, Punct, Invalid, End }

    private readonly record struct Token(TokenKind Kind, string Text, int Start, int End, bool Verbatim = false);

    private Token Peek() => _peeked ??= Lex();

    private Token Next()
    {
        Token token = Peek();
        _peeked = null;
        return token;
    }

    private void SetPosition(int position)
    {
        _pos = position;
        _peeked = null;
    }

    private Token Lex()
    {
        SkipTrivia();
        string t = _text;
        int start = _pos;
        if (start >= t.Length) return new Token(TokenKind.End, "", t.Length, t.Length);
        char c = t[start];

        if (c is '(' or ')' or '{' or '}' or ',' or ';' or ':')
        {
            _pos++;
            return new Token(TokenKind.Punct, c.ToString(), start, _pos);
        }

        if (c == '"' || (c == '@' && start + 1 < t.Length && t[start + 1] == '"'))
        {
            bool verbatim = c == '@';
            int i = start + (verbatim ? 2 : 1);
            while (i < t.Length)
            {
                if (verbatim && t[i] == '"')
                {
                    if (i + 1 < t.Length && t[i + 1] == '"') { i += 2; continue; }
                    break;
                }
                if (!verbatim)
                {
                    if (t[i] == '\\') { i += 2; continue; }
                    if (t[i] == '"' || IsNewLine(t[i])) break;
                }
                i++;
            }
            if (i >= t.Length || t[i] != '"')
            {
                Error("ASL002", "Unterminated string literal.", start);
                _pos = Math.Min(i, t.Length);
                return new Token(TokenKind.Invalid, t[start.._pos], start, _pos);
            }
            _pos = i + 1;
            return new Token(TokenKind.String, t[start.._pos], start, _pos, verbatim);
        }

        if (c == '$')
        {
            _pos++;
            Error("ASL003", "Interpolated strings are not allowed outside action bodies.", start);
            return new Token(TokenKind.Invalid, "$", start, _pos);
        }

        if (IsIdentifierStart(c) || (c == '@' && start + 1 < t.Length && IsIdentifierStart(t[start + 1])))
        {
            int i = start + 1;
            while (i < t.Length && IsIdentifierPart(t[i])) i++;
            _pos = i;
            string text = t[start..i];
            return new Token(TokenKind.Identifier, text[0] == '@' ? text[1..] : text, start, i);
        }

        if (char.IsAsciiDigit(c) || ((c is '+' or '-' or '.') && start + 1 < t.Length && char.IsAsciiDigit(t[start + 1])))
        {
            int i = start + 1;
            while (i < t.Length && (char.IsAsciiLetterOrDigit(t[i]) || t[i] is '_' or '.')) i++;
            _pos = i;
            return new Token(TokenKind.Number, t[start..i], start, i);
        }

        _pos++;
        Error("ASL001", $"Unexpected character '{c}'.", start);
        return new Token(TokenKind.Invalid, c.ToString(), start, _pos);
    }

    private void SkipTrivia()
    {
        string t = _text;
        while (_pos < t.Length)
        {
            char c = t[_pos];
            if (char.IsWhiteSpace(c)) { _pos++; continue; }
            if (c == '/' && _pos + 1 < t.Length && t[_pos + 1] == '/')
            {
                while (_pos < t.Length && !IsNewLine(t[_pos])) _pos++;
                continue;
            }
            if (c == '/' && _pos + 1 < t.Length && t[_pos + 1] == '*')
            {
                int close = t.IndexOf("*/", _pos + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    Error("ASL004", "Unterminated block comment.", _pos);
                    _pos = t.Length;
                    return;
                }
                _pos = close + 2;
                continue;
            }
            return;
        }
    }

    private string DecodeString(Token token)
    {
        string raw = token.Text;
        if (token.Verbatim) return raw[2..^1].Replace("\"\"", "\"", StringComparison.Ordinal);
        var sb = new StringBuilder(raw.Length);
        for (int i = 1; i < raw.Length - 1; i++)
        {
            char c = raw[i];
            if (c != '\\') { sb.Append(c); continue; }
            char e = raw[++i];
            switch (e)
            {
                case '\'': sb.Append('\''); break;
                case '"': sb.Append('"'); break;
                case '\\': sb.Append('\\'); break;
                case '0': sb.Append('\0'); break;
                case 'a': sb.Append('\a'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'v': sb.Append('\v'); break;
                case 'u' or 'U' or 'x':
                {
                    int max = e == 'u' ? 4 : e == 'U' ? 8 : 4;
                    int j = i + 1;
                    while (j < raw.Length - 1 && j - i - 1 < max && char.IsAsciiHexDigit(raw[j])) j++;
                    int count = j - i - 1;
                    if (count == 0 || (e != 'x' && count != max) ||
                        !int.TryParse(raw.AsSpan(i + 1, count), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int cp) ||
                        cp > 0x10FFFF)
                    {
                        Error("ASL005", $"Invalid escape sequence '\\{e}' in string literal.", token.Start + i - 1);
                        break;
                    }
                    sb.Append(char.ConvertFromUtf32(cp));
                    i = j - 1;
                    break;
                }
                default:
                    Error("ASL005", $"Invalid escape sequence '\\{e}' in string literal.", token.Start + i - 1);
                    break;
            }
        }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- helpers

    private bool ExpectPunct(string punct, string context)
    {
        Token token = Peek();
        if (IsPunct(token, punct)) { Next(); return true; }
        Error("ASL006", $"Expected '{punct}' {context}, found {Describe(token)}.", token.Start);
        return false;
    }

    private static bool IsPunct(Token token, string text) => token.Kind == TokenKind.Punct && token.Text == text;

    private static string Describe(Token token) => token.Kind switch
    {
        TokenKind.End => "end of file",
        TokenKind.String => $"string {token.Text}",
        TokenKind.Number => $"number '{token.Text}'",
        TokenKind.Identifier => $"'{token.Text}'",
        _ => $"'{token.Text}'",
    };

    private static bool IsNewLine(char c) => c is '\n' or '\r' or '\u2028' or '\u2029' or '\u0085';

    private static bool IsIdentifierStart(char c) => c == '_' || char.IsLetter(c);

    private static bool IsIdentifierPart(char c) => c == '_' || char.IsLetterOrDigit(c) ||
        CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.ConnectorPunctuation or UnicodeCategory.Format;

    private SourceLocation Loc(int offset)
    {
        int index = Array.BinarySearch(_lineStarts, offset);
        if (index < 0) index = ~index - 1;
        return new SourceLocation(offset, index + 1, offset - _lineStarts[index] + 1);
    }

    private void Error(string code, string message, int offset) =>
        _diagnostics.Add(new AslDiagnostic(AslSeverity.Error, code, message, Loc(offset)));

    private void Warning(string code, string message, int offset) =>
        _diagnostics.Add(new AslDiagnostic(AslSeverity.Warning, code, message, Loc(offset)));

    private void Warning(string code, string message, SourceLocation location) =>
        _diagnostics.Add(new AslDiagnostic(AslSeverity.Warning, code, message, location));
}
