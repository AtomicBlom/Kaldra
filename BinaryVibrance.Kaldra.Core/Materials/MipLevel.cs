namespace BinaryVibrance.Kaldra.Core.Materials;

/// <summary>
/// One level of a texture's mip chain, tightly packed: rows without padding, and in a volume its slices one after the
/// other. The backend re-pads to its own row-pitch rules on upload.
/// </summary>
/// <param name="Width">Level width in texels.</param>
/// <param name="Height">Level height in texels.</param>
/// <param name="Pixels">The texels in the texture's format, row by row (length == <c>Width*Height*Depth</c> texels).</param>
/// <param name="Depth">Level depth in texels: 1 for all but a volume.</param>
public readonly record struct MipLevel(int Width, int Height, byte[] Pixels, int Depth = 1);
