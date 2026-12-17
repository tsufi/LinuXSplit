using System.Collections.Immutable;
using System.Diagnostics;
using System.Dynamic;
using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;
using LinuxSplit.Compat;
using LiveSplit.ASL;
using LiveSplit.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;

namespace LinuxSplit.Asl;

public sealed record AslCompileDiagnostic(bool IsError, string Code, string Message, string Action, int Line, int Column)
{
    public override string ToString() =>
        $"{Line}:{Column}: {(IsError ? "error" : "warning")} {Code} [{Action}]: {Message}";
}

public sealed record AslCompileResult(
    AslCompiledScript? Script,
    IReadOnlyList<AslCompileDiagnostic> Diagnostics,
    int RedirectedHelperLoads)
{
    public bool Success => Script is not null;
    public IEnumerable<AslCompileDiagnostic> Errors => Diagnostics.Where(d => d.IsError);
}

/// <summary>
/// Compiles ASL action bodies the way LiveSplit's ASLMethod does (Roslyn, same template, usings, Debug build,
/// unsafe allowed, <c>return;</c> → <c>return null;</c> text replacement, <c>#line</c> mapping), against .NET and the
/// LinuxSplit.Compat LiveSplit surface instead of .NET Framework 4.7.2 and LiveSplit.Core. The only template change
/// is the type of <c>game</c> (<see cref="GameProcess"/>). Each action becomes its own class in one compilation.
/// </summary>
public static class AslCompiler
{
    private static readonly string[] HelperLoadMethods = ["Load", "LoadFrom", "LoadFile", "UnsafeLoadFrom"];
    private static ImmutableArray<MetadataReference> _references;

    public static string ClassName(AslActionKind kind) => "CompiledScript_" + Name(kind);

    public static string Name(AslActionKind kind) => char.ToLowerInvariant(kind.ToString()[0]) + kind.ToString()[1..];

    /// <summary>The generated source for one action (exposed for tests and diagnostics).</summary>
    public static string GenerateSource(AslAction action, string fileName)
    {
        string code = action.Body.Replace("return;", "return null;"); // LiveSplit's hack, reproduced exactly.
        string safeName = fileName.Replace("\"", "").Replace("\\", "/");
        // Pad the first body line so columns on it map to the script too (#line only maps lines).
        string pad = new(' ', Math.Max(0, action.BodyLocation.Column - 1));
        return $$"""
            using System;
            using System.Buffers;
            using System.Collections.Generic;
            using System.Diagnostics;
            using System.Dynamic;
            using System.IO;
            using System.Linq;
            using System.Reflection;
            using System.Text;
            using System.Text.Json;
            using System.Text.Json.Nodes;
            using System.Text.RegularExpressions;
            using System.Threading;
            using System.Windows.Forms;

            using LiveSplit.ComponentUtil;
            using LiveSplit.Model;
            using LiveSplit.Options;

            public class {{ClassName(action.Kind)}}
            {
                public string version;
                public double refreshRate;

                private void print(string s) => Log.Info(s);

                public dynamic Execute(LiveSplitState timer, dynamic old, dynamic current, dynamic vars, global::LinuxSplit.Compat.GameProcess game, dynamic settings)
                {
                    var memory = game;
                    var modules = game != null ? game.ModulesWow64Safe() : null;

            #line {{action.BodyLocation.Line}} "{{safeName}}"
            """ + "\n" + pad + code + ";\n#line default\n        return null;\n    }\n}\n";
    }

    public static AslCompileResult Compile(AslScript script, string path, bool emit = true)
    {
        string fileName = Path.GetFileName(path);
        var parseOptions = CSharpParseOptions.Default;
        var actions = script.Actions.Values.Where(a => !a.IsEmpty).OrderBy(a => a.Kind).ToArray();
        var trees = actions.ToDictionary(a => a.Kind,
            a => CSharpSyntaxTree.ParseText(GenerateSource(a, fileName), parseOptions, path: Name(a.Kind) + ".g.cs", encoding: Encoding.UTF8));

        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: OptimizationLevel.Debug, allowUnsafe: true);
        var compilation = CSharpCompilation.Create($"ASLCompiledScript_{Guid.NewGuid():N}", trees.Values, References(), options);

        // Redirect helper-assembly loads (Uhara, asl-help, ...) so they are never loaded; see HelperAssemblies.
        int redirected = 0;
        foreach (var (kind, tree) in trees.ToArray())
        {
            var rewritten = RedirectHelperLoads(compilation.GetSemanticModel(tree), out int count);
            if (count == 0) continue;
            redirected += count;
            var newTree = tree.WithRootAndOptions(rewritten, tree.Options);
            compilation = compilation.ReplaceSyntaxTree(tree, newTree);
            trees[kind] = newTree;
        }

        var actionOfTree = trees.ToDictionary(kv => kv.Value, kv => kv.Key);
        using var assemblyStream = new MemoryStream();
        using var pdbStream = new MemoryStream();
        ImmutableArray<Diagnostic> diagnostics;
        bool success;
        if (emit)
        {
            var result = compilation.Emit(assemblyStream, pdbStream,
                options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            diagnostics = result.Diagnostics;
            success = result.Success;
        }
        else
        {
            diagnostics = compilation.GetDiagnostics();
            success = !diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
        }

        var mapped = diagnostics
            .Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .Select(d => Map(d, actionOfTree))
            .OrderBy(d => d.Line).ThenBy(d => d.Column)
            .ToArray();
        if (!success || !emit) return new AslCompileResult(null, mapped, redirected);

        var assembly = Assembly.Load(assemblyStream.ToArray(), pdbStream.ToArray());
        var compiled = actions.ToDictionary(a => a.Kind, a => new AslCompiledAction(a.Kind, assembly.GetType(ClassName(a.Kind))!));
        return new AslCompileResult(new AslCompiledScript(script, compiled) { ScriptPath = Path.GetFullPath(path) }, mapped, redirected);
    }

    private static AslCompileDiagnostic Map(Diagnostic d, Dictionary<SyntaxTree, AslActionKind> actionOfTree)
    {
        string action = d.Location.SourceTree is { } t && actionOfTree.TryGetValue(t, out var k) ? Name(k) : "-";
        var span = d.Location.GetMappedLineSpan();
        bool inScript = span.HasMappedPath;
        return new AslCompileDiagnostic(d.Severity == DiagnosticSeverity.Error, d.Id, d.GetMessage(), action,
            span.IsValid && inScript ? span.StartLinePosition.Line + 1 : 0,
            span.IsValid && inScript ? span.StartLinePosition.Character + 1 : 0);
    }

    private static SyntaxNode RedirectHelperLoads(SemanticModel model, out int count)
    {
        var root = model.SyntaxTree.GetRoot();
        var targets = new List<ExpressionSyntax>();
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var info = model.GetSymbolInfo(invocation);
            var candidates = info.Symbol is { } s ? [s] : info.CandidateSymbols;
            if (candidates.Length > 0 && candidates.All(c => c is IMethodSymbol m && m.IsStatic &&
                    m.ContainingType.ToDisplayString() == "System.Reflection.Assembly" && HelperLoadMethods.Contains(m.Name)))
                targets.Add(invocation.Expression);
        }
        count = targets.Count;
        return count == 0 ? root : root.ReplaceNodes(targets, (original, _) =>
        {
            string method = ((IMethodSymbol)(model.GetSymbolInfo((InvocationExpressionSyntax)original.Parent!).Symbol
                ?? model.GetSymbolInfo((InvocationExpressionSyntax)original.Parent!).CandidateSymbols[0])).Name;
            return SyntaxFactory.ParseExpression("global::LinuxSplit.Compat.HelperAssemblies." + method).WithTriviaFrom(original);
        });
    }

    /// <summary>The shared framework's managed assemblies plus LinuxSplit.Compat (no Roslyn, no LinuxSplit internals).</summary>
    private static ImmutableArray<MetadataReference> References()
    {
        if (!_references.IsDefault) return _references;
        var list = new List<MetadataReference>();
        foreach (string file in Directory.EnumerateFiles(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll").Order())
        {
            try
            {
                using var pe = new PEReader(File.OpenRead(file));
                if (pe.HasMetadata) list.Add(MetadataReference.CreateFromFile(file));
            }
            catch (BadImageFormatException) { }
        }
        list.Add(MetadataReference.CreateFromFile(typeof(GameProcess).Assembly.Location));
        return _references = [.. list];
    }
}

public sealed class AslCompiledAction(AslActionKind kind, Type type)
{
    private readonly object _instance = Activator.CreateInstance(type)!;
    private readonly FieldInfo _version = type.GetField("version")!;
    private readonly FieldInfo _refreshRate = type.GetField("refreshRate")!;
    private readonly MethodInfo _execute = type.GetMethod("Execute")!;

    public AslActionKind Kind { get; } = kind;

    /// <summary>LiveSplit's ASLMethod.Call: version and refreshRate go in and come back out.</summary>
    public object? Call(LiveSplitState timer, ExpandoObject vars, ref string version, ref double refreshRate,
        object settings, ExpandoObject? old = null, ExpandoObject? current = null, GameProcess? game = null)
    {
        _version.SetValue(_instance, version);
        _refreshRate.SetValue(_instance, refreshRate);
        object? result;
        try
        {
            result = _execute.Invoke(_instance, [timer, old, current, vars, game, settings]);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw new AslRuntimeException(Kind, ex.InnerException);
        }
        version = (string)_version.GetValue(_instance)!;
        refreshRate = (double)_refreshRate.GetValue(_instance)!;
        return result;
    }
}

public sealed class AslRuntimeException(AslActionKind action, Exception inner)
    : Exception($"Exception in {AslCompiler.Name(action)}: {inner.GetType().Name}: {inner.Message}", inner)
{
    public AslActionKind Action { get; } = action;

    /// <summary>The script line of the innermost frame in script code, from the PDB (0 if unknown).</summary>
    public int ScriptLine { get; } = new StackTrace(inner, true).GetFrames()
        .Where(f => f.GetMethod()?.DeclaringType?.Name.StartsWith("CompiledScript_", StringComparison.Ordinal) == true)
        .Select(f => f.GetFileLineNumber()).FirstOrDefault(l => l > 0);
}

/// <summary>
/// A compiled script plus the state LiveSplit's ASLScript keeps between calls: vars, settings, version and
/// refresh rate. The full update lifecycle (attach, init, update → isLoading/gameTime/reset/split/start) is Phase 1.9.
/// </summary>
public sealed class AslCompiledScript
{
    public AslCompiledScript(AslScript source, IReadOnlyDictionary<AslActionKind, AslCompiledAction> actions)
    {
        Source = source;
        Actions = actions;
        foreach (var (kind, name) in new[] { (AslActionKind.Start, "start"), (AslActionKind.Split, "split"), (AslActionKind.Reset, "reset") })
            if (actions.ContainsKey(kind)) Settings.AddBasicSetting(name);
    }

    public AslScript Source { get; }
    /// <summary>Full path of the .asl file (for resolving helper files next to it).</summary>
    public string ScriptPath { get; init; } = "";
    public IReadOnlyDictionary<AslActionKind, AslCompiledAction> Actions { get; }
    public ASLSettings Settings { get; } = new();
    public ExpandoObject Vars { get; } = new();
    public ExpandoObject Old { get; set; } = new();
    public ExpandoObject Current { get; set; } = new();

    /// <summary>The script whose action is running on this host (helpers such as Uhara attach to it).</summary>
    public static AslCompiledScript? Active { get; private set; }
    public LiveSplitState Timer { get; set; } = new();
    public GameProcess? Game { get; set; }
    public string Version { get; set; } = "";
    public double RefreshRate { get; set; } = 1000 / 15d;

    /// <summary>
    /// Runs one action with LiveSplit's arguments. startup/shutdown/exit run without a process (no old/current/game);
    /// startup gets the settings builder, every other action the reader. Empty actions return null.
    /// </summary>
    public object? Run(AslActionKind kind)
    {
        if (!Actions.TryGetValue(kind, out var action)) return null;
        bool noProcess = kind is AslActionKind.Startup or AslActionKind.Shutdown or AslActionKind.Exit;
        object settings = kind == AslActionKind.Startup ? Settings.Builder : Settings.Reader;
        string version = Version;
        double refreshRate = RefreshRate;
        var previous = Active;
        Active = this;
        object? result;
        try
        {
            result = noProcess
                ? action.Call(Timer, Vars, ref version, ref refreshRate, settings)
                : action.Call(Timer, Vars, ref version, ref refreshRate, settings, Old, Current, Game);
        }
        finally
        {
            Active = previous;
        }
        if (!noProcess) Version = version; // RunNoProcessMethod discards version changes, as in LiveSplit.
        RefreshRate = refreshRate;
        return result;
    }
}
