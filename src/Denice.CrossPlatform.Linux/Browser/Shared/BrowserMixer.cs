// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Browser;

/// <summary>
/// The Windows and Linux browser mixer (production-audio-core): the OS-agnostic <see cref="MixerCore"/> played by the
/// output its platform creates when the mixer starts. The desktop starts it before the browser, so the redirection is
/// installed on a running mixer and Chromium's first stream is pulled from its first sample, and disposes it only after
/// CEF shutdown, when no Chromium stream can call the mixer. Authored with the Linux library and compile-linked into the
/// Windows one.
/// </summary>
internal sealed class BrowserMixer : IDisposable
{
    private readonly Func<MixerCore, TimeProvider, IMixerOutput> _createOutput;
    private IMixerOutput? _output;

    private BrowserMixer(Func<MixerCore, TimeProvider, IMixerOutput> createOutput) => _createOutput = createOutput;

    /// <summary>Gets the mixer core every redirected stream and page speech joins.</summary>
    internal MixerCore Core { get; } = new();

    /// <summary>Gets the injected clock given to Start, or null before the mixer has started.</summary>
    internal TimeProvider? Clock { get; private set; }

    /// <summary>Gets a value indicating whether the mixer's output is playing.</summary>
    internal bool IsStarted => _output is not null;

    /// <summary>Gets the started output's type name, or null before <see cref="Start"/>.</summary>
    internal string? OutputName => _output?.GetType().Name;

    /// <summary>Stops and releases the mixer's output; call only after CEF shutdown.</summary>
    public void Dispose()
    {
        _output?.Dispose();
        _output = null;
    }

    /// <summary>Creates the stopped mixer.</summary>
    /// <param name="createOutput">Creates the mixer's output for its core and the start clock when the mixer starts.</param>
    /// <returns>The mixer.</returns>
    internal static BrowserMixer Create(Func<MixerCore, TimeProvider, IMixerOutput> createOutput)
    {
        ArgumentNullException.ThrowIfNull(createOutput);
        return new(createOutput);
    }

    /// <summary>Starts the mixer's output and returns only after its first render cycle; an output that cannot start throws.</summary>
    /// <param name="clock">The injected clock for bounded waits and the redirected streams' timing.</param>
    internal void Start(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (_output is not null)
        {
            throw new InvalidOperationException("The browser audio output has already started.");
        }

        Core.UseClock(clock);
        IMixerOutput output = _createOutput(Core, clock);
        try
        {
            output.Start(Core, clock);
        }
        catch
        {
            output.Dispose();
            throw;
        }

        _output = output;
        Clock = clock;
    }
}
