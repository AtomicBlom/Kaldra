using System.Runtime.InteropServices;
using BinaryVibrance.Kaldra.Backend.DirectX12;
using BinaryVibrance.Kaldra.Backend.Vulkan;
using BinaryVibrance.Kaldra.Core.Diagnostics;
using BinaryVibrance.Kaldra.Core.Graph;
using BinaryVibrance.Kaldra.Core.Hosting;
using BinaryVibrance.Kaldra.Core.Materials;
using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// Images with a memory of one frame (<see cref="GraphBuilder.History"/>): what the declaration says, what the graph
/// refuses, how the two handles trade images, and on the GPU that <see cref="HistoryPair.Previous"/> holds exactly what
/// was written into <see cref="HistoryPair.Current"/> one frame before, whichever kind of pass writes it and across a
/// resize.
/// </summary>
[NotInParallel] // one GPU engine at a time, and KaldraLog.Sink is process-wide
public class HistoryPairTests
{
	[Test]
	public void A_history_is_two_persistent_images_one_naming_the_others_last_frame()
	{
		HistoryPair history = default;
		var graph = RenderGraph.Define(g => history = g.Domain("grid", 8, 4).History("light", Format.Rgba16F));

		history.Current.Kind.ShouldBe(ResourceKind.Persistent);
		history.Previous.Kind.ShouldBe(ResourceKind.Persistent);
		history.Previous.LastFrameOf.ShouldBeSameAs(history.Current);
		history.Current.LastFrameOf.ShouldBeNull();
		(history.Current.Name, history.Previous.Name).ShouldBe(("light", "light.previous"));
		history.Previous.Resolve().ShouldBe((8, 4));
		graph.Dump().ShouldContain("last frame of light");
	}

	[Test]
	public void A_history_is_not_the_same_graph_as_two_persistents()
	{
		static RenderGraph Graph(bool history) => RenderGraph.Define(g =>
		{
			var grid = g.Domain("grid", 8, 4);
			var (previous, current) = history
				? grid.History("light", Format.R32F)
				: new HistoryPair(Previous: null!, Current: grid.Persistent("light", Format.R32F));
			previous ??= grid.Persistent("light.previous", Format.R32F);
			g.Compute("blend").Samples(previous).ReadWrites(current).Dispatch(_ => { });
		});

		Graph(history: true).Hash().ShouldNotBe(Graph(history: false).Hash());
		Graph(history: true).Hash().ShouldBe(Graph(history: true).Hash());
	}

	[Test]
	public void A_history_drawn_into_by_the_frames_last_pass_is_stored()
	{
		var plan = BarrierPlan.Derive(GraphSchedule.Derive(RenderGraph.Define(g =>
		{
			var (previous, current) = g.Domain("grid", 8, 4).History("light", Format.Rgba16F, noClear: true);
			g.Pass("blend").Samples(previous).Writes(current).Draw(_ => { });
		})));

		var attachment = plan.Passes.Single().Attachments.Single();
		attachment.Store.ShouldBe(StoreAction.Store, "next frame reads it, and a tile-based GPU may discard what isn't stored");
		attachment.Load.ShouldBe(LoadAction.DontCare);
	}

	[Test]
	public void Writing_last_frames_image_is_refused() =>
		Refused(g =>
		{
			var (previous, current) = g.History("light", Format.R32F);
			g.Compute("blend").ReadWrites(previous, current).Dispatch(_ => { });
		}).ShouldContain("'light.previous'");

	[Test]
	public void Reading_this_frames_image_before_it_is_written_is_refused() =>
		Refused(g =>
		{
			var (previous, current) = g.History("light", Format.R32F);
			var shown = g.Screen.Color("shown", Format.R32F);
			g.Pass("show").Samples(current).Writes(shown).Draw(_ => { });
			g.Compute("blend").Samples(previous).ReadWrites(current).Dispatch(_ => { });
		}).ShouldContain("Sample 'light.previous'");

	[Test]
	public void Blending_onto_this_frames_image_before_it_is_written_is_refused() =>
		Refused(g =>
		{
			var (previous, current) = g.History("light", Format.Rgba16F);
			g.Pass("blend").Samples(previous).Blends(current).Draw(_ => { });
		}).ShouldContain("blends onto 'light' before any pass writes it");

	[Test]
	public void Blending_onto_this_frames_image_once_it_is_written_keeps_what_was_written()
	{
		var plan = BarrierPlan.Derive(GraphSchedule.Derive(RenderGraph.Define(g =>
		{
			var (previous, current) = g.History("light", Format.Rgba16F);
			g.Pass("carry").Samples(previous).Writes(current).Draw(_ => { });
			g.Pass("add").Blends(current).Draw(_ => { });
		})));

		plan.Passes.Select(p => p.Attachments.Single().Load).ShouldBe([LoadAction.Clear, LoadAction.Load]);
	}

	[Test]
	public void Sampling_last_frames_image_when_nothing_writes_this_frames_is_refused() =>
		Refused(g =>
		{
			var history = g.History("light", Format.R32F);
			var shown = g.Screen.Color("shown", Format.R32F);
			g.Pass("show").Samples(history.Previous).Writes(shown).Draw(_ => { });
		}).ShouldContain("no pass writes 'light'");

	[Test]
	public void The_handles_trade_images_each_frame_and_no_other_handle_moves()
	{
		HistoryPair history = default;
		ResourceHandle other = null!;
		var graph = RenderGraph.Define(g =>
		{
			other = g.Persistent("exposure", Format.R32F);
			history = g.History("light", Format.R32F);
		});
		var swap = new HistorySwap(graph.Resources);

		var written = new List<int>();
		for (var frame = 0; frame < 4; frame++)
		{
			if (frame > 0)
				swap.Image(history.Previous.Id).ShouldBe(written[^1], "last frame's image is the one last frame wrote");
			written.Add(swap.Image(history.Current.Id));
			swap.Image(history.Current.Id).ShouldNotBe(swap.Image(history.Previous.Id));
			swap.Image(other.Id).ShouldBe(other.Id);
			swap.EndFrame();
		}

		var sampled = new HashSet<int> { history.Previous.Id };
		swap.UsedAs(sampled, history.Current.Id).ShouldBeTrue("either image is sampled every second frame");
		swap.UsedAs(sampled, other.Id).ShouldBeFalse();
	}

	private static string Refused(Action<GraphBuilder> author) =>
		Should.Throw<GraphValidationException>(() => GraphSchedule.Derive(RenderGraph.Define(author))).Message;

	// ── On the GPU ───────────────────────────────────────────────────────────────────────────────────────────────────

	private const int Width = 8; // history_shift_compute's numthreads

	[Test]
	[Arguments(false)]
	[Arguments(true)]
	public void Last_frames_image_holds_what_was_written_one_frame_ago(bool compute)
	{
		foreach (var backend in AvailableBackends())
		{
			var errors = CaptureErrors(() =>
			{
				using var engine = Engine(backend);
				var frame = 0;
				HistoryPair history = default;
				engine.SetGraph(Shifting(compute, height: 1, g => g.Domain("row", Width, 1).History("row", Format.R32F), () => frame, h => history = h));

				Render(engine, 3 * Width, ref frame);
				ShouldBeConsecutiveFrames(engine, history, frame, $"{backend.Name}: after {frame} frames");

				// A fixed-size image is left alone by a resize, so the run of frames carries straight on through it. An odd
				// number of frames before it, so that a resize putting the two images back as they began would show.
				Render(engine, 1, ref frame);
				engine.Resize(24, 12);
				Render(engine, 5, ref frame);
				ShouldBeConsecutiveFrames(engine, history, frame, $"{backend.Name}: 5 frames after a resize");
			});
			errors.ShouldBeEmpty($"{backend.Name} reported errors:\n  " + string.Join("\n  ", errors));
		}
	}

	[Test]
	[Arguments(false)]
	[Arguments(true)]
	public void A_screen_sized_history_works_again_after_a_resize(bool compute)
	{
		foreach (var backend in AvailableBackends())
		{
			var errors = CaptureErrors(() =>
			{
				using var engine = Engine(backend);
				var frame = 0;
				HistoryPair history = default;
				engine.SetGraph(Shifting(compute, height: 2, g => g.History("row", Format.R32F), () => frame, h => history = h));

				Render(engine, 5, ref frame);
				engine.Resize(Width, 2);
				Render(engine, 2 * Width, ref frame);
				ShouldBeConsecutiveFrames(engine, history, frame, $"{backend.Name}: after a resize");
			});
			errors.ShouldBeEmpty($"{backend.Name} reported errors:\n  " + string.Join("\n  ", errors));
		}
	}

	// A graph whose one history moves along by a texel each frame, the frame's number entering at texel 0
	private static RenderGraph Shifting(bool compute, int height, Func<GraphBuilder, HistoryPair> declare, Func<int> frame, Action<HistoryPair> declared) =>
		RenderGraph.Define(g =>
		{
			var history = declare(g);
			declared(history);
			ResourceHandle[] previous = [history.Previous];
			ResourceHandle[] current = [history.Current];
			if (compute)
				g.Compute("shift").Samples(history.Previous).ReadWrites(history.Current)
					.Dispatch(ctx => ctx.Dispatch("history.shift.compute", (1, 1, 1), [frame(), Width, height, 0f], previous, current));
			else
				g.Pass("shift").Samples(history.Previous).Writes(history.Current)
					.Draw(ctx => ctx.FullScreen("history.shift", [frame(), Width, height, 0f], previous));
			g.Readback(history.Current);
			g.Pass("view").Writes(g.Backbuffer).Draw(_ => { });
			g.Present(g.Backbuffer);
		});

	private static void Render(IEngine engine, int frames, ref int frame)
	{
		for (var i = 0; i < frames; i++)
		{
			frame++;
			engine.Render(new FrameInputs { Time = frame / 60.0, DeltaSeconds = 1.0 / 60.0 });
		}
	}

	// The readback is a frame or two old, so which frame is newest is only bounded; each texel after it is one frame older
	private static void ShouldBeConsecutiveFrames(IEngine engine, HistoryPair history, int frame, string what)
	{
		var row = MemoryMarshal.Cast<byte, float>(engine.Read(history.Current))[..Width].ToArray();
		row[0].ShouldBeInRange(frame - 3, frame, $"{what}: the newest frame read back");
		row.ShouldBe(Enumerable.Range(0, Width).Select(x => row[0] - x), $"{what}: read [{string.Join(", ", row)}]");
	}

	private static IEngine Engine(IRenderBackend backend)
	{
		var engine = backend.Create(Surface.Offscreen(16, 16), 16, 16, new EngineSettings());
		engine.DefineTechnique("history.shift", new TechniqueDescriptor("history_shift", HasFragmentPush: true));
		engine.DefineTechnique("history.shift.compute", TechniqueDescriptor.Compute("history_shift_compute", hasFragmentPush: true));
		return engine;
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
