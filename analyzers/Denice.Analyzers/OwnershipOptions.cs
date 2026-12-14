// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// The .editorconfig options DN0109 reads, with CA2000's names and defaults. Each is looked up first for DN0109
/// (<c>dotnet_code_quality.DN0109.&lt;name&gt;</c>), then for every rule (<c>dotnet_code_quality.&lt;name&gt;</c>):
/// <list type="bullet">
/// <item><c>dispose_ownership_transfer_at_constructor</c> (default false): a disposable passed to any constructor is
/// owned by the new object.</item>
/// <item><c>dispose_ownership_transfer_at_method_call</c> (default false): a disposable passed to any method is owned by
/// the method.</item>
/// <item><c>dispose_analysis_kind</c> (default <c>NonExceptionPaths</c>): which paths are checked, and whether "may be
/// disposed" is reported.</item>
/// <item><c>interprocedural_analysis_kind</c> (default <c>ContextSensitive</c>), <c>max_interprocedural_method_call_chain</c>
/// and <c>max_interprocedural_lambda_or_local_function_call_chain</c> (default 3 each): how far calls are followed.</item>
/// </list>
/// </summary>
internal sealed class OwnershipOptions
{
    private const string Prefix = "dotnet_code_quality.";
    private const string RulePrefix = Prefix + DisposeOwnedObjectsAnalyzer.DiagnosticId + ".";
    private const uint DefaultCallChain = 3;

    private OwnershipOptions(AnalyzerConfigOptions options)
    {
        TransferAtConstructor = ReadBool(options, "dispose_ownership_transfer_at_constructor");
        TransferAtMethodCall = ReadBool(options, "dispose_ownership_transfer_at_method_call");
        Kind = Read(options, "dispose_analysis_kind", OwnershipAnalysisKind.NonExceptionPaths);
        Interprocedural = Read(options, "interprocedural_analysis_kind", InterproceduralKind.ContextSensitive) != InterproceduralKind.None;
        MaxMethodCallChain = ReadCount(options, "max_interprocedural_method_call_chain");
        MaxLambdaCallChain = ReadCount(options, "max_interprocedural_lambda_or_local_function_call_chain");
    }

    /// <summary>
    /// The interprocedural analysis kinds CA2000's option accepts.
    /// </summary>
    private enum InterproceduralKind
    {
        /// <summary>Calls are not followed.</summary>
        None,

        /// <summary>Calls are followed without their arguments' values; CA2000 then resets what it knows.</summary>
        ContextInsensitive,

        /// <summary>Calls are followed with their arguments' values.</summary>
        ContextSensitive,
    }

    /// <summary>Gets a value indicating whether a disposable passed to any constructor is owned by the new object.</summary>
    public bool TransferAtConstructor { get; }

    /// <summary>Gets a value indicating whether a disposable passed to any method is owned by the method.</summary>
    public bool TransferAtMethodCall { get; }

    /// <summary>Gets which paths are checked, and whether "may be disposed" is reported.</summary>
    public OwnershipAnalysisKind Kind { get; }

    /// <summary>Gets a value indicating whether calls to methods are followed.</summary>
    public bool Interprocedural { get; }

    /// <summary>Gets how many method calls deep the analysis follows.</summary>
    public uint MaxMethodCallChain { get; }

    /// <summary>Gets how many lambda or local function calls deep the analysis follows.</summary>
    public uint MaxLambdaCallChain { get; }

    /// <summary>Gets a value indicating whether exception paths are checked.</summary>
    public bool ExceptionPaths => Kind is OwnershipAnalysisKind.AllPaths or OwnershipAnalysisKind.AllPathsOnlyNotDisposed;

    /// <summary>Gets a value indicating whether "may be disposed" is reported.</summary>
    public bool MayBeDisposed => Kind is OwnershipAnalysisKind.AllPaths or OwnershipAnalysisKind.NonExceptionPaths;

    /// <summary>Reads the options that apply to a syntax tree.</summary>
    /// <param name="options">The analyzer options.</param>
    /// <param name="tree">The tree.</param>
    /// <returns>The options.</returns>
    public static OwnershipOptions For(AnalyzerOptions options, SyntaxTree tree) =>
        new(options.AnalyzerConfigOptionsProvider.GetOptions(tree));

    private static bool TryGet(AnalyzerConfigOptions options, string name, out string value)
    {
        if (options.TryGetValue(RulePrefix + name, out string? specific) || options.TryGetValue(Prefix + name, out specific))
        {
            value = specific ?? string.Empty;
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static bool ReadBool(AnalyzerConfigOptions options, string name) =>
        TryGet(options, name, out string value) && bool.TryParse(value.Trim(), out bool parsed) && parsed;

    private static T Read<T>(AnalyzerConfigOptions options, string name, T fallback)
        where T : struct =>
        TryGet(options, name, out string value) && Enum.TryParse(value.Trim(), ignoreCase: true, out T parsed) ? parsed : fallback;

    private static uint ReadCount(AnalyzerConfigOptions options, string name) =>
        TryGet(options, name, out string value) && uint.TryParse(value.Trim(), out uint parsed) ? parsed : DefaultCallChain;
}
