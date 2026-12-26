namespace BinaryVibrance.Kaldra.Graph;

/// <summary>
/// The CPU-visible memory a backend's uploads wait in on their way to the GPU: blocks of one size, bump-allocated by the
/// batch being recorded, kept from reuse while the GPU copies out of them, then used again. Only so many are ever in use,
/// so staging costs the same however much is uploaded: a batch that has filled them has to be submitted before it can
/// stage more, and an upload bigger than a block goes in pieces.
/// <para>
/// A block that nothing has used for a while is let go, so what loading took doesn't stay for as long as the app runs,
/// while an app that uploads every frame keeps the blocks it needs and makes none.
/// </para>
/// <para>
/// The bookkeeping only: the backend makes and frees the blocks, records the copies, and says when a batch was submitted
/// and when it has run.
/// </para>
/// </summary>
/// <typeparam name="T">A backend's block: its buffer, and where that is mapped.</typeparam>
/// <param name="make">Make a block of <see cref="BlockBytes"/>.</param>
/// <param name="free">Let one go, which the GPU is done with.</param>
public sealed class StagingBlocks<T>(Func<T> make, Action<T> free)
{
	/// <summary>The size of a block, and so the most that is staged in one piece.</summary>
	public const int BlockBytes = 4 << 20;

	/// <summary>The most blocks in use at once: room for a 4K image a frame without a second submission.</summary>
	public const int MostBlocks = 16;

	/// <summary>How many calls of <see cref="Age"/> a block is kept for unused, which a backend makes once a frame or so.</summary>
	public const int IdleAges = 120;

	private readonly List<T> _open = [];
	private readonly List<T> _inFlight = [];
	private readonly List<(T Block, int Idle)> _free = [];
	private int _head;

	/// <summary>
	/// Whether the open batch can stage <paramref name="bytes"/> more. If not, the backend submits it and opens another
	/// before it calls <see cref="Reserve"/>.
	/// </summary>
	public bool HasRoom(int bytes, int alignment) => _open.Count < MostBlocks || FitsLast(bytes, alignment);

	/// <summary>Room for <paramref name="bytes"/>, no more than <see cref="BlockBytes"/>, for the open batch to copy out of.</summary>
	/// <returns>The block, and how far into it the room starts: a multiple of <paramref name="alignment"/>.</returns>
	public (T Block, int Offset) Reserve(int bytes, int alignment)
	{
		ArgumentOutOfRangeException.ThrowIfGreaterThan(bytes, BlockBytes);
		if (!HasRoom(bytes, alignment))
			throw new InvalidOperationException($"All {MostBlocks} staging blocks are full: submit the batch before staging {bytes} bytes more.");

		var offset = Aligned(alignment);
		if (!FitsLast(bytes, alignment))
		{
			_open.Add(Take());
			offset = 0;
		}
		_head = offset + bytes;
		return (_open[^1], offset);
	}

	/// <summary>The open batch went to the GPU, which may read its blocks until <see cref="Completed"/>.</summary>
	public void Submitted()
	{
		_inFlight.AddRange(_open);
		_open.Clear();
	}

	/// <summary>The GPU has run every batch submitted, or never will.</summary>
	public void Completed()
	{
		foreach (var block in _inFlight)
			_free.Add((block, 0));
		_inFlight.Clear();
	}

	/// <summary>Let go of what has been free for <see cref="IdleAges"/> calls of this.</summary>
	public void Age()
	{
		for (var i = _free.Count - 1; i >= 0; i--)
		{
			var (block, idle) = _free[i];
			if (idle + 1 < IdleAges)
			{
				_free[i] = (block, idle + 1);
				continue;
			}
			_free.RemoveAt(i);
			free(block);
		}
	}

	/// <summary>Let go of every block, once the GPU has nothing left to read from any.</summary>
	public void FreeAll()
	{
		Submitted();
		Completed();
		foreach (var (block, _) in _free)
			free(block);
		_free.Clear();
	}

	private bool FitsLast(int bytes, int alignment) => _open.Count > 0 && Aligned(alignment) + (long)bytes <= BlockBytes;

	private int Aligned(int alignment) => (_head + alignment - 1) / alignment * alignment;

	// The one freed last, so that the ones a smaller load no longer needs stay idle and go.
	private T Take()
	{
		if (_free.Count == 0)
			return make();
		var (block, _) = _free[^1];
		_free.RemoveAt(_free.Count - 1);
		return block;
	}
}
