using System.Text.Json;
using System.Text.RegularExpressions;

namespace LinuxSplit.Configuration;

/// <summary>
/// Privacy for diagnostic reports (Help → Diagnostics…): before a report is shown for copying, tokens and other secrets
/// from the settings are replaced, the home folder becomes "~", other absolute paths keep only their last part, and
/// network addresses other than this computer's loopback are replaced unless the user asks to include them.
/// </summary>
public static partial class DiagnosticText
{
    /// <summary>Every string value in the settings whose name says it is a secret (token, secret, password, key).</summary>
    public static IReadOnlyList<string> SecretsOf(AppSettings settings)
    {
        var found = new List<string>();
        void Walk(JsonElement e, string? name)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var p in e.EnumerateObject()) Walk(p.Value, p.Name);
                    break;
                case JsonValueKind.Array:
                    foreach (var x in e.EnumerateArray()) Walk(x, name);
                    break;
                case JsonValueKind.String when name is not null && SecretName().IsMatch(name) && e.GetString() is { Length: >= 4 } value:
                    found.Add(value);
                    break;
            }
        }
        using var doc = JsonDocument.Parse(settings.ToJson());
        Walk(doc.RootElement, null);
        return found;
    }

    public static string Redact(string text, IEnumerable<string> secrets, string? home, bool includeAddresses)
    {
        foreach (var s in secrets.Where(s => s.Length >= 4).OrderByDescending(s => s.Length)) text = text.Replace(s, "<token>", StringComparison.Ordinal);
        if (!string.IsNullOrEmpty(home) && home.Length > 1) text = text.Replace(home.TrimEnd('/'), "~", StringComparison.Ordinal);
        // Absolute paths outside the home folder: only the last part (a file or folder name) is kept.
        text = AbsolutePath().Replace(text, m => "<path>/" + m.Groups["last"].Value);
        if (!includeAddresses)
        {
            text = Ipv4().Replace(text, m => m.Value is "127.0.0.1" or "0.0.0.0" ? m.Value : "<address>");
            text = Ipv6().Replace(text, m => m.Value == "::1" ? m.Value : "<address>");
        }
        // Tokens in URLs that were not in the settings (e.g. a display opened elsewhere): /d/<token>/.
        text = UrlToken().Replace(text, "/d/<token>/");
        return text;
    }

    [GeneratedRegex("token|secret|password|passphrase|apikey|api_key", RegexOptions.IgnoreCase)]
    private static partial Regex SecretName();

    [GeneratedRegex(@"(?<![\w~.<>])/(?:[^\s/:'""<>|]+/)+(?<last>[^\s/:'""<>|]*)")]
    private static partial Regex AbsolutePath();

    [GeneratedRegex(@"\b(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)\b")]
    private static partial Regex Ipv4();

    // Full addresses (eight groups) or compressed ones with "::" after at least one group ("fe80::1"); clock times such
    // as 12:34:56 do not match, and "::1" (loopback) is left alone.
    [GeneratedRegex(@"(?<![\w:])(?:[0-9a-fA-F]{1,4}:){7}[0-9a-fA-F]{1,4}(?![\w:])|(?<![\w:])(?:[0-9a-fA-F]{1,4}:){1,6}:(?:[0-9a-fA-F]{1,4}(?::[0-9a-fA-F]{1,4}){0,5})?(?![\w:])")]
    private static partial Regex Ipv6();

    [GeneratedRegex(@"/d/[A-Za-z0-9_\-]{8,}/")]
    private static partial Regex UrlToken();
}
