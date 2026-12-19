// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// The one category the build gives every binary it produces (eng/binary-categories.targets), read by
/// <see cref="BinaryCategories"/> so a rule can give each category different rights.
/// </summary>
internal enum BinaryCategory
{
    /// <summary>A binary the packaging ships: Denice Runtime and the Rust programs, with everything they pull in.</summary>
    Production,

    /// <summary>Any other built binary: the test projects, their helpers and proofs, and other tools.</summary>
    Test,

    /// <summary>A code analyzer: a project referenced as an analyzer, or a Rust dylint library.</summary>
    Analyzer,
}
