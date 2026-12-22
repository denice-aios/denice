// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The crash and wait of the embedded Kestrel web server's host (<c>webserver.application</c>): the crash stops the
/// supervisor's active host underneath it; the wait observes that loss and the replacement host and application page
/// passing their checks.
/// </summary>
public interface IApplicationDiagnostics : IComponentDiagnostics
{
}
