using BinaryVibrance.Kaldra.Backend.Metal.Interop;
using BinaryVibrance.Kaldra.Core.Diagnostics;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// Which timestamp samples bracket each pass of a frame. Metal samples a timestamp at an encoder's boundaries, and a pass
/// can open more than one encoder: a raster pass is closed and opened again around a draw list's group-opacity layer,
/// which draws in a render pass of its own. So each encoder takes the next free samples of its frame slot as it opens,
/// and a pass begins at its first encoder's opening sample and ends at its last encoder's closing one. No sample is taken
/// twice in one frame, and an encoder opened outside a pass takes none.
/// <para>
/// Once the frame has completed, <see cref="Resolve"/> turns the samples the GPU took into a begin/end pair per pass, in
/// the order the passes ran, which is what the engine's timing decode reads. The Metal calls are the engine's: this is
/// bookkeeping alone, so it runs, and is tested, anywhere.
/// </para>
/// </summary>
internal sealed class MetalPassTimestamps
{
	/// <summary>The sample index that takes no sample.</summary>
	public const int NoSample = -1;

	private readonly int _samplesPerSlot;
	private readonly int[] _taken;     // how many samples each slot's last submitted frame took
	private readonly bool[] _pending;  // whether that frame waits to be resolved
	private readonly bool[] _complete; // whether every encoder of it had samples to take
	private readonly ulong[] _floor;   // the latest sample that slot's frame before it held
	private int[] _begin = [];         // per slot and pass: the sample holding the pass's begin, or NoSample
	private int[] _end = [];           // and its end
	private ulong[] _pairs = [];
	private bool _warnedFull;

	// The frame being recorded.
	private bool _recording;
	private int _slot;
	private int _next;
	private bool _full;
	private int _pass = -1;
	private bool _passOpened;

	/// <summary>Bookkeeping for <paramref name="slots"/> frame slots of <paramref name="samplesPerSlot"/> samples each.</summary>
	public MetalPassTimestamps(int slots, int samplesPerSlot)
	{
		_samplesPerSlot = samplesPerSlot;
		_taken = new int[slots];
		_pending = new bool[slots];
		_complete = new bool[slots];
		_floor = new ulong[slots];
	}

	/// <summary>How many passes the graph runs, and so how many begin/end pairs a frame resolves to.</summary>
	public int PassCount { get; private set; }

	/// <summary>Whether an encoder opened now samples: a timed frame is recording a pass.</summary>
	public bool Sampling => _pass >= 0;

	/// <summary>Size the bookkeeping for a graph of <paramref name="passCount"/> passes. A frame recorded for the graph
	/// before is not resolved.</summary>
	public void SetPassCount(int passCount)
	{
		PassCount = passCount;
		_begin = new int[_taken.Length * passCount];
		_end = new int[_taken.Length * passCount];
		_pairs = new ulong[2 * passCount];
		Array.Clear(_pending);
		_recording = false;
		_pass = -1;
	}

	/// <summary>A timed frame begins recording into <paramref name="slot"/>, its samples taken from the slot's first.</summary>
	public void BeginFrame(int slot)
	{
		_recording = true;
		_slot = slot;
		_next = 0;
		_full = false;
		_pass = -1;
		_pending[slot] = false;
	}

	/// <summary>Pass <paramref name="pass"/> begins recording: the encoders it opens until <see cref="EndPass"/> time it.</summary>
	public void BeginPass(int pass)
	{
		if (!_recording || pass >= PassCount)
			return;
		_pass = pass;
		_passOpened = false;
		var at = _slot * PassCount + pass;
		_begin[at] = NoSample;
		_end[at] = NoSample;
	}

	/// <summary>The pass has finished recording.</summary>
	public void EndPass() => _pass = -1;

	/// <summary>
	/// The samples, from the slot's first, of an encoder opening now: where its start and its end are sampled, each
	/// <see cref="NoSample"/> when it takes none. Only a pass's first encoder samples its start.
	/// </summary>
	public (int Start, int End) OpenEncoder()
	{
		if (_pass < 0)
			return (NoSample, NoSample);
		var at = _slot * PassCount + _pass;
		var start = NoSample;
		if (!_passOpened)
		{
			_passOpened = true;
			start = _begin[at] = Take();
		}
		var end = _end[at] = Take();
		return (start, end);
	}

	private int Take()
	{
		if (_next < _samplesPerSlot)
			return _next++;
		_full = true;
		return NoSample;
	}

	/// <summary>The frame being recorded reached the GPU: it is resolved once it has completed.</summary>
	public void Submitted()
	{
		if (!_recording)
			return;
		_recording = false;
		_pass = -1;
		_taken[_slot] = _next;
		_pending[_slot] = true;
		_complete[_slot] = !_full;
		if (_full && !_warnedFull)
		{
			_warnedFull = true;
			KaldraLog.Warning($"[metal] A frame opened more encoders than GPU timing has samples for ({_samplesPerSlot} a frame); such a frame is not timed.");
		}
	}

	/// <summary>The frame being recorded was abandoned: nothing it sampled reaches the GPU.</summary>
	public void Abandoned()
	{
		_recording = false;
		_pass = -1;
	}

	/// <summary>Whether <paramref name="slot"/>'s submitted frame waits to be resolved.</summary>
	public bool IsPending(int slot) => _pending[slot];

	/// <summary>How many samples <paramref name="slot"/>'s submitted frame took, from the slot's first.</summary>
	public int Taken(int slot) => _taken[slot];

	/// <summary>
	/// Read <paramref name="slot"/>'s completed frame back from <paramref name="samples"/>, the samples it took as the GPU
	/// left them, into a begin/end pair per pass. A sample the GPU did not take is filled in: a pass with no begin begins
	/// where the pass before it ended, and a pass with no end ends where it began, so a pass the GPU could not time reads as
	/// no longer than the gap it sits in. Empty when the frame ran out of samples or the GPU took none of them. The pairs
	/// hold until the next call.
	/// </summary>
	public ReadOnlySpan<ulong> Resolve(int slot, ReadOnlySpan<ulong> samples)
	{
		_pending[slot] = false;
		var floor = _floor[slot];
		var latest = 0UL;
		foreach (var sample in samples)
			if (sample != Mtl.CounterErrorValue && sample > latest)
				latest = sample;
		_floor[slot] = latest;
		if (!_complete[slot] || PassCount == 0)
			return default;

		var pairs = _pairs.AsSpan();
		var at = slot * PassCount;
		for (var pass = 0; pass < PassCount; pass++)
		{
			pairs[2 * pass] = TakenThisFrame(samples, _begin[at + pass], floor);
			pairs[2 * pass + 1] = TakenThisFrame(samples, _end[at + pass], floor);
		}

		var first = 0UL;
		foreach (var sample in pairs)
		{
			if (sample != 0)
			{
				first = sample;
				break;
			}
		}
		if (first == 0)
			return default;
		var previous = first;
		for (var i = 0; i < pairs.Length; i++)
		{
			if (pairs[i] == 0)
				pairs[i] = previous;
			else
				previous = pairs[i];
		}
		return pairs;
	}

	// A sample the GPU took for this frame, or zero: one it wrote (not Metal's error value, nor the zero of a sample never
	// written) and later than any the slot's frame before held, since an index the GPU skips keeps that frame's value. The
	// slot's frames are two apart and the one before had completed before this one was recorded, so every sample this one
	// took is later. After the GPU's clock starts again from zero, one frame per slot reads as untimed.
	private static ulong TakenThisFrame(ReadOnlySpan<ulong> samples, int index, ulong floor)
	{
		if (index < 0 || index >= samples.Length)
			return 0;
		var sample = samples[index];
		return sample == Mtl.CounterErrorValue || sample <= floor ? 0 : sample;
	}
}
