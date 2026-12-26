using BinaryVibrance.Kaldra.Core.Graph;

namespace BinaryVibrance.Kaldra.Core.Hosting;

/// <summary>
/// Dispatching a compute technique over an image: the group counts derived from the image's size this frame rather
/// than counted by the app, so a pass over a screen-sized target follows the window through a resize.
/// </summary>
public static class RenderContextDispatch
{
	extension(IRenderContext context)
	{
		/// <summary>
		/// Dispatch a compute technique with one thread per texel of <paramref name="over"/>: enough groups of
		/// <paramref name="groupSize"/> threads to cover its width and height this frame (<see cref="IRenderContext.SizeOf"/>,
		/// rounded up), and one group deep per layer — six for a cube target, a face each, so <c>SV_DispatchThreadID.z</c>
		/// is the face. Declare the shader's <c>[numthreads(X, Y, 1)]</c> to match <paramref name="groupSize"/>, and
		/// return early from the threads past the edge: the last row and column of groups overhang a size that isn't a
		/// multiple of it. Otherwise as <see cref="IRenderContext.Dispatch"/>: <paramref name="over"/> is only the
		/// extent, and binds nothing by itself — pass it in <paramref name="storage"/> or <paramref name="sampled"/> as
		/// well if the shader writes or reads it.
		/// </summary>
		/// <param name="technique">The compute technique.</param>
		/// <param name="over">The image whose size the dispatch covers: a colour, depth or persistent target, or the backbuffer.</param>
		/// <param name="groupSize">The threads in one group, as the shader's <c>numthreads</c> declares them (X and Y; Z is 1).</param>
		/// <param name="push">The up-to-sixteen-float scalar block, as for <see cref="IRenderContext.Dispatch"/>.</param>
		/// <param name="sampled">The textures for the samplers the technique declares, as for <see cref="IRenderContext.Dispatch"/>: targets the pass <c>.Samples</c>, and uploaded textures.</param>
		/// <param name="storage">The technique's read-write inputs (the pass's <c>.ReadWrites</c>).</param>
		/// <exception cref="ArgumentOutOfRangeException">A group size of zero.</exception>
		/// <exception cref="ArgumentException"><paramref name="over"/> is a buffer, which has no pixel size.</exception>
		public void Dispatch(string technique, ResourceHandle over, (uint X, uint Y) groupSize,
			ReadOnlySpan<float> push, SampledTextures sampled, ReadOnlySpan<ResourceHandle> storage)
		{
			ArgumentNullException.ThrowIfNull(over);
			if (groupSize.X == 0 || groupSize.Y == 0)
				throw new ArgumentOutOfRangeException(nameof(groupSize), groupSize, $"Dispatch over '{over.Name}': a group is at least one thread on each axis.");
			var (width, height) = context.SizeOf(over);
			context.Dispatch(technique, (GroupsToCover(width, groupSize.X), GroupsToCover(height, groupSize.Y), (uint)over.Layers), push, sampled, storage);
		}
	}

	/// <summary>How many groups of <paramref name="groupSize"/> threads cover <paramref name="extent"/> texels: the extent divided by the group size, rounded up.</summary>
	public static uint GroupsToCover(int extent, uint groupSize) => ((uint)extent + groupSize - 1) / groupSize;
}
