namespace BinaryVibrance.Kaldra.Core.Materials;

/// <summary>
/// A rectangle of an image's texels, counted from its top left corner as its rows are: what a part of a texture is
/// written by (<see cref="Hosting.IEngine.UpdateTexture(Texture, TextureRegion, ReadOnlySpan{byte})"/>).
/// </summary>
/// <param name="X">The leftmost column.</param>
/// <param name="Y">The topmost row.</param>
/// <param name="Width">How many columns.</param>
/// <param name="Height">How many rows.</param>
public readonly record struct TextureRegion(int X, int Y, int Width, int Height);
