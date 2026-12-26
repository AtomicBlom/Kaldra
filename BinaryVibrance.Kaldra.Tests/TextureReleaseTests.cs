using System.Numerics;
using System.Runtime.InteropServices;

using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Backend.Vulkan;
using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Core.Primitives;
using BinaryVibrance.Kaldra.Graph;
using BinaryVibrance.Kaldra.UI.Vysara;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// <see cref="IEngine.ReleaseTexture"/> lets an image live shorter than the engine — a UI image replaced when its source
/// changes, a level's art. What can go wrong is invisible in any one frame: the image is destroyed while a frame in
/// flight still samples it (a validation error or device fault a frame or two later), or something keyed by its view —
/// a cached descriptor set or bind group — outlives it and binds the destroyed view to whatever inherits its handle.
/// So this swaps the texture a draw list samples across frames, releasing each predecessor while frames are in flight
/// and some textures before any frame has drawn them (their uploads still pending), and asserts the frame shows the
/// newest texture, the validation layers stay quiet, and a stale handle is refused by name. This is the draw list's half: a
/// material pins its textures, and <see cref="UploadedTextureInPassTests"/> does the same to a texture that a draw or
/// dispatch names itself.
/// GPU-gated — SKIPPED when no backend is available. The WebGPU backend's half — its recycled view handles — is pinned
/// on the CPU by <see cref="BindingCacheTests"/>.
/// </summary>
[NotInParallel] // one GPU engine at a time, and KaldraLog.Sink is process-wide
public class TextureReleaseTests
{
	private const int W = 64, H = 64;

	private static readonly byte[] Red = [255, 0, 0, 255];
	private static readonly byte[] Green = [0, 255, 0, 255];
	private static readonly byte[] Blue = [0, 0, 255, 255];

	[Test]
	public void A_released_texture_stops_drawing_and_its_replacement_draws()
	{
		foreach (var backend in AvailableBackends())
		{
			var errors = CaptureErrors(out var restore);
			byte[] centre;
			try
			{
				// Scoped so the engine is disposed inside the capture: DirectX12 reports its debug-layer tally on teardown.
				using (var scene = new Scene(backend))
				{
					// Churn: each round replaces the texture the pass samples and renders a frame or two, so releases land
					// while earlier frames are in flight. Every third round also releases a texture no frame has drawn,
					// whose upload is still waiting for the next frame's submission.
					var current = scene.Upload(Red);
					for (var round = 0; round < 12; round++)
					{
						scene.Drawn = current;
						scene.Render(frames: 1 + (round % 2));

						if (round % 3 == 0)
							scene.Engine.ReleaseTexture(scene.Upload(Blue));

						var next = scene.Upload(round % 2 == 0 ? Green : Red);
						scene.Drawn = next;
						scene.Engine.ReleaseTexture(current);
						current = next;
					}

					var final = scene.Upload(Blue);
					scene.Drawn = final;
					scene.Engine.ReleaseTexture(current);
					centre = scene.CaptureCentre();
				}
			}
			finally
			{
				restore();
			}

			centre.ShouldBe(Blue, $"{backend.Name}: the frame should show the newest texture (blue) — another colour is a released texture still being sampled, or the replacement's upload not yet arrived.");
			errors.ShouldBeEmpty($"{backend.Name}: releasing textures across frames in flight should leave the validation layer silent.");
		}
	}

	[Test]
	public void A_released_handle_is_refused()
	{
		foreach (var backend in AvailableBackends())
		{
			using var scene = new Scene(backend);
			var texture = scene.Upload(Green);
			scene.Drawn = texture;
			scene.Render(frames: 2);

			scene.Engine.ReleaseTexture(texture);

			// Releasing it twice would free it twice; that is the caller holding a dead handle, so it names it.
			var twice = Should.Throw<Exception>(() => scene.Engine.ReleaseTexture(texture));
			twice.Message.ShouldContain("released", customMessage: $"{backend.Name}: releasing a texture twice should say it was released.");

			// Sampling it would read memory the engine is about to free, or already has.
			var drawn = Should.Throw<Exception>(() => scene.Render(frames: 1));
			drawn.ToString().ShouldContain("released", customMessage: $"{backend.Name}: sampling a released texture should say it was released.");
		}
	}

	[Test]
	public void An_unassigned_texture_handle_is_refused()
	{
		foreach (var backend in AvailableBackends())
		{
			// Texture ids start at 1, so a Texture field nobody assigned names nothing rather than the first upload.
			using var scene = new Scene(backend);
			scene.Drawn = default;
			var drawn = Should.Throw<Exception>(() => scene.Render(frames: 1));
			drawn.ToString().ShouldContain("default(Texture)", customMessage: $"{backend.Name}: sampling default(Texture) should say the handle was never assigned.");
		}
	}

	[Test]
	public void A_texture_a_material_holds_cannot_be_released()
	{
		foreach (var backend in AvailableBackends())
		{
			using var scene = new Scene(backend);
			var texture = scene.Upload(Red);
			var material = scene.Engine.CreateMaterial(texture);

			// A material keeps its textures as long as it lives — the engine's lifetime — and every backend caches what a
			// material binds, so letting the texture go would leave that cache naming a destroyed image.
			var refused = Should.Throw<InvalidOperationException>(() => scene.Engine.ReleaseTexture(texture));
			refused.Message.ShouldContain($"material {material.Id}", customMessage: $"{backend.Name}: the refusal should name the material holding the texture.");

			// Refused means untouched: the texture still draws.
			scene.Drawn = texture;
			scene.CaptureCentre().ShouldBe(Red, $"{backend.Name}: a texture whose release was refused should still draw.");
		}
	}

	[Test]
	public void An_updated_texture_draws_its_new_texels_while_frames_are_in_flight()
	{
		foreach (var backend in AvailableBackends())
		{
			var errors = CaptureErrors(out var restore);
			byte[] centre;
			try
			{
				using (var scene = new Scene(backend))
				{
					// One texture, rewritten every round while the frames before still sample it: the copy has to wait for
					// their reads on the GPU, and the staging the last round filled has to be free before it is refilled.
					var texture = scene.Upload(Red);
					scene.Drawn = texture;
					for (var round = 0; round < 12; round++)
					{
						scene.Engine.UpdateTexture(texture, Texels(round % 2 == 0 ? Green : Red));
						scene.Render(frames: 1 + (round % 2));
					}

					// Updated before any frame drew it, its upload still waiting, and twice before one frame: the last wins.
					var fresh = scene.Upload(Red);
					scene.Engine.UpdateTexture(fresh, Texels(Green));
					scene.Engine.UpdateTexture(fresh, Texels(Blue));
					scene.Drawn = fresh;
					centre = scene.CaptureCentre();

					// The handle is the one it was: a material built from it binds the new texels too, and may be updated.
					scene.Engine.CreateMaterial(texture);
					Should.NotThrow(() => scene.Engine.UpdateTexture(texture, Texels(Blue)), $"{backend.Name}: a texture a material holds may still be updated.");
				}
			}
			finally
			{
				restore();
			}

			centre.ShouldBe(Blue, $"{backend.Name}: the frame should show the last texels written (blue).");
			errors.ShouldBeEmpty($"{backend.Name}: updating a texture across frames in flight should leave the validation layer silent.");
		}
	}

	[Test]
	public void An_update_is_refused_that_the_texture_cannot_take()
	{
		foreach (var backend in AvailableBackends())
		{
			using var scene = new Scene(backend);
			var engine = scene.Engine;

			// Part of an image is not enough to make its smaller levels from; all of it is.
			var mipped = engine.CreateTexture(TextureData.FromRgba8(4, 4, [.. Enumerable.Repeat(Red, 16).SelectMany(texel => texel)], TextureFormat.Rgba8Unorm, generateMips: true));
			Should.Throw<InvalidOperationException>(() => engine.UpdateTexture(mipped, new TextureRegion(0, 0, 2, 2), Texels(Green, 4)))
				.Message.ShouldContain("mip level", customMessage: $"{backend.Name}: updating part of a mipped texture should say why not.");
			Should.NotThrow(() => engine.UpdateTexture(mipped, Texels(Green)), $"{backend.Name}: updating all of a mipped texture");

			// The texels are the whole image, rows tightly packed.
			var texture = scene.Upload(Red);
			Should.Throw<ArgumentException>(() => engine.UpdateTexture(texture, Green))
				.Message.ShouldContain("64", customMessage: $"{backend.Name}: a short update should give the size it needs.");

			// A released handle is dead for updates as for everything else.
			engine.ReleaseTexture(texture);
			Should.Throw<Exception>(() => engine.UpdateTexture(texture, Texels(Green)))
				.Message.ShouldContain("released", customMessage: $"{backend.Name}: updating a released texture should say it was released.");
		}
	}

	[Test]
	public void A_region_written_lands_in_its_place_and_leaves_the_rest()
	{
		foreach (var backend in AvailableBackends())
		{
			var errors = CaptureErrors(out var restore);
			byte[] frame;
			try
			{
				using (var scene = new Scene(backend))
				{
					// One texel to a pixel, so each shows by itself. Blank, over red, so what was never written shows the red.
					var texture = scene.Engine.CreateTexture(Scene.Side, Scene.Side, TextureFormat.Rgba8Unorm);
					scene.Behind = scene.Upload(Red);
					scene.Drawn = texture;

					// Odd sizes and corners, so that a row pitch that isn't the region's own, or x taken for y, shows.
					scene.Engine.UpdateTexture(texture, new TextureRegion(5, 11, 13, 7), Texels(Green, 13 * 7));
					scene.Engine.UpdateTexture(texture, new TextureRegion(Scene.Side - 1, Scene.Side - 1, 1, 1), Blue);
					// Over part of the first: the one written last shows
					scene.Engine.UpdateTexture(texture, new TextureRegion(9, 13, 3, 20), Texels(Blue, 3 * 20));
					scene.Render(frames: 2);

					// And with frames in flight that sample it.
					scene.Engine.UpdateTexture(texture, new TextureRegion(30, 0, 2, 40), Texels(Green, 2 * 40));
					frame = scene.Capture();
				}
			}
			finally
			{
				restore();
			}

			for (var y = 0; y < Scene.Side; y++)
			{
				for (var x = 0; x < Scene.Side; x++)
				{
					var expected = (x, y) switch
					{
						( >= 30 and < 32, < 40) => Green,
						( >= 9 and < 12, >= 13 and < 33) => Blue,
						(Scene.Side - 1, Scene.Side - 1) => Blue,
						( >= 5 and < 18, >= 11 and < 18) => Green,
						_ => Red,
					};
					Scene.TexelAt(frame, x, y).ShouldBe(expected, $"{backend.Name}: texel ({x}, {y})");
				}
			}
			errors.ShouldBeEmpty($"{backend.Name}: writing regions should leave the validation layer silent.");
		}
	}

	[Test]
	public void A_region_outside_the_texture_or_of_another_size_is_refused()
	{
		foreach (var backend in AvailableBackends())
		{
			using var scene = new Scene(backend);
			var texture = scene.Upload(Red); // 4×4
			TextureRegion[] outside =
			[
				new(-1, 0, 1, 1), new(0, -1, 1, 1), new(4, 0, 1, 1), new(1, 0, 4, 1), new(0, 1, 1, 4), new(0, 0, 0, 1), new(0, 0, 1, 0),
				new(1, 0, int.MaxValue, 1), new(int.MaxValue, 0, int.MaxValue, 1),
			];
			foreach (var region in outside)
			{
				Should.Throw<ArgumentOutOfRangeException>(() => scene.Engine.UpdateTexture(texture, region, Green), $"{backend.Name}: {region}")
					.Message.ShouldContain("4×4", customMessage: $"{backend.Name}: refusing {region} should give the texture's size.");
			}
			Should.Throw<ArgumentException>(() => scene.Engine.UpdateTexture(texture, new TextureRegion(1, 1, 2, 2), Green))
				.Message.ShouldContain("16 bytes", customMessage: $"{backend.Name}: a short region should give the size it needs.");
			Should.Throw<ArgumentOutOfRangeException>(() => scene.Engine.CreateTexture(0, 4, TextureFormat.Rgba8Unorm));

			// Refused means untouched.
			scene.Drawn = texture;
			scene.CaptureCentre().ShouldBe(Red, $"{backend.Name}: a texture whose updates were refused should still draw what it had.");
		}
	}

	[Test]
	public void A_sheet_bigger_than_all_the_staging_arrives_whole()
	{
		// Bands of a sheet, written one after another out of one buffer: more than may wait for the GPU at once, so the
		// batch goes in several submissions, and a band whose texels weren't taken when it was written shows a later one.
		const int bands = Scene.Side / 2, bandRows = 192, width = 4096;
		(bands * bandRows * width * 4L).ShouldBeGreaterThan((long)StagingBlocks<int>.BlockBytes * StagingBlocks<int>.MostBlocks);

		foreach (var backend in AvailableBackends())
		{
			var errors = CaptureErrors(out var restore);
			byte[] inRegions, inUse, whole;
			try
			{
				using (var scene = new Scene(backend))
				{
					var sheet = scene.Engine.CreateTexture(width, bands * bandRows, TextureFormat.Rgba8Unorm);
					var band = new byte[width * bandRows * 4];
					void WriteBands(int firstColour)
					{
						for (var i = 0; i < bands; i++)
						{
							MemoryMarshal.Cast<byte, uint>(band).Fill(MemoryMarshal.Read<uint>(BandColour(firstColour + i)));
							scene.Engine.UpdateTexture(sheet, new TextureRegion(0, i * bandRows, width, bandRows), band);
						}
					}

					WriteBands(0);
					scene.Drawn = sheet;
					inRegions = scene.Capture();

					// Again in other colours, with frames in flight that sample it
					WriteBands(3);
					inUse = scene.Capture();

					var all = new byte[bands * band.Length];
					for (var i = 0; i < bands; i++)
						MemoryMarshal.Cast<byte, uint>(all.AsSpan(i * band.Length, band.Length)).Fill(MemoryMarshal.Read<uint>(BandColour(i)));
					scene.Drawn = scene.Engine.CreateTexture(TextureData.FromRgba8(width, bands * bandRows, all, TextureFormat.Rgba8Unorm, generateMips: false));
					whole = scene.Capture();
				}
			}
			finally
			{
				restore();
			}

			for (var y = 0; y < Scene.Side; y++)
			{
				foreach (var x in (ReadOnlySpan<int>)[0, Scene.Side / 2, Scene.Side - 1])
				{
					Scene.TexelAt(inRegions, x, y).ShouldBe(BandColour(y / 2), $"{backend.Name}: the sheet written in regions, at ({x}, {y})");
					Scene.TexelAt(inUse, x, y).ShouldBe(BandColour(3 + (y / 2)), $"{backend.Name}: the sheet written again while it is drawn, at ({x}, {y})");
					Scene.TexelAt(whole, x, y).ShouldBe(BandColour(y / 2), $"{backend.Name}: the sheet uploaded whole, at ({x}, {y})");
				}
			}
			errors.ShouldBeEmpty($"{backend.Name}: uploading more than the staging holds should leave the validation layer silent.");
		}
	}

	[Test]
	public void A_blank_texture_is_transparent_whatever_its_memory_held_before()
	{
		// Memory a released texture gave back may be handed to the next one with its old texels still in it.
		const int size = 1024, count = 8;
		var opaque = Texels(Green, size * size);
		foreach (var backend in AvailableBackends())
		{
			var errors = CaptureErrors(out var restore);
			var frames = new List<byte[]>();
			try
			{
				using (var scene = new Scene(backend))
				{
					scene.Behind = scene.Upload(Red);
					for (var round = 0; round < 3; round++)
					{
						var filled = Enumerable.Range(0, count)
							.Select(_ => scene.Engine.CreateTexture(TextureData.FromRgba8(size, size, opaque, TextureFormat.Rgba8Unorm, generateMips: false)))
							.ToArray();
						scene.Drawn = filled[0];
						scene.Render(frames: 2);
						foreach (var texture in filled)
							scene.Engine.ReleaseTexture(texture);
						scene.Engine.WaitIdle(); // nothing reads them now, so their memory is free to be used again

						var blank = Enumerable.Range(0, count).Select(_ => scene.Engine.CreateTexture(size, size, TextureFormat.Rgba8Unorm)).ToArray();
						foreach (var texture in blank)
						{
							scene.Drawn = texture;
							frames.Add(scene.Capture());
						}
						foreach (var texture in blank)
							scene.Engine.ReleaseTexture(texture);
					}
				}
			}
			finally
			{
				restore();
			}

			for (var i = 0; i < frames.Count; i++)
			{
				for (var y = 0; y < Scene.Side; y++)
				{
					for (var x = 0; x < Scene.Side; x++)
						Scene.TexelAt(frames[i], x, y).ShouldBe(Red, $"{backend.Name}: blank texture {i} at ({x}, {y}) should let what is behind it show.");
				}
			}
			errors.ShouldBeEmpty($"{backend.Name}: making blank textures should leave the validation layer silent.");
		}
	}

	[Test]
	public void Regions_written_every_frame_allocate_nothing()
	{
		const int WarmupFrames = 20, MeasuredFrames = 30;
		var sprite = Texels(Green, 31 * 17);
		// More than a block of staging, so it goes in pieces
		var band = new byte[2048 * 700 * 4];
		band.Length.ShouldBeGreaterThan(StagingBlocks<int>.BlockBytes);

		foreach (var backend in AvailableBackends())
		{
			using var scene = new Scene(backend);
			var texture = scene.Engine.CreateTexture(2048, 1024, TextureFormat.Rgba8Unorm);
			scene.Drawn = texture;
			void Frame()
			{
				for (var i = 0; i < 40; i++)
					scene.Engine.UpdateTexture(texture, new TextureRegion(i * 31, i, 31, 17), sprite);
				scene.Engine.UpdateTexture(texture, new TextureRegion(0, 300, 2048, 700), band);
				scene.Render(frames: 1);
			}

			for (var i = 0; i < WarmupFrames; i++)
				Frame();
			Allocations.ShouldAllocateNothing(() =>
			{
				for (var i = 0; i < MeasuredFrames; i++)
					Frame();
			}, $"{backend.Name}: writing regions of a texture every frame.");
		}
	}

	// A colour of its own for each band next to another, every channel full or empty so nothing on the way rounds it.
	private static byte[] BandColour(int band)
	{
		var bits = (band % 7) + 1;
		return [(byte)((bits & 1) * 255), (byte)((bits >> 1 & 1) * 255), (byte)((bits >> 2 & 1) * 255), 255];
	}

	[Test]
	public void Creating_or_releasing_inside_a_pass_throws()
	{
		foreach (var backend in AvailableBackends())
		{
			using var scene = new Scene(backend);
			var engine = scene.Engine;
			var drawn = scene.Upload(Green);
			var spareTexture = scene.Upload(Red);
			var spareMesh = engine.CreateMesh([default, default, default], [0, 1, 2]);
			var data = Solid(Blue);
			scene.Drawn = drawn;

			// Every create and release, attempted from inside the pass callback on the render thread. Each is refused there
			// — an upload made mid-recording reaches the GPU only with the next frame, and a release could free what this
			// frame already draws with — while a background thread queuing an upload is exactly what the async overloads
			// are for, so it is let through.
			var refusals = new List<(string Verb, Exception? Thrown)>();
			Task<Texture>? queuedOffThread = null;
			scene.DuringPass = () =>
			{
				refusals.Add(("CreateTexture", Catch(() => engine.CreateTexture(data))));
				refusals.Add(("CreateTexture", Catch(() => engine.CreateTexture(4, 4, TextureFormat.Rgba8Unorm))));
				refusals.Add(("CreateTextureAsync", Catch(() => engine.CreateTextureAsync(data))));
				refusals.Add(("ReleaseTexture", Catch(() => engine.ReleaseTexture(spareTexture))));
				refusals.Add(("UpdateTexture", Catch(() => engine.UpdateTexture(drawn, Texels(Red)))));
				refusals.Add(("UpdateTexture", Catch(() => engine.UpdateTexture(drawn, new TextureRegion(1, 1, 1, 1), Red))));
				refusals.Add(("CreateMesh", Catch(() => engine.CreateMesh([default, default, default], [0, 1, 2]))));
				refusals.Add(("ReleaseMesh", Catch(() => engine.ReleaseMesh(spareMesh))));
				var background = new Thread(() => queuedOffThread = engine.CreateTextureAsync(data));
				background.Start();
				background.Join();
			};
			scene.Render(frames: 1);
			scene.DuringPass = null;

			foreach (var (verb, thrown) in refusals)
			{
				var refused = thrown.ShouldBeOfType<InvalidOperationException>($"{backend.Name}: {verb} inside a pass should be refused.");
				refused.Message.ShouldContain("pass 'list'", customMessage: $"{backend.Name}: the refusal of {verb} should name the recording pass.");
			}

			// Refused means untouched: both spares are still live, so releasing them between frames succeeds, and the
			// upload queued off the render thread completes with the next frame.
			engine.ReleaseTexture(spareTexture);
			engine.ReleaseMesh(spareMesh);
			scene.CaptureCentre().ShouldBe(Green, $"{backend.Name}: the frame whose pass refused the calls should still draw.");
			queuedOffThread.ShouldNotBeNull();
			queuedOffThread.IsCompletedSuccessfully.ShouldBeTrue($"{backend.Name}: an upload queued from another thread while a frame recorded should complete with the next frame.");
		}
	}

	private static Exception? Catch(Action action)
	{
		try
		{
			action();
			return null;
		}
		catch (Exception e)
		{
			return e;
		}
	}

	private static List<IRenderBackend> AvailableBackends()
	{
		_ = new VulkanEngineSettings();
		_ = new DirectX12EngineSettings();
		if (Backends.Available.Count == 0)
			throw new TUnit.Core.Exceptions.SkipTestException("No GPU backend is available on this box (Backends.Available is empty).");
		return [.. Backends.Available];
	}

	// Collect what the driver's debug layer reports as an error until the returned action restores the previous sink.
	private static List<string> CaptureErrors(out Action restore)
	{
		var errors = new List<string>();
		var previous = KaldraLog.Sink;
		KaldraLog.Sink = (level, message) =>
		{
			if (level == KaldraLogLevel.Error)
				lock (errors) errors.Add(message);
		};
		restore = () => KaldraLog.Sink = previous;
		return errors;
	}

	private static TextureData Solid(byte[] rgba) =>
		TextureData.FromRgba8(4, 4, [.. Enumerable.Repeat(rgba, 16).SelectMany(texel => texel)], TextureFormat.Rgba8Unorm, generateMips: false);

	// The 4×4 texels of Solid's image, for IEngine.UpdateTexture.
	private static byte[] Texels(byte[] rgba, int count = 16) => [.. Enumerable.Repeat(rgba, count).SelectMany(texel => texel)];

	// An offscreen engine whose one pass draws a quad sampling whichever texture Drawn names this frame, through the
	// draw-list verb the UI painter uses — the pass reads it live, the way a painter holds the image it currently shows.
	private sealed class Scene : IDisposable
	{
		private const int Inset = 8;

		/// <summary>The quad's width and height in pixels.</summary>
		public const int Side = W - (2 * Inset);

		public IEngine Engine { get; }
		public Texture Drawn { get; set; }

		/// <summary>Drawn over the same quad first, to show through what is transparent of <see cref="Drawn"/>.</summary>
		public Texture? Behind { get; set; }

		/// <summary>Run inside the pass callback this frame, for probing what the engine allows while recording.</summary>
		public Action? DuringPass { get; set; }

		private readonly OverlayVertex[] _quad;
		private readonly ushort[] _indices = [0, 1, 2, 0, 2, 3];
		private readonly DrawCommand[] _command;
		private readonly TextureRef[] _bound = new TextureRef[1];

		public Scene(IRenderBackend backend)
		{
			Engine = backend.Create(Surface.Offscreen(W, H), W, H, new EngineSettings());
			// The painter is created only for the "ui" technique it defines; nothing here draws a UI host.
			UIPainter.Create(Engine, new global::BinaryVibrance.Vysara.UIHost());

			var white = new Half4((Half)1f, (Half)1f, (Half)1f, (Half)1f);
			_quad =
			[
				new(new Vector2(Inset, Inset), new Vector2(0, 0), white, Vector4.Zero),
				new(new Vector2(W - Inset, Inset), new Vector2(1, 0), white, Vector4.Zero),
				new(new Vector2(W - Inset, H - Inset), new Vector2(1, 1), white, Vector4.Zero),
				new(new Vector2(Inset, H - Inset), new Vector2(0, 1), white, Vector4.Zero),
			];
			_command = [new DrawCommand(new Rect(0, 0, W, H), TextureIndex: 0, IndexOffset: 0, IndexCount: 6, VertexOffset: 0, DrawListGeometry.KindImage)];

			Engine.SetGraph(RenderGraph.Define(g =>
			{
				var screen = g.Backbuffer;
				g.Pass("list").Writes(screen).Draw(this, static (ctx, scene) => scene.Record(ctx));
				g.Present(screen);
			}));
		}

		public Texture Upload(byte[] rgba) => Engine.CreateTexture(Solid(rgba));

		public void Render(int frames)
		{
			var inputs = new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 };
			for (var frame = 0; frame < frames; frame++)
				Engine.Render(inputs);
		}

		// The centre texel of a capture of the next frame.
		public byte[] CaptureCentre() => TexelAt(Capture(), Side / 2, Side / 2);

		/// <summary>What a frame that <see cref="Capture"/> took shows, that far into the quad.</summary>
		public static byte[] TexelAt(byte[] frame, int x, int y)
		{
			var i = (((Inset + y) * W) + Inset + x) * 4;
			return frame[i..(i + 4)];
		}

		// The next frame's pixels.
		public byte[] Capture()
		{
			var path = Path.Combine(Path.GetTempPath(), $"kaldra-texture-release-{Guid.NewGuid():N}.png");
			try
			{
				Engine.RequestCapture(path);
				Render(frames: 3);
				return PngReader.Read(path).Rgba;
			}
			finally
			{
				if (File.Exists(path))
					File.Delete(path);
			}
		}

		public void Dispose() => Engine.Dispose();

		private void Record(IRenderContext ctx)
		{
			DuringPass?.Invoke();
			if (Behind is { } behind)
				DrawQuad(ctx, behind);
			DrawQuad(ctx, Drawn);
		}

		private void DrawQuad(IRenderContext ctx, Texture texture)
		{
			_bound[0] = texture;
			// surface pixels → clip, paper white 1, SDR.
			Span<float> push = [2f / W, 2f / H, -1f, -1f, 1f, 0f];
			ctx.DrawList("ui", DrawListIdentity.Transient, _bound, _quad, _indices, _command, push);
		}
	}
}
