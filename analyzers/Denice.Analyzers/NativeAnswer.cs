// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>An answer to one of <see cref="NativeDefinition"/>'s questions.</summary>
internal enum NativeAnswer
{
    /// <summary>Not native for the question.</summary>
    No,

    /// <summary>Native for the question.</summary>
    Yes,

    /// <summary>The type alone cannot say: the plain <c>Handle</c>, or an interface or abstract class with no concrete
    /// implementer in its own assembly. What is assigned to the field decides.</summary>
    ByWhatIsAssigned,
}
