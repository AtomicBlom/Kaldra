using System.Runtime.InteropServices;
using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Backend.Vulkan;
using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// A shader's <c>SV_Target0</c> reaches the first image its pass names in <c>.Writes</c>, whichever the graph declared
/// first. The two images have different formats, so a pipeline baked for the formats in another order than the targets
/// are bound in is a validation error, not only a wrong value. The order itself is pinned on the CPU by
/// <see cref="BarrierPlanTests"/>, which is what covers WebGPU: that backend runs only in a browser, and reads the same list.
/// GPU-gated: SKIPPED when no backend is available.
/// </summary>
[NotInParallel] // one GPU engine at a time, and KaldraLog.Sink is process-wide
public class ColorOutputOrderTests
{
	// What two_outputs.slang writes to each output, as far as each format keeps it: one channel of R32F, two of Rg32F.
	private static readonly float[] First = [1, 2];
	private static readonly float[] Second = [5, 6];

	[Test]
	public void The_first_output_reaches_the_first_image_the_pass_writes()
	{
		var checkedOn = new List<string>();
		foreach (var backend in AvailableBackends())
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
				// Disposed inside the capture: DirectX 12 reports its debug layer's tally on teardown.
				using var engine = backend.Create(Surface.Offscreen(4, 4), 4, 4, new EngineSettings());
				engine.DefineTechnique("two.outputs", new TechniqueDescriptor("two_outputs"));

				// One engine, one graph after the other, differing only in the order the pass names its images in.
				foreach (var declaredOrder in new[] { false, true, false })
				{
					var (one, two) = Render(engine, declaredOrder);
					var what = $"{backend.Name}, writing {(declaredOrder ? "(one, two)" : "(two, one)")}";
					one.ShouldBe((declaredOrder ? First : Second)[..1], $"{what}: image one");
					two.ShouldBe(declaredOrder ? Second : First, $"{what}: image two");
				}
			}
			finally
			{
				KaldraLog.Sink = previous;
			}
			errors.ShouldBeEmpty($"{backend.Name}: {string.Join("\n", errors)}");
			checkedOn.Add(backend.Name);
		}
		Console.WriteLine($"Checked: {string.Join(", ", checkedOn)}");
	}

	// The first texel of each image, the graph declaring `one` first whichever the pass names first.
	private static (float[] One, float[] Two) Render(IEngine engine, bool declaredOrder)
	{
		ResourceHandle? readOne = null, readTwo = null;
		engine.SetGraph(RenderGraph.Define(g =>
		{
			var domain = g.Domain("texels", 4, 4);
			var one = domain.Color("one", Format.R32F);
			var two = domain.Color("two", Format.Rg32F);
			var pass = g.Pass("outputs");
			_ = declaredOrder ? pass.Writes(one, two) : pass.Writes(two, one);
			pass.Draw(ctx => ctx.FullScreen("two.outputs"));
			readOne = g.Readback(one);
			readTwo = g.Readback(two);
			g.Pass("view").Writes(g.Backbuffer).Draw(_ => { });
			g.Present(g.Backbuffer);
		}));

		var inputs = new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 };
		for (var frame = 0; frame < 6; frame++) // a readback is a frame or two old by design
			engine.Render(inputs);

		return (MemoryMarshal.Cast<byte, float>(engine.Read(readOne!))[..1].ToArray(),
			MemoryMarshal.Cast<byte, float>(engine.Read(readTwo!))[..2].ToArray());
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
