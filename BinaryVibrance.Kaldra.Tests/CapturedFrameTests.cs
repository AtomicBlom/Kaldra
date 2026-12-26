using System.Runtime.InteropServices;
using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Backend.Vulkan;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// A frame captured for the app rather than to a file: it holds what a file of the same frame does, on every backend and
/// in HDR as well as SDR, and the app gets it between frames, when it can use the engine. GPU-gated: SKIPPED when
/// <see cref="Backends.Available"/> is empty.
/// </summary>
[NotInParallel] // brings backend devices up and down; concurrent bring-up is not something either backend survives
public class CapturedFrameTests
{
	// Narrow enough that DirectX 12 pads each row of its copy
	private const int Width = 50;
	private const int Height = 20;
	private static readonly FrameInputs Inputs = new() { Time = 0, DeltaSeconds = 1.0 / 60.0 };

	[Test]
	public void A_captured_frame_holds_what_a_png_of_it_does()
	{
		foreach (var backend in AvailableBackends())
		{
			using var engine = Create(backend, hdr: false);
			var path = Path.Combine(Path.GetTempPath(), $"kaldra-frame-{backend.Name}-{Guid.NewGuid():N}.png");
			try
			{
				engine.RequestCapture(path);
				engine.Render(Inputs);
				var frame = Take(engine);

				var (w, h, rgba) = PngReader.Read(path);
				(frame.Width, frame.Height, frame.Format).ShouldBe((w, h, Format.Rgba8Srgb), backend.Name);
				frame.Pixels.ToArray().ShouldBe(rgba, backend.Name);
			}
			finally
			{
				File.Delete(path);
			}
		}
	}

	[Test]
	public void An_hdr_frame_keeps_its_values_above_one()
	{
		foreach (var backend in AvailableBackends())
		{
			using var engine = Create(backend, hdr: true);
			var frame = Take(engine);

			(frame.Width, frame.Height, frame.Format).ShouldBe((Width, Height, Format.Rgba16F), backend.Name);
			var values = MemoryMarshal.Cast<byte, Half>(frame.Pixels.Span);
			values.Length.ShouldBe(Width * Height * 4, backend.Name);
			var lastRow = (Height - 1) * Width * 4;
			((float)values[lastRow]).ShouldBe(0f, 0.1f, $"{backend.Name}: the left edge");
			((float)values[lastRow + (Width - 1) * 4 + 1]).ShouldBe(2f, 0.1f, $"{backend.Name}: the right edge");
		}
	}

	[Test]
	public void The_app_can_use_the_engine_when_it_gets_its_frame()
	{
		foreach (var backend in AvailableBackends())
		{
			using var engine = Create(backend, hdr: false);
			var rendered = 0;
			var taken = new List<int>();
			engine.RequestCapture(first =>
			{
				taken.Add(rendered);
				engine.CreateTexture(TextureData.FromRgba8(first.Width, first.Height, first.Pixels.ToArray(), TextureFormat.Rgba8Srgb, generateMips: false));
				engine.SetGraph(Ramp());
				engine.RequestCapture(second =>
				{
					taken.Add(rendered);
					second.Pixels.ToArray().ShouldBe(first.Pixels.ToArray(), backend.Name);
				});
			});

			for (; rendered < 4; rendered++)
				engine.Render(Inputs);

			taken.ShouldBe([0, 1], backend.Name);
		}
	}

	[Test]
	public void An_app_that_throws_on_its_frame_is_heard_and_not_called_again()
	{
		foreach (var backend in AvailableBackends())
		{
			using var engine = Create(backend, hdr: false);
			var calls = 0;
			engine.RequestCapture(_ =>
			{
				calls++;
				throw new InvalidOperationException("on purpose");
			});

			Should.Throw<InvalidOperationException>(() => engine.Render(Inputs)).Message.ShouldBe("on purpose", backend.Name);
			engine.Render(Inputs);

			calls.ShouldBe(1, backend.Name);
			Take(engine).Width.ShouldBe(Width, backend.Name);
		}
	}

	[Test]
	public void A_frame_whose_pass_throws_leaves_the_capture_to_the_next()
	{
		foreach (var backend in AvailableBackends())
		{
			var throwing = true;
			using var engine = Create(backend, hdr: false, () =>
			{
				if (throwing)
					throw new InvalidOperationException("on purpose");
			});
			var taken = 0;
			engine.RequestCapture(_ => taken++);

			Should.Throw<InvalidOperationException>(() => engine.Render(Inputs));
			taken.ShouldBe(0, backend.Name);
			throwing = false;
			engine.Render(Inputs);

			taken.ShouldBe(1, backend.Name);
		}
	}

	[Test]
	public void A_file_that_cannot_be_written_fails_one_frame_and_no_more()
	{
		foreach (var backend in AvailableBackends())
		{
			using var engine = Create(backend, hdr: false);
			engine.RequestCapture(Path.Combine(Path.GetTempPath(), $"kaldra-missing-{Guid.NewGuid():N}", "frame.png"));

			Should.Throw<DirectoryNotFoundException>(() => engine.Render(Inputs), backend.Name);
			engine.Render(Inputs);

			Take(engine).Width.ShouldBe(Width, backend.Name);
		}
	}

	[Test]
	public void A_capture_asked_for_while_a_frame_is_captured_is_the_next_frames()
	{
		foreach (var backend in AvailableBackends())
		{
			var taken = new List<string>();
			IEngine? engine = null;
			var asking = true;
			engine = Create(backend, hdr: false, () =>
			{
				if (asking)
					engine!.RequestCapture(_ => taken.Add("asked for by a pass"));
				asking = false;
			});
			using (engine)
			{
				engine.RequestCapture(_ => taken.Add("asked for before the frame"));
				engine.Render(Inputs);
				taken.ShouldBe(["asked for before the frame"], backend.Name);

				engine.Render(Inputs);
				engine.Render(Inputs);
				taken.ShouldBe(["asked for before the frame", "asked for by a pass"], backend.Name);
			}
		}
	}

	[Test]
	public void A_request_replaces_one_no_frame_has_taken()
	{
		foreach (var backend in AvailableBackends())
		{
			using var engine = Create(backend, hdr: false);
			var taken = new List<string>();
			engine.RequestCapture(_ => taken.Add("first"));
			engine.RequestCapture(_ => taken.Add("second"));

			engine.Render(Inputs);
			engine.Render(Inputs);

			taken.ShouldBe(["second"], backend.Name);
		}
	}

	[Test]
	public void A_frame_resized_after_it_was_asked_for_comes_at_its_new_size()
	{
		foreach (var backend in AvailableBackends())
		{
			using var engine = Create(backend, hdr: false);
			engine.Render(Inputs);
			CapturedFrame? taken = null;
			engine.RequestCapture(frame => taken = frame);
			engine.Resize(Width + 7, Height + 3);

			// Vulkan rebuilds its target at the end of the frame it learns of the resize in, so that one is the old size
			engine.Render(Inputs);
			(taken.ShouldNotBeNull().Width, taken.Height).ShouldBeOneOf((Width, Height), (Width + 7, Height + 3));
			taken.Pixels.Length.ShouldBe(taken.Width * taken.Height * 4, backend.Name);

			var next = Take(engine);
			(next.Width, next.Height, next.Pixels.Length).ShouldBe((Width + 7, Height + 3, (Width + 7) * (Height + 3) * 4), backend.Name);
		}
	}

	[Test]
	public void A_capture_needs_somewhere_to_go()
	{
		foreach (var backend in AvailableBackends())
		{
			using var engine = Create(backend, hdr: false);
			Should.Throw<ArgumentNullException>(() => engine.RequestCapture((string)null!), backend.Name);
			Should.Throw<ArgumentNullException>(() => engine.RequestCapture((Action<CapturedFrame>)null!), backend.Name);
			engine.Render(Inputs);
		}
	}

	private static CapturedFrame Take(IEngine engine)
	{
		CapturedFrame? taken = null;
		engine.RequestCapture(frame => taken = frame);
		engine.Render(Inputs);
		return taken.ShouldNotBeNull();
	}

	private static IEngine Create(IRenderBackend backend, bool hdr, Action? recording = null)
	{
		var engine = backend.Create(Surface.Offscreen(Width, Height), Width, Height, new EngineSettings { HdrOutput = hdr });
		engine.DefineTechnique("ramp", new TechniqueDescriptor("probe", HasFragmentPush: true));
		engine.SetGraph(Ramp(recording));
		return engine;
	}

	// From 0 at the left to 2 at the right
	private static RenderGraph Ramp(Action? recording = null) => RenderGraph.Define(g =>
	{
		var screen = g.Backbuffer;
		g.Pass("ramp").Writes(screen).Draw(ctx =>
		{
			ctx.FullScreen("ramp", [2f, 2f, 1f, 1f]);
			recording?.Invoke();
		});
		g.Present(screen);
	});

	private static IReadOnlyList<IRenderBackend> AvailableBackends()
	{
		// Touch each backend's settings type so its assembly loads and self-registers into Backends.Available.
		_ = new VulkanEngineSettings();
		_ = new DirectX12EngineSettings();
		if (Backends.Available.Count == 0)
			throw new TUnit.Core.Exceptions.SkipTestException("No GPU backend is available on this box (Backends.Available is empty).");
		return Backends.Available;
	}
}
