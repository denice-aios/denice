// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>Makes the input an AudioConverter pulls for one stream converter; registered, so the input is made only in Register.</summary>
/// <param name="converter">The converter's state.</param>
/// <returns>The converter's input.</returns>
internal delegate IAudioConverterSource ConverterInputMaker(StreamRateConverter converter);
