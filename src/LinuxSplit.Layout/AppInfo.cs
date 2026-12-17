using System.Reflection;

namespace LinuxSplit.Configuration;

/// <summary>The application version (from Directory.Build.props) and build details, for --version, logs and bug reports.</summary>
public static class AppInfo
{
    private static readonly string Informational =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    /// <summary>"0.1.0-alpha.1" (without build metadata).</summary>
    public static string Version => Informational.Split('+')[0];

    /// <summary>"0.1.0" — the numeric part, for compatibility comparisons.</summary>
    public static string NumericVersion => Version.Split('-')[0];

    /// <summary>The git commit the build was made from, if the build recorded it.</summary>
    public static string? Commit => Informational.Contains('+') ? Informational[(Informational.IndexOf('+') + 1)..] : null;

    public static string Describe() =>
        $"LinuXSplit {Version}{(Commit is { Length: > 0 } c ? $" ({c[..Math.Min(12, c.Length)]})" : "")} · .NET {Environment.Version} · " +
        $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription} {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}";
}
