namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// What a frame draws into, from <see cref="IMetalPresentTarget.Acquire"/>: the texture, the drawable that presents it
/// (zero when the target presents nothing), and whether a blit can copy the texture out, which a capture needs.
/// </summary>
internal readonly record struct MetalFrameImage(nint Texture, nint Drawable, bool Readable);
