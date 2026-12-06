// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The three pictures of one browser layer and who owns each (frame-ownership design §4, approved by Tim on 2026-12-05):
/// each picture is free, being written by the main thread, ready (the latest finished), on screen (the frames thread
/// draws it every slot), or retiring (replaced, but the GPU may still read it until the frame that last drew it has
/// finished). Only a picture's owner touches it. It is plain state: the caller holds its lock around every member, and no
/// member calls the GPU or waits.
/// </summary>
internal sealed class LayerPictures
{
    /// <summary>The pictures per layer: one being written, one on screen and one retiring.</summary>
    internal const int Count = 3;

    private readonly Picture[] _pictures = [new(), new(), new()];
    private int _ready = -1;
    private int _onScreen = -1;

    /// <summary>One picture's owner.</summary>
    internal enum Owner
    {
        /// <summary>No one uses it.</summary>
        Free,

        /// <summary>The main thread copies a browser frame into it.</summary>
        Writing,

        /// <summary>The latest finished picture, not yet picked up.</summary>
        Ready,

        /// <summary>The frames thread draws it every slot until a newer one is ready.</summary>
        OnScreen,

        /// <summary>Replaced on screen; free once the frame that last drew it has finished on the GPU.</summary>
        Retiring,
    }

    /// <summary>Gets the picture the frames thread draws, or <see langword="null"/> before the first is picked up.</summary>
    internal PictureSource? OnScreen => _onScreen >= 0 ? new PictureSource(_onScreen, _pictures[_onScreen].Visible) : null;

    /// <summary>Gets a value indicating whether a picture has been finished: one is ready or on screen.</summary>
    internal bool HasPicture => _ready >= 0 || _onScreen >= 0;

    /// <summary>Gets a picture's owner.</summary>
    /// <param name="picture">The picture, 0 to <see cref="Count"/> - 1.</param>
    /// <returns>Its owner.</returns>
    internal Owner OwnerOf(int picture) => _pictures[picture].Owner;

    /// <summary>
    /// Frees every retiring picture whose last frame has finished, then gives the main thread a free picture to write.
    /// </summary>
    /// <param name="completedFrames">The frames the GPU has finished: frame n is finished when this is above n.</param>
    /// <param name="picture">The picture now being written.</param>
    /// <returns><see langword="false"/> when no picture is free.</returns>
    internal bool TryTakeFree(long completedFrames, out int picture)
    {
        foreach (Picture retiring in _pictures)
        {
            if (retiring.Owner == Owner.Retiring && retiring.LastFrame < completedFrames)
            {
                retiring.Owner = Owner.Free;
            }
        }

        picture = Array.FindIndex(_pictures, candidate => candidate.Owner == Owner.Free);
        if (picture < 0)
        {
            return false;
        }

        _pictures[picture].Owner = Owner.Writing;
        return true;
    }

    /// <summary>Gets the frame the oldest retiring picture waits for, which the main thread waits for when none is free.</summary>
    /// <returns>The frame, or <see langword="null"/> when no picture is retiring.</returns>
    internal long? OldestRetiringFrame()
    {
        long? oldest = null;
        foreach (Picture retiring in _pictures)
        {
            if (retiring.Owner == Owner.Retiring && (oldest is null || retiring.LastFrame < oldest))
            {
                oldest = retiring.LastFrame;
            }
        }

        return oldest;
    }

    /// <summary>
    /// Publishes a written picture as the latest finished one; a ready picture it replaces was never shown or read and is
    /// free again.
    /// </summary>
    /// <param name="picture">The picture the main thread wrote.</param>
    /// <param name="visible">The browser frame's visible rectangle in it.</param>
    internal void Publish(int picture, SKRect visible)
    {
        Require(picture, Owner.Writing);
        if (_ready >= 0)
        {
            _pictures[_ready].Owner = Owner.Free;
        }

        _pictures[picture].Owner = Owner.Ready;
        _pictures[picture].Visible = visible;
        _ready = picture;
    }

    /// <summary>Gives back a picture whose write failed: it is free again, unseen.</summary>
    /// <param name="picture">The picture the main thread was writing.</param>
    internal void Abandon(int picture)
    {
        Require(picture, Owner.Writing);
        _pictures[picture].Owner = Owner.Free;
    }

    /// <summary>
    /// Picks up the latest finished picture for the frames thread, when there is one: it goes on screen, and the one it
    /// replaces retires until the frame that last drew it has finished.
    /// </summary>
    /// <param name="lastDrawnFrame">The last frame the frames thread drew, which last read the picture on screen.</param>
    internal void PickUp(long lastDrawnFrame)
    {
        if (_ready < 0)
        {
            return;
        }

        if (_onScreen >= 0)
        {
            _pictures[_onScreen].Owner = Owner.Retiring;
            _pictures[_onScreen].LastFrame = lastDrawnFrame;
        }

        _pictures[_ready].Owner = Owner.OnScreen;
        _onScreen = _ready;
        _ready = -1;
    }

    private void Require(int picture, Owner owner)
    {
        if (_pictures[picture].Owner != owner)
        {
            throw new InvalidOperationException($"Picture {picture} is {_pictures[picture].Owner}, not {owner}.");
        }
    }

    /// <summary>One picture's owner, the frame that last drew it, and its browser frame's visible rectangle.</summary>
    private sealed class Picture
    {
        internal Owner Owner { get; set; }

        internal long LastFrame { get; set; }

        internal SKRect Visible { get; set; }
    }
}
