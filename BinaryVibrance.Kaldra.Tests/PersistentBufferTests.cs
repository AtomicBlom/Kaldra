using System.Runtime.InteropServices;
using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Backend.Vulkan;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// Persistent GPU buffers (<see cref="GraphBuilder.PersistentBuffer{T}"/>) and reading a GPU buffer in a later pass
/// (<see cref="PassBuilder.Reads(BufferHandle)"/>): what the declaration says, the barrier a read derives, and on the GPU
/// that compute passes' atomics accumulate in it across frames from zero, survive a resize, and reach a raster and a
/// compute pass that read it.
/// </summary>
[NotInParallel] // one GPU engine at a time
public class PersistentBufferTests
{
	[Test]
	public void A_persistent_buffer_is_one_buffer_that_persists_and_ignores_the_window()
	{
		BufferHandle persistent = null!, transient = null!;
		var graph = RenderGraph.Define(g =>
		{
			persistent = g.PersistentBuffer<uint>("counters", 8);
			transient = g.Buffer<uint>("scratch", 8);
		});

		persistent.Kind.ShouldBe(ResourceKind.Buffer);
		persistent.Persists.ShouldBeTrue();
		(persistent.ElementCount, persistent.Stride, persistent.ByteSize).ShouldBe((8, 4, 32));
		persistent.FollowsSwapchain.ShouldBeFalse("a resize must not reallocate it, and lose its contents");
		transient.Persists.ShouldBeFalse();
		graph.Dump().ShouldContain("persists");
	}

	[Test]
	public void Persisting_is_part_of_the_graph_hash()
	{
		static RenderGraph Graph(bool persists) => RenderGraph.Define(g =>
		{
			var counters = persists ? g.PersistentBuffer<uint>("counters", 8) : g.Buffer<uint>("counters", 8);
			g.Compute("count").ReadWrites(counters).Dispatch(_ => { });
		});

		Graph(persists: true).Hash().ShouldNotBe(Graph(persists: false).Hash());
		Graph(persists: true).Hash().ShouldBe(Graph(persists: true).Hash());
	}

	[Test]
	public void Reading_a_gpu_buffer_waits_for_the_compute_that_wrote_it()
	{
		var plan = BarrierPlan.Derive(GraphSchedule.Derive(RenderGraph.Define(g =>
		{
			var counters = g.PersistentBuffer<uint>("counters", 8);
			var parameters = g.Storage<uint>("parameters", 8);
			var shown = g.Domain("shown", 8, 1).Color("shown", Format.R32Uint);
			g.Compute("count").ReadWrites(counters).Dispatch(_ => { });
			g.Compute("count.again").ReadWrites(counters).Dispatch(_ => { });
			g.Pass("show").Reads(counters).Reads(parameters).Writes(shown).Draw(_ => { });
		})));

		static PassBarriers Pass(BarrierPlan plan, string name) => plan.Passes.Single(p => p.Pass.Name == name);
		Pass(plan, "count.again").Transitions.ShouldContain(t => t.Resource.Name == "counters" && t.From == ResourceState.Storage && t.To == ResourceState.Storage);
		Pass(plan, "show").Transitions.ShouldContain(t => t.Resource.Name == "counters" && t.From == ResourceState.Storage && t.To == ResourceState.ShaderRead);
		Pass(plan, "show").Transitions.ShouldNotContain(t => t.Resource.Name == "parameters", "an app-written storage buffer is host-coherent");
	}

	// ── On the GPU ───────────────────────────────────────────────────────────────────────────────────────────────────

	private const int Counters = 8;
	private const int Threads = 64; // atomic_accumulate's numthreads

	[Test]
	public void Atomics_accumulate_in_a_persistent_buffer_across_frames_and_a_resize_and_later_passes_read_it()
	{
		var checkedOn = new List<string>();
		foreach (var backend in AvailableBackends())
		{
			using var engine = backend.Create(Surface.Offscreen(16, 16), 16, 16, new EngineSettings());
			engine.DefineTechnique("atomic.seed", TechniqueDescriptor.Compute("atomic_seed"));
			engine.DefineTechnique("atomic.accumulate", TechniqueDescriptor.Compute("atomic_accumulate"));
			engine.DefineTechnique("atomic.read.fragment", new TechniqueDescriptor("atomic_read_fragment"));
			engine.DefineTechnique("atomic.read.compute", TechniqueDescriptor.Compute("atomic_read_compute"));

			ResourceHandle? fromFragment = null, fromCompute = null;
			engine.SetGraph(RenderGraph.Define(g =>
			{
				var counters = g.PersistentBuffer<uint>("counters", Counters);
				var row = g.Domain("row", Counters, 1);
				var shown = row.Color("shown", Format.R32Uint);
				var copied = row.Color("copied", Format.R32F);
				ResourceHandle[] countersOnly = [counters];
				ResourceHandle[] copiedOnly = [copied];

				// Two passes read-writing the buffer back to back, then a raster and a compute pass reading it
				g.Compute("seed").ReadWrites(counters).Dispatch(ctx => ctx.Dispatch("atomic.seed", (1, 1, 1), default, default, countersOnly));
				g.Compute("accumulate").ReadWrites(counters).Dispatch(ctx => ctx.Dispatch("atomic.accumulate", (1, 1, 1), default, default, countersOnly));
				g.Pass("show").Reads(counters).Writes(shown).Draw(ctx => ctx.FullScreen("atomic.read.fragment"));
				g.Compute("copy").Reads(counters).ReadWrites(copied).Dispatch(ctx => ctx.Dispatch("atomic.read.compute", (1, 1, 1), default, default, copiedOnly));
				fromFragment = g.Readback(shown);
				fromCompute = g.Readback(copied);
				g.Pass("view").Writes(g.Backbuffer).Draw(_ => { });
				g.Present(g.Backbuffer);
			}));

			const int FramesBefore = 10, FramesAfter = 10;
			RenderFrames(engine, FramesBefore);
			var before = Read(engine, fromFragment!, fromCompute!, backend.Name);
			ShouldHaveAccumulated(before, minimumFrames: FramesBefore - 3, $"{backend.Name}: after {FramesBefore} frames");

			engine.Resize(24, 12);
			RenderFrames(engine, FramesAfter);
			var after = Read(engine, fromFragment!, fromCompute!, backend.Name);
			ShouldHaveAccumulated(after, minimumFrames: FramesBefore + FramesAfter - 3, $"{backend.Name}: {FramesAfter} frames after a resize");
			checkedOn.Add(backend.Name);
		}
		Console.WriteLine($"Checked: {string.Join(", ", checkedOn)}");
	}

	// Ordinary writes, so that Vulkan's validation layer sees them for what they are: it takes an atomic for a read alone, and
	// says nothing of a barrier missing after one. A barrier missing between this buffer's passes, or its frames, fails here.
	[Test]
	public void Ordinary_writes_to_a_persistent_buffer_reach_later_passes_and_the_next_frame()
	{
		foreach (var backend in AvailableBackends())
		{
			using var engine = backend.Create(Surface.Offscreen(16, 16), 16, 16, new EngineSettings());
			engine.DefineTechnique("plain.accumulate", TechniqueDescriptor.Compute("plain_accumulate"));
			engine.DefineTechnique("atomic.read.fragment", new TechniqueDescriptor("atomic_read_fragment"));
			engine.DefineTechnique("atomic.read.compute", TechniqueDescriptor.Compute("atomic_read_compute"));

			ResourceHandle? fromFragment = null, fromCompute = null;
			engine.SetGraph(RenderGraph.Define(g =>
			{
				var counters = g.PersistentBuffer<uint>("counters", Counters);
				var row = g.Domain("row", Counters, 1);
				var shown = row.Color("shown", Format.R32Uint);
				var copied = row.Color("copied", Format.R32F);
				ResourceHandle[] countersOnly = [counters];
				ResourceHandle[] copiedOnly = [copied];

				g.Compute("accumulate").ReadWrites(counters).Dispatch(ctx => ctx.Dispatch("plain.accumulate", (1, 1, 1), default, default, countersOnly));
				g.Compute("accumulate.again").ReadWrites(counters).Dispatch(ctx => ctx.Dispatch("plain.accumulate", (1, 1, 1), default, default, countersOnly));
				g.Pass("show").Reads(counters).Writes(shown).Draw(ctx => ctx.FullScreen("atomic.read.fragment"));
				g.Compute("copy").Reads(counters).ReadWrites(copied).Dispatch(ctx => ctx.Dispatch("atomic.read.compute", (1, 1, 1), default, default, copiedOnly));
				fromFragment = g.Readback(shown);
				fromCompute = g.Readback(copied);
				g.Pass("view").Writes(g.Backbuffer).Draw(_ => { });
				g.Present(g.Backbuffer);
			}));

			const int Frames = 10;
			RenderFrames(engine, Frames);
			var read = Read(engine, fromFragment!, fromCompute!, backend.Name);
			read[0].ShouldBeInRange(2u * (Frames - 3), 2u * Frames, $"{backend.Name}: two adds a frame, read back a frame or two late");
			for (var i = 0; i < Counters; i++)
				read[i].ShouldBe(read[0] * (uint)(i + 1), $"{backend.Name}: counter {i}");
		}
	}

	private static void RenderFrames(IEngine engine, int frames)
	{
		var inputs = new FrameInputs { Time = 0, DeltaSeconds = 1.0 / 60.0 };
		for (var frame = 0; frame < frames; frame++)
			engine.Render(inputs);
	}

	// The counters as the raster pass read them, checked against the compute pass's reading of the same frame
	private static uint[] Read(IEngine engine, ResourceHandle fromFragment, ResourceHandle fromCompute, string backend)
	{
		var shown = MemoryMarshal.Cast<byte, uint>(engine.Read(fromFragment)).ToArray();
		var copied = MemoryMarshal.Cast<byte, float>(engine.Read(fromCompute)).ToArray();
		shown.Length.ShouldBe(Counters, $"{backend}: the raster pass's reading");
		copied.Select(c => (uint)c).ShouldBe(shown, $"{backend}: the compute pass read what the raster pass read");
		return shown;
	}

	// What atomic_accumulate leaves after the frames counter 6 counted, from a buffer that started at zero and was
	// never reset. A readback is a frame or two old, so the count is only bounded below; a buffer per frame in flight
	// rather than one shared would count about half the frames.
	private static void ShouldHaveAccumulated(uint[] counters, int minimumFrames, string what)
	{
		var frames = counters[6];
		frames.ShouldBeGreaterThanOrEqualTo((uint)minimumFrames, $"{what}: frames counted (a buffer per frame, or one reset, counts fewer)");
		counters[0].ShouldBe(frames * Threads, $"{what}: one add per thread per frame");
		counters[1].ShouldBe((uint)Threads - 1, $"{what}: the max of the thread indices");
		counters[2].ShouldBe(500u, $"{what}: the min against the seed of 1000");
		counters[3].ShouldBeInRange(1u, (uint)Threads, $"{what}: the first compare-exchange's winner, its index + 1");
		counters[4].ShouldBe(1u, $"{what}: one compare-exchange ever found zero");
		counters[5].ShouldBe(0u, $"{what}: the counter nothing touches");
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
