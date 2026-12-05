// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Helpers;

/// <summary>Starts a resolved helper file as a child process.</summary>
/// <param name="path">The helper file's full path in the installation's helper directory.</param>
/// <param name="arguments">Its arguments, passed as they are, with no shell.</param>
/// <returns>The running helper.</returns>
internal delegate IHelperProcess HelperProcessMaker(string path, IReadOnlyList<string> arguments);
