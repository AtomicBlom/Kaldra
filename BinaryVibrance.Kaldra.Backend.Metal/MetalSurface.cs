namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// What a host hands <see cref="MetalBackend.Create"/>: the <c>CAMetalLayer</c> the engine presents into, by its
/// Objective-C handle (a UIView's or NSView's layer). The host keeps the layer alive for the engine's lifetime and sizes
/// the engine in the layer's pixels, not points.
/// </summary>
public sealed class MetalSurface(nint layer)
{
	/// <summary>The <c>CAMetalLayer</c>'s handle.</summary>
	public nint Layer { get; } = layer != 0 ? layer : throw new ArgumentException("A Metal surface needs a CAMetalLayer.", nameof(layer));
}
