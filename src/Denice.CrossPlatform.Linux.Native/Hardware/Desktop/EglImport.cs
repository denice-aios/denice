// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Desktop;

/// <summary>
/// The import side of the Linux GPU as <see cref="IEglGraphics.CreateImportContext"/> hands it out: its <see cref="EglImportState"/>, which its holder passes back to <see cref="IEglGraphics"/> without reading.
/// </summary>
/// <param name="Value">The import side.</param>
internal sealed record EglImport(EglImportState Value) : Handle<EglImportState>(Value);
