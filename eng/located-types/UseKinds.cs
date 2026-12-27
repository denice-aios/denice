// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;

namespace Denice.LocatedTypes;

/// <summary>
/// What a call does when it is not a call on the lookup (<see cref="ServiceScan"/>): native code, file, network or process
/// I/O, making a thread or timer, reading the environment, or using the console.
/// </summary>
internal static class UseKinds
{
    /// <summary>A native use as the analyzers define it (<c>Denice.Analyzers.NativeInteropUse.IsNativeMemberUse</c>): a
    /// P/Invoke, a <c>Marshal</c> or <c>NativeLibrary</c> member, the address of an <c>[UnmanagedCallersOnly]</c> method, a
    /// <c>ComWrappers</c> creation, or a member of a GPU or media type DN0104 confines; or a function-pointer call. A call
    /// on a SkiaSharp drawing type is not one.</summary>
    internal const string Native = "native";

    /// <summary>A file or directory call of System.IO.</summary>
    internal const string File = "file";

    /// <summary>A call of System.Net.</summary>
    internal const string Network = "network";

    /// <summary>A call of System.Diagnostics.Process.</summary>
    internal const string Process = "process";

    /// <summary>A new thread or timer.</summary>
    internal const string Thread = "thread";

    /// <summary>A call of System.Environment.</summary>
    internal const string Environment = "environment";

    /// <summary>A call of System.Console.</summary>
    internal const string Console = "console";

    /// <summary>Every kind, in the order they are written.</summary>
    internal static readonly ImmutableArray<string> Order = [Native, File, Network, Process, Thread, Environment, Console];

    /// <summary>The kinds that are service work: everything but the environment and the console.</summary>
    internal static readonly ImmutableHashSet<string> Work = [Native, File, Network, Process, Thread];
}
