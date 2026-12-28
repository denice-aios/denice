// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Frames;

/// <summary>
/// What the orb plays, frame by frame, from the orb's display stack (<see cref="OrbStack"/>): the boot show first
/// (<see cref="BootShow"/>, its timings its own), its logo the boot showing's figure, then, from the moment the boot show
/// has finished, its own walk of the stored motion graph (<see cref="OrbGraph"/>), only playing what was stored. The idle
/// orb is the floor: with nothing waiting it walks the idle ring, and the shell layer always walks its own. At a shared
/// keyframe on the ring a waiting showing begins: the core gathers into its figure (<see cref="OrbClip.Gather"/>), is
/// formed, and holds (<see cref="OrbClip.Hold"/>) for the showing's hold, counted from the shared keyframe it was formed
/// at; at the first shared keyframe once its hold has passed it ends, and the next showing waiting, if any, is changed into
/// straight from it (figure to figure, <see cref="OrbShowingBeats.ChangeSteps"/>), otherwise it releases back to the ring
/// (<see cref="OrbClip.Release"/>). A higher priority cuts in at the next shared keyframe at which the figure is not already
/// changing: the showing it cuts is Interrupted and simply expires (Tim, Dec 15: "for now it just expires"; what to do
/// with an interrupted showing later is open). A showing whose caller cancels it ends at the next shared keyframe once it
/// is formed. A logo that flips turns its coin at the first shared keyframe after about half its hold, and holds until it
/// has flipped; a held text sways. A showing ends, and its caller is told, once the orb has let it go: when its release has
/// reached the ring, or when the next figure has fully taken its place. Degraded is a modifier over all of it, as it is
/// over the boot show (<see cref="OrbDegraded"/>), never a showing. Times are seconds on the run's frame clock. Played by
/// the frames thread, one frame at a time. The stage owns the figure of every showing it has taken, the boot showing's
/// from its creation and each other's from the moment it takes it off the stack: once the orb has let a showing go (the
/// boot show finished, a change into the next figure done, or a release back on the ring), its figure is retired, and it
/// is disposed on the frames thread at the next frame whose pose no longer shows it, neither as the figure nor as the one
/// before it (the frame before has been drawn by then). Whatever it still owns is disposed with it (<see cref="Dispose"/>),
/// on the frames thread after its last frame.
/// </summary>
internal sealed class OrbStage : IDisposable
{
    /// <summary>
    /// The longest the boot show waits at the jitter's first shared keyframe for a showing still being made: the opening it
    /// would otherwise play, from that keyframe to the end of the show.
    /// </summary>
    internal const double HandOffWait = BootShow.End - BootShow.OpenFrom;

    private const uint WalkSeed = 41;
    private const double Tick = 1e-9;
    private readonly BootShow _show;
    private readonly OrbShowing _boot;
    private readonly OrbGraph _graph;
    private readonly OrbGraph _shellGraph;
    private readonly OrbOpening _opening;
    private readonly int _coreRoutes;
    private readonly int _shellRoutes;
    private readonly OrbDegraded _degraded = OrbDegraded.Create();
    private readonly SeededRandom _walk = new(WalkSeed);

    // The figures the stage has taken and not yet disposed, and those of them the orb has let go, disposed once no pose shows them.
    private readonly List<OrbFigure> _owned = [];
    private readonly List<OrbFigure> _retired = [];
    private Phase _phase;
    private bool _walking;
    private bool _bootFormed;
    private bool _bootReleasing;
    private bool _faster;
    private int _edge;
    private int _shellEdge;
    private int _coreRoute;
    private int _shellRoute;
    private long _key;
    private double _stepStart;
    private double _clipStart;
    private double _shellClipStart;
    private OrbClip _lookClip = OrbClip.Idle;
    private int _bootEdge = -1;
    private OrbShowing? _current;
    private OrbFigure? _figure;
    private bool _formed;
    private double _formedAt;
    private double _flipFrom = double.NaN;
    private double _changeFrom = double.NaN;
    private FigurePlace? _previous;
    private FigurePlace? _released;
    private Leaving? _leaving;
    private Held? _held;
    private double _paused;

    private OrbStage(BootShow show, OrbShowing boot, OrbMotion motion)
    {
        _show = show;
        _boot = boot;
        _graph = motion.Graph;
        _shellGraph = motion.ShellGraph;
        _opening = motion.Opening;
        _coreRoutes = motion.Core.Routes;
        _shellRoutes = motion.Shell.Routes;
        Own(boot.Figure);
    }

    private enum Phase
    {
        Idle,
        Gathering,
        Held,
        Releasing,
    }

    /// <summary>Gets a value indicating whether the orb is Degraded now (<see cref="OrbDegraded.Shown"/>).</summary>
    internal bool Degraded => _degraded.Shown;

    /// <summary>Gets a value indicating whether the boot show has finished and the stage walks the motion graph itself.</summary>
    internal bool Walking => _walking;

    /// <inheritdoc />
    /// <remarks>
    /// Disposes every figure the stage still owns: the boot showing's if it never finished, the showing on the orb, one
    /// leaving or released, and those retired but still shown by the last frame. Called on the frames thread after its last
    /// frame; a second call does nothing.
    /// </remarks>
    public void Dispose()
    {
        foreach (OrbFigure figure in _owned)
        {
            figure.Dispose();
        }

        _owned.Clear();
        _retired.Clear();
    }

    /// <summary>Creates the stage over the boot show, whose showing is the stack's first, playing the stored motion embedded in the app.</summary>
    /// <param name="show">The boot show.</param>
    /// <param name="boot">The boot show's showing: its logo's figure, which the stage now owns.</param>
    /// <returns>The stage, before its first frame.</returns>
    internal static OrbStage Create(BootShow show, OrbShowing boot) => Create(show, boot, OrbMotion.Stored);

    /// <summary>Creates the stage over the boot show and the given stored motion.</summary>
    /// <param name="show">The boot show.</param>
    /// <param name="boot">The boot show's showing: its logo's figure, which the stage now owns.</param>
    /// <param name="motion">The stored motion the boot show plays.</param>
    /// <returns>The stage, before its first frame.</returns>
    internal static OrbStage Create(BootShow show, OrbShowing boot, OrbMotion motion)
    {
        ArgumentNullException.ThrowIfNull(boot);
        try
        {
            ArgumentNullException.ThrowIfNull(show);
            ArgumentNullException.ThrowIfNull(motion);
            boot.Note("forming");
            return new OrbStage(show, boot, motion);
        }
        catch
        {
            // No stage was made to own it, so the boot showing's figure is disposed here.
            boot.Figure?.Dispose();
            throw;
        }
    }

    /// <summary>Follows the OS Reduce Motion setting once the boot show has finished: off plays the faster mode.</summary>
    /// <param name="reduced">Whether Reduce Motion is on.</param>
    internal void FollowMotion(bool reduced) => _faster = !reduced;

    /// <summary>Gets what the orb plays in a frame, with the Degraded look while any part is Down.</summary>
    /// <param name="seconds">The frame's time.</param>
    /// <param name="anyDown">Whether any part is Down in this frame.</param>
    /// <param name="stack">The orb's display stack, which the showings are taken from.</param>
    /// <returns>The pose.</returns>
    internal OrbPose Advance(double seconds, bool anyDown, OrbStack stack)
    {
        ArgumentNullException.ThrowIfNull(stack);
        OrbPose pose = _walking ? Walk(seconds, stack) : Boot(seconds, stack);
        Sweep(pose);
        return pose with { Degraded = _degraded.Next(seconds, anyDown) };
    }

    /// <summary>
    /// The boot show's frame, its logo the boot showing's figure; once it has finished, the stage walks on from it. When a
    /// showing waits as the boot show's walk reaches the keyframe its mark has left by (the jitter's first shared keyframe),
    /// the stage takes the walk there and goes from the jitter straight into the showing's figure, instead of the opening
    /// into the idle orb (<see cref="OrbClip.JitterToFigure"/>); the shell plays the boot show's opening on as it does today.
    /// When a showing has been asked for by then but is still being made (Tim, Dec 16: the logo always turns straight into
    /// a showing asked before its opening has finished), the boot show holds at that keyframe, its clock paused, until the
    /// showing is on the stack and then turns into it; should it be refused, or not be made within
    /// <see cref="HandOffWait"/>, the boot show goes on from where it held, opening into the idle orb as today.
    /// </summary>
    private OrbPose Boot(double seconds, OrbStack stack)
    {
        if (_held is { } held)
        {
            bool making = stack.Building;
            if (stack.Take() is { } waited)
            {
                _held = null;
                return HandOff(held.Pose, held.Edge, seconds, waited, stack);
            }

            if (making && seconds - held.From < HandOffWait)
            {
                return held.Pose with { Figure = _boot.Figure };
            }

            _held = null;
            _paused += seconds - held.From;
        }

        double played = seconds - _paused;
        OrbPose pose = _show.Advance(played);
        bool stepped = pose.Edge != _bootEdge;
        _bootEdge = pose.Edge;
        if (!_bootFormed && played >= BootShow.MarkFormed)
        {
            _bootFormed = true;
            _boot.Note("formed");
        }

        if (!_bootReleasing && played >= _show.JitterAt)
        {
            _bootReleasing = true;
            _boot.Note("releasing");
        }

        if (stepped && _graph.TryFindEdge(OrbClip.JitterToFigure, _graph.Edges[pose.Edge].From, out int handoff))
        {
            bool making = stack.Building;
            if (stack.Take() is { } first)
            {
                return HandOff(pose, handoff, seconds, first, stack);
            }

            if (making)
            {
                _held = new Held(pose, handoff, seconds);
                return pose with { Figure = _boot.Figure };
            }
        }

        if (_show.Finished)
        {
            TakeWalk(pose, seconds);
            _edge = pose.Edge;
            StartClip();
        }

        return pose with { Figure = _boot.Figure };
    }

    /// <summary>The stage takes the walk at the jitter's keyframe and goes from the jitter straight into the showing's figure.</summary>
    private OrbPose HandOff(in OrbPose pose, int handoff, double seconds, OrbShowing first, OrbStack stack)
    {
        TakeWalk(pose, seconds);
        _edge = handoff;
        StartClip();
        _shellClipStart = seconds - pose.ClipSeconds;
        Begin(first);
        _phase = Phase.Gathering;
        return Walk(seconds, stack);
    }

    /// <summary>The stage takes the boot show's walk where it is, on its step and routes, and the boot showing ends shown.</summary>
    private void TakeWalk(in OrbPose pose, double seconds)
    {
        _walking = true;
        _faster = pose.Faster;
        _shellEdge = pose.ShellEdge;
        _coreRoute = pose.CoreRoute;
        _shellRoute = pose.ShellRoute;
        _key = pose.Key;
        _stepStart = seconds - pose.Seconds;
        _boot.Finish(OrbShowingEnd.Shown, TimeSpan.FromSeconds(_show.JitterAt - BootShow.MarkFormed), reason: null);
        Retire(_boot.Figure);
    }

    /// <summary>A clip starts on this keyframe: its look is played from here.</summary>
    private void StartClip()
    {
        _clipStart = _stepStart;
        _lookClip = _graph.Edges[_edge].Clip;
    }

    /// <summary>The stage's own walk, once the boot show has finished: steps to each keyframe, then the frame on its step.</summary>
    private OrbPose Walk(double seconds, OrbStack stack)
    {
        while (seconds - _stepStart >= OrbGraph.KeySeconds - Tick)
        {
            _stepStart += OrbGraph.KeySeconds;
            _key++;
            Arrive(stack);
        }

        // Each layer's share of the look from its own clip, as the boot show puts them together: the core's activity and
        // figure from the core's, the sphere's size, density, filaments and light from the shell's.
        OrbLook core = _opening.Look(_lookClip, seconds - _clipStart);
        OrbLook shell = _opening.Look(_shellGraph.Edges[_shellEdge].Clip, seconds - _shellClipStart);
        OrbLook look = core with { Radius = shell.Radius, Density = shell.Density, Filaments = shell.Filaments, Fade = shell.Fade };
        FigurePlace? shown = Shown(seconds);
        return new OrbPose(look, _edge, _coreRoute, _shellRoute, seconds - _stepStart)
        {
            ShellEdge = _shellEdge,
            ClipSeconds = seconds - _clipStart,
            Key = _key,
            Faster = _faster,
            Figure = shown?.Figure,
            CoinTurns = shown?.Turns ?? 0,
            Sway = shown?.Sway ?? 0,
            Previous = _previous,
            Change = double.IsNaN(_changeFrom) ? 1 : _opening.Change(seconds - _changeFrom),
        };
    }

    /// <summary>The figure the core is, or becomes, in a frame, with its coin's turns and its sway; the released one as it leaves.</summary>
    private FigurePlace? Shown(double seconds)
    {
        if (_phase == Phase.Releasing)
        {
            return _released;
        }

        if (_figure is null)
        {
            return null;
        }

        double turns = double.IsNaN(_flipFrom) ? 0 : _opening.Flip(seconds - _flipFrom);
        double sway = _formed && _figure.Sways ? _opening.Sway(seconds - _formedAt) : 0;
        return new FigurePlace(_figure, turns, sway);
    }

    /// <summary>The walk has reached a keyframe: the showings' turns are decided here, and the next step of each layer.</summary>
    private void Arrive(OrbStack stack)
    {
        int at = _graph.Edges[_edge].To;
        bool shared = _key % OrbGraph.SharedEvery == 0;
        _shellEdge = ShellNext();
        bool changing = !double.IsNaN(_changeFrom) && _stepStart < _changeFrom + OrbShowingBeats.ChangeSeconds - Tick;
        if (!changing && !double.IsNaN(_changeFrom))
        {
            _changeFrom = double.NaN;
            _previous = null;
            Let(_leaving);
        }

        switch (_phase)
        {
            case Phase.Gathering:
                Gathering(at, shared, changing, stack);
                break;
            case Phase.Held:
                Holding(at, shared, changing, stack);
                break;
            case Phase.Releasing:
                Releasing(at, shared, stack);
                break;
            default:
                Idle(at, shared, stack);
                break;
        }

        _coreRoute = Pick(_coreRoutes);
        _shellRoute = Pick(_shellRoutes);
    }

    /// <summary>On the idle ring: a waiting showing begins gathering at a shared keyframe; otherwise the ring goes on.</summary>
    private void Idle(int at, bool shared, OrbStack stack)
    {
        if (!shared || !_graph.TryFindEdge(OrbClip.Gather, at, out int gather) || stack.Take() is not { } next)
        {
            _edge = _graph.FindEdge(OrbClip.Idle, at);
            _lookClip = OrbClip.Idle;
            return;
        }

        Begin(next);
        _phase = Phase.Gathering;
        _edge = gather;
        StartClip();
    }

    /// <summary>Gathering into the figure: on along the chain, a higher priority cutting in at a shared keyframe, formed at its end.</summary>
    private void Gathering(int at, bool shared, bool changing, OrbStack stack)
    {
        if (_graph.TryFindEdge(OrbClip.Gather, at, out int edge))
        {
            _edge = edge;
            if (shared && !changing)
            {
                _ = CutIn(stack);
            }

            return;
        }

        _phase = Phase.Held;
        _edge = _graph.FindEdge(OrbClip.Hold, at);
        StartClip();
        if (!changing)
        {
            Formed();
        }
    }

    /// <summary>
    /// Holding the figure: formed once no change is under way; at a shared keyframe, ended when cancelled, cut by a higher
    /// priority, or held long enough (a logo that flips flipping first), the next showing changed into or the figure released.
    /// </summary>
    private void Holding(int at, bool shared, bool changing, OrbStack stack)
    {
        _edge = _graph.FindEdge(OrbClip.Hold, at);
        if (changing)
        {
            return;
        }

        if (!_formed)
        {
            Formed();
            return;
        }

        if (!shared)
        {
            return;
        }

        OrbShowing current = _current!;
        double held = _stepStart - _formedAt;
        bool flips = current.Figure!.Back is not null;
        if (current.Cancelled)
        {
            End(at, OrbShowingEnd.Cancelled, "cancelled by its caller", stack);
        }
        else if (CutIn(stack))
        {
            return;
        }
        else if (flips && double.IsNaN(_flipFrom) && held >= ((current.Request.Hold.TotalSeconds - OrbShowingBeats.FlipSeconds) / 2) - Tick)
        {
            _flipFrom = _stepStart;
        }
        else if (held >= current.Request.Hold.TotalSeconds - Tick && (!flips || _stepStart >= _flipFrom + OrbShowingBeats.FlipSeconds - Tick))
        {
            End(at, OrbShowingEnd.Shown, reason: null, stack);
        }
    }

    /// <summary>Releasing to the ring: on along the chain; once on the ring the showing is let go and the ring goes on.</summary>
    private void Releasing(int at, bool shared, OrbStack stack)
    {
        if (_graph.TryFindEdge(OrbClip.Release, at, out int edge))
        {
            _edge = edge;
            return;
        }

        _phase = Phase.Idle;
        _released = null;
        Let(_leaving);
        StartClip();
        Idle(at, shared, stack);
    }

    /// <summary>A showing begins: the figure the core becomes.</summary>
    private void Begin(OrbShowing showing)
    {
        Own(showing.Figure);
        _current = showing;
        _figure = showing.Figure;
        _formed = false;
        _flipFrom = double.NaN;
        showing.Note("forming");
    }

    /// <summary>The figure is formed: its hold counts from here.</summary>
    private void Formed()
    {
        _formed = true;
        _formedAt = _stepStart;
        _current!.Note("formed");
    }

    /// <summary>The showing on the orb ends here: the next waiting is changed into straight from it, or the figure releases.</summary>
    private void End(int at, OrbShowingEnd end, string? reason, OrbStack stack)
    {
        Leave(end, reason);
        if (stack.Take() is { } next)
        {
            ChangeTo(next);
            return;
        }

        _released = Shown(_stepStart);
        _phase = Phase.Releasing;
        _edge = _graph.FindEdge(OrbClip.Release, at);
        StartClip();
        _current = null;
        _figure = null;
    }

    /// <summary>
    /// A higher priority waiting cuts in: taken first (<see cref="OrbStack.TakeAbove"/>), so the showing on the orb leaves,
    /// Interrupted, only for a showing actually taken, and one changes straight into the other. A cut-in cancelled before it
    /// is taken cuts nothing.
    /// </summary>
    /// <returns><see langword="true"/> when one cut in.</returns>
    private bool CutIn(OrbStack stack)
    {
        if (stack.TakeAbove(_current!.Priority) is not { } next)
        {
            return false;
        }

        Leave(OrbShowingEnd.Interrupted, "a higher priority cut in");
        ChangeTo(next);
        return true;
    }

    /// <summary>The showing on the orb is leaving: its hold is over, and it is let go once the orb no longer shows it.</summary>
    private void Leave(OrbShowingEnd end, string? reason)
    {
        OrbShowing current = _current!;
        TimeSpan held = _formed ? TimeSpan.FromSeconds(_stepStart - _formedAt) : TimeSpan.Zero;
        current.Note("releasing");
        _leaving = new Leaving(current, end, held, reason);
    }

    /// <summary>One figure becomes the next straight from where it is, its coin's turns and sway kept as they are now.</summary>
    private void ChangeTo(OrbShowing next)
    {
        _previous = Shown(_stepStart);
        _changeFrom = _stepStart;
        Begin(next);
    }

    /// <summary>The orb has let a showing go: it ends, and its caller is told.</summary>
    private void Let(Leaving? leaving)
    {
        if (leaving is { } gone)
        {
            gone.Showing.Finish(gone.End, gone.Held, gone.Reason);
            _leaving = null;
            Retire(gone.Showing.Figure);
        }
    }

    /// <summary>The stage takes a showing's figure: it is the stage's to dispose.</summary>
    private void Own(OrbFigure? figure)
    {
        if (figure is not null && !_owned.Contains(figure))
        {
            _owned.Add(figure);
        }
    }

    /// <summary>The orb has let a figure go: it is disposed at the first frame that no longer shows it.</summary>
    private void Retire(OrbFigure? figure)
    {
        if (figure is not null && _owned.Contains(figure) && !_retired.Contains(figure))
        {
            _retired.Add(figure);
        }
    }

    /// <summary>
    /// Disposes each retired figure this frame's pose no longer shows, as its figure or the one before it. The frame before,
    /// which may have shown it, has been drawn by the time this frame is advanced.
    /// </summary>
    private void Sweep(in OrbPose pose)
    {
        for (int index = _retired.Count - 1; index >= 0; index--)
        {
            OrbFigure figure = _retired[index];
            if (ReferenceEquals(pose.Figure, figure) || (pose.Previous is { } before && ReferenceEquals(before.Figure, figure)))
            {
                continue;
            }

            _retired.RemoveAt(index);
            _ = _owned.Remove(figure);
            figure.Dispose();
        }
    }

    /// <summary>
    /// The shell's next step: on along the boot show's opening while it plays (after a handoff from the jitter), then its own
    /// idle ring.
    /// </summary>
    private int ShellNext()
    {
        OrbEdge played = _shellGraph.Edges[_shellEdge];
        int next = _shellEdge + 1;
        bool chained = played.Clip != OrbClip.Idle && next < _shellGraph.Edges.Length && _shellGraph.Edges[next].Clip == played.Clip && _shellGraph.Edges[next].From == played.To;
        return chained ? next : _shellGraph.FindEdge(OrbClip.Idle, played.To);
    }

    private int Pick(int count) => Math.Min(count - 1, (int)(_walk.Next() * count));

    /// <summary>The boot show held at the jitter's first shared keyframe, waiting for a showing being made.</summary>
    /// <param name="Pose">The pose it holds.</param>
    /// <param name="Edge">The edge from the jitter into a figure it turns along.</param>
    /// <param name="From">The frame time it began to hold at.</param>
    private sealed record Held(OrbPose Pose, int Edge, double From);

    /// <summary>A showing whose hold is over, let go once the orb no longer shows it.</summary>
    private sealed record Leaving(OrbShowing Showing, OrbShowingEnd End, TimeSpan Held, string? Reason);
}
