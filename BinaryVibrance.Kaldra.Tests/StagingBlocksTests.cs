using BinaryVibrance.Kaldra.Graph;

namespace BinaryVibrance.Kaldra.Tests;

/// <summary>
/// What an upload batch waits in on its way to the GPU: how much of it there may be, when a block is used again, and when
/// one that loading needed goes. A block handed out while the GPU still copies from it is texels of the wrong picture and
/// nothing to say so, so the reuse is held here, over numbers in place of buffers.
/// </summary>
public class StagingBlocksTests
{
	private const int Block = StagingBlocks<int>.BlockBytes;

	private readonly List<int> _freed = [];
	private int _made;

	private StagingBlocks<int> Blocks() => new(() => ++_made, _freed.Add);

	[Test]
	public void Uploads_share_a_block_until_one_does_not_fit()
	{
		var blocks = Blocks();

		blocks.Reserve(100, 16).ShouldBe((1, 0));
		blocks.Reserve(100, 16).ShouldBe((1, 112), "the next multiple of 16");
		blocks.Reserve(1, 512).ShouldBe((1, 512));
		blocks.Reserve(Block - 1024, 512).ShouldBe((1, 1024), "it just fits");
		blocks.Reserve(1, 1).ShouldBe((2, 0));
	}

	[Test]
	public void A_block_is_not_used_again_until_the_batch_that_filled_it_has_run()
	{
		var blocks = Blocks();
		blocks.Reserve(Block, 1);
		blocks.Submitted();

		blocks.Reserve(10, 1).ShouldBe((2, 0), "the GPU may still be reading the first");
		blocks.Submitted();
		blocks.Completed();

		_made.ShouldBe(2);
		blocks.Reserve(10, 1);
		blocks.Reserve(Block, 1);
		_made.ShouldBe(2, "both had run, so neither had to be made again");
	}

	[Test]
	public void A_new_batch_starts_a_block_of_its_own()
	{
		var blocks = Blocks();
		blocks.Reserve(10, 1);
		blocks.Submitted();

		// There is room left in the block the GPU is reading, and it isn't touched.
		blocks.Reserve(10, 1).ShouldBe((2, 0));
	}

	[Test]
	public void A_batch_that_has_filled_every_block_has_to_be_submitted()
	{
		var blocks = Blocks();
		for (var i = 0; i < StagingBlocks<int>.MostBlocks; i++)
		{
			blocks.HasRoom(Block, 1).ShouldBeTrue();
			blocks.Reserve(Block - 10, 1);
		}

		blocks.HasRoom(10, 1).ShouldBeTrue("the last block has that left");
		blocks.HasRoom(11, 1).ShouldBeFalse();
		Should.Throw<InvalidOperationException>(() => blocks.Reserve(11, 1));

		blocks.Submitted();
		blocks.Completed();
		blocks.HasRoom(Block, 1).ShouldBeTrue();
		blocks.Reserve(Block, 1);
		_made.ShouldBe(StagingBlocks<int>.MostBlocks);
	}

	[Test]
	public void More_than_a_block_in_one_piece_is_refused()
	{
		Should.Throw<ArgumentOutOfRangeException>(() => Blocks().Reserve(Block + 1, 1));
	}

	[Test]
	public void What_loading_took_goes_and_what_every_frame_uses_stays()
	{
		var blocks = Blocks();
		for (var i = 0; i < 5; i++)
			blocks.Reserve(Block, 1);

		// Then a frame uploads a little, every frame.
		for (var frame = 0; frame < StagingBlocks<int>.IdleAges * 3; frame++)
		{
			blocks.Age();
			blocks.Submitted();
			blocks.Completed();
			blocks.Reserve(10, 1);
		}

		_freed.Count.ShouldBe(4);
		_made.ShouldBe(5, "the one a frame uses is the one it used before");
	}

	[Test]
	public void Everything_is_let_go_of_at_the_end()
	{
		var blocks = Blocks();
		blocks.Reserve(Block, 1);
		blocks.Submitted();
		blocks.Completed();
		blocks.Reserve(Block, 1);
		blocks.Reserve(Block, 1);
		blocks.Submitted();
		blocks.Reserve(Block, 1);

		blocks.FreeAll();

		_freed.Order().ShouldBe(Enumerable.Range(1, _made));
	}
}
