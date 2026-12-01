// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>The replacement function addresses for libcef.dll's COM activation imports.</summary>
/// <param name="CreateInstance">The <c>CoCreateInstance</c> replacement.</param>
/// <param name="GetClassObject">The <c>CoGetClassObject</c> replacement.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ComActivationHooks(nint CreateInstance, nint GetClassObject);
