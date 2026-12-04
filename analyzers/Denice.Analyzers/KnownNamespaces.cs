// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// The fully qualified BCL namespace names the OS-primitive boundary rules match against, named once here so the
/// same literal is not repeated across the rules.
/// </summary>
internal static class KnownNamespaces
{
    /// <summary>The <c>Denice.Abstractions.Contracts</c> sub-namespace, where the owned boundary interfaces and
    /// the <c>ISystemServices</c> container are defined.</summary>
    internal const string DeniceAbstractionsContracts = "Denice.Abstractions.Contracts";

    /// <summary>The <c>System</c> namespace.</summary>
    internal const string System = "System";

    /// <summary>The <c>System.IO</c> namespace.</summary>
    internal const string SystemIO = "System.IO";

    /// <summary>The <c>System.IO.Enumeration</c> namespace.</summary>
    internal const string SystemIOEnumeration = "System.IO.Enumeration";

    /// <summary>The <c>System.Diagnostics</c> namespace.</summary>
    internal const string SystemDiagnostics = "System.Diagnostics";

    /// <summary>The <c>System.Reflection</c> namespace.</summary>
    internal const string SystemReflection = "System.Reflection";

    /// <summary>The <c>System.Security.Cryptography</c> namespace.</summary>
    internal const string SystemSecurityCryptography = "System.Security.Cryptography";

    /// <summary>The <c>System.Runtime.InteropServices</c> namespace.</summary>
    internal const string SystemRuntimeInteropServices = "System.Runtime.InteropServices";

    /// <summary>The source-generated COM namespace, whose <c>[GeneratedComInterface]</c> marks a COM interface.</summary>
    internal const string SystemRuntimeInteropServicesMarshalling = "System.Runtime.InteropServices.Marshalling";

    /// <summary>The lookup's namespace: <c>ServiceLookup</c>, <c>Registrar</c>, <c>Resolver</c>.</summary>
    internal const string DeniceComposition = "Denice.Composition";

    /// <summary>The <c>System.Runtime.CompilerServices</c> namespace, home of <c>CallerFilePathAttribute</c> — the
    /// compile-time source-path capture the DN0039 rule bans.</summary>
    internal const string SystemRuntimeCompilerServices = "System.Runtime.CompilerServices";

    /// <summary>The generic collections namespace, whose classes are mutable collections.</summary>
    internal const string SystemCollectionsGeneric = "System.Collections.Generic";

    /// <summary>The <c>System.Collections.Concurrent</c> namespace, home of <c>BlockingCollection&lt;T&gt;</c> — whose
    /// timed <c>TryTake</c>/<c>TryAdd</c> DN0042 matches against.</summary>
    internal const string SystemCollectionsConcurrent = "System.Collections.Concurrent";

    /// <summary>The <c>System.Threading</c> namespace, home of <c>CancellationTokenSource</c>, <c>Thread</c>,
    /// <c>Timer</c>, and <c>PeriodicTimer</c> — the timeout/wait types DN0038 matches against — and of the blocking
    /// wait primitives whose timed waits DN0042 matches against.</summary>
    internal const string SystemThreading = "System.Threading";

    /// <summary>The <c>System.Threading.Tasks</c> namespace, home of <c>Task</c> — whose <c>Delay</c>/<c>WaitAsync</c>
    /// bounded waits DN0038 matches against, and whose timed <c>Wait</c>/<c>WaitAll</c>/<c>WaitAny</c> DN0042 does.</summary>
    internal const string SystemThreadingTasks = "System.Threading.Tasks";

    /// <summary>The <c>Xunit</c> namespace, home of the test framework's <c>FactAttribute</c>,
    /// <c>TheoryAttribute</c>, and <c>TraitAttribute</c> — which DN0026 and DN0042 match against.</summary>
    internal const string Xunit = "Xunit";
}
