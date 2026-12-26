namespace BinaryVibrance.Kaldra.Core.Materials;

/// <summary>
/// What a texture is made of, and so how a shader samples it. A texture and the sampler that reads it must have the
/// same shape: the engine refuses a pair that doesn't, naming both.
/// </summary>
public enum TextureShape
{
	/// <summary>One image. A shader reads it with <c>Sampler2D</c>, by <c>(u, v)</c>.</summary>
	Flat,

	/// <summary>
	/// Many images of one size, picked by a whole number. A shader reads it with <c>Sampler2DArray</c>, by
	/// <c>(u, v, layer)</c>. A layer never blends with its neighbour, and repeats, clamps and has its mips by itself: a
	/// tile set, or a set of sprites.
	/// </summary>
	Array,

	/// <summary>
	/// Six square images, the faces of a cube in the order +X, −X, +Y, −Y, +Z, −Z. A shader reads it with
	/// <c>SamplerCube</c>, by direction.
	/// </summary>
	Cube,

	/// <summary>
	/// One image with depth. A shader reads it with <c>Sampler3D</c>, by <c>(u, v, w)</c>, each from 0 to 1, and a linear
	/// filter blends across depth as it does across the other two: a colour-grading table, noise, fog.
	/// </summary>
	Volume,
}
