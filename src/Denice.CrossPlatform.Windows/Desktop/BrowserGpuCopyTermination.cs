// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// The <see cref="IBrowserGpuCopyTermination"/>: ends the process when a borrowed browser GPU frame cannot be completed
/// safely (approved GPU completion policy): a copy still pending past the browser GPU copy timeout, or an unexplained
/// completion-query failure, on a live device. The process ends through the owned environment
/// (<see cref="IEnvironment.FailFast"/>), fetched from the lookup. Made only in the assembly's Register method and handed
/// out only as its interface.
/// </summary>
internal sealed class BrowserGpuCopyTermination : IBrowserGpuCopyTermination
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BrowserGpuCopyTermination"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal BrowserGpuCopyTermination()
    {
    }

    /// <inheritdoc />
    [DoesNotReturn]
    public void Terminate(string message) => ServiceLookup.Get<IEnvironment>().FailFast(message);
}
