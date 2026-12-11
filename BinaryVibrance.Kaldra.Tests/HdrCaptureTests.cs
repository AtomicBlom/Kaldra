using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Backend.Vulkan;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// HDR output rendered and captured with no HDR display: an offscreen engine asked for HDR output presents half-float
/// scRGB, its frames capture to OpenEXR with their values above 1, and a PNG is refused them. The frame is the
/// <c>probe</c> technique's 0→2 ramp written straight to the backbuffer, so what lands in the file is known exactly.
/// GPU-gated — SKIPPED when <see cref="Backends.Available"/> is empty; each available backend is checked on its own.
/// </summary>
[NotInParallel] // brings backend devices up and down; concurrent bring-up is not something either backend survives
public class HdrCaptureTests
{
	private const int Width = 64;
	private const int Height = 16;
	private static readonly float[] Ramp = [2f, 2f, 2f, 1f]; // probe scales this by uv.x: 0 at the left, 2 at the right

	[Test]
	public void An_hdr_offscreen_frame_captures_to_exr_with_its_highlights()
	{
		var failures = new List<string>();
		foreach (var backend in AvailableBackends())
		{
			var path = TempPath(backend, ".exr");
			try
			{
				Capture(backend, hdr: true, path);
				if (!File.Exists(path))
				{
					failures.Add($"{backend.Name}: no EXR was written.");
					continue;
				}
				var image = ExrReader.Read(path);
				if ((image.Width, image.Height) != (Width, Height))
					failures.Add($"{backend.Name}: captured {image.Width}x{image.Height}, expected {Width}x{Height}.");
				var row = Height / 2;
				Check(failures, backend, "left edge", image.At(0, row, 0), 0f, 0.1f);
				Check(failures, backend, "middle", image.At(Width / 2, row, 1), 1f, 0.06f);
				Check(failures, backend, "right edge", image.At(Width - 1, row, 2), 2f, 0.1f);
			}
			finally
			{
				File.Delete(path);
			}
		}
		Console.WriteLine($"Checked: {string.Join(", ", AvailableBackends().Select(b => b.Name))}");
		failures.ShouldBeEmpty();
	}

	[Test]
	public void An_hdr_offscreen_frame_is_refused_a_png()
	{
		foreach (var backend in AvailableBackends())
		{
			var path = TempPath(backend, ".png");
			try
			{
				Capture(backend, hdr: true, path);
				File.Exists(path).ShouldBeFalse($"{backend.Name}: an HDR frame was written to a PNG, which clips it.");
			}
			finally
			{
				File.Delete(path);
			}
		}
	}

	[Test]
	public void An_sdr_offscreen_frame_captures_to_exr_decoded_to_linear()
	{
		var failures = new List<string>();
		foreach (var backend in AvailableBackends())
		{
			var path = TempPath(backend, ".exr");
			try
			{
				Capture(backend, hdr: false, path);
				var image = ExrReader.Read(path);
				var row = Height / 2;
				// The SDR target clips the ramp at 1; below that the sRGB encode and decode give back the linear value.
				Check(failures, backend, "quarter", image.At(Width / 4, row, 0), 0.5f, 0.04f);
				Check(failures, backend, "right edge", image.At(Width - 1, row, 0), 1f, 0.01f);
			}
			finally
			{
				File.Delete(path);
			}
		}
		failures.ShouldBeEmpty();
	}

	private static void Capture(IRenderBackend backend, bool hdr, string path)
	{
		using var engine = backend.Create(Surface.Offscreen(Width, Height), Width, Height, new EngineSettings { HdrOutput = hdr });
		engine.DefineTechnique("probe.opaque", new TechniqueDescriptor("probe", HasFragmentPush: true));
		engine.SetGraph(RenderGraph.Define(g =>
		{
			var screen = g.Backbuffer;
			g.Pass("ramp").Writes(screen).Draw(ctx => ctx.FullScreen("probe.opaque", Ramp));
			g.Present(screen);
		}));

		var inputs = new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 };
		for (var frame = 0; frame < 3; frame++)
		{
			if (frame == 2)
				engine.RequestCapture(path);
			engine.Render(inputs);
		}
	}

	private static void Check(List<string> failures, IRenderBackend backend, string where, float got, float expected, float tolerance)
	{
		if (MathF.Abs(got - expected) > tolerance)
			failures.Add($"{backend.Name}: the {where} should be about {expected} (got {got}).");
	}

	private static string TempPath(IRenderBackend backend, string extension) =>
		Path.Combine(Path.GetTempPath(), $"kaldra-hdr-{backend.Name}-{Guid.NewGuid():N}{extension}");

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
