// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Analyzers;

/// <summary>
/// What <see cref="NativeDefinition.Explain"/> read for one type: its kind, both answers, and every check asked with its
/// result and where it was read from.
/// </summary>
internal sealed class NativeReading
{
    /// <summary>Initializes a new instance of the <see cref="NativeReading"/> class.</summary>
    /// <param name="kind">The type's kind.</param>
    /// <param name="disposability">The answer to <see cref="NativeDefinition.IsNativeForResourceDisposability"/>.</param>
    /// <param name="boundary">The answer to <see cref="NativeDefinition.IsNativeForBoundaryCrossing"/>.</param>
    /// <param name="checks">Each check, in the order asked.</param>
    internal NativeReading(NativeKind kind, NativeAnswer disposability, NativeAnswer boundary, IReadOnlyList<NativeCheck> checks)
    {
        Kind = kind;
        Disposability = disposability;
        Boundary = boundary;
        Checks = checks;
    }

    /// <summary>Gets the type's kind.</summary>
    internal NativeKind Kind { get; }

    /// <summary>Gets the answer to <see cref="NativeDefinition.IsNativeForResourceDisposability"/>.</summary>
    internal NativeAnswer Disposability { get; }

    /// <summary>Gets the answer to <see cref="NativeDefinition.IsNativeForBoundaryCrossing"/>.</summary>
    internal NativeAnswer Boundary { get; }

    /// <summary>Gets each check, in the order asked.</summary>
    internal IReadOnlyList<NativeCheck> Checks { get; }
}
