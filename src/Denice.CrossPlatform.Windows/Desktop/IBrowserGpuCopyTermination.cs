// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// Ends the process when a borrowed browser GPU frame cannot be completed safely (approved GPU completion policy): a
/// copy still pending past <c>browser.gpuCopyTimeoutSeconds</c>, or an unexplained completion-query failure, on a live
/// device (<see cref="BrowserGpuCopyTermination"/>).
/// </summary>
internal interface IBrowserGpuCopyTermination
{
    /// <summary>Ends the process at once with the reason.</summary>
    /// <param name="message">Why the borrowed frame could not be completed safely.</param>
    [DoesNotReturn]
    void Terminate(string message);
}
