// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Numerics;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Settings;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The main camera as the run's frames play it (<see cref="OrbCameras"/> is its door): today's view, locked (head-on, at
/// <see cref="OrbScene.CameraZ"/>, facing the orb's centre). Until a change of zoom is asked, it shows the zoom the orb.zoom
/// setting gives (<see cref="OrbSettings.Zoom"/>, 100% unless set), read at each frame from the first; a change is asked on any thread (<see cref="Ask"/>) and played
/// by the run's frames (<see cref="View"/>): the orb's slot grown about its centre by the zoom, never past where the slot
/// fills the layout's orb area (<see cref="Fill"/>), so the orb is never clipped and the page's layout never changes. A
/// change of zoom is eased over its time, even in scale; one asked beyond the fill stops at it, and the run's output says so:
/// <c>orb camera=main zoom=300% held=266% reason=fills-orb-area ms=...</c>, written again each time the fill changes while
/// the zoom is held. A reached zoom is written <c>orb camera=main zoom=200% ms=...</c>. Registered once in the desktop's
/// Registration.Register. Thread-safe.
/// </summary>
internal sealed class MainCamera
{
    // How near 1 a zoom is today's size, drawn in the layout's slot itself.
    private const double Today = 1e-9;
    private readonly Lock _gate = new();
    private readonly List<Asked> _asked = [];
    private double? _zoom;
    private Change? _change;
    private (double Zoom, int? Held) _written = (1, null);

    /// <summary>Initializes a new instance of the <see cref="MainCamera"/> class: the one main camera, made only in the desktop's Register method.</summary>
    internal MainCamera()
    {
    }

    /// <summary>Gets the main camera: today's view, head-on at <see cref="OrbScene.CameraZ"/>, locked; only its zoom changes.</summary>
    internal OrbCamera Camera { get; } = new("main", new Vector3(0, 0, (float)OrbScene.CameraZ), Quaternion.Identity, Locked: true);

    /// <summary>
    /// Gets the largest zoom at which the slot, grown about its centre, stays inside the area on every side, measured from
    /// the slot's centre; at least 1, so today's size always shows.
    /// </summary>
    /// <param name="slot">The orb's square slot, as the layout gives it.</param>
    /// <param name="area">The layout's orb area the slot sits in.</param>
    /// <returns>The fill zoom.</returns>
    internal static double Fill(SKRect slot, SKRect area)
    {
        double half = Math.Min(slot.Width, slot.Height) / 2;
        if (!(half > 0))
        {
            return 1;
        }

        double room = Math.Min(Math.Min(slot.MidX - area.Left, area.Right - slot.MidX), Math.Min(slot.MidY - area.Top, area.Bottom - slot.MidY));
        return Math.Max(1, room / half);
    }

    /// <summary>Gets the slot grown about its centre by a zoom: 1 gives the slot itself.</summary>
    /// <param name="slot">The orb's square slot.</param>
    /// <param name="zoom">The zoom, as a share of the original size.</param>
    /// <returns>The grown slot the orb is drawn in.</returns>
    internal static SKRect Grow(SKRect slot, double zoom)
    {
        if (Math.Abs(zoom - 1) < Today)
        {
            return slot;
        }

        float width = (float)(slot.Width * zoom);
        float height = (float)(slot.Height * zoom);
        return SKRect.Create(slot.MidX - (width / 2), slot.MidY - (height / 2), width, height);
    }

    /// <summary>Asks for a zoom, which the frames take at their next frame; a later zoom replaces one still changing.</summary>
    /// <param name="zoom">The zoom, checked by the door: greater than 0, over no less than nothing.</param>
    /// <param name="cancel">Stops waiting: a zoom not yet taken is dropped, one changing stops where it has reached.</param>
    /// <returns>A task that completes when the zoom is reached, or as near as the orb's area lets it.</returns>
    internal Task Ask(OrbCameraZoom zoom, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(zoom);
        var asked = new Asked(zoom, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (_gate)
        {
            _asked.Add(asked);
        }

        if (cancel.CanBeCanceled)
        {
            CancellationTokenRegistration watch = cancel.Register(() => Stop(asked));
            _ = asked.Reached.Task.ContinueWith(_ => watch.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        return asked.Reached.Task;
    }

    /// <summary>
    /// Plays the main camera for one frame: takes the zooms asked since the last, moves the zoom on by the frame's time, and
    /// gives where the orb is drawn: the slot grown by the zoom, held at the area's fill.
    /// </summary>
    /// <param name="seconds">The frame's time on the frame clock.</param>
    /// <param name="slot">The orb's slot, as the layout gives it.</param>
    /// <param name="area">The layout's orb area the slot sits in.</param>
    /// <returns>Where the orb is drawn this frame.</returns>
    internal SKRect View(double seconds, SKRect slot, SKRect area)
    {
        double fill = Fill(slot, area);
        double zoom;
        lock (_gate)
        {
            Take(seconds);
            zoom = Play(seconds);
            Note(fill);
        }

        return Grow(slot, Math.Min(zoom, fill));
    }

    // The zoom the camera shows: the last one a change reached, or until any change, the one orb.zoom gives.
    private static double Setting(double? zoom) => zoom ?? ServiceLookup.Get<ISettings>().Read(OrbSettings.Zoom);

    // Takes the zooms asked since the last frame: each later one starts from where the one before has reached.
    private void Take(double seconds)
    {
        foreach (Asked asked in _asked)
        {
            _change?.Asked.Reached.TrySetResult();
            _change = new Change(asked, Setting(_zoom), seconds);
        }

        _asked.Clear();
    }

    // Moves the zoom on by the frame's time, eased in and out, and completes the change once reached.
    private double Play(double seconds)
    {
        if (_change is not { } change)
        {
            return Setting(_zoom);
        }

        double over = change.Asked.Zoom.Over.TotalSeconds;
        double done = over > 0 ? Math.Clamp((seconds - change.Start) / over, 0, 1) : 1;
        double eased = done * done * (3 - (2 * done));
        _zoom = change.From * Math.Pow(change.Asked.Zoom.Zoom / change.From, eased);
        if (done >= 1)
        {
            _zoom = change.Asked.Zoom.Zoom;
            _change = null;
            change.Asked.Reached.TrySetResult();
        }

        return _zoom.Value;
    }

    // Writes the reached zoom, and whether it is held at the area's fill, each time either changes once no change is playing.
    private void Note(double fill)
    {
        if (_change is not null)
        {
            return;
        }

        double zoom = Setting(_zoom);
        int? held = zoom > fill ? (int)Math.Floor(fill * 100) : null;
        if (_written == (zoom, held))
        {
            return;
        }

        _written = (zoom, held);
        string percent = (zoom * 100).ToString("0.##", CultureInfo.InvariantCulture);
        string tail = held is { } at ? string.Create(CultureInfo.InvariantCulture, $" held={at}% reason=fills-orb-area") : string.Empty;
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(CultureInfo.InvariantCulture, $"orb camera={Camera.Name} zoom={percent}%{tail} ms={ServiceLookup.Get<IRunClock>().Milliseconds}"));
    }

    // Stops waiting for a zoom: one not yet taken is dropped; one changing stops where it has reached.
    private void Stop(Asked asked)
    {
        lock (_gate)
        {
            _asked.Remove(asked);
            if (ReferenceEquals(_change?.Asked, asked))
            {
                _change = null;
            }
        }

        asked.Reached.TrySetCanceled();
    }

    /// <summary>A zoom asked, and the task that completes when it is reached.</summary>
    /// <param name="Zoom">The zoom asked.</param>
    /// <param name="Reached">Completes when the zoom is reached, or is cancelled when the asker stops waiting.</param>
    private sealed record Asked(OrbCameraZoom Zoom, TaskCompletionSource Reached);

    /// <summary>A zoom changing: what was asked, the zoom it started from and the frame time it started at.</summary>
    /// <param name="Asked">The zoom asked.</param>
    /// <param name="From">The zoom it started from.</param>
    /// <param name="Start">The frame time it started at.</param>
    private sealed record Change(Asked Asked, double From, double Start);
}
