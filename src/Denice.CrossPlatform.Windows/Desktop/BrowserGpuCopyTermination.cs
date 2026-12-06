// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// Ends the process when a borrowed browser GPU frame cannot be completed safely (approved GPU completion policy): a
/// copy still pending past <c>browser.gpuCopyTimeoutSeconds</c>, or an unexplained completion-query failure, on a live
/// device. The process ends through the owned environment (<see cref="IEnvironment.FailFast"/>), fetched from the lookup.
/// </summary>
internal static class BrowserGpuCopyTermination
{
    /// <summary>Ends the process at once with the reason.</summary>
    /// <param name="message">Why the borrowed frame could not be completed safely.</param>
    [DoesNotReturn]
    internal static void Terminate(string message) => ServiceLookup.Get<IEnvironment>().FailFast(message);
}
