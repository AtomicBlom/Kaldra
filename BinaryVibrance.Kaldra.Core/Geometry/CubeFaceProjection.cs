using System.Numerics;
using BinaryVibrance.Kaldra.Core.Graph;

namespace BinaryVibrance.Kaldra.Core.Geometry;

/// <summary>
/// The six views a cube target is rendered through from one point, and the depth each face stores — the maths of an
/// omnidirectional shadow map (a point light, a lantern), with nothing of a light in it. Build one from the point and
/// its near and far planes, draw face <c>f</c> of a <see cref="DepthCubeHandle"/> with <see cref="ViewProjection"/>,
/// and a shader that samples the cube along <c>p - Position</c> reads the depth this face stored for that direction.
/// <para>
/// <b>The convention.</b> Vulkan, DirectX 12 and WebGPU share one cube layout: layers in <see cref="CubeFace"/> order,
/// a direction reading the face its largest component names, and within a face, texel (0,0) at the corner the
/// direction (<see cref="Forward"/> − right + <see cref="Up"/>) points through. So each face looks along its axis with
/// the up vector <see cref="Up"/> gives (−Z for +Y, +Z for −Y, +Y for the rest) and right = up × forward, which makes
/// every face's view <em>left-handed</em>. Every backend's clip space is Y-up, rendering NDC +Y on texel row 0 — the way a
/// sampled texture reads it — so the same matrices are correct on every backend. <see cref="ViewProjection"/> composes the
/// engine's <c>ClipSpaceCorrection</c> (identity on every backend) as every other view-projection does.
/// </para>
/// <para>
/// <b>Winding.</b> A left-handed view mirrors a triangle's winding relative to a right-handed camera
/// (<c>Concepts.Camera</c>), so a technique that culls back faces through a camera culls the front faces here. Draw
/// the faces with <see cref="CullMode.None"/>, or with the opposite cull mode on purpose.
/// </para>
/// <para>
/// <b>Comparing a distance.</b> A face stores the projected depth of the nearest surface, and a point's depth on its
/// face depends only on the largest absolute component of <c>d = p - Position</c>:
/// <c>depth = DepthConstants.X + DepthConstants.Y / max(|d.x|, |d.y|, |d.z|)</c>. A shader computes that for the
/// fragment it shades and compares it with the cube sampled along <c>d</c> (a <c>SamplerCubeShadow</c> does the
/// comparison in the sampler); <see cref="DepthOf"/> is the same sum on the CPU.
/// </para>
/// </summary>
public readonly struct CubeFaceProjection
{
	/// <summary>The point every face looks out from.</summary>
	public Vector3 Position { get; }

	/// <summary>The near plane's distance along each face's axis.</summary>
	public float Near { get; }

	/// <summary>The far plane's distance along each face's axis.</summary>
	public float Far { get; }

	/// <summary>Whether depth runs 1 at the near plane to 0 at the far one (reversed-Z), to pair with a cube declared with
	/// <c>clearDepth: 0</c> and techniques testing <see cref="DepthCompare.GreaterOrEqual"/>.</summary>
	public bool ReversedZ { get; }

	/// <summary>
	/// The projection every face shares: a 90° square frustum, left-handed, depth in [0, 1] (or [1, 0] under
	/// <see cref="ReversedZ"/>). Compose it after a face's <see cref="View"/>.
	/// </summary>
	public Matrix4x4 Projection { get; }

	/// <summary>
	/// The two numbers that turn a distance along a face's axis into the depth that face stores:
	/// <c>depth = X + Y / axisDistance</c>, where the axis distance of a point is <c>max(|d.x|, |d.y|, |d.z|)</c> of its
	/// offset <c>d</c> from <see cref="Position"/>. Hand them to the shader that compares against the cube.
	/// </summary>
	public Vector2 DepthConstants => new(Projection.M33, Projection.M43);

	/// <summary>Build the views from <paramref name="position"/>, with depth between <paramref name="near"/> and <paramref name="far"/>.</summary>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="near"/> is not positive, or <paramref name="far"/> is not beyond it.</exception>
	public CubeFaceProjection(Vector3 position, float near, float far, bool reversedZ = false)
	{
		if (!(near > 0f))
			throw new ArgumentOutOfRangeException(nameof(near), near, "The near plane must be a positive distance.");
		if (!(far > near))
			throw new ArgumentOutOfRangeException(nameof(far), far, $"The far plane must lie beyond the near plane ({near}).");

		Position = position;
		Near = near;
		Far = far;
		ReversedZ = reversedZ;

		// clip = (x_view, y_view, a·z_view + b, z_view): a 90° field of view (cot 45° = 1) on a square face, and depth
		// a + b / z_view, which is 0 at the near plane and 1 at the far one, or the other way round when reversed.
		var range = far - near;
		var (a, b) = reversedZ ? (-near / range, near * far / range) : (far / range, -near * far / range);
		Projection = new Matrix4x4(
			1f, 0f, 0f, 0f,
			0f, 1f, 0f, 0f,
			0f, 0f, a, 1f,
			0f, 0f, b, 0f);
	}

	/// <summary>The direction <paramref name="face"/> looks along: its axis.</summary>
	public static Vector3 Forward(CubeFace face) => face switch
	{
		CubeFace.PositiveX => Vector3.UnitX,
		CubeFace.NegativeX => -Vector3.UnitX,
		CubeFace.PositiveY => Vector3.UnitY,
		CubeFace.NegativeY => -Vector3.UnitY,
		CubeFace.PositiveZ => Vector3.UnitZ,
		CubeFace.NegativeZ => -Vector3.UnitZ,
		_ => throw new ArgumentOutOfRangeException(nameof(face), face, "Not one of the six cube faces."),
	};

	/// <summary>
	/// The direction that is up in <paramref name="face"/>'s image — toward texel row 0 — as the cube layout every backend
	/// shares has it: −Z for the +Y face, +Z for the −Y face, +Y for the four around the sides.
	/// </summary>
	public static Vector3 Up(CubeFace face) => face switch
	{
		CubeFace.PositiveY => -Vector3.UnitZ,
		CubeFace.NegativeY => Vector3.UnitZ,
		CubeFace.PositiveX or CubeFace.NegativeX or CubeFace.PositiveZ or CubeFace.NegativeZ => Vector3.UnitY,
		_ => throw new ArgumentOutOfRangeException(nameof(face), face, "Not one of the six cube faces."),
	};

	/// <summary>
	/// The view <paramref name="face"/> is rendered through: from <see cref="Position"/>, looking along
	/// <see cref="Forward"/> with <see cref="Up"/> up and right = up × forward (left-handed — see the type's remarks).
	/// </summary>
	public Matrix4x4 View(CubeFace face)
	{
		var forward = Forward(face);
		var up = Up(face);
		var right = Vector3.Cross(up, forward);
		return new Matrix4x4(
			right.X, up.X, forward.X, 0f,
			right.Y, up.Y, forward.Y, 0f,
			right.Z, up.Z, forward.Z, 0f,
			-Vector3.Dot(right, Position), -Vector3.Dot(up, Position), -Vector3.Dot(forward, Position), 1f);
	}

	/// <summary>
	/// The matrix to draw <paramref name="face"/> with: <see cref="View"/> · <see cref="Projection"/> ·
	/// <paramref name="clipSpaceCorrection"/>, the engine's <c>IEngineClipSpace.ClipSpaceCorrection</c>. That correction is
	/// identity on every backend, whose Y-up clip space already puts the face in the layout a sampler reads; pass the engine's
	/// all the same, as every view-projection composes it.
	/// </summary>
	public Matrix4x4 ViewProjection(CubeFace face, Matrix4x4 clipSpaceCorrection) =>
		View(face) * Projection * clipSpaceCorrection;

	/// <summary>
	/// The depth the cube stores for a surface at <paramref name="point"/>, on whichever face it lands —
	/// <c>DepthConstants.X + DepthConstants.Y / max(|d.x|, |d.y|, |d.z|)</c> for <c>d = point - Position</c>. Meaningful
	/// between the near and far planes; a point outside them is clipped and never stored.
	/// </summary>
	public float DepthOf(Vector3 point)
	{
		var d = Vector3.Abs(point - Position);
		var axisDistance = MathF.Max(d.X, MathF.Max(d.Y, d.Z));
		return Projection.M33 + Projection.M43 / axisDistance;
	}
}
