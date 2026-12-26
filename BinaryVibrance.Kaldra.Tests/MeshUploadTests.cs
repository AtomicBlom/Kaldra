using System.Numerics;
using System.Runtime.InteropServices;
using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Backend.Vulkan;
using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// A mesh too big to be staged in one piece still arrives whole. A finely divided sloping sheet fills the view, so a piece
/// of its vertices or of its indices that went missing, or went to the wrong place, is a hole in the depth it draws.
/// GPU-gated — SKIPPED when no backend is available.
/// </summary>
[NotInParallel] // one GPU engine at a time, and KaldraLog.Sink is process-wide
public class MeshUploadTests
{
	private const int Size = 64;
	private const int Divisions = 512;

	// The sheet's height at a place in clip space.
	private static float Slope(float x, float y) => 0.5f + (0.2f * x) + (0.1f * y);

	private static (Vertex[] Vertices, uint[] Indices) Sheet()
	{
		const int across = Divisions + 1;
		var vertices = new Vertex[across * across];
		for (var row = 0; row < across; row++)
		{
			for (var column = 0; column < across; column++)
			{
				var (x, y) = ((2f * column / Divisions) - 1f, (2f * row / Divisions) - 1f);
				vertices[(row * across) + column] = new Vertex(new Vector3(x, y, Slope(x, y)), Vector3.UnitZ, new Vector2(x, y), Vector4.UnitX);
			}
		}

		var indices = new uint[Divisions * Divisions * 6];
		var next = 0;
		for (var row = 0u; row < Divisions; row++)
		{
			for (var column = 0u; column < Divisions; column++)
			{
				var corner = (row * across) + column;
				foreach (var index in (ReadOnlySpan<uint>)[corner, corner + 1, corner + across + 1, corner, corner + across + 1, corner + across])
					indices[next++] = index;
			}
		}
		return (vertices, indices);
	}

	[Test]
	public void A_mesh_bigger_than_a_piece_of_staging_arrives_whole()
	{
		var (vertices, indices) = Sheet();
		MemoryMarshal.AsBytes(vertices.AsSpan()).Length.ShouldBeGreaterThan(StagingBlocks<int>.BlockBytes);
		MemoryMarshal.AsBytes(indices.AsSpan()).Length.ShouldBeGreaterThan(StagingBlocks<int>.BlockBytes);

		foreach (var backend in AvailableBackends())
		{
			var errors = new List<string>();
			var previous = KaldraLog.Sink;
			KaldraLog.Sink = (level, message) =>
			{
				if (level == KaldraLogLevel.Error)
					lock (errors) errors.Add(message);
			};
			Vector4[] rebuilt;
			try
			{
				rebuilt = Draw(backend, vertices, indices);
			}
			finally
			{
				KaldraLog.Sink = previous;
			}

			rebuilt.Length.ShouldBe(Size * Size, $"{backend.Name}: one Rgba32F texel per pixel");
			for (var i = 0; i < rebuilt.Length; i++)
			{
				var (x, y) = ((2f * ((i % Size) + 0.5f) / Size) - 1f, 1f - (2f * ((i / Size) + 0.5f) / Size));
				var drawn = new Vector3(rebuilt[i].X, rebuilt[i].Y, rebuilt[i].Z);
				Vector3.Distance(drawn, new Vector3(x, y, Slope(x, y))).ShouldBeLessThan(1e-3f, $"{backend.Name}: pixel ({i % Size}, {i / Size}) shows {drawn}");
			}
			errors.ShouldBeEmpty($"{backend.Name}: uploading a mesh in pieces should leave the validation layer silent.");
		}
	}

	// Where each pixel's part of the mesh is, rebuilt from the depth it drew.
	private static Vector4[] Draw(IRenderBackend backend, Vertex[] vertices, uint[] indices)
	{
		using var engine = backend.Create(Surface.Offscreen(Size, Size), Size, Size, new EngineSettings());
		engine.DefineTechnique("sheet.depth", new TechniqueDescriptor("cube_depth", HasVertexInput: true));
		engine.DefineTechnique("world", new TechniqueDescriptor("world_from_depth"));
		var mesh = engine.CreateMesh(vertices, indices);

		ConstantsHandle? viewProjection = null, inverse = null;
		ResourceHandle? positions = null;
		engine.SetGraph(RenderGraph.Define(g =>
		{
			var domain = g.Domain("view", Size, Size);
			var depth = domain.Depth("depth", Format.Depth32F);
			var world = domain.Color("positions", Format.Rgba32F);
			var forward = viewProjection = g.Constants<Matrix4x4>("view.projection");
			var backward = inverse = g.Constants<Matrix4x4>("view.inverse");
			g.Pass("depth").Reads(forward).WritesDepth(depth).Draw(ctx => ctx.Draw(DrawCall.Create(mesh, "sheet.depth")));
			g.Pass("world").Samples(depth).Reads(backward).Writes(world).Draw(ctx => ctx.FullScreen("world", depth));
			positions = g.Readback(world);
			g.Pass("view").Writes(g.Backbuffer).Draw(_ => { });
			g.Present(g.Backbuffer);
		}));

		// The mesh is in clip space already, but for what the backend's differs from the engine's.
		Matrix4x4.Invert(engine.ClipSpaceCorrection, out var back).ShouldBeTrue();
		engine.Write(viewProjection!, engine.ClipSpaceCorrection);
		engine.Write(inverse!, back);

		var inputs = new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 };
		for (var frame = 0; frame < 6; frame++) // a readback is a frame or two old by design
			engine.Render(inputs);
		return MemoryMarshal.Cast<byte, Vector4>(engine.Read(positions!)).ToArray();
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
