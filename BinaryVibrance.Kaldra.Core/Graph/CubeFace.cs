namespace BinaryVibrance.Kaldra.Core.Graph;

/// <summary>
/// One face of a cube target, numbered as the array layer it occupies. The order is the one Vulkan, DirectX 12 and
/// WebGPU all share for a cube's layers — +X, −X, +Y, −Y, +Z, −Z — so a face's number is the same layer on every
/// backend, and a shader sampling the cube along a direction reads the face that direction's largest component names.
/// <see cref="Geometry.CubeFaceProjection"/> builds the view each face is rendered through.
/// </summary>
public enum CubeFace
{
	/// <summary>Layer 0: the face looking along +X.</summary>
	PositiveX,

	/// <summary>Layer 1: the face looking along −X.</summary>
	NegativeX,

	/// <summary>Layer 2: the face looking along +Y.</summary>
	PositiveY,

	/// <summary>Layer 3: the face looking along −Y.</summary>
	NegativeY,

	/// <summary>Layer 4: the face looking along +Z.</summary>
	PositiveZ,

	/// <summary>Layer 5: the face looking along −Z.</summary>
	NegativeZ,
}
