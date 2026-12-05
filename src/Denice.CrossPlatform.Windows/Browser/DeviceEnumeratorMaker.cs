// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// Makes the device enumerator the browser mixer's output opens its stream through, on the output's own thread; registered
/// in Windows's <c>PlatformServices.Register</c> as DENICE's own enumerator of the system's endpoints
/// (<see cref="WasapiMixerOutput.CreateSystemEnumerator"/>).
/// </summary>
/// <returns>The enumerator, released by its wrapper.</returns>
internal delegate IMMDeviceEnumerator DeviceEnumeratorMaker();
