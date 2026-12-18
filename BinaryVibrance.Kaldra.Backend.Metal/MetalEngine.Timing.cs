using System.Diagnostics;

using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Diagnostics;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// Per-pass GPU timing (<see cref="BinaryVibrance.Kaldra.Core.Hosting.IEngine.GpuTimingEnabled"/>). Each encoder a timed
/// pass opens samples the GPU's timestamp into a counter sample buffer, as its pass descriptor names: a render encoder as
/// its vertex stage starts and its fragment stage ends, a compute encoder as it starts and ends. Once the engine has
/// waited for a frame, its samples are resolved into a begin/end pair per pass (<see cref="MetalPassTimestamps"/>) and
/// decoded as the other backends' are, so a frame's timings are read two frames after it is recorded.
/// </summary>
internal sealed partial class MetalEngine
{
	// The one counter sample buffer, made once, half of it each frame slot's: 4096 timestamps, 32 KB. A frame takes a
	// sample per pass and one more per encoder a pass opens, so a slot times a frame of 1024 passes at least.
	private const int TimestampSamples = 4096;
	private const int TimestampSamplesPerSlot = TimestampSamples / FrameSlots;

	// Null where the device can't time a pass, which leaves Capabilities.GpuTiming false.
	private MetalPassTimestamps? _timestamps;
	private MtlCounterSampleBuffer _sampleBuffer;

	// GPU ticks to milliseconds: how far the CPU's clock (nanoseconds) moved over how far the GPU's did, between a reading
	// of both taken as the engine starts and the latest one. A reading can trap into the kernel, so the latest is taken at
	// most once a second, and every ratio is measured from the first reading, the span growing finer as the engine runs.
	private ulong _clockCpuStart;
	private ulong _clockGpuStart;
	private long _clockReadAt;
	private double _millisecondsPerTick;

	// Whether this frame samples timestamps: timing is on, and the device has the counter buffer.
	private bool TimingActive => GpuTimingEnabled && _timestamps is not null;

	// GPU timing takes the device's timestamp counter set, sampled at the boundaries of a pass's stages, which is how an
	// Apple GPU samples (a Mac's AMD or Intel GPU samples between commands instead, which this backend doesn't), and the
	// counter sample buffer made from it. Without any of them the engine can't time a pass, and says why.
	private void SetUpTiming()
	{
		var pool = ObjC.PushPool();
		try
		{
			if (!_device.SupportsCounterSampling(Mtl.CounterSamplingPoint.AtStageBoundary))
			{
				KaldraLog.Info($"[metal] GPU timing is unavailable: {DeviceName} does not sample counters at a pass's stage boundaries.");
				return;
			}
			var counterSet = _device.TimestampCounterSet();
			if (counterSet == 0)
			{
				KaldraLog.Info($"[metal] GPU timing is unavailable: {DeviceName} has no timestamp counter set.");
				return;
			}
			var buffer = _device.NewCounterSampleBuffer(counterSet, TimestampSamples, "GPU timing", out var error);
			if (buffer.Handle == 0)
			{
				KaldraLog.Warning($"[metal] GPU timing is unavailable: Metal made no counter sample buffer ({error}).");
				return;
			}
			_sampleBuffer = buffer;
			_timestamps = new MetalPassTimestamps(FrameSlots, TimestampSamplesPerSlot);
			_device.SampleTimestamps(out _clockCpuStart, out _clockGpuStart);
			_clockReadAt = Stopwatch.GetTimestamp();
		}
		finally
		{
			ObjC.PopPool(pool);
		}
	}

	// A graph's passes are timed from its first frame; what the frames before it took is not read.
	private void RebuildTiming()
	{
		_timestamps?.SetPassCount(Barriers.Passes.Length);
		ResetTimings();
	}

	private void ReleaseTiming()
	{
		_sampleBuffer.Release();
		_sampleBuffer = default;
		_timestamps = null;
	}

	protected override void BeginFrameTimestamps()
	{
		if (TimingActive)
			_timestamps!.BeginFrame(_slot);
	}

	// The samples themselves are taken by the encoders the pass opens (OpenRenderEncoder, OpenComputeEncoder).
	protected override void WritePassBeginTimestamp(int passIndex) => _timestamps?.BeginPass(passIndex);

	protected override void WritePassEndTimestamp(int passIndex) => _timestamps?.EndPass();

	/// <summary>Open a render encoder on this frame's command buffer: one a timed pass opens samples its timestamps.</summary>
	internal MtlRenderEncoder OpenRenderEncoder(MtlRenderPass descriptor)
	{
		if (_timestamps is { Sampling: true } timestamps)
		{
			var (start, end) = timestamps.OpenEncoder();
			if (start != MetalPassTimestamps.NoSample || end != MetalPassTimestamps.NoSample)
				descriptor.SampleTimestamps(_sampleBuffer.Handle, SampleIndex(start), SampleIndex(end));
		}
		return _commandBuffer.RenderEncoder(descriptor);
	}

	/// <summary>Open a compute encoder on this frame's command buffer: one a timed pass opens samples its timestamps.</summary>
	internal MtlComputeEncoder OpenComputeEncoder()
	{
		if (_timestamps is not { Sampling: true } timestamps)
			return _commandBuffer.ComputeEncoder();
		var (start, end) = timestamps.OpenEncoder();
		if (start == MetalPassTimestamps.NoSample && end == MetalPassTimestamps.NoSample)
			return _commandBuffer.ComputeEncoder();
		var descriptor = MtlComputePass.Create();
		descriptor.SampleTimestamps(_sampleBuffer.Handle, SampleIndex(start), SampleIndex(end));
		return _commandBuffer.ComputeEncoder(descriptor);
	}

	// A sample of this frame's slot, as an index into the whole counter sample buffer.
	private nuint SampleIndex(int sample) =>
		sample == MetalPassTimestamps.NoSample ? Mtl.CounterDontSample : (nuint)(_slot * TimestampSamplesPerSlot + sample);

	// The slot's frame has finished: read back what it sampled. Its samples are resolved even when the frame failed, or
	// timing was turned off since, so the slot's next frame can tell a sample of its own from one left from this one.
	private void DownloadTimings(int slot, bool failed)
	{
		if (_timestamps is not { } timestamps || !timestamps.IsPending(slot))
			return;
		var pool = ObjC.PushPool();
		try
		{
			var samples = _sampleBuffer.Resolve(slot * TimestampSamplesPerSlot, timestamps.Taken(slot));
			var pairs = timestamps.Resolve(slot, samples);
			if (failed || pairs.IsEmpty || !GpuTimingEnabled || timestamps.PassCount != Barriers.Passes.Length)
				return;
			ReadClocks();
			if (_millisecondsPerTick > 0)
				DecodeTimings(pairs, Barriers, _millisecondsPerTick);
		}
		finally
		{
			ObjC.PopPool(pool);
		}
	}

	// Take a reading of both clocks, if a second has passed since the last (or no ratio holds yet), and measure the ratio
	// from the first. A GPU clock that went back, or didn't move, can give no ratio: the reading becomes the first instead.
	private void ReadClocks()
	{
		var now = Stopwatch.GetTimestamp();
		if (_millisecondsPerTick > 0 && now - _clockReadAt < Stopwatch.Frequency)
			return;
		_device.SampleTimestamps(out var cpu, out var gpu);
		_clockReadAt = now;
		if (cpu > _clockCpuStart && gpu > _clockGpuStart)
			_millisecondsPerTick = (cpu - _clockCpuStart) / 1e6 / (gpu - _clockGpuStart);
		else
			(_clockCpuStart, _clockGpuStart) = (cpu, gpu);
	}
}
