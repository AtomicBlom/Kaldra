namespace BinaryVibrance.Kaldra.Core.Graph;

/// <summary>
/// A cube depth target: six square depth faces in one image — the shape of an omnidirectional (point-light) shadow map.
/// Declared with <see cref="Domain.DepthCube"/>. A pass renders into one face at a time, named with
/// <see cref="Face"/> (<c>.WritesDepth(cube.Face(CubeFace.PositiveX))</c>); a later pass samples the whole cube by
/// direction (<c>.Samples(cube)</c>, a Slang <c>SamplerCube</c> or <c>SamplerCubeShadow</c>).
/// <para>
/// Each face is its own first write: the engine clears a face to <see cref="ClearDepth"/> when the first pass to write
/// that face begins, so six face passes each start from the far plane. A pass that samples the cube must come after a
/// write to every face — an unwritten face holds undefined depth, and derivation refuses the graph rather than sample
/// it.
/// </para>
/// </summary>
public sealed class DepthCubeHandle : ResourceHandle, ITextureHandle
{
	/// <summary>
	/// The value the engine clears each face to before the first pass writes it: 1 (the far plane) for a conventional
	/// depth buffer, 0 for reversed-Z, which must be paired with a reversed projection
	/// (<see cref="Geometry.CubeFaceProjection"/> with <c>reversedZ: true</c>) and a
	/// <see cref="DepthCompare.GreaterOrEqual"/> test on the techniques that draw into it.
	/// </summary>
	public float ClearDepth { get; }

	/// <summary>
	/// When true the engine skips the clear on each face's first write (<c>LoadOp.DontCare</c>). Only correct when the
	/// first pass to write each face covers every pixel of it.
	/// </summary>
	public bool NoClear { get; }

	internal DepthCubeHandle(int id, string name, Format format, Domain domain, float clearDepth, bool noClear)
		: base(id, name, format, ResourceKind.Depth, domain, scale: 1f, count: 1, byteSize: 0, isCube: true)
	{
		ClearDepth = clearDepth;
		NoClear = noClear;
	}

	/// <summary>One face of this cube, for a pass to render into with <c>.WritesDepth</c> or test against with <c>.ReadsDepth</c>.</summary>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="face"/> is not one of the six named faces.</exception>
	public DepthCubeFace Face(CubeFace face)
	{
		if (face is < CubeFace.PositiveX or > CubeFace.NegativeZ)
			throw new ArgumentOutOfRangeException(nameof(face), face, $"'{Name}' has six faces, numbered 0 to 5; {(int)face} is not one of them.");
		return new DepthCubeFace(this, face);
	}
}
