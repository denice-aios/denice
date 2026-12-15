// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

// Every P/Invoke of this assembly searches only the safe directories (moved here when ANGLE's bindings moved to
// Denice.CrossPlatform.Windows.Native, and kept when the window's module handle moved to IImagePatcher there; that
// assembly declares the same for its own).
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
