// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// The .editorconfig options DN0109 and DN0110 read, with CA2000's (and CA2213's) names and defaults. Each is looked up
/// first for the rule (<c>dotnet_code_quality.DN0109.&lt;name&gt;</c>), then for every rule
/// (<c>dotnet_code_quality.&lt;name&gt;</c>):
/// <list type="bullet">
/// <item><c>dispose_ownership_transfer_at_constructor</c> (default false): a disposable passed to any constructor is
/// owned by the new object.</item>
/// <item><c>dispose_ownership_transfer_at_method_call</c> (default false): a disposable passed to any method is owned by
/// the method.</item>
/// <item><c>dispose_analysis_kind</c> (default <c>NonExceptionPaths</c>): which paths are checked, and whether "may be
/// disposed" is reported.</item>
/// <item><c>interprocedural_analysis_kind</c> (default <c>ContextSensitive</c>; <c>None</c> where CA2213 finds the objects
/// a field is assigned), <c>max_interprocedural_method_call_chain</c>
/// and <c>max_interprocedural_lambda_or_local_function_call_chain</c> (default 3 each): how far calls are followed.</item>
/// </list>
/// </summary>
internal sealed class OwnershipOptions
{
    private const string Prefix = "dotnet_code_quality.";
    private const uint DefaultCallChain = 3;

    private OwnershipOptions(AnalyzerConfigOptions options, string ruleId, bool followCallsByDefault)
    {
        string rulePrefix = Prefix + ruleId + ".";
        InterproceduralKind defaultKind = followCallsByDefault ? InterproceduralKind.ContextSensitive : InterproceduralKind.None;
        TransferAtConstructor = ReadBool(options, rulePrefix, "dispose_ownership_transfer_at_constructor");
        TransferAtMethodCall = ReadBool(options, rulePrefix, "dispose_ownership_transfer_at_method_call");
        Kind = Read(options, rulePrefix, "dispose_analysis_kind", OwnershipAnalysisKind.NonExceptionPaths);
        Interprocedural = Read(options, rulePrefix, "interprocedural_analysis_kind", defaultKind) != InterproceduralKind.None;
        MaxMethodCallChain = ReadCount(options, rulePrefix, "max_interprocedural_method_call_chain");
        MaxLambdaCallChain = ReadCount(options, rulePrefix, "max_interprocedural_lambda_or_local_function_call_chain");
    }

    private OwnershipOptions()
    {
        Kind = OwnershipAnalysisKind.NonExceptionPaths;
        MaxMethodCallChain = DefaultCallChain;
        MaxLambdaCallChain = DefaultCallChain;
    }

    private OwnershipOptions(OwnershipOptions options, OwnershipAnalysisKind kind)
    {
        TransferAtConstructor = options.TransferAtConstructor;
        TransferAtMethodCall = options.TransferAtMethodCall;
        Kind = kind;
        Interprocedural = options.Interprocedural;
        MaxMethodCallChain = options.MaxMethodCallChain;
        MaxLambdaCallChain = options.MaxLambdaCallChain;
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

    /// <summary>
    /// Gets the options the compilation-wide ownership facts (<see cref="OwnershipFacts"/>) read each body with: calls to
    /// methods are not followed inside a body (the facts link bodies through what each one returns), and no option of the
    /// rules' own applies.
    /// </summary>
    public static OwnershipOptions BodyOnly { get; } = new();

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

    /// <summary>Reads the options that apply to a syntax tree, for a rule.</summary>
    /// <param name="options">The analyzer options.</param>
    /// <param name="tree">The tree.</param>
    /// <param name="ruleId">The rule's identifier, for options set for that rule alone.</param>
    /// <param name="followCallsByDefault">Whether calls are followed when <c>interprocedural_analysis_kind</c> is not set.</param>
    /// <returns>The options.</returns>
    public static OwnershipOptions For(AnalyzerOptions options, SyntaxTree tree, string ruleId, bool followCallsByDefault = true) =>
        new(options.AnalyzerConfigOptionsProvider.GetOptions(tree), ruleId, followCallsByDefault);

    /// <summary>Returns these options, checking paths without exceptions only.</summary>
    /// <returns>The options.</returns>
    public OwnershipOptions OnNonExceptionPaths() => new(this, OwnershipAnalysisKind.NonExceptionPaths);

    private static bool TryGet(AnalyzerConfigOptions options, string rulePrefix, string name, out string value)
    {
        if (options.TryGetValue(rulePrefix + name, out string? specific) || options.TryGetValue(Prefix + name, out specific))
        {
            value = specific ?? string.Empty;
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static bool ReadBool(AnalyzerConfigOptions options, string rulePrefix, string name) =>
        TryGet(options, rulePrefix, name, out string value) && bool.TryParse(value.Trim(), out bool parsed) && parsed;

    private static T Read<T>(AnalyzerConfigOptions options, string rulePrefix, string name, T fallback)
        where T : struct =>
        TryGet(options, rulePrefix, name, out string value) && Enum.TryParse(value.Trim(), ignoreCase: true, out T parsed) ? parsed : fallback;

    private static uint ReadCount(AnalyzerConfigOptions options, string rulePrefix, string name) =>
        TryGet(options, rulePrefix, name, out string value) && uint.TryParse(value.Trim(), out uint parsed) ? parsed : DefaultCallChain;
}
