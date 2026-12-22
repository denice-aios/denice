// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>
/// A call a native callback makes through <see cref="BrowserState.Contain{TCall}(in TCall)"/>: its arguments are its own
/// fields, so no closure is made to carry them, and a span the callback borrows is passed on within the call.
/// </summary>
internal interface IContainedCall
{
    /// <summary>Makes the call.</summary>
    void Run();
}
