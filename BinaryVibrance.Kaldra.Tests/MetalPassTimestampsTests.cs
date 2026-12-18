using BinaryVibrance.Kaldra.Backend.Metal;
using BinaryVibrance.Kaldra.Core.Diagnostics;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// How the Metal backend maps the timestamps its encoders sample back to a begin/end pair per pass: each encoder takes the
/// next free samples of its frame slot, a pass opened in several encoders runs from its first's start to its last's end,
/// and a sample the GPU did not take is filled from its neighbour rather than read as a time. Bookkeeping alone, so it
/// runs here; on a Mac the GPU-timing tests of <see cref="OffscreenEngineTests"/> take it through Metal.
/// </summary>
public class MetalPassTimestampsTests
{
	private const ulong Error = ulong.MaxValue; // MTLCounterErrorValue

	[Test]
	public void Each_pass_takes_the_next_two_samples_of_its_slot()
	{
		var timestamps = Timestamps(passes: 2);

		timestamps.BeginFrame(1);
		timestamps.BeginPass(0);
		timestamps.OpenEncoder().ShouldBe((0, 1));
		timestamps.EndPass();
		timestamps.BeginPass(1);
		timestamps.OpenEncoder().ShouldBe((2, 3));
		timestamps.EndPass();
		timestamps.Submitted();

		timestamps.IsPending(1).ShouldBeTrue();
		timestamps.IsPending(0).ShouldBeFalse();
		timestamps.Taken(1).ShouldBe(4);
		timestamps.Resolve(1, [100, 150, 160, 200]).ToArray().ShouldBe([100UL, 150, 160, 200]);
		timestamps.IsPending(1).ShouldBeFalse();
	}

	[Test]
	public void A_pass_reopened_around_a_layer_runs_from_its_first_encoder_to_its_last()
	{
		var timestamps = Timestamps(passes: 2);

		timestamps.BeginFrame(0);
		timestamps.BeginPass(0);
		timestamps.OpenEncoder().ShouldBe((0, 1));                             // the pass's own attachments
		timestamps.OpenEncoder().ShouldBe((MetalPassTimestamps.NoSample, 2));  // the layer's render pass
		timestamps.OpenEncoder().ShouldBe((MetalPassTimestamps.NoSample, 3));  // the pass, opened again after it
		timestamps.EndPass();
		timestamps.BeginPass(1);
		timestamps.OpenEncoder().ShouldBe((4, 5));
		timestamps.EndPass();
		timestamps.Submitted();

		timestamps.Resolve(0, [100, 110, 120, 130, 140, 150]).ToArray().ShouldBe([100UL, 130, 140, 150]);
	}

	[Test]
	public void Only_an_encoder_a_timed_pass_opens_takes_samples()
	{
		var timestamps = Timestamps(passes: 1);

		// Timing off: the engine begins no frame, so a pass samples nothing.
		timestamps.BeginPass(0);
		timestamps.Sampling.ShouldBeFalse();
		timestamps.OpenEncoder().ShouldBe((MetalPassTimestamps.NoSample, MetalPassTimestamps.NoSample));

		// A texture update's blit, ahead of the passes, and a readback's, after them.
		timestamps.BeginFrame(0);
		timestamps.OpenEncoder().ShouldBe((MetalPassTimestamps.NoSample, MetalPassTimestamps.NoSample));
		timestamps.BeginPass(0);
		timestamps.Sampling.ShouldBeTrue();
		timestamps.OpenEncoder().ShouldBe((0, 1));
		timestamps.EndPass();
		timestamps.Sampling.ShouldBeFalse();
		timestamps.OpenEncoder().ShouldBe((MetalPassTimestamps.NoSample, MetalPassTimestamps.NoSample));
		timestamps.Submitted();

		timestamps.Taken(0).ShouldBe(2);
	}

	[Test]
	public void A_sample_the_GPU_did_not_take_is_filled_from_the_one_before()
	{
		var timestamps = Timestamps(passes: 3);
		RecordOneEncoderPerPass(timestamps, slot: 0);

		// The first pass has no begin (it takes the first sample there is), the second none either (it begins where the
		// first ended), and the third no end (it ends where it began).
		timestamps.Resolve(0, [Error, 150, Error, 200, 210, 0]).ToArray().ShouldBe([150UL, 150, 150, 200, 210, 210]);
	}

	[Test]
	public void A_sample_left_from_the_slots_frame_before_is_not_read_as_this_frames()
	{
		var timestamps = Timestamps(passes: 2);
		RecordOneEncoderPerPass(timestamps, slot: 0);
		timestamps.Resolve(0, [100, 150, 160, 200]).ToArray().ShouldBe([100UL, 150, 160, 200]);

		// The GPU skipped the second pass's begin, whose sample still holds the 160 the frame before wrote.
		RecordOneEncoderPerPass(timestamps, slot: 0);
		timestamps.Resolve(0, [300, 350, 160, 400]).ToArray().ShouldBe([300UL, 350, 350, 400]);
	}

	[Test]
	[NotInParallel] // KaldraLog.Sink is process-wide
	public void A_frame_whose_samples_ran_out_is_not_timed_and_says_so_once()
	{
		var timestamps = new MetalPassTimestamps(slots: 2, samplesPerSlot: 3);
		timestamps.SetPassCount(2);
		var warnings = new List<string>();
		var previous = KaldraLog.Sink;
		KaldraLog.Sink = (level, message) =>
		{
			if (level == KaldraLogLevel.Warning)
				warnings.Add(message);
		};
		try
		{
			for (var frame = 0; frame < 2; frame++)
			{
				timestamps.BeginFrame(0);
				timestamps.BeginPass(0);
				timestamps.OpenEncoder().ShouldBe((0, 1));
				timestamps.EndPass();
				timestamps.BeginPass(1);
				timestamps.OpenEncoder().ShouldBe((2, MetalPassTimestamps.NoSample));
				timestamps.EndPass();
				timestamps.Submitted();

				timestamps.IsPending(0).ShouldBeTrue();
				timestamps.Resolve(0, [100 + 1000UL * (ulong)frame, 150 + 1000UL * (ulong)frame, 160 + 1000UL * (ulong)frame]).IsEmpty.ShouldBeTrue();
			}
		}
		finally
		{
			KaldraLog.Sink = previous;
		}

		warnings.Count.ShouldBe(1);
		warnings[0].ShouldContain("not timed");
	}

	[Test]
	public void An_abandoned_frame_leaves_nothing_to_resolve_and_its_slot_starts_again()
	{
		var timestamps = Timestamps(passes: 1);

		timestamps.BeginFrame(0);
		timestamps.BeginPass(0);
		timestamps.OpenEncoder().ShouldBe((0, 1));
		timestamps.Abandoned();

		timestamps.IsPending(0).ShouldBeFalse();
		timestamps.Sampling.ShouldBeFalse();
		RecordOneEncoderPerPass(timestamps, slot: 0);
		timestamps.Taken(0).ShouldBe(2);
	}

	[Test]
	public void After_the_GPU_clock_starts_again_one_frame_reads_as_untimed()
	{
		var timestamps = Timestamps(passes: 1);
		RecordOneEncoderPerPass(timestamps, slot: 0);
		timestamps.Resolve(0, [1000, 1100]).ToArray().ShouldBe([1000UL, 1100]);

		RecordOneEncoderPerPass(timestamps, slot: 0);
		timestamps.Resolve(0, [10, 20]).IsEmpty.ShouldBeTrue();

		RecordOneEncoderPerPass(timestamps, slot: 0);
		timestamps.Resolve(0, [30, 40]).ToArray().ShouldBe([30UL, 40]);
	}

	[Test]
	public void A_new_graph_drops_the_frames_recorded_for_the_one_before()
	{
		var timestamps = Timestamps(passes: 2);
		RecordOneEncoderPerPass(timestamps, slot: 1);

		timestamps.SetPassCount(3);

		timestamps.IsPending(1).ShouldBeFalse();
		timestamps.PassCount.ShouldBe(3);
	}

	private static MetalPassTimestamps Timestamps(int passes)
	{
		var timestamps = new MetalPassTimestamps(slots: 2, samplesPerSlot: 64);
		timestamps.SetPassCount(passes);
		return timestamps;
	}

	private static void RecordOneEncoderPerPass(MetalPassTimestamps timestamps, int slot)
	{
		timestamps.BeginFrame(slot);
		for (var pass = 0; pass < timestamps.PassCount; pass++)
		{
			timestamps.BeginPass(pass);
			timestamps.OpenEncoder();
			timestamps.EndPass();
		}
		timestamps.Submitted();
	}
}
