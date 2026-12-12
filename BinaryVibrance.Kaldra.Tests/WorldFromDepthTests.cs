using System.Numerics;
using System.Runtime.InteropServices;
using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Backend.Vulkan;
using BinaryVibrance.Kaldra.Concepts;
using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// Rebuilding a pixel's world position from a depth target: <c>kaldraWorldFromDepth</c> (imported from
/// <c>kaldra_depth.module.slang</c>) and <c>KALDRA_UV_TO_CLIP</c> (in <c>kaldra_platform.module.slang</c>), fed
/// <see cref="Camera.InverseViewProjection"/>. The GPU test renders a tilted plane's depth, rebuilds every pixel's position
/// from it in a fullscreen pass, in a fullscreen pass whose shader names a constant buffer <c>mul</c>, and in a compute
/// pass, and holds each to where the pixel's ray meets the plane, computed on the CPU from the camera's own +Y-up NDC — so
/// a backend whose viewport put clip space the other way up, or a macro whose uv flip disagreed with it, would put the
/// plane upside down, metres off.
/// </summary>
[NotInParallel] // one GPU engine at a time
public class WorldFromDepthTests
{
	[Test]
	public void The_inverse_view_projection_undoes_the_corrected_view_projection()
	{
		// No backend reports this correction, but it is not identity, so the inverse is seen to undo the correction too.
		var flip = Matrix4x4.CreateScale(1f, -1f, 1f);
		var camera = new Camera(new FixedClipSpace(flip))
			.LookAt(new Vector3(2f, 5f, -4f), new Vector3(0.5f, 0f, 1f))
			.Perspective(MathF.PI / 3f, 1.5f, 0.5f, 100f);

		var product = camera.ViewProjection * camera.InverseViewProjection;
		for (var row = 0; row < 4; row++)
		{
			for (var column = 0; column < 4; column++)
				product[row, column].ShouldBe(row == column ? 1f : 0f, 1e-4f, $"[{row},{column}]");
		}
	}

	[Test]
	public void A_view_projection_with_no_inverse_is_refused()
	{
		var camera = new Camera { Projection = new Matrix4x4() };
		Should.Throw<InvalidOperationException>(() => camera.InverseViewProjection).Message.ShouldContain("no inverse");
	}

	private sealed class FixedClipSpace(Matrix4x4 correction) : IEngineClipSpace
	{
		public Matrix4x4 ClipSpaceCorrection => correction;
	}

	// ── On the GPU ───────────────────────────────────────────────────────────────────────────────────────────────────

	// Wider than tall and not a multiple of the compute group, so a swapped axis or an unguarded edge thread shows.
	private const int Width = 12;
	private const int Height = 8;
	private static readonly Vector3 Eye = new(0f, 10f, -5f);
	private static readonly Vector3 PlaneNormal = Vector3.Normalize(new Vector3(0.2f, 1f, 0.15f)); // through the origin

	// Looks down at the plane steeply enough that every pixel's ray meets it within the far plane.
	private static Camera CameraFor(IEngineClipSpace? clipSpace) => new Camera(clipSpace)
		.LookAt(Eye, Vector3.Zero)
		.Perspective(MathF.PI / 3f, (float)Width / Height, 0.5f, 100f);

	// A quad on the plane, far wider than the view.
	private static (Vertex[] Vertices, uint[] Indices) Plane()
	{
		var across = Vector3.Normalize(Vector3.Cross(PlaneNormal, Vector3.UnitZ));
		var along = Vector3.Cross(across, PlaneNormal);
		var tangent = new Vector4(across, 1f);
		Vertex Corner(float a, float b) => new(200f * (a * across + b * along), PlaneNormal, new Vector2(a, b), tangent);
		return ([Corner(-1f, -1f), Corner(1f, -1f), Corner(1f, 1f), Corner(-1f, 1f)], [0, 1, 2, 0, 2, 3]);
	}

	// Where pixel (x, y)'s ray meets the plane, and the depth that point projects to. Row 0 is the top on every backend,
	// so the pixel's NDC here is the camera's own (+Y up), with no clip-space correction.
	private static (Vector3 World, float Depth) Expected(int x, int y)
	{
		var viewProjection = CameraFor(null).ViewProjection;
		Matrix4x4.Invert(viewProjection, out var inverse).ShouldBeTrue();
		var ndc = new Vector2(2f * (x + 0.5f) / Width - 1f, 1f - 2f * (y + 0.5f) / Height);
		var near = Unproject(new Vector4(ndc, 0f, 1f), inverse);
		var far = Unproject(new Vector4(ndc, 1f, 1f), inverse);
		var direction = far - near;
		var world = near - direction * (Vector3.Dot(PlaneNormal, near) / Vector3.Dot(PlaneNormal, direction));
		var clip = Vector4.Transform(new Vector4(world, 1f), viewProjection);
		return (world, clip.Z / clip.W);
	}

	private static Vector3 Unproject(Vector4 clip, Matrix4x4 inverse)
	{
		var world = Vector4.Transform(clip, inverse);
		return new Vector3(world.X, world.Y, world.Z) / world.W;
	}

	[Test]
	public void A_fullscreen_pass_and_a_compute_pass_rebuild_world_positions_from_depth()
	{
		var checkedOn = new List<string>();
		foreach (var backend in AvailableBackends())
		{
			using var engine = backend.Create(Surface.Offscreen(Width, Height), Width, Height, new EngineSettings());
			engine.DefineTechnique("plane.depth", new TechniqueDescriptor("cube_depth", HasVertexInput: true));
			engine.DefineTechnique("world.fullscreen", new TechniqueDescriptor("world_from_depth"));
			engine.DefineTechnique("world.shadowed", new TechniqueDescriptor("world_from_depth_shadowed"));
			engine.DefineTechnique("world.compute", TechniqueDescriptor.Compute("world_from_depth_compute"));
			var (vertices, indices) = Plane();
			var plane = engine.CreateMesh(vertices, indices);

			ConstantsHandle? viewProjection = null, inverse = null;
			ResourceHandle? positions = null, shadowedPositions = null, x = null, y = null, z = null;
			engine.SetGraph(RenderGraph.Define(g =>
			{
				var domain = g.Domain("view", Width, Height);
				var depth = domain.Depth("depth", Format.Depth32F);
				var rebuilt = domain.Color("positions", Format.Rgba32F);
				var shadowed = domain.Color("positions.shadowed", Format.Rgba32F);
				var worldX = domain.Color("world.x", Format.R32F);
				var worldY = domain.Color("world.y", Format.R32F);
				var worldZ = domain.Color("world.z", Format.R32F);
				var forward = viewProjection = g.Constants<Matrix4x4>("view.projection");
				var backward = inverse = g.Constants<Matrix4x4>("view.inverse");
				ResourceHandle[] sampled = [depth];
				ResourceHandle[] storage = [worldX, worldY, worldZ];

				g.Pass("depth").Reads(forward).WritesDepth(depth).Draw(ctx => ctx.Draw(DrawCall.Create(plane, "plane.depth")));
				g.Pass("fullscreen").Samples(depth).Reads(backward).Writes(rebuilt)
					.Draw(ctx => ctx.FullScreen("world.fullscreen", depth));
				// The same pass through a shader whose constant buffer is named mul, hiding the built-in in that shader
				g.Pass("shadowed").Samples(depth).Reads(backward).Writes(shadowed)
					.Draw(ctx => ctx.FullScreen("world.shadowed", depth));
				g.Compute("compute").Samples(depth).Reads(backward).ReadWrites(worldX, worldY, worldZ)
					.Dispatch(ctx => ctx.Dispatch("world.compute", ((Width + 7) / 8, (Height + 7) / 8, 1), default, sampled, storage));
				positions = g.Readback(rebuilt);
				shadowedPositions = g.Readback(shadowed);
				x = g.Readback(worldX);
				y = g.Readback(worldY);
				z = g.Readback(worldZ);
				g.Pass("view").Writes(g.Backbuffer).Draw(_ => { });
				g.Present(g.Backbuffer);
			}));

			var camera = CameraFor(engine);
			engine.Write(viewProjection!, camera.ViewProjection);
			engine.Write(inverse!, camera.InverseViewProjection);

			var inputs = new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 };
			for (var frame = 0; frame < 6; frame++) // a readback is a frame or two old by design
				engine.Render(inputs);

			var fullscreen = MemoryMarshal.Cast<byte, Vector4>(engine.Read(positions!));
			var fullscreenShadowed = MemoryMarshal.Cast<byte, Vector4>(engine.Read(shadowedPositions!));
			var computedX = MemoryMarshal.Cast<byte, float>(engine.Read(x!));
			var computedY = MemoryMarshal.Cast<byte, float>(engine.Read(y!));
			var computedZ = MemoryMarshal.Cast<byte, float>(engine.Read(z!));
			fullscreen.Length.ShouldBe(Width * Height, $"{backend.Name}: one Rgba32F texel per pixel");
			fullscreenShadowed.Length.ShouldBe(Width * Height, $"{backend.Name}: one Rgba32F texel per pixel");
			computedX.Length.ShouldBe(Width * Height, $"{backend.Name}: one R32F texel per pixel");
			for (var row = 0; row < Height; row++)
			{
				for (var column = 0; column < Width; column++)
				{
					var i = row * Width + column;
					var (world, depth) = Expected(column, row);
					// The depth target holds 24 significant bits of a value near 1, which is centimetres at this range
					var tolerance = 0.002f + 0.0005f * Vector3.Distance(Eye, world);
					var at = $"{backend.Name}: pixel ({column}, {row})";
					fullscreen[i].W.ShouldBe(depth, 1e-5f, $"{at}: the depth the fullscreen pass read");
					Vector3.Distance(new Vector3(fullscreen[i].X, fullscreen[i].Y, fullscreen[i].Z), world)
						.ShouldBeLessThan(tolerance, $"{at}: fullscreen rebuilt {fullscreen[i]}, the ray meets the plane at {world}");
					Vector3.Distance(new Vector3(fullscreenShadowed[i].X, fullscreenShadowed[i].Y, fullscreenShadowed[i].Z), world)
						.ShouldBeLessThan(tolerance, $"{at}: the shader naming a buffer mul rebuilt {fullscreenShadowed[i]}, the ray meets the plane at {world}");
					Vector3.Distance(new Vector3(computedX[i], computedY[i], computedZ[i]), world)
						.ShouldBeLessThan(tolerance, $"{at}: compute rebuilt ({computedX[i]}, {computedY[i]}, {computedZ[i]}), the ray meets the plane at {world}");
				}
			}
			checkedOn.Add(backend.Name);
		}
		Console.WriteLine($"Checked: {string.Join(", ", checkedOn)}");
	}

	private static List<IRenderBackend> AvailableBackends()
	{
		_ = new VulkanEngineSettings();
		_ = new DirectX12EngineSettings();
		if (Backends.Available.Count == 0)
			throw new TUnit.Core.Exceptions.SkipTestException("No GPU backend is available on this box (Backends.Available is empty).");
		return [.. Backends.Available];
	}
}
