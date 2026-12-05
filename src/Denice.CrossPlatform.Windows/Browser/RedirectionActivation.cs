// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Native;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The target of libcef.dll's COM activation replacements: <see cref="IComRuntime.HookActivation"/> keeps it in the
/// replacements' native callback slot, and each call goes to <see cref="WindowsAudioRedirection"/>. It holds nothing; the
/// redirected objects reach the mixer and the clock through the lookup.
/// </summary>
internal sealed class RedirectionActivation : IComActivationTarget
{
    /// <summary>Initializes a new instance of the <see cref="RedirectionActivation"/> class.</summary>
    internal RedirectionActivation()
    {
    }

    /// <inheritdoc />
    public int CreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance) =>
        WindowsAudioRedirection.Create(clsid, outer, context, iid, out instance);

    /// <inheritdoc />
    public void OnClassObject(in Guid clsid) => WindowsAudioRedirection.CheckClassObject(clsid);
}
