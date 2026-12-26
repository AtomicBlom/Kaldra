using System.Numerics;
using System.Runtime.InteropServices;

using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// One draw or dispatch that samples both what the graph rendered and what the app uploaded, on the GPU: a finished frame
/// graded by a table of colours, a texture tiled over it. A texture bound to another's sampler, or read through another
/// sampler than its technique asks for, still shows a picture, so every pixel is held to what the CPU makes of the same
/// frame and texture. The validation layers must have nothing to say, including to a texture replaced while frames that
/// sample it are in flight.
/// GPU-gated — SKIPPED when no backend is available. WebGPU runs none of this, since it needs a browser.
/// </summary>
[NotInParallel] // one GPU engine at a time, and KaldraLog.Sink is process-wide
public class UploadedTextureInPassTests
{
	private const int W = 64, H = 64;
	private const int TableSide = 16; // what the grade shaders are written for
	private static readonly (uint, uint, uint) Groups = (W / 8, H / 8, 1);

	[Test]
	public void A_frame_graded_by_a_table_comes_out_as_the_table_says()
	{
		ForEachBackend((scene, name) =>
		{
			var table = scene.Engine.CreateTexture(Table(Swapped));
			var results = scene.Run(g =>
			{
				var frame = scene.PaintFrame(g);
				var fullScreen = g.Screen.Color("full screen", Format.Rgba8Unorm);
				var drawn = g.Screen.Color("drawn", Format.Rgba8Unorm);
				var dispatched = g.Screen.Color("dispatched", Format.R32F);
				g.Pass("full screen").Samples(frame).Writes(fullScreen).Draw(ctx => ctx.FullScreen("grade", frame, table));
				g.Pass("drawn").Samples(frame).Writes(drawn).Draw(ctx => ctx.Draw(new DrawCall { Technique = "grade, mesh", Mesh = scene.Square, Sampled = [frame, table] }));
				g.Compute("dispatched").Samples(frame).ReadWrites(dispatched).Dispatch(ctx => ctx.Dispatch("grade, compute", Groups, default, [frame, table], [dispatched]));
				return [fullScreen, drawn, dispatched];
			});

			ForEachPixel((x, y) =>
			{
				var (r, g, b) = Swapped(FrameAt(x, y));
				ShouldBeNear(Rgb(results[0], x, y), (r, g, b), $"{name}: a full-screen draw, pixel ({x}, {y})");
				ShouldBeNear(Rgb(results[1], x, y), (r, g, b), $"{name}: a draw, pixel ({x}, {y})");
				ShouldBeNear((Red(results[2], x, y), 0, 0), (r, 0, 0), $"{name}: a dispatch, pixel ({x}, {y})");
			});
		});
	}

	[Test]
	public void Each_texture_lands_on_the_sampler_in_its_place_in_the_list()
	{
		ForEachBackend((scene, name) =>
		{
			var table = scene.Engine.CreateTexture(Table(Swapped));
			var layers = scene.Engine.CreateTexture(TextureData.FromLayers([Solid(1, 1, 1), Solid(2, 2, 2), Solid(200, 40, 10)]));
			var volume = scene.Engine.CreateTexture(TextureData.FromVolume(1, 1, 2, [9, 9, 9, 255, 30, 210, 60, 255], TextureFormat.Rgba8Unorm));
			byte[] faces = [.. Enumerable.Range(0, 6).SelectMany(face => (byte[])[(byte)(face * 40), 100, 250, 255])];
			var sky = scene.Engine.CreateTexture(TextureData.FromCubeFaces(1, faces, TextureFormat.Rgba8Unorm));
			var picture = scene.Engine.CreateTexture(Solid(70, 80, 90));

			var results = scene.Run(g =>
			{
				var frame = scene.PaintFrame(g);
				var depth = g.Screen.Depth("depth", Format.Depth32F);
				var graded = g.Screen.Color("graded", Format.Rgba8Unorm);
				var shapes = g.Screen.Color("shapes", Format.Rgba8Unorm);
				g.Pass("depth").WritesDepth(depth).Draw(ctx => ctx.FullScreen("depth ramp"));
				g.Pass("graded").Samples(frame).Writes(graded).Draw(ctx => ctx.FullScreen("grade, table first", table, frame));
				g.Pass("shapes").Samples(frame, depth).Writes(shapes).Draw(ctx => ctx.FullScreen("every shape", layers, frame, volume, depth, sky, picture));
				return [graded, shapes];
			});

			ForEachPixel((x, y) =>
			{
				ShouldBeNear(Rgb(results[0], x, y), Swapped(FrameAt(x, y)), $"{name}: the table before the frame, pixel ({x}, {y})");
				var (stripe, expected) = (int)((x + 0.5f) / W * 6) switch
				{
					0 => ("the array's third layer", Bytes(200, 40, 10)),
					1 => ("the frame", FrameAt(x, y)),
					2 => ("the volume's second slice", Bytes(30, 210, 60)),
					3 => ("the depth, compared on the right and on the left", (1f, 0f, 0.25f)),
					4 => ("the cube's +Y face", Bytes(80, 100, 250)),
					_ => ("the flat texture", Bytes(70, 80, 90)),
				};
				ShouldBeNear(Rgb(results[1], x, y), expected, $"{name}: {stripe}, pixel ({x}, {y})");
			});
		});
	}

	[Test]
	public void A_texture_laid_over_a_frame_repeats_as_its_technique_says()
	{
		byte[] greys = [40, 90, 150, 220];
		ForEachBackend((scene, name) =>
		{
			var pattern = scene.Engine.CreateTexture(TextureData.FromRgba8(4, 1, [.. greys.SelectMany(grey => (byte[])[grey, grey, grey, 255])], TextureFormat.Rgba8Unorm, generateMips: false));
			foreach (var address in Enum.GetValues<SamplerAddress>())
			{
				var results = scene.Run(g =>
				{
					var frame = scene.PaintFrame(g);
					var fullScreen = g.Screen.Color("full screen", Format.Rgba8Unorm);
					var dispatched = g.Screen.Color("dispatched", Format.R32F);
					g.Pass("full screen").Samples(frame).Writes(fullScreen).Draw(ctx => ctx.FullScreen($"tiled, {address}", frame, pattern));
					g.Compute("dispatched").Samples(frame).ReadWrites(dispatched).Dispatch(ctx => ctx.Dispatch($"tiled, {address}, compute", Groups, default, [frame, pattern], [dispatched]));
					return [fullScreen, dispatched];
				});

				ForEachPixel((x, y) =>
				{
					var shown = Texel(x - W / 2) is { } texel ? greys[texel] / 255f : 0;
					ShouldBeNear(Rgb(results[0], x, y), (FrameAt(x, y).R, shown, 0), $"{name}: {address}, a full-screen draw, pixel ({x}, {y})");
					ShouldBeNear((Red(results[1], x, y), 0, 0), (shown, 0, 0), $"{name}: {address}, a dispatch, pixel ({x}, {y})");
				});

				// Which of the four texels a texel's distance from the texture's 0 reads, or none for the border
				int? Texel(int i) => address switch
				{
					SamplerAddress.Clamp => Math.Clamp(i, 0, 3),
					SamplerAddress.Repeat => i & 3,
					SamplerAddress.MirrorRepeat => (i & 7) is var turn && turn < 4 ? turn : 7 - turn,
					SamplerAddress.ClampToBorder => i is >= 0 and < 4 ? i : null,
					SamplerAddress.MirrorClampToEdge => Math.Min(i < 0 ? -1 - i : i, 3),
					_ => throw new ArgumentOutOfRangeException(nameof(i)),
				};
			}
		});
	}

	[Test]
	[Arguments(true)]
	[Arguments(false)] // the validation layers give every object a handle of its own, where a driver may give a dead one's to the next
	public void A_table_replaced_while_frames_sample_it_is_the_new_one_from_the_next_frame(bool validated)
	{
		ForEachBackend((scene, name) =>
		{
			var current = scene.Engine.CreateTexture(Table(Inverted));
			ColorHandle graded = null!, computed = null!;
			scene.SetGraph(g =>
			{
				var frame = scene.PaintFrame(g);
				graded = g.Screen.Color("graded", Format.Rgba8Unorm);
				computed = g.Screen.Color("computed", Format.R32F);
				g.Pass("graded").Samples(frame).Writes(graded).Draw(ctx => ctx.FullScreen("grade", frame, current));
				g.Compute("computed").Samples(frame).ReadWrites(computed).Dispatch(ctx => ctx.Dispatch("grade, compute", Groups, default, [frame, current], [computed]));
				return [graded, computed];
			});

			// Each is released with frames in flight that sample it, and what replaces it may take its place in memory and
			// its handle in the driver, so a set or view still naming the old one would show
			for (var round = 0; round < 12; round++)
			{
				scene.Render(frames: 1 + round % 2);
				var next = scene.Engine.CreateTexture(Table(round % 2 == 0 ? Swapped : Inverted));
				scene.Engine.ReleaseTexture(current);
				current = next;
			}
			scene.Render(frames: 1);
			scene.Engine.UpdateTexture(current, Table(Swapped).Levels[0].Pixels);
			scene.Render(frames: 6);

			var (shown, dispatched) = (scene.Engine.Read(graded).ToArray(), scene.Engine.Read(computed).ToArray());
			ForEachPixel((x, y) =>
			{
				var expected = Swapped(FrameAt(x, y));
				ShouldBeNear(Rgb(shown, x, y), expected, $"{name}: the last table, pixel ({x}, {y})");
				ShouldBeNear((Red(dispatched, x, y), 0, 0), (expected.R, 0, 0), $"{name}: the last table, dispatched, pixel ({x}, {y})");
			});
		}, new EngineSettings { EnableValidation = validated });
	}

	[Test]
	[Arguments(true)]
	[Arguments(false)]
	public void What_a_sampler_cannot_take_is_refused_by_name(bool validateRecording)
	{
		ForEachBackend((scene, name) =>
		{
			var table = scene.Engine.CreateTexture(Table(Swapped));
			var flat = scene.Engine.CreateTexture(Solid(1, 2, 3));
			var array = scene.Engine.CreateTexture(TextureDescriptor.Array(4, 4, 6, TextureFormat.Rgba8Unorm));
			var released = scene.Engine.CreateTexture(Table(Swapped));
			scene.Engine.ReleaseTexture(released);
			var material = scene.Engine.CreateMaterial(flat);
			Texture unassigned = default;

			Refused<TechniqueMismatchException>("a flat texture for the table", "grade", frame => [frame, flat], "'table' as Sampler3D", "a flat texture");
			Refused<TechniqueMismatchException>("an array for the table", "grade", frame => [frame, array], "'table' as Sampler3D", "an array of 6 layer(s)");
			Refused<TechniqueMismatchException>("the table for the frame", "grade", _ => [table, table], "'frame' as Sampler2D", "volume");
			Refused<PassBindingException>("the frame for the table", "grade", frame => [frame, frame], "'table' as Sampler3D", "'frame'");
			Refused<TechniqueMismatchException>("the two the wrong way round", "grade", frame => [table, frame], "'frame' as Sampler2D");
			Refused<TechniqueMismatchException>("no table", "grade", frame => [frame], "'table'", "none");
			Refused<TechniqueMismatchException>("nothing at all", "grade", _ => [], "'frame'", "none");
			Refused<TechniqueMismatchException>("one too many", "grade", frame => [frame, table, flat], "more than it reads");
			Refused<InvalidDrawCallException>("a texture nobody assigned", "grade", frame => [frame, unassigned], "'table'", "unassigned");
			Refused<InvalidDrawCallException>("a released table", "grade", frame => [frame, released], "'table'", "released");
			Refused<TechniqueMismatchException>("a colour texture for a shadow sampler", "compare", _ => [flat], "'depthMap'", "comparison");

			void Refused<TException>(string what, string technique, Func<ColorHandle, TextureRef[]> sampled, params string[] says) where TException : Exception
			{
				Refuses<TException>($"{name}: {what}, a full-screen draw", g =>
				{
					var frame = scene.PaintFrame(g);
					var textures = sampled(frame);
					g.Pass("refused").Samples(frame).Writes(g.Backbuffer).Draw(ctx => ctx.FullScreen(technique, textures));
				}, [technique, .. says]);
				Refuses<TException>($"{name}: {what}, a draw", g =>
				{
					var frame = scene.PaintFrame(g);
					var textures = sampled(frame);
					g.Pass("refused").Samples(frame).Writes(g.Backbuffer).Draw(ctx => ctx.Draw(new DrawCall { Technique = technique, Mesh = scene.Square, Sampled = textures }));
				}, [technique, .. says]);
				Refuses<TException>($"{name}: {what}, a dispatch", g =>
				{
					var frame = scene.PaintFrame(g);
					var textures = sampled(frame);
					var graded = g.Screen.Color("graded", Format.R32F);
					g.Compute("refused").Samples(frame).ReadWrites(graded).Dispatch(ctx => ctx.Dispatch($"{technique}, compute", Groups, default, textures, [graded]));
					g.Pass("shown").Samples(graded).Writes(g.Backbuffer).Draw(ctx => ctx.FullScreen("copy", graded));
				}, [technique, .. says]);
			}

			Refuses<InvalidDrawCallException>($"{name}: a material beside a list", g =>
			{
				var frame = scene.PaintFrame(g);
				g.Pass("refused").Samples(frame).Writes(g.Backbuffer).Draw(ctx => ctx.Draw(new DrawCall { Technique = "copy", Mesh = scene.Square, Material = material, Sampled = [frame] }));
			}, "copy", "Material", "Sampled");

			void Refuses<TException>(string what, Action<GraphBuilder> author, params string[] says) where TException : Exception
			{
				scene.Engine.SetGraph(RenderGraph.Define(g =>
				{
					author(g);
					g.Present(g.Backbuffer);
				}));
				var refused = Should.Throw<TException>(() => scene.Render(frames: 1), what);
				foreach (var said in (string[])["refused", .. says])
					refused.Message.ShouldContain(said, customMessage: what);
			}
		}, new EngineSettings { ValidateRecording = validateRecording });
	}

	[Test]
	public void Grading_every_frame_allocates_nothing()
	{
		const int warmupFrames = 20, measuredFrames = 30;
		ForEachBackend((scene, name) =>
		{
			var table = scene.Engine.CreateTexture(Table(Swapped));
			var texels = Table(Inverted).Levels[0].Pixels;
			scene.SetGraph(g =>
			{
				var frame = scene.PaintFrame(g);
				var graded = g.Screen.Color("graded", Format.Rgba8Unorm);
				var again = g.Screen.Color("again", Format.Rgba8Unorm);
				var computed = g.Screen.Color("computed", Format.R32F);
				g.Pass("graded").Samples(frame).Writes(graded).Draw(ctx => ctx.FullScreen("grade", frame, table));
				g.Pass("again").Samples(graded).Writes(again).Draw(ctx => ctx.Draw(new DrawCall { Technique = "grade, mesh", Mesh = scene.Square, Sampled = [graded, table] }));
				g.Compute("computed").Samples(frame).ReadWrites(computed).Dispatch(ctx => ctx.Dispatch("grade, compute", Groups, default, [frame, table], [computed]));
				return [again, computed];
			});

			var count = 0;
			void Frame()
			{
				texels[0] = (byte)count++;
				scene.Engine.UpdateTexture(table, texels);
				scene.Render(frames: 1);
			}

			for (var i = 0; i < warmupFrames; i++)
				Frame();
			Allocations.ShouldAllocateNothing(() =>
			{
				for (var i = 0; i < measuredFrames; i++)
					Frame();
			}, $"{name}: a frame graded three ways, with its table written each time.");
		});
	}

	// The colour colour_ramp.slang paints at a pixel
	private static (float R, float G, float B) FrameAt(int x, int y)
	{
		var (u, v) = ((x + 0.5f) / W, (y + 0.5f) / H);
		return (u, v, Math.Abs(u - v));
	}

	// Two grades, each of which sends every channel to another. Both are straight lines, so a table of them filtered between
	// its texels is exact, and a wrong slot, filter or half texel is not.
	private static (float R, float G, float B) Swapped((float R, float G, float B) colour) => (colour.B, 1 - colour.R, colour.G);

	private static (float R, float G, float B) Inverted((float R, float G, float B) colour) => (1 - colour.G, colour.B, 1 - colour.R);

	private static TextureData Table(Func<(float R, float G, float B), (float R, float G, float B)> grade)
	{
		var texels = new byte[TableSide * TableSide * TableSide * 4];
		for (var i = 0; i < texels.Length / 4; i++)
		{
			const float last = TableSide - 1;
			var (r, g, b) = grade((i % TableSide / last, i / TableSide % TableSide / last, i / TableSide / TableSide / last));
			(texels[i * 4], texels[i * 4 + 1], texels[i * 4 + 2], texels[i * 4 + 3]) = (Byte(r), Byte(g), Byte(b), 255);
		}
		return TextureData.FromVolume(TableSide, TableSide, TableSide, texels, TextureFormat.Rgba8Unorm);

		static byte Byte(float value) => (byte)MathF.Round(value * 255);
	}

	private static TextureData Solid(byte r, byte g, byte b) => TextureData.FromRgba8(1, 1, [r, g, b, 255], TextureFormat.Rgba8Unorm);

	private static (float R, float G, float B) Bytes(byte r, byte g, byte b) => (r / 255f, g / 255f, b / 255f);

	private static (float R, float G, float B) Rgb(byte[] rgba8, int x, int y)
	{
		var i = (y * W + x) * 4;
		return Bytes(rgba8[i], rgba8[i + 1], rgba8[i + 2]);
	}

	private static float Red(byte[] r32f, int x, int y) => MemoryMarshal.Cast<byte, float>(r32f)[y * W + x];

	private static void ForEachPixel(Action<int, int> check)
	{
		for (var y = 0; y < H; y++)
		{
			for (var x = 0; x < W; x++)
				check(x, y);
		}
	}

	private static void ShouldBeNear((float R, float G, float B) shown, (float R, float G, float B) expected, string what)
	{
		const float within = 2 / 255f;
		if (Math.Abs(shown.R - expected.R) > within || Math.Abs(shown.G - expected.G) > within || Math.Abs(shown.B - expected.B) > within)
			throw new ShouldAssertException($"{what}: shows {shown}, not {expected}.");
	}

	/// <summary>Run <paramref name="test"/> on each backend, and hold its validation layer to silence, teardown included.</summary>
	private static void ForEachBackend(Action<Scene, string> test, EngineSettings? settings = null)
	{
		if (Backends.Available.Count == 0)
			throw new TUnit.Core.Exceptions.SkipTestException("No GPU backend is available on this box (Backends.Available is empty).");
		foreach (var backend in Backends.Available)
		{
			var errors = new List<string>();
			var previous = KaldraLog.Sink;
			KaldraLog.Sink = (level, message) =>
			{
				if (level == KaldraLogLevel.Error)
					lock (errors) errors.Add(message);
			};
			try
			{
				// Which state the textures in a DirectX 12 descriptor table are in is checked on the GPU or not at all
				using var scene = new Scene(backend, settings ?? new DirectX12EngineSettings { GpuBasedValidation = true });
				test(scene, backend.Name);
			}
			finally
			{
				KaldraLog.Sink = previous;
			}
			errors.ShouldBeEmpty($"{backend.Name}: the validation layer should have nothing to say.");
		}
	}

	// An offscreen engine with the techniques these tests draw with, and the frame they draw over
	private sealed class Scene : IDisposable
	{
		private static readonly VertexLayout Corner = new(new VertexAttribute("CORNER", VertexFormat.Float2));

		public IEngine Engine { get; }

		/// <summary>A square that covers the target.</summary>
		public Mesh Square { get; }

		public Scene(IRenderBackend backend, EngineSettings settings)
		{
			// Baked afresh: a DirectX 12 pipeline some drivers load from the cache samples as another does that differs only in
			// its sampler, and the tiled techniques differ in nothing else
			settings.PersistentPipelineCache = false;
			Engine = backend.Create(Surface.Offscreen(W, H), W, H, settings);
			Square = Engine.CreateMesh<Vector2>([new(0, 0), new(1, 0), new(0, 1), new(1, 1)], Corner, [0, 1, 2, 2, 1, 3]);
			Engine.DefineTechnique("frame", new TechniqueDescriptor("colour_ramp"));
			Engine.DefineTechnique("copy", new TechniqueDescriptor("float_copy"));
			Engine.DefineTechnique("depth ramp", new TechniqueDescriptor("depth_ramp", DepthTest: DepthCompare.Always));
			Engine.DefineTechnique("grade", new TechniqueDescriptor("grade", LinearFilter: true));
			Engine.DefineTechnique("grade, mesh", new TechniqueDescriptor("grade_mesh", LinearFilter: true, Layout: Corner));
			Engine.DefineTechnique("grade, table first", new TechniqueDescriptor("grade_table_first", LinearFilter: true));
			Engine.DefineTechnique("grade, compute", TechniqueDescriptor.Compute("grade_compute") with { LinearFilter = true });
			Engine.DefineTechnique("every shape", new TechniqueDescriptor("every_shape", SampleCompare: DepthCompare.LessOrEqual));
			Engine.DefineTechnique("compare", new TechniqueDescriptor("compare_probe", SampleCompare: DepthCompare.LessOrEqual));
			Engine.DefineTechnique("compare, compute", TechniqueDescriptor.Compute("compare_probe_compute", sampleCompare: DepthCompare.LessOrEqual));
			foreach (var address in Enum.GetValues<SamplerAddress>())
			{
				Engine.DefineTechnique($"tiled, {address}", new TechniqueDescriptor("tiled", Address: address));
				Engine.DefineTechnique($"tiled, {address}, compute", TechniqueDescriptor.Compute("tiled_compute") with { Address = address });
			}
		}

		public ColorHandle PaintFrame(GraphBuilder g)
		{
			var frame = g.Screen.Color("frame", Format.Rgba16F);
			g.Pass("frame").Writes(frame).Draw(ctx => ctx.FullScreen("frame"));
			return frame;
		}

		/// <summary>Run the graph <paramref name="author"/> makes, which returns the targets to read back.</summary>
		public void SetGraph(Func<GraphBuilder, ColorHandle[]> author) => Engine.SetGraph(RenderGraph.Define(g =>
		{
			foreach (var target in author(g))
				g.Readback(target);
			g.Pass("view").Writes(g.Backbuffer).Draw(_ => { });
			g.Present(g.Backbuffer);
		}));

		/// <summary>Draw with the graph <paramref name="author"/> makes until each target it returns can be read, and read them.</summary>
		public byte[][] Run(Func<GraphBuilder, ColorHandle[]> author)
		{
			ColorHandle[] targets = [];
			SetGraph(g => targets = author(g));
			Render(frames: 6); // a readback is a frame or two old by design
			return [.. targets.Select(target => Engine.Read(target).ToArray())];
		}

		public void Render(int frames)
		{
			var inputs = new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 };
			for (var frame = 0; frame < frames; frame++)
				Engine.Render(inputs);
		}

		public void Dispose() => Engine.Dispose();
	}
}
