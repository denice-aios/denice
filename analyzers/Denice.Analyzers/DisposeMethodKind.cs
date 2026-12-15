// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// How a method of a disposable type disposes its instance (DN0109), as CA2000 classifies it.
/// </summary>
internal enum DisposeMethodKind
{
    /// <summary>The method does not dispose.</summary>
    None,

    /// <summary><c>void Dispose()</c>.</summary>
    Dispose,

    /// <summary><c>void Dispose(bool)</c>.</summary>
    DisposeBool,

    /// <summary><c>DisposeAsync()</c>.</summary>
    DisposeAsync,

    /// <summary><c>DisposeAsyncCore</c> or <c>DisposeCoreAsync</c>.</summary>
    DisposeCoreAsync,

    /// <summary><c>void Close()</c>.</summary>
    Close,

    /// <summary><c>Task CloseAsync()</c>.</summary>
    CloseAsync,
}
