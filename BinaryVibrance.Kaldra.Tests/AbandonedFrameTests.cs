using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Backend.Vulkan;
using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Geometry;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Core.Primitives;
using BinaryVibrance.Kaldra.UI.Vysara;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Silk.NET.Windowing.Glfw;
using UIHost = BinaryVibrance.Vysara.UIHost;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// An exception thrown from a pass abandons its frame and nothing more: the caller gets that exception, and the frames
/// rendered after it are right. One graph uses everything whose state is carried from frame to frame (a persistent
/// buffer, a persistent image, a multisampled target and its resolve, a draw list's opacity layer, readbacks, GPU timing,
/// an app-written constants block), each of its passes throws in turn, and the driver's debug layer must stay silent. A
/// window's swapchain is checked too, since an abandoned frame there leaves an image acquired. GPU-gated.
/// </summary>
[NotInParallel] // one GPU engine at a time, and KaldraLog.Sink is process-wide
public class AbandonedFrameTests
{
	private const int Counters = 8;
	private const int Threads = 64; // atomic_accumulate's numthreads
	private const int Texels = 4;
	private const int W = 64, H = 32;

	// Generous beside the second or so a run takes: what it has to catch is a frame waiting on the GPU for ever.
	private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

	[StructLayout(LayoutKind.Sequential)]
	private struct FourTexels
	{
		public Vector4 A, B, C, D;
	}

	private sealed class PassFailed(string pass) : Exception($"pass '{pass}' threw on purpose");

	[Test]
	public void A_pass_that_throws_abandons_only_its_own_frame()
	{
		foreach (var backend in AvailableBackends())
		{
			WithinLimit($"{backend.Name}: rendering after a pass threw", () =>
			{
				var errors = CaptureErrors(() => ThrowFromEachPass(backend));
				errors.ShouldBeEmpty($"{backend.Name} reported errors:\n  " + string.Join("\n  ", errors));
			});
		}
	}

	private static void ThrowFromEachPass(IRenderBackend backend)
	{
		using var engine = backend.Create(Surface.Offscreen(W, H), W, H, new EngineSettings());
		var scene = new Scene(engine);
		engine.GpuTimingEnabled = true;

		// The very first frame, after its last pass has recorded: every resource is then still as it was created
		scene.ShouldThrow(engine, scene.Passes[^1]);

		foreach (var pass in scene.Passes)
		{
			// An odd number of frames between, so the abandoned ones fall on both frame slots; then two in a row on one slot
			scene.Render(engine, 3);
			scene.ShouldThrow(engine, pass);
			scene.ShouldThrow(engine, pass);
		}

		// What a frame was asked to do is still to be done by the next one: the last Write to a buffer, and a capture
		var written = new FourTexels { A = new(1, 2, 3, 4), B = new(5, 6, 7, 8), C = new(9, 10, 11, 12), D = new(13, 14, 15, 16) };
		engine.Write(scene.Written, written);
		var path = Path.Combine(Path.GetTempPath(), $"kaldra-abandoned-{backend.Name}-{Guid.NewGuid():N}.png");
		try
		{
			engine.RequestCapture(path);
			scene.ShouldThrow(engine, scene.Passes[^1]);
			File.Exists(path).ShouldBeFalse($"{backend.Name}: an abandoned frame was captured");
			scene.Render(engine, 1);
			File.Exists(path).ShouldBeTrue($"{backend.Name}: the frame after an abandoned one was not captured");
			var (_, _, rgba) = PngReader.Read(path);
			Pixel(rgba, W / 4, H / 2).ShouldBe((255, 0, 0), $"{backend.Name}: the draw list's opacity layer in the frame after an abandoned one");
		}
		finally
		{
			File.Delete(path);
		}

		scene.Render(engine, 4);
		scene.ShouldHoldEveryRenderedFrame(engine, written, backend.Name);
		if (engine.GpuTimingEnabled)
			engine.LastFrameTimings.Count.ShouldBe(scene.Passes.Count, $"{backend.Name}: passes timed");
	}

	[Test]
	// Ahead of every test that brings up DirectX 12: its debug layer is on for the rest of the process once enabled, and with
	// it on, a Vulkan driver that presents through D3D12 can fail inside vkCreateSwapchainKHR.
	[NotInParallel(Order = -1)]
	public void A_pass_that_throws_leaves_a_window_presenting()
	{
		_ = new VulkanEngineSettings(); // load the backend so it self-registers (behind its own IsSupported probe)
		if (!Backends.Available.Any(b => b.Name == "Vulkan"))
			throw new TUnit.Core.Exceptions.SkipTestException("Vulkan is not available on this box.");

		WithinLimit("Vulkan: presenting to a window after a pass threw", () =>
		{
			var errors = CaptureErrors(ThrowIntoAWindow);
			errors.ShouldBeEmpty("Vulkan reported errors:\n  " + string.Join("\n  ", errors));
		});
	}

	private static void ThrowIntoAWindow()
	{
		GlfwWindowing.RegisterPlatform();
		using var window = Window.Create(WindowOptions.DefaultVulkan with
		{
			Size = new Vector2D<int>(256, 192),
			IsVisible = false,
			Title = "Kaldra abandoned frame test",
		});
		window.Initialize();
		var surface = window.VkSurface ?? throw new InvalidOperationException("The test window exposes no Vulkan surface.");

		using var engine = new VulkanBackend().Create(surface, window.FramebufferSize.X, window.FramebufferSize.Y, new VulkanEngineSettings());
		var scene = new Scene(engine);
		var written = new FourTexels { A = new(1, 2, 3, 4) };
		engine.Write(scene.Written, written);

		// More abandoned in a row than the swapchain has images: one that kept its image would leave none to acquire
		scene.Render(engine, 3);
		for (var i = 0; i < 8; i++)
			scene.ShouldThrow(engine, scene.Passes[i % scene.Passes.Count]);
		scene.Render(engine, 6);
		scene.ShouldHoldEveryRenderedFrame(engine, written, "in a window");

		// More captures that can't be written than it has images, either: their frames are presented all the same
		for (var i = 0; i < 8; i++)
			scene.ShouldFailToCapture(engine);
		scene.Render(engine, 6);
		scene.ShouldHoldEveryRenderedFrame(engine, written, "in a window, after captures that failed");

		// The window resized while the abandoned frame's image is still held
		scene.ShouldThrow(engine, scene.Passes[^1]);
		engine.Resize(window.FramebufferSize.X, window.FramebufferSize.Y);
		scene.Render(engine, 6);
		scene.ShouldHoldEveryRenderedFrame(engine, written, "in a window, resized after an abandoned frame");

		// Its surface taken away and given back meanwhile
		scene.ShouldThrow(engine, scene.Passes[^1]);
		var reattachable = engine.ShouldBeAssignableTo<IReattachableSurface>()!;
		reattachable.DetachSurface();
		reattachable.AttachSurface(surface, window.FramebufferSize.X, window.FramebufferSize.Y);
		scene.Render(engine, 6);
		scene.ShouldHoldEveryRenderedFrame(engine, written, "in a window, on a new surface after an abandoned frame");

		// And the engine disposed with one held
		scene.ShouldThrow(engine, scene.Passes[^1]);
	}

	/// <summary>A graph whose frames can be told apart by what they leave behind, any pass of which can be made to throw
	/// once it has recorded its work.</summary>
	private sealed class Scene
	{
		private readonly ResourceHandle _countedInBuffer = null!, _countedInImage = null!, _resolved = null!, _copied = null!;
		private string? _throwing;
		private int _rendered;

		public ConstantsHandle Written { get; } = null!;

		public IReadOnlyList<string> Passes { get; } = ["count.buffer", "count.image", "show.buffer", "show.image", "multisampled", "resolved", "constants", "list"];

		public Scene(IEngine engine)
		{
			engine.DefineTechnique("seed", TechniqueDescriptor.Compute("atomic_seed"));
			engine.DefineTechnique("count.buffer", TechniqueDescriptor.Compute("atomic_accumulate"));
			engine.DefineTechnique("count.image", TechniqueDescriptor.Compute("persistent_count", hasFragmentPush: true));
			engine.DefineTechnique("show.buffer", new TechniqueDescriptor("atomic_read_fragment"));
			engine.DefineTechnique("copy", new TechniqueDescriptor("float_copy"));
			engine.DefineTechnique("constants", new TechniqueDescriptor("float_write"));
			UIPainter.Create(engine, new UIHost()); // defines the ui technique; this draws no host
			TextureRef[] white = [engine.CreateTexture(TextureData.FromRgba8(1, 1, [255, 255, 255, 255], TextureFormat.Rgba8Unorm, generateMips: false))];

			// A red quad over the left half, inside an opaque group-opacity layer
			var red = Half4.FromStraight(1f, 0f, 0f, 1f);
			OverlayVertex[] vertices =
			[
				new(default, default, Half4.FromStraight(1f, 1f, 1f, 1f), default), // the layer's tint
				new(new(0, 0), new(0, 0), red, default),
				new(new(W / 2f, 0), new(1, 0), red, default),
				new(new(W / 2f, H), new(1, 1), red, default),
				new(new(0, H), new(0, 1), red, default),
			];
			ushort[] indices = [0, 1, 2, 0, 2, 3];
			var whole = new Rect(0, 0, W, H);
			DrawCommand[] commands =
			[
				new(whole, 0, 0, 0, VertexOffset: 0, Tag: DrawListGeometry.TagBeginLayer),
				new(whole, 0, 0, 6, VertexOffset: 1, Tag: 0),
				new(whole, 0, 0, 0, VertexOffset: 0, Tag: DrawListGeometry.TagEndLayer),
			];

			ConstantsHandle written = null!;
			ResourceHandle countedInBuffer = null!, countedInImage = null!, resolved = null!, copied = null!;
			engine.SetGraph(RenderGraph.Define(g =>
			{
				var counters = g.PersistentBuffer<uint>("counters", Counters);
				var row = g.Domain("row", Counters, 1);
				var texels = g.Domain("texels", Texels, 1);
				var one = g.Domain("one", 1, 1);
				var total = one.Persistent("total", Format.R32F);
				var shownBuffer = row.Color("shown.buffer", Format.R32Uint);
				var shownImage = one.Color("shown.image", Format.R32F);
				var multisampled = g.Domain("multisampled", Texels, 1, samples: 4).Color("multisampled", Format.Rgba16F);
				var single = texels.Color("single", Format.Rgba32F);
				var constants = texels.Color("constants", Format.Rgba32F);
				var values = written = g.Constants<FourTexels>("written");
				ResourceHandle[] countersOnly = [counters];
				ResourceHandle[] totalOnly = [total];

				g.Compute("count.buffer").ReadWrites(counters).Dispatch(ctx =>
				{
					ctx.Dispatch("count.buffer", (1, 1, 1), default, default, countersOnly);
					ThrowIfAsked("count.buffer");
				});
				g.Compute("count.image").ReadWrites(total).Dispatch(ctx =>
				{
					ctx.Dispatch("count.image", (1, 1, 1), [_rendered == 0 ? 1f : 0f, 0f, 0f, 0f], default, totalOnly);
					ThrowIfAsked("count.image");
				});
				g.Pass("show.buffer").Reads(counters).Writes(shownBuffer).Draw(ctx =>
				{
					ctx.FullScreen("show.buffer");
					ThrowIfAsked("show.buffer");
				});
				g.Pass("show.image").Samples(total).Writes(shownImage).Draw(ctx =>
				{
					ctx.FullScreen("copy", total);
					ThrowIfAsked("show.image");
				});
				g.Pass("multisampled").Reads(values).Writes(multisampled).Draw(ctx =>
				{
					ctx.FullScreen("constants");
					ThrowIfAsked("multisampled");
				});
				g.Pass("resolved").Samples(multisampled).Writes(single).Draw(ctx =>
				{
					ctx.FullScreen("copy", multisampled);
					ThrowIfAsked("resolved");
				});
				g.Pass("constants").Reads(values).Writes(constants).Draw(ctx =>
				{
					ctx.FullScreen("constants");
					ThrowIfAsked("constants");
				});
				g.Pass("list").Writes(g.Backbuffer).Draw(ctx =>
				{
					ctx.DrawList("ui", DrawListIdentity.Transient, white, vertices, indices, commands, [2f / W, 2f / H, -1f, -1f, 1f, 0f]);
					ThrowIfAsked("list");
				});
				countedInBuffer = g.Readback(shownBuffer);
				countedInImage = g.Readback(shownImage);
				resolved = g.Readback(single);
				copied = g.Readback(constants);
				g.Present(g.Backbuffer);
			}));
			(Written, _countedInBuffer, _countedInImage, _resolved, _copied) = (written, countedInBuffer, countedInImage, resolved, copied);
		}

		private void ThrowIfAsked(string pass)
		{
			if (_throwing == pass)
				throw new PassFailed(pass);
		}

		public void Render(IEngine engine, int frames)
		{
			for (var i = 0; i < frames; i++)
			{
				engine.Render(new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 });
				_rendered++;
			}
		}

		// The frame is rendered and presented; only its file can't be made
		public void ShouldFailToCapture(IEngine engine)
		{
			engine.RequestCapture(Path.Combine(Path.GetTempPath(), $"kaldra-missing-{Guid.NewGuid():N}", "frame.png"));
			Should.Throw<DirectoryNotFoundException>(() => engine.Render(new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 }));
			_rendered++;
		}

		public void ShouldThrow(IEngine engine, string pass)
		{
			_throwing = pass;
			try
			{
				Should.Throw<PassFailed>(() => engine.Render(new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 }));
			}
			finally
			{
				_throwing = null;
			}
		}

		// Both counts are of the frames rendered to their end and no others. A readback is a frame or two old, so they are
		// only bounded below, by fewer frames than any one round of these tests abandons.
		public void ShouldHoldEveryRenderedFrame(IEngine engine, FourTexels written, string what)
		{
			var counters = MemoryMarshal.Cast<byte, uint>(engine.Read(_countedInBuffer)).ToArray();
			counters[6].ShouldBeInRange((uint)_rendered - 3, (uint)_rendered, $"{what}: frames counted in the persistent buffer");
			counters[0].ShouldBe(counters[6] * Threads, $"{what}: one add per thread per frame");
			MemoryMarshal.Cast<byte, float>(engine.Read(_countedInImage))[0].ShouldBe(counters[6], $"{what}: frames counted in the persistent image");

			Vector4[] expected = [written.A, written.B, written.C, written.D];
			MemoryMarshal.Cast<byte, Vector4>(engine.Read(_copied)).ToArray().ShouldBe(expected, $"{what}: the constants last written");
			MemoryMarshal.Cast<byte, Vector4>(engine.Read(_resolved)).ToArray().ShouldBe(expected, $"{what}: the multisampled target's resolve");
		}
	}

	private static (int R, int G, int B) Pixel(byte[] rgba, int x, int y)
	{
		var i = (y * W + x) * 4;
		return (rgba[i], rgba[i + 1], rgba[i + 2]);
	}

	// Run on a thread of its own, which an engine belongs to, so that a wait on the GPU that never ends fails the test
	// rather than blocking the run. A background thread, since nothing can end such a wait and it must not keep the
	// process alive.
	private static void WithinLimit(string what, Action run)
	{
		ExceptionDispatchInfo? failure = null;
		var thread = new Thread(() =>
		{
			try { run(); }
			catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
		})
		{ IsBackground = true };
		thread.Start();
		thread.Join(Limit).ShouldBeTrue($"{what} did not finish within {Limit.TotalSeconds} seconds");
		failure?.Throw();
	}

	// Every backend reports its validation layer's complaints through KaldraLog, the last of them as the engine is disposed
	private static List<string> CaptureErrors(Action run)
	{
		var errors = new List<string>();
		var sink = KaldraLog.Sink;
		KaldraLog.Sink = (level, message) =>
		{
			if (level == KaldraLogLevel.Error)
				lock (errors)
					errors.Add(message);
		};
		try
		{
			run();
		}
		finally
		{
			KaldraLog.Sink = sink;
		}
		return errors;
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
