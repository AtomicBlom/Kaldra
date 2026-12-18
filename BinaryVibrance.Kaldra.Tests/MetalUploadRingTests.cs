using BinaryVibrance.Kaldra.Backend.Metal;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// How the Metal backend's per-frame upload ring keeps the buffers it grows out of, over stand-in buffers so no Metal
/// device is needed. A buffer a frame grew out of lives until the slot's next frame begins, since a handle given out for
/// it may not have been encoded yet; a buffer Metal refuses to make leaves the ring as it was.
/// </summary>
public class MetalUploadRingTests
{
	private const int Mebibyte = 1 << 20;

	[Test]
	public void A_handle_given_out_before_the_ring_grows_lives_until_its_slot_begins_again()
	{
		var buffers = new StandInBuffers();
		using var ring = buffers.Ring();

		ring.Begin(0);
		var (vertices, _) = ring.Reserve(Mebibyte * 3 / 4);
		var (indices, offset) = ring.Reserve(Mebibyte / 2);

		indices.ShouldNotBe(vertices);
		offset.ShouldBe(0);
		buffers.Released.ShouldBeEmpty();

		ring.Begin(1);
		buffers.Released.ShouldBeEmpty();

		ring.Begin(0);
		buffers.Released.ShouldBe([vertices]);
	}

	[Test]
	public void A_buffer_Metal_refuses_to_make_leaves_the_ring_as_it_was()
	{
		var buffers = new StandInBuffers();
		using var ring = buffers.Ring();

		ring.Begin(0);
		var (first, _) = ring.Reserve(Mebibyte * 3 / 4);
		buffers.RefuseNext = true;
		Should.Throw<MetalException>(() => ring.Reserve(Mebibyte / 2));

		// The engine survives a frame that throws, and the next one records in the same slot.
		ring.Begin(0);
		buffers.Released.ShouldBeEmpty();
		ring.Reserve(16).Buffer.ShouldBe(first);
	}

	[Test]
	public void An_upload_bigger_than_the_ring_gets_a_buffer_that_holds_it_which_the_slot_keeps()
	{
		var buffers = new StandInBuffers();
		using var ring = buffers.Ring();

		ring.Begin(0);
		ring.Reserve(64);
		var (big, offset) = ring.Reserve(5 * Mebibyte);

		offset.ShouldBe(0);
		buffers.LengthOf(big).ShouldBeGreaterThanOrEqualTo(5 * Mebibyte);

		ring.Begin(1);
		ring.Begin(0);
		ring.Reserve(4 * Mebibyte).Buffer.ShouldBe(big);
	}

	[Test]
	public void Disposing_releases_every_buffer_once_retired_ones_included()
	{
		var buffers = new StandInBuffers();
		var ring = buffers.Ring();

		ring.Begin(0);
		ring.Reserve(Mebibyte * 3 / 4);
		ring.Reserve(Mebibyte / 2);
		ring.Dispose();

		buffers.Made.Count.ShouldBe(3);
		buffers.Released.ShouldBe(buffers.Made, ignoreOrder: true);
	}

	// Buffers as handles counted up from 1, each one's length kept and each release recorded. RefuseNext makes the next
	// one throw, as MtlDevice.NewBuffer does when Metal returns no buffer.
	private sealed class StandInBuffers
	{
		private readonly Dictionary<nint, int> _lengths = [];

		public List<nint> Made { get; } = [];

		public List<nint> Released { get; } = [];

		public bool RefuseNext { get; set; }

		public MetalUploadRing Ring() => new(slots: 2, initialBytes: Mebibyte, Make, Released.Add);

		public int LengthOf(nint buffer) => _lengths[buffer];

		private nint Make(int bytes)
		{
			if (RefuseNext)
			{
				RefuseNext = false;
				throw new MetalException($"Metal could not make a buffer of {bytes} bytes.");
			}
			nint buffer = Made.Count + 1;
			Made.Add(buffer);
			_lengths[buffer] = bytes;
			return buffer;
		}
	}
}
