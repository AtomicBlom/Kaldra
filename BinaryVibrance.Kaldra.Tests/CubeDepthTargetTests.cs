using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Backend.Vulkan;
using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// Cube depth targets (<see cref="Domain.DepthCube"/>): six faces each rendered by a pass of its own, then sampled whole
/// by direction — an omnidirectional shadow map. The graph tests check the derivation (a clear per face, the validation
/// of faces written before the cube is read); the projection tests check <see cref="CubeFaceProjection"/> against the
/// cube layout the graphics APIs specify; the GPU test renders a quad into one quadrant of every face at a distance of
/// its own and reads it back along known directions, plainly and by comparison (from a fragment pass and from a compute
/// pass), on every available backend.
/// </summary>
[NotInParallel] // one GPU engine at a time
public class CubeDepthTargetTests
{
	// ── Declaration ──────────────────────────────────────────────────────────────────────────────────────────────────

	[Test]
	public void A_cube_needs_a_square_fixed_size_domain_and_a_32_bit_float_depth_format()
	{
		RenderGraph.Define(g =>
		{
			Should.Throw<NotSupportedException>(() => g.Screen.DepthCube("screen", Format.Depth32F));
			Should.Throw<NotSupportedException>(() => g.Domain("wide", 64, 32).DepthCube("wide", Format.Depth32F));
			Should.Throw<NotSupportedException>(() => g.Domain("msaa", 64, 64, samples: 4).DepthCube("msaa", Format.Depth32F));
			Should.Throw<ArgumentException>(() => g.Domain("colour", 64, 64).DepthCube("colour", Format.R32F));

			var cube = g.Domain("cube", 64, 64).DepthCube("cube", Format.Depth32F);
			cube.IsCube.ShouldBeTrue();
			cube.Layers.ShouldBe(6);
			cube.Face(CubeFace.NegativeY).ShouldBe(new DepthCubeFace(cube, CubeFace.NegativeY));
			Should.Throw<ArgumentOutOfRangeException>(() => cube.Face((CubeFace)6));
		});
	}

	// ── Derivation ───────────────────────────────────────────────────────────────────────────────────────────────────

	[Test]
	public void Each_face_clears_on_its_own_first_write_and_loads_on_a_later_one()
	{
		var plan = BarrierPlan.Derive(GraphSchedule.Derive(RenderGraph.Define(g =>
		{
			var cube = g.Domain("cube", 64, 64).DepthCube("cube", Format.Depth32F);
			foreach (var face in Enum.GetValues<CubeFace>())
				g.Pass($"face.{face}").WritesDepth(cube.Face(face));
			g.Pass("again.+X").WritesDepth(cube.Face(CubeFace.PositiveX));
			g.Pass("view").Samples(cube).Writes(g.Backbuffer);
			g.Present(g.Backbuffer);
		})));

		foreach (var face in Enum.GetValues<CubeFace>())
		{
			var attachment = plan.Passes.Single(p => p.Pass.Name == $"face.{face}").Attachments.Single();
			attachment.Layer.ShouldBe((int)face);
			attachment.Load.ShouldBe(LoadAction.Clear, $"{face}");
			attachment.DepthClear.ShouldBe(1f);
			attachment.Store.ShouldBe(StoreAction.Store, $"{face}");
		}
		var again = plan.Passes.Single(p => p.Pass.Name == "again.+X").Attachments.Single();
		again.Layer.ShouldBe((int)CubeFace.PositiveX);
		again.Load.ShouldBe(LoadAction.Load);
	}

	[Test]
	public void A_reversed_z_cube_clears_each_face_to_zero()
	{
		var plan = BarrierPlan.Derive(GraphSchedule.Derive(RenderGraph.Define(g =>
		{
			var cube = g.Domain("cube", 64, 64).DepthCube("cube", Format.Depth32F, clearDepth: 0f);
			foreach (var face in Enum.GetValues<CubeFace>())
				g.Pass($"face.{face}").WritesDepth(cube.Face(face));
			g.Pass("view").Samples(cube).Writes(g.Backbuffer);
			g.Present(g.Backbuffer);
		})));

		plan.Passes.Where(p => p.Pass.Name.StartsWith("face.", StringComparison.Ordinal))
			.Select(p => p.Attachments.Single().DepthClear)
			.ShouldAllBe(clear => clear == 0f);
	}

	[Test]
	public void Sampling_a_cube_before_every_face_is_written_names_the_missing_faces()
	{
		var error = Should.Throw<GraphValidationException>(() => GraphSchedule.Derive(RenderGraph.Define(g =>
		{
			var cube = g.Domain("cube", 64, 64).DepthCube("cube", Format.Depth32F);
			g.Pass("face.+X").WritesDepth(cube.Face(CubeFace.PositiveX));
			g.Pass("face.-Z").WritesDepth(cube.Face(CubeFace.NegativeZ));
			g.Pass("view").Samples(cube).Writes(g.Backbuffer);
			g.Present(g.Backbuffer);
		})));

		error.Message.ShouldContain("NegativeX, PositiveY, NegativeY, PositiveZ");
	}

	[Test]
	public void Testing_against_a_face_no_pass_wrote_is_refused()
	{
		var error = Should.Throw<GraphValidationException>(() => GraphSchedule.Derive(RenderGraph.Define(g =>
		{
			var domain = g.Domain("cube", 64, 64);
			var cube = domain.DepthCube("cube", Format.Depth32F);
			var colour = domain.Color("colour", Format.Rgba8Unorm);
			g.Pass("face.+X").WritesDepth(cube.Face(CubeFace.PositiveX));
			g.Pass("decal").Writes(colour).ReadsDepth(cube.Face(CubeFace.PositiveY));
			g.Pass("view").Samples(colour).Writes(g.Backbuffer);
			g.Present(g.Backbuffer);
		})));

		error.Message.ShouldContain("face PositiveY of cube 'cube'");
	}

	[Test]
	public void A_pass_renders_into_one_face_of_a_cube()
	{
		var error = Should.Throw<GraphValidationException>(() => GraphSchedule.Derive(RenderGraph.Define(g =>
		{
			var cube = g.Domain("cube", 64, 64).DepthCube("cube", Format.Depth32F);
			g.Pass("two").WritesDepth(cube.Face(CubeFace.PositiveX)).WritesDepth(cube.Face(CubeFace.NegativeX));
			g.Pass("view").Samples(cube).Writes(g.Backbuffer);
			g.Present(g.Backbuffer);
		})));

		error.Message.ShouldContain("more than one face of cube 'cube'");
	}

	[Test]
	public void A_pass_cannot_sample_the_cube_it_renders_a_face_of()
	{
		Should.Throw<GraphValidationException>(() => BarrierPlan.Derive(GraphSchedule.Derive(RenderGraph.Define(g =>
		{
			var cube = g.Domain("cube", 64, 64).DepthCube("cube", Format.Depth32F);
			foreach (var face in Enum.GetValues<CubeFace>())
				g.Pass($"face.{face}").WritesDepth(cube.Face(face));
			g.Pass("feedback").Samples(cube).WritesDepth(cube.Face(CubeFace.PositiveX));
			g.Pass("view").Samples(cube).Writes(g.Backbuffer);
			g.Present(g.Backbuffer);
		})))).Message.ShouldContain("both sampled and attached");
	}

	[Test]
	public void The_face_a_pass_renders_is_part_of_the_graph_hash()
	{
		static RenderGraph Graph(CubeFace first) => RenderGraph.Define(g =>
		{
			var cube = g.Domain("cube", 64, 64).DepthCube("cube", Format.Depth32F);
			g.Pass("a").WritesDepth(cube.Face(first));
			g.Pass("b").WritesDepth(cube.Face(first == CubeFace.PositiveX ? CubeFace.NegativeX : CubeFace.PositiveX));
			g.Present(g.Backbuffer);
		});

		Graph(CubeFace.PositiveX).Hash().ShouldNotBe(Graph(CubeFace.NegativeX).Hash());
		Graph(CubeFace.PositiveX).Hash().ShouldBe(Graph(CubeFace.PositiveX).Hash());
	}

	// ── Projection ───────────────────────────────────────────────────────────────────────────────────────────────────

	// The cube layout Vulkan, DirectX 12 and WebGPU share (the major-axis table): which face a direction reads, and its
	// texture coordinate there, v = 0 at row 0.
	private static (CubeFace Face, Vector2 Uv) SpecifiedTexel(Vector3 r)
	{
		var a = Vector3.Abs(r);
		var (face, sc, tc, ma) =
			a.X >= a.Y && a.X >= a.Z ? r.X > 0 ? (CubeFace.PositiveX, -r.Z, -r.Y, a.X) : (CubeFace.NegativeX, r.Z, -r.Y, a.X)
			: a.Y >= a.Z ? r.Y > 0 ? (CubeFace.PositiveY, r.X, r.Z, a.Y) : (CubeFace.NegativeY, r.X, -r.Z, a.Y)
			: r.Z > 0 ? (CubeFace.PositiveZ, r.X, -r.Y, a.Z) : (CubeFace.NegativeZ, -r.X, -r.Y, a.Z);
		return (face, new Vector2(0.5f * (sc / ma + 1f), 0.5f * (tc / ma + 1f)));
	}

	[Test]
	public void Each_face_projects_a_direction_to_the_texel_the_cube_layout_samples_it_from()
	{
		var light = new Vector3(0.75f, -1.5f, 2f);
		var projection = new CubeFaceProjection(light, near: 0.1f, far: 20f);
		Vector3[] directions =
		[
			new(1f, 0.5f, -0.25f), new(-1f, 0.3f, 0.6f), new(0.2f, 1f, -0.7f), new(-0.4f, -1f, 0.8f),
			new(0.6f, -0.3f, 1f), new(-0.5f, 0.45f, -1f), new(1f, -0.9f, 0.9f), new(0.1f, 0.2f, -1f),
		];

		foreach (var direction in directions)
		{
			var (face, uv) = SpecifiedTexel(direction);
			// Identity correction: the host's +Y-up NDC, which every backend's correction maps to texel row 0 at the top
			var clip = Vector4.Transform(new Vector4(light + direction * 3f, 1f), projection.ViewProjection(face, Matrix4x4.Identity));
			var ndc = new Vector2(clip.X, clip.Y) / clip.W;
			var projected = new Vector2(0.5f * (ndc.X + 1f), 0.5f * (1f - ndc.Y));
			projected.X.ShouldBe(uv.X, 1e-5f, $"{direction} on {face}");
			projected.Y.ShouldBe(uv.Y, 1e-5f, $"{direction} on {face}");
		}
	}

	[Test]
	public void The_depth_a_face_stores_is_the_depth_constants_sum()
	{
		var light = new Vector3(-2f, 0.5f, 1f);
		foreach (var reversed in new[] { false, true })
		{
			var projection = new CubeFaceProjection(light, near: 0.25f, far: 12f, reversedZ: reversed);
			foreach (var face in Enum.GetValues<CubeFace>())
			{
				foreach (var distance in new[] { 0.25f, 1f, 5f, 12f })
				{
					var point = light + CubeFaceProjection.Forward(face) * distance + CubeFaceProjection.Up(face) * (distance * 0.4f);
					var clip = Vector4.Transform(new Vector4(point, 1f), projection.ViewProjection(face, Matrix4x4.Identity));
					projection.DepthOf(point).ShouldBe(clip.Z / clip.W, 1e-5f, $"{face} at {distance}");
				}
			}
			projection.DepthOf(light + Vector3.UnitZ * 0.25f).ShouldBe(reversed ? 1f : 0f, 1e-5f);
			projection.DepthOf(light - Vector3.UnitY * 12f).ShouldBe(reversed ? 0f : 1f, 1e-5f);
		}
	}

	[Test]
	public void A_projection_needs_a_positive_near_plane_before_its_far_one()
	{
		Should.Throw<ArgumentOutOfRangeException>(() => new CubeFaceProjection(Vector3.Zero, 0f, 10f));
		Should.Throw<ArgumentOutOfRangeException>(() => new CubeFaceProjection(Vector3.Zero, 1f, 1f));
	}

	// ── On the GPU ───────────────────────────────────────────────────────────────────────────────────────────────────

	private const int CubeSize = 64;
	private const int ProbeCount = 30; // five per face
	private static readonly Vector3 Light = new(0.3f, -0.2f, 0.1f);

	// Face f's quad lies across the face's axis at this distance from the light, so each face stores a depth of its own.
	private static float QuadDistance(CubeFace face) => 1.5f + 0.5f * (int)face;

	// A point offset from the light along a face's axis by distance, and across it by (right, up) times that distance.
	private static Vector3 OnFace(CubeFace face, float distance, float right, float up)
	{
		var forward = CubeFaceProjection.Forward(face);
		var upAxis = CubeFaceProjection.Up(face);
		var rightAxis = Vector3.Cross(upAxis, forward);
		return Light + distance * (forward + right * rightAxis + up * upAxis);
	}

	// One quad per face, filling that face's upper-right quadrant (right and up 0.1 to 0.9 of the distance): seen from
	// the light it lies in its own face's frustum and no other's.
	private static (Vertex[] Vertices, uint[] Indices) Quads()
	{
		var vertices = new List<Vertex>();
		var indices = new List<uint>();
		foreach (var face in Enum.GetValues<CubeFace>())
		{
			var d = QuadDistance(face);
			var first = (uint)vertices.Count;
			foreach (var (right, up) in new[] { (0.1f, 0.1f), (0.9f, 0.1f), (0.9f, 0.9f), (0.1f, 0.9f) })
				vertices.Add(new Vertex(OnFace(face, d, right, up), -CubeFaceProjection.Forward(face), new Vector2(right, up), Vector4.UnitX));
			indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
		}
		return ([.. vertices], [.. indices]);
	}

	// Per face: 0 in front of the quad and 1 behind it, along a direction through it; then 2, 3 and 4 behind it along the
	// direction mirrored vertically, horizontally and both, which no quad covers — so a face stored upside down, or
	// mirrored, or swapped with another, puts the quad where a probe expects nothing.
	private static Vector3 Probe(int index)
	{
		var face = (CubeFace)(index / 5);
		var d = QuadDistance(face);
		return (index % 5) switch
		{
			0 => OnFace(face, 0.5f * d, 0.5f, 0.5f),
			1 => OnFace(face, 1.5f * d, 0.5f, 0.5f),
			2 => OnFace(face, 1.5f * d, 0.5f, -0.5f),
			3 => OnFace(face, 1.5f * d, -0.5f, 0.5f),
			_ => OnFace(face, 1.5f * d, -0.5f, -0.5f),
		};
	}

	[InlineArray(32)]
	private struct ProbePoints
	{
		private Vector4 _point;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct ProbeBlock
	{
		public Vector4 Light;
		public Vector4 Depth;
		public ProbePoints Points;
	}

	[Test]
	public void Six_face_passes_render_a_cube_a_later_pass_samples_by_direction()
	{
		var projection = new CubeFaceProjection(Light, near: 0.1f, far: 10f);
		var checkedOn = new List<string>();
		foreach (var backend in AvailableBackends())
		{
			using var engine = backend.Create(Surface.Offscreen(ProbeCount, 1), ProbeCount, 1, new EngineSettings());
			engine.DefineTechnique("cube.depth", new TechniqueDescriptor("cube_depth", HasVertexInput: true));
			engine.DefineTechnique("cube.probe", new TechniqueDescriptor("cube_probe"));
			engine.DefineTechnique("cube.shadow", new TechniqueDescriptor("cube_shadow_probe", SampleCompare: DepthCompare.LessOrEqual));
			engine.DefineTechnique("cube.shadow.compute", TechniqueDescriptor.Compute("cube_shadow_compute", sampleCompare: DepthCompare.LessOrEqual));
			var (vertices, indices) = Quads();
			var quads = engine.CreateMesh(vertices, indices);

			var faceViews = new ConstantsHandle[6];
			ConstantsHandle? probes = null;
			ResourceHandle? stored = null, lit = null, litInCompute = null;
			engine.SetGraph(RenderGraph.Define(g =>
			{
				var cube = g.Domain("lantern", CubeSize, CubeSize).DepthCube("lantern.depth", Format.Depth32F);
				foreach (var face in Enum.GetValues<CubeFace>())
				{
					var view = faceViews[(int)face] = g.Constants<Matrix4x4>($"lantern.{face}");
					g.Pass($"lantern.{face}").Reads(view).WritesDepth(cube.Face(face))
						.Draw(ctx => ctx.Draw(DrawCall.Create(quads, "cube.depth")));
				}

				probes = g.Constants<ProbeBlock>("probes");
				var probeDomain = g.Domain("probes", ProbeCount, 1);
				var plain = probeDomain.Color("stored", Format.R32F);
				var compared = probeDomain.Color("lit", Format.Rgba8Unorm);
				var probeBlock = probes;
				g.Pass("probe").Samples(cube).Reads(probeBlock).Writes(plain).Draw(ctx => ctx.FullScreen("cube.probe", cube));
				g.Pass("shadow").Samples(cube).Reads(probeBlock).Writes(compared).Draw(ctx => ctx.FullScreen("cube.shadow", cube));
				// The same comparison from compute, which has no derivatives: SampleCmpLevelZero into a storage image
				var computed = probeDomain.Color("lit.compute", Format.R32F);
				ResourceHandle[] cubeOnly = [cube];
				ResourceHandle[] computedOnly = [computed];
				g.Compute("shadow.compute").Samples(cube).Reads(probeBlock).ReadWrites(computed)
					.Dispatch(ctx => ctx.Dispatch("cube.shadow.compute", (1, 1, 1), default, cubeOnly, computedOnly));
				stored = g.Readback(plain);
				lit = g.Readback(compared);
				litInCompute = g.Readback(computed);
				g.Pass("view").Writes(g.Backbuffer).Draw(_ => { });
				g.Present(g.Backbuffer);
			}));

			foreach (var face in Enum.GetValues<CubeFace>())
				engine.Write(faceViews[(int)face], projection.ViewProjection(face, engine.ClipSpaceCorrection));
			var block = new ProbeBlock { Light = new Vector4(Light, 1f), Depth = new Vector4(projection.DepthConstants, 0f, 0f) };
			for (var i = 0; i < ProbeCount; i++)
				block.Points[i] = new Vector4(Probe(i), 1f);
			engine.Write(probes!, block);

			var inputs = new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 };
			for (var frame = 0; frame < 6; frame++) // a readback is a frame or two old by design
				engine.Render(inputs);

			var depths = MemoryMarshal.Cast<byte, float>(engine.Read(stored!));
			var shades = engine.Read(lit!);
			var computedShades = MemoryMarshal.Cast<byte, float>(engine.Read(litInCompute!));
			computedShades.Length.ShouldBe(ProbeCount, $"{backend.Name}: one R32F texel per probe from compute");
			depths.Length.ShouldBe(ProbeCount, $"{backend.Name}: one R32F texel per probe");
			shades.Length.ShouldBe(ProbeCount * 4, $"{backend.Name}: one RGBA8 texel per probe");
			for (var i = 0; i < ProbeCount; i++)
			{
				var face = (CubeFace)(i / 5);
				var throughQuad = i % 5 < 2;
				var expectedDepth = throughQuad ? projection.DepthOf(OnFace(face, QuadDistance(face), 0.5f, 0.5f)) : 1f;
				depths[i].ShouldBe(expectedDepth, 1e-4f, $"{backend.Name}: probe {i} ({face}, {(i % 5)}) sampled plainly");
				var shadowed = i % 5 == 1;
				var red = shades[i * 4];
				(shadowed ? red < 5 : red > 250).ShouldBeTrue($"{backend.Name}: probe {i} ({face}, {(i % 5)}) should be {(shadowed ? "shadowed" : "lit")}, red was {red}");
				var fromCompute = computedShades[i];
				(shadowed ? fromCompute < 0.02f : fromCompute > 0.98f).ShouldBeTrue($"{backend.Name}: probe {i} ({face}, {(i % 5)}) should be {(shadowed ? "shadowed" : "lit")} from compute, was {fromCompute}");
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
