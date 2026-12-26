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
/// Every level of every face of an uploaded texture reaches the place on the GPU it is sampled from. Each quarter of each
/// level of each face is painted a colour of its own, so a level, a face or some of a level's rows that went anywhere else
/// is read back as the colour of what it was. The biggest levels don't fit in one block of staging
/// (<see cref="StagingBlocks{T}.BlockBytes"/>), so they are copied in pieces, and the sizes are no powers of two, so rows
/// need padding where a graphics API asks for a row pitch.
/// <para>
/// GPU-gated: SKIPPED when no backend is available. How <see cref="TextureData"/> lays the levels out is
/// <see cref="TextureDataTests"/>' to check.
/// </para>
/// </summary>
[NotInParallel] // one GPU engine at a time, and KaldraLog.Sink is process-wide
public class TextureLevelTests
{
	private const int Quarters = 4;

	[Test]
	public void Every_level_of_a_mipped_texture_is_sampled_from_its_place()
	{
		const int width = 1500, height = 1100;
		var data = TextureData.FromRgba8(width, height, new byte[width * height * 4], TextureFormat.Rgba8Unorm);
		Check(data, "level_probe", static (_, u, v) => new Vector3(u, v, 0f));
	}

	[Test]
	public void Every_level_of_every_face_of_a_mipped_cube_is_sampled_from_its_place()
	{
		const int size = 1200;
		var data = TextureData.FromCubeFaces(size, new byte[6 * size * size * 4], TextureFormat.Rgba8Unorm);
		Check(data, "cube_level_probe", Direction);
	}

	// The direction that reads a face at a texture coordinate, v = 0 at row 0: the major-axis table the graphics APIs
	// share, read backwards.
	private static Vector3 Direction(int face, float u, float v)
	{
		var (s, t) = ((2f * u) - 1f, (2f * v) - 1f);
		return (CubeFace)face switch
		{
			CubeFace.PositiveX => new Vector3(1f, -t, -s),
			CubeFace.NegativeX => new Vector3(-1f, -t, s),
			CubeFace.PositiveY => new Vector3(s, 1f, t),
			CubeFace.NegativeY => new Vector3(s, -1f, -t),
			CubeFace.PositiveZ => new Vector3(s, -t, 1f),
			_ => new Vector3(-s, -t, -1f),
		};
	}

	private static byte[] Colour(int face, int level, int quarter) => [(byte)(20 + (face * 40)), (byte)(20 + (level * 20)), (byte)(20 + (quarter * 60)), 255];

	// Which quarter of a level a texel is in: 0 and 1 along the top, 2 and 3 below. A level one texel across has no
	// further half that way.
	private static int QuarterOf(int x, int y, MipLevel level) =>
		(level.Width > 1 && x >= level.Width / 2 ? 1 : 0) + (level.Height > 1 && y >= level.Height / 2 ? 2 : 0);

	private static void Paint(TextureData data)
	{
		for (var i = 0; i < data.Levels.Count; i++)
		{
			var level = data.Levels[i];
			var texels = MemoryMarshal.Cast<byte, uint>(level.Pixels.AsSpan());
			for (var y = 0; y < level.Height; y++)
			{
				for (var x = 0; x < level.Width; x++)
					texels[(y * level.Width) + x] = MemoryMarshal.Read<uint>(Colour(i / data.Descriptor.MipLevels, i % data.Descriptor.MipLevels, QuarterOf(x, y, level)));
			}
		}
	}

	// Upload the texture, sample the middle of every quarter of every level of every face, and expect each one's colour.
	private static void Check(TextureData data, string shader, Func<int, float, float, Vector3> at)
	{
		data.Levels[0].Pixels.Length.ShouldBeGreaterThan(StagingBlocks<int>.BlockBytes, "The first level should take more than one piece to stage.");
		Paint(data);

		var probes = data.Levels.Count * Quarters;
		var (vertices, indices) = Quads(data, probes, at);
		foreach (var backend in AvailableBackends())
		{
			var errors = new List<string>();
			var previous = KaldraLog.Sink;
			KaldraLog.Sink = (level, message) =>
			{
				if (level == KaldraLogLevel.Error)
					lock (errors) errors.Add(message);
			};
			byte[] read;
			try
			{
				// Scoped so the engine is disposed inside the capture: DirectX 12 reports its debug layer's tally on teardown.
				using (var engine = backend.Create(Surface.Offscreen(probes, 1), probes, 1, new EngineSettings()))
				{
					engine.DefineTechnique("probe", new TechniqueDescriptor(shader, HasVertexInput: true));
					var quads = engine.CreateMesh(vertices, indices);
					var material = engine.CreateMaterial(engine.CreateTexture(data));
					ResourceHandle? result = null;
					engine.SetGraph(RenderGraph.Define(g =>
					{
						var probed = g.Domain("probes", probes, 1).Color("probed", Format.Rgba8Unorm);
						g.Pass("probe").Writes(probed).Draw(ctx => ctx.Draw(DrawCall.Create(quads, "probe") with { Material = material }));
						result = g.Readback(probed);
						g.Pass("view").Writes(g.Backbuffer).Draw(_ => { });
						g.Present(g.Backbuffer);
					}));

					for (var frame = 0; frame < 6; frame++) // a readback is a frame or two old by design
						engine.Render(new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 });
					read = engine.Read(result!).ToArray();
				}
			}
			finally
			{
				KaldraLog.Sink = previous;
			}

			read.Length.ShouldBe(probes * 4, $"{backend.Name}: one RGBA8 texel per probe");
			for (var i = 0; i < probes; i++)
			{
				var (face, mip, quarter) = Probed(data, i);
				var level = data.Levels[i / Quarters];
				var (u, v) = MiddleOf(quarter);
				var expected = Colour(face, mip, QuarterOf((int)(u * level.Width), (int)(v * level.Height), level));
				read[(i * 4)..((i + 1) * 4)].ShouldBe(expected, $"{backend.Name}: quarter {quarter} of the {level.Width}×{level.Height} level {mip} of face {face}");
			}
			errors.ShouldBeEmpty($"{backend.Name}: uploading and sampling the texture should leave the validation layer silent.");
		}
	}

	private static (int Face, int Mip, int Quarter) Probed(TextureData data, int probe)
	{
		var level = probe / Quarters;
		return (level / data.Descriptor.MipLevels, level % data.Descriptor.MipLevels, probe % Quarters);
	}

	private static (float U, float V) MiddleOf(int quarter) => (0.25f + (0.5f * (quarter & 1)), 0.25f + (0.5f * (quarter >> 1)));

	// A quad over each probe's own pixel of the one row, its normal saying where to sample and its uv.x which level.
	private static (Vertex[] Vertices, uint[] Indices) Quads(TextureData data, int probes, Func<int, float, float, Vector3> at)
	{
		var vertices = new List<Vertex>();
		var indices = new List<uint>();
		for (var i = 0; i < probes; i++)
		{
			var (face, mip, quarter) = Probed(data, i);
			var (u, v) = MiddleOf(quarter);
			var (left, right) = ((2f * i / probes) - 1f, (2f * (i + 1) / probes) - 1f);
			var first = (uint)vertices.Count;
			foreach (var (x, y) in new[] { (left, -1f), (right, -1f), (right, 1f), (left, 1f) })
				vertices.Add(new Vertex(new Vector3(x, y, 0.5f), at(face, u, v), new Vector2(mip, 0f), Vector4.UnitX));
			indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
		}
		return ([.. vertices], [.. indices]);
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
