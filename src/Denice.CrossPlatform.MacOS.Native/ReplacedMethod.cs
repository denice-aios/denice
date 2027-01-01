// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// One method entry <see cref="IObjectiveCRuntime.ReplaceMethods"/> changed, and the implementation it had before, so
/// <see cref="IObjectiveCRuntime.RestoreMethods"/> can put that implementation back.
/// </summary>
/// <param name="Method">The <c>Method</c> entry.</param>
/// <param name="Original">The implementation the entry had before.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ReplacedMethod(nint Method, nint Original);
