// LinuxSplit-side hooks for the LiveSplit compatibility surface: how scripts reach the game, the log, dialogs and
// helper assemblies. Everything here is set up by the script host before any script code runs.
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Windows.Forms;
using LiveSplit.ComponentUtil;

namespace LinuxSplit.Compat;

/// <summary>
/// Read-only access to one game process. Implemented by the host (process_vm_readv on Linux). There is
/// deliberately no write method: LinuxSplit never writes game memory.
/// </summary>
public interface IGameMemory
{
    int Id { get; }
    /// <summary>LiveSplit-style process name: the image file name without ".exe".</summary>
    string ProcessName { get; }
    bool Is64Bit { get; }
    bool HasExited { get; }
    /// <summary>Reads exactly <c>buffer.Length</c> bytes; false on any failure or short read.</summary>
    bool TryRead(long address, Span<byte> buffer);
    /// <summary>Loaded PE modules, main module first.</summary>
    IReadOnlyList<ProcessModuleWow64Safe> Modules { get; }
}

/// <summary>
/// The type of the ASL <c>game</c>/<c>memory</c> variables. It derives from <see cref="Process"/> so scripts can
/// pass it where LiveSplit passes a Process, and hides the members whose .NET-on-Linux behaviour differs from
/// Windows (process name, modules) with Wine-aware ones.
/// </summary>
public sealed class GameProcess : Process
{
    public GameProcess(IGameMemory memory) => Memory = memory ?? throw new ArgumentNullException(nameof(memory));

    public IGameMemory Memory { get; }
    public new int Id => Memory.Id;
    public new string ProcessName => Memory.ProcessName;
    public new bool HasExited => Memory.HasExited;
    public new ProcessModuleWow64Safe MainModule => Memory.Modules.Count > 0 ? Memory.Modules[0] : null;
    public new ProcessModuleWow64Safe[] Modules => Memory.Modules.ToArray();
    public new IntPtr Handle => IntPtr.Zero;
    public new void Refresh() { }
    public override string ToString() => $"GameProcess ({ProcessName}, {Id})";

    internal static GameProcess From(Process process) => process as GameProcess ?? throw new NotSupportedException(
        "LinuxSplit can only access game memory through the ASL 'game'/'memory' process.");
}

/// <summary>Host callbacks used by the compatibility types. Defaults are safe for tests and headless use.</summary>
public static class ScriptEnvironment
{
    /// <summary>Receives <c>print</c> and <c>Log.*</c> output.</summary>
    public static Action<string> LogSink { get; set; } = message => Console.Error.WriteLine(message);

    /// <summary>
    /// Answers <c>MessageBox.Show</c>. Without a UI the default logs the dialog and returns the non-destructive answer
    /// (No, Cancel or OK), so a script that asks to change timer settings leaves them unchanged.
    /// </summary>
    public static Func<string, string, MessageBoxButtons, MessageBoxIcon, DialogResult> MessageBoxHandler { get; set; }
        = DefaultMessageBox;

    public static DialogResult DefaultMessageBox(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
    {
        DialogResult answer = buttons switch
        {
            MessageBoxButtons.OK => DialogResult.OK,
            MessageBoxButtons.YesNo => DialogResult.No,
            MessageBoxButtons.AbortRetryIgnore => DialogResult.Ignore,
            _ => DialogResult.Cancel,
        };
        LogSink($"[MessageBox] {caption}: {text.Replace("\n", " ")} -> {answer} (no dialog shown)");
        return answer;
    }

    /// <summary>
    /// Compatibility fix. The host enables it by default; strict LiveSplit mode turns it off. LiveSplit's StringWatcher compares
    /// <c>Current.Equals(Old)</c>, which throws when a failed read with <c>ReadFailAction.SetZeroOrNull</c> made Current
    /// null, aborting the calling action every tick for as long as the pointer chain is null. When enabled, the
    /// comparison is null-safe, so null is reported as a value, as such scripts expect.
    /// </summary>
    public static bool NullSafeStringWatchers { get; set; }

    internal static NotSupportedException ReadOnly(string api) =>
        new($"{api} is not supported: LinuxSplit only reads game memory and never modifies the game process.");
}

/// <summary>Identity of a helper assembly, read from its metadata without loading or executing it.</summary>
public sealed record HelperAssemblyInfo(string Name, Version Version, byte[] RawAssembly, string Path);

public sealed class AslHelperNotSupportedException(string message) : NotSupportedException(message);

/// <summary>
/// Calls to <c>Assembly.Load(byte[])</c>, <c>LoadFrom</c>, <c>LoadFile</c> and <c>UnsafeLoadFrom</c> in ASL code are
/// redirected here by the compiler. LinuxSplit never loads third-party .NET Framework helpers such as Uhara or
/// asl-help: they reference LiveSplit and WinForms and may not be redistributable. A <see cref="Resolver"/> can return
/// a native reimplementation instead. This is a compatibility policy, not a security boundary.
/// </summary>
public static class HelperAssemblies
{
    public static Func<HelperAssemblyInfo, Assembly> Resolver { get; set; }

    public static Assembly Load(byte[] rawAssembly) => Resolve(rawAssembly, null);
    // Loading by name only reaches assemblies that are already part of the runtime; passed through unchanged.
    public static Assembly Load(string assemblyString) => Assembly.Load(assemblyString);
    public static Assembly Load(AssemblyName assemblyRef) => Assembly.Load(assemblyRef);
    public static Assembly Load(byte[] rawAssembly, byte[] rawSymbolStore) => Resolve(rawAssembly, null);
    public static Assembly LoadFrom(string assemblyFile) => Resolve(File.ReadAllBytes(assemblyFile), assemblyFile);
    public static Assembly LoadFile(string path) => Resolve(File.ReadAllBytes(path), path);
    public static Assembly UnsafeLoadFrom(string assemblyFile) => Resolve(File.ReadAllBytes(assemblyFile), assemblyFile);

    public static HelperAssemblyInfo Identify(byte[] rawAssembly, string path = null)
    {
        ArgumentNullException.ThrowIfNull(rawAssembly);
        try
        {
            using var pe = new PEReader(new MemoryStream(rawAssembly, writable: false));
            var metadata = pe.GetMetadataReader();
            var definition = metadata.GetAssemblyDefinition();
            return new HelperAssemblyInfo(metadata.GetString(definition.Name), definition.Version, rawAssembly, path);
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException)
        {
            throw new BadImageFormatException("The data is not a .NET assembly.", ex);
        }
    }

    private static Assembly Resolve(byte[] rawAssembly, string path)
    {
        var info = Identify(rawAssembly, path);
        return Resolver?.Invoke(info) ?? throw new AslHelperNotSupportedException(
            $"Helper assembly '{info.Name}' {info.Version}{(path is null ? "" : $" ({path})")} is not supported yet. " +
            "LinuxSplit does not load .NET Framework helper assemblies; it needs a native reimplementation.");
    }
}
