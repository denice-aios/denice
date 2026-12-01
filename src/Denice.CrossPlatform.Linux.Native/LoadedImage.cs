// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>One loaded ELF image, as <c>dl_iterate_phdr</c> reports it (struct dl_phdr_info).</summary>
/// <param name="Name">The image's path (<c>dlpi_name</c>).</param>
/// <param name="Bias">The load bias (<c>dlpi_addr</c>).</param>
/// <param name="Headers">The first program header (<c>dlpi_phdr</c>).</param>
/// <param name="HeaderCount">The number of program headers (<c>dlpi_phnum</c>).</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct LoadedImage(string Name, nint Bias, nint Headers, int HeaderCount);
