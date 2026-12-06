// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// The frames thread's GLES bindings of one browser layer's pictures on the draw context: each picture's draw-device texture
/// is bound once (<see cref="WindowsGpuContext.BindTexture"/>) and kept while the layer's slot holds that picture; a picture
/// the main thread made again is bound anew and the old binding released. Only the frames thread uses it, with the draw
/// context current.
/// </summary>
internal sealed class DrawnPictures
{
    private readonly WindowsPicture?[] _sources = new WindowsPicture?[LayerPictures.Count];
    private readonly GlPicture?[] _bound = new GlPicture?[LayerPictures.Count];

    /// <summary>Returns a picture's binding, binding it first when the slot holds a picture not bound yet.</summary>
    /// <param name="context">The draw context, current on the calling thread.</param>
    /// <param name="picture">The slot, 0 to <see cref="LayerPictures.Count"/> - 1.</param>
    /// <param name="source">The picture the slot holds now.</param>
    /// <returns>The binding.</returns>
    internal GlPicture Bind(WindowsGpuContext context, int picture, WindowsPicture source)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(source);
        if (ReferenceEquals(_sources[picture], source) && _bound[picture] is { } bound)
        {
            return bound;
        }

        Unbind(context, picture);
        GlPicture made = context.BindTexture(source.Drawn);
        _sources[picture] = source;
        _bound[picture] = made;
        return made;
    }

    /// <summary>Releases every binding, as drawing ends.</summary>
    /// <param name="context">The draw context, current on the calling thread.</param>
    internal void Release(WindowsGpuContext context)
    {
        for (int picture = 0; picture < _bound.Length; picture++)
        {
            Unbind(context, picture);
        }
    }

    private void Unbind(WindowsGpuContext context, int picture)
    {
        if (_bound[picture] is { } bound)
        {
            context.ReleasePicture(bound);
        }

        _bound[picture] = null;
        _sources[picture] = null;
    }
}
