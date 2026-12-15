// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// Makes the device enumerator the mixer's output watches and opens its streams through, on the output's own thread;
/// registered in <see cref="Registration.Register"/> as DENICE's own enumerator of the system's endpoints
/// (<see cref="RenderEndpoint.CreateSystemEnumerator"/>).
/// </summary>
/// <param name="failure">The failure, when no enumerator was made.</param>
/// <returns>The enumerator, released by its wrapper, or <see langword="null"/> on failure.</returns>
internal delegate IMMDeviceEnumerator? DeviceEnumeratorMaker(out ComFailure failure);
