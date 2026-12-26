using System.Runtime.InteropServices;
using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// The heap DirectX 12's samplers are read from: that they stay clear of the one handle NVIDIA's driver can't read
/// through, and stay bound when the descriptor heap beside theirs is replaced in the middle of a pass. That each is the
/// sampler its technique asks for is <see cref="CachedPipelineSamplerTests"/>' to check.
/// </summary>
[NotInParallel] // one GPU engine at a time, and KaldraLog.Sink is process-wide
public class DirectX12SamplerHeapTests
{
	[Test]
	[Arguments(0x35678A0001FF00ul, 8, true)]     // its eighth is the handle
	[Arguments(0x35678A0001FF00ul, 7, false)]    // and stops just short of it
	[Arguments(0x35678A0001FFE0ul, 1, true)]
	[Arguments(0x35678A00020000ul, 18, false)]   // starts just past it
	[Arguments(0x35678A0000FF00ul, 2048, false)] // the biggest heap there is, ending short
	[Arguments(0x10000ul, 2048, true)]           // and the same ending on it
	[Arguments(0x3FE00ul, 18, true)]             // every block has one
	public void The_handle_the_driver_cannot_read_is_found(ulong start, int samplers, bool found) =>
		DirectX12SamplerHeap.HasUnreadable(start, (ulong)samplers * 32).ShouldBe(found);

	[Test]
	public void Samplers_stay_bound_when_the_descriptor_heap_grows_in_a_pass()
	{
		if (Backends.Available.FirstOrDefault(b => b.Name == "DirectX12") is not { } backend)
			throw new TUnit.Core.Exceptions.SkipTestException("DirectX 12 is not available on this box.");

		var log = new List<(KaldraLogLevel Level, string Message)>();
		var previous = KaldraLog.Sink;
		KaldraLog.Sink = (level, message) =>
		{
			lock (log) log.Add((level, message));
		};
		try
		{
			// Scoped so the engine is disposed inside the capture: it reports its debug layer's tally on teardown.
			using var engine = backend.Create(Surface.Offscreen(2, 1), 2, 1, new EngineSettings { EnableValidation = true });
			engine.DefineTechnique("ramp", new TechniqueDescriptor("depth_ramp", DepthTest: DepthCompare.Always));
			engine.DefineTechnique("compare", new TechniqueDescriptor("compare_probe", SampleCompare: DepthCompare.LessOrEqual));

			ResourceHandle? result = null;
			engine.SetGraph(RenderGraph.Define(g =>
			{
				var ramp = g.Screen.Depth("ramp", Format.Depth32F);
				var compared = g.Screen.Color("compared", Format.R32F);
				g.Pass("ramp").WritesDepth(ramp).Draw(ctx => ctx.FullScreen("ramp"));
				// More draws of one technique than a frame's descriptors, so the heap is replaced between two of them
				g.Pass("compare").Samples(ramp).Writes(compared).Draw(ctx =>
				{
					for (var i = 0; i < 1000; i++)
						ctx.FullScreen("compare", ramp);
				});
				result = g.Readback(compared);
				g.Pass("view").Writes(g.Backbuffer).Draw(_ => { });
				g.Present(g.Backbuffer);
			}));

			for (var frame = 0; frame < 6; frame++) // a readback is a frame or two old by design
			{
				engine.Render(new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 });
				engine.WaitIdle();
			}
			MemoryMarshal.Cast<byte, float>(engine.Read(result!)).ToArray().ShouldBe([0f, 1f], "The ramp is 0.25 then 0.75, compared with 0.5.");
		}
		finally
		{
			KaldraLog.Sink = previous;
		}

		log.ShouldContain(entry => entry.Message.Contains("descriptor heap grew"), "The pass should outgrow the heap, or this checks nothing.");
		log.Where(entry => entry.Level == KaldraLogLevel.Error).ShouldBeEmpty();
	}
}
