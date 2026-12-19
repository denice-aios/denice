// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// The <see cref="IBrowserGpuCopyTermination"/>: the process ends through the owned environment
/// (<see cref="IEnvironment.FailFast"/>), fetched from the lookup. Made only in the assembly's Register method and handed out
/// only as its interface.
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
