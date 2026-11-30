// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.MacOS.Hardware.Desktop;

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>
/// Refuses to start the browser on a Mac whose graphics Chromium's Metal renderer (ANGLE) refuses. CEF 156.0.8078.80 has no
/// other GL implementation on macOS: when ANGLE refuses Metal, EGL display creation fails ("GLDisplayEGL::Initialize
/// failed"), the GL implementation stays None, and the in-process GPU thread reaches the <c>NOTREACHED()</c> default of
/// <c>gl::init::CreateGLContext</c> (ui/gl/init/gl_factory_mac.cc), which ends the process with SIGTRAP (exit 133). This
/// check applies ANGLE's own gates first, in ANGLE's order, so such a Mac gets one clear error instead.
/// </summary>
/// <remarks>
/// The gates are those of <c>angle::IsMetalRendererAvailable</c> in <c>src/common/apple_platform_utils.mm</c> at ANGLE
/// 127e783de33425c27a70a3f48da9d9202d6a0745, the revision Chromium 156.0.8078.80's DEPS pins
/// (https://chromium.googlesource.com/angle/angle/+/127e783de33425c27a70a3f48da9d9202d6a0745/src/common/apple_platform_utils.mm):
/// the machine model must not be below the per-family minimum; <c>MTLCreateSystemDefaultDevice()</c> must return a device;
/// and the device must <c>supportsFamily:MTLGPUFamilyMac2</c>. The model is parsed as that revision's
/// <c>ParseMacMachineModel</c> (src/common/system_utils_apple.cpp) parses it; a model it cannot parse, or a family with no
/// minimum, passes, as it does in ANGLE. ANGLE's one other gate, arm64 macOS 15.0.x with a non-ASCII executable path, is
/// not applied here.
/// </remarks>
internal sealed class BrowserGraphicsCheck
{
    // ANGLE's minimum machine models: { name, major, minor } and the Mac each first names.
    private static readonly (string Name, int Major, int Minor)[] MinimumModels =
    [
        ("MacBookAir", 8, 1), // MacBook Air (Retina, 13-inch, 2018)
        ("MacBookPro", 13, 1), // MacBook Pro (13-inch, 2016)
        ("MacBook", 9, 1), // MacBook (Retina, 12-inch, Early 2016)
        ("Macmini", 8, 1), // Mac mini (2018)
        ("iMac", 17, 1), // iMac (Retina 5K, 27-inch, Late 2015)
        ("iMacPro", 1, 1), // iMac Pro
    ];

    private readonly IPlatformSystem _system;
    private readonly IMetalRendererProbe _probe;

    /// <summary>Initializes a new instance of the <see cref="BrowserGraphicsCheck"/> class over the platform's system information and the Metal device probe.</summary>
    /// <param name="system">Reads the machine model.</param>
    /// <param name="probe">Reads the Metal device.</param>
    internal BrowserGraphicsCheck(IPlatformSystem system, IMetalRendererProbe probe)
    {
        ArgumentNullException.ThrowIfNull(system);
        ArgumentNullException.ThrowIfNull(probe);
        _system = system;
        _probe = probe;
    }

    /// <summary>Throws when Chromium's Metal renderer would refuse this Mac's graphics; returns without effect otherwise.</summary>
    /// <exception cref="PlatformNotSupportedException">The reason, naming the machine model and GPU, for the user.</exception>
    internal void EnsureSupported()
    {
        string? model = _system.GetMachineModel();
        MetalRendererFacts facts = _probe.Read();
        if (FindRefusal(model, facts) is { } reason)
        {
            throw new PlatformNotSupportedException(string.Create(CultureInfo.InvariantCulture, $"This Mac's graphics ({model ?? "unknown model"}, {facts.GpuName ?? "no Metal GPU"}) cannot run Denice's browser: {reason}"));
        }
    }

    private static string? FindRefusal(string? model, MetalRendererFacts facts)
    {
        if (model is not null && TryParseModel(model, out string name, out int major, out int minor))
        {
            foreach ((string family, int minimumMajor, int minimumMinor) in MinimumModels)
            {
                if (string.Equals(family, name, StringComparison.Ordinal) && (major < minimumMajor || (major == minimumMajor && minor < minimumMinor)))
                {
                    return string.Create(CultureInfo.InvariantCulture, $"Chromium's Metal renderer does not run on {family} models older than {family}{minimumMajor},{minimumMinor}.");
                }
            }
        }

        if (!facts.HasMetalDevice)
        {
            return "Chromium requires Metal on a Mac2-family GPU, and this Mac has no Metal GPU.";
        }

        return facts.SupportsMac2Family ? null : "Chromium requires Metal on a Mac2-family GPU, and this GPU is not in the Mac2 family.";
    }

    // ANGLE's ParseMacMachineModel: the name runs to the first digit, the major number starts there and the minor number
    // starts after the next comma; each is read like strtol (leading spaces, an optional sign, then digits).
    private static bool TryParseModel(string identifier, out string name, out int major, out int minor)
    {
        name = string.Empty;
        major = 0;
        minor = 0;
        int numberAt = identifier.AsSpan().IndexOfAnyInRange('0', '9');
        if (numberAt < 0)
        {
            return false;
        }

        int commaAt = identifier.IndexOf(',', numberAt);
        if (commaAt < 0 || !TryReadInteger(identifier.AsSpan(numberAt), out major) || !TryReadInteger(identifier.AsSpan(commaAt + 1), out minor))
        {
            return false;
        }

        name = identifier[..numberAt];
        return true;
    }

    private static bool TryReadInteger(ReadOnlySpan<char> text, out int value)
    {
        value = 0;
        text = text.TrimStart();
        bool negative = text.Length > 0 && text[0] == '-';
        if (text.Length > 0 && (text[0] == '-' || text[0] == '+'))
        {
            text = text[1..];
        }

        int digits = text.IndexOfAnyExceptInRange('0', '9');
        digits = digits < 0 ? text.Length : digits;
        if (digits == 0)
        {
            return false;
        }

        long magnitude = 0;
        foreach (char digit in text[..digits])
        {
            magnitude = Math.Min((magnitude * 10) + (digit - '0'), int.MaxValue);
        }

        value = (int)(negative ? -magnitude : magnitude);
        return true;
    }
}
