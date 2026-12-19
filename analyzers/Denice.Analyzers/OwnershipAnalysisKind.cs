// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// The values of the <c>dispose_analysis_kind</c> option (DN0109), with CA2000's names.
/// </summary>
internal enum OwnershipAnalysisKind
{
    /// <summary>All paths, including exception paths; "may be disposed" is reported.</summary>
    AllPaths,

    /// <summary>All paths, including exception paths; only "not disposed" is reported.</summary>
    AllPathsOnlyNotDisposed,

    /// <summary>Paths without exceptions only; "may be disposed" is reported. The default.</summary>
    NonExceptionPaths,

    /// <summary>Paths without exceptions only; only "not disposed" is reported.</summary>
    NonExceptionPathsOnlyNotDisposed,
}
