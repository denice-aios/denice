// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// One stream converter's AudioConverter input: the <see cref="IAudioConverterSource"/> the converter's input procedure
/// reaches through its native context, over the converter's plain state. Made by the registered
/// <see cref="ConverterInputMaker"/> when the converter is built; only the native converter handle refers to it.
/// </summary>
internal sealed class ConverterInput : IAudioConverterSource
{
    private readonly StreamRateConverter _converter;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConverterInput"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    /// <param name="converter">The converter's state.</param>
    internal ConverterInput(StreamRateConverter converter) => _converter = converter;

    /// <inheritdoc />
    [AllocationFree]
    public int Provide(int requested, out RenderBufferList input) => _converter.Provide(requested, out input);
}
