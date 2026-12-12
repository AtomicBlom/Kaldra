using System.Runtime.InteropServices;
using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Backend.Vulkan;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// Dispatching a compute technique over an image (<c>ctx.Dispatch(technique, over, groupSize, …)</c>): the group
/// counts come from the image's size this frame, rounded up, and one group deep per layer. The GPU tests write each
/// texel's own index from a shader that returns early past the edge, so a readback shows a dispatch that reached every
/// texel and no other — over a screen-sized target before and after the window resizes, and over a cube's six faces.
/// </summary>
[NotInParallel] // one GPU engine at a time
public class DispatchOverTests
{
	[Test]
	public void Groups_cover_an_extent_rounding_up()
	{
		RenderContextDispatch.GroupsToCover(16, 8).ShouldBe(2u);
		RenderContextDispatch.GroupsToCover(17, 8).ShouldBe(3u);
		RenderContextDispatch.GroupsToCover(1, 8).ShouldBe(1u);
		RenderContextDispatch.GroupsToCover(13, 1).ShouldBe(13u);
	}

	// ── On the GPU ───────────────────────────────────────────────────────────────────────────────────────────────────

	private const int Width = 13, Height = 9;       // neither a multiple of the group size, so the last groups overhang
	private const int ResizedWidth = 21, ResizedHeight = 6;
	private const int Side = 12;                     // a cube face's side, also not a multiple of the group size

	[Test]
	public void A_dispatch_over_a_screen_target_reaches_every_texel_and_follows_a_resize()
	{
		var checkedOn = new List<string>();
		foreach (var backend in AvailableBackends())
		{
			using var engine = backend.Create(Surface.Offscreen(Width, Height), Width, Height, new EngineSettings());
			engine.DefineTechnique("cover", TechniqueDescriptor.Compute("cover"));

			ResourceHandle? readback = null;
			engine.SetGraph(RenderGraph.Define(g =>
			{
				var covered = g.Screen.Color("covered", Format.R32F);
				ResourceHandle[] coveredOnly = [covered];
				g.Compute("cover").ReadWrites(covered)
					.Dispatch(ctx => ctx.Dispatch("cover", covered, (8, 8), default, default, coveredOnly));
				readback = g.Readback(covered);
				g.Pass("view").Writes(g.Backbuffer).Draw(_ => { });
				g.Present(g.Backbuffer);
			}));

			RenderFrames(engine);
			ShouldBeIndexed(engine.Read(readback!), Width, Height, $"{backend.Name}: at {Width}×{Height}");

			engine.Resize(ResizedWidth, ResizedHeight);
			RenderFrames(engine);
			ShouldBeIndexed(engine.Read(readback!), ResizedWidth, ResizedHeight, $"{backend.Name}: after resizing to {ResizedWidth}×{ResizedHeight}");
			checkedOn.Add(backend.Name);
		}
		Console.WriteLine($"Checked: {string.Join(", ", checkedOn)}");
	}

	[Test]
	public void A_dispatch_over_a_cube_is_one_group_deep_per_face()
	{
		var checkedOn = new List<string>();
		foreach (var backend in AvailableBackends())
		{
			using var engine = backend.Create(Surface.Offscreen(16, 16), 16, 16, new EngineSettings());
			engine.DefineTechnique("cover.layers", TechniqueDescriptor.Compute("cover_layers"));

			ResourceHandle? readback = null;
			engine.SetGraph(RenderGraph.Define(g =>
			{
				var cube = g.Domain("cube", Side, Side).DepthCube("cube", Format.Depth32F);
				foreach (var face in Enum.GetValues<CubeFace>())
					g.Pass($"face.{face}").WritesDepth(cube.Face(face)).Draw(_ => { }); // the clear alone
				var strip = g.Domain("strip", Side * 6, Side).Color("strip", Format.R32F);
				ResourceHandle[] cubeOnly = [cube];
				ResourceHandle[] stripOnly = [strip];
				g.Compute("faces").Samples(cube).ReadWrites(strip)
					.Dispatch(ctx => ctx.Dispatch("cover.layers", cube, (8, 8), default, cubeOnly, stripOnly));
				readback = g.Readback(strip);
				g.Pass("view").Writes(g.Backbuffer).Draw(_ => { });
				g.Present(g.Backbuffer);
			}));

			RenderFrames(engine);
			var texels = MemoryMarshal.Cast<byte, float>(engine.Read(readback!));
			texels.Length.ShouldBe(Side * 6 * Side, $"{backend.Name}: the strip's readback");
			var wrong = new List<string>();
			for (var y = 0; y < Side; y++)
				for (var x = 0; x < Side * 6; x++)
				{
					float expected = x / Side + 1;
					if (texels[y * Side * 6 + x] != expected && wrong.Count < 8)
						wrong.Add($"({x}, {y}) = {texels[y * Side * 6 + x]}, expected face {expected - 1}");
				}
			wrong.ShouldBeEmpty($"{backend.Name}: a face's square the dispatch's depth didn't reach");
			checkedOn.Add(backend.Name);
		}
		Console.WriteLine($"Checked: {string.Join(", ", checkedOn)}");
	}

	[Test]
	public void A_dispatch_over_a_buffer_or_by_an_empty_group_is_refused()
	{
		foreach (var backend in AvailableBackends())
		{
			foreach (var (over, groupSize, refusal) in new (string, (uint, uint), string)[]
			{
				("buffer", (8, 8), "no pixel size"),
				("covered", (0, 8), "at least one thread"),
			})
			{
				using var engine = backend.Create(Surface.Offscreen(Width, Height), Width, Height, new EngineSettings());
				engine.DefineTechnique("cover", TechniqueDescriptor.Compute("cover"));
				engine.SetGraph(RenderGraph.Define(g =>
				{
					var covered = g.Screen.Color("covered", Format.R32F);
					var buffer = g.Buffer<uint>("buffer", 16);
					var target = over == "buffer" ? (ResourceHandle)buffer : covered;
					ResourceHandle[] coveredOnly = [covered];
					g.Compute("cover").ReadWrites(covered)
						.Dispatch(ctx => ctx.Dispatch("cover", target, groupSize, default, default, coveredOnly));
					g.Pass("view").Samples(covered).Writes(g.Backbuffer).Draw(_ => { });
					g.Present(g.Backbuffer);
				}));

				var thrown = Should.Throw<Exception>(() => engine.Render(new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 }));
				thrown.ToString().ShouldContain(refusal, customMessage: $"{backend.Name}: a dispatch over '{over}' by {groupSize}");
			}
		}
	}

	private static void RenderFrames(IEngine engine)
	{
		var inputs = new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 };
		for (var frame = 0; frame < 6; frame++) // a readback is a frame or two old by design
			engine.Render(inputs);
	}

	// Every texel holds its row-major index plus one: the dispatch reached it, and the extent it read was the image's.
	private static void ShouldBeIndexed(ReadOnlySpan<byte> bytes, int width, int height, string what)
	{
		var texels = MemoryMarshal.Cast<byte, float>(bytes);
		texels.Length.ShouldBe(width * height, $"{what}: the readback's size");
		var wrong = new List<string>();
		for (var i = 0; i < texels.Length && wrong.Count < 8; i++)
			if (texels[i] != i + 1)
				wrong.Add($"({i % width}, {i / width}) = {texels[i]}, expected {i + 1}");
		wrong.ShouldBeEmpty($"{what}: texels the dispatch didn't reach");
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
