namespace BinaryVibrance.Kaldra.Core.Graph;

/// <summary>
/// An image with a memory of one frame (<see cref="GraphBuilder.History"/>, <see cref="Domain.History"/>): what a pass
/// writes into <see cref="Current"/> this frame is what <see cref="Previous"/> reads next frame. Two images back it and
/// the handles trade them after every frame, so a pass can sample last frame's value anywhere in the image while it
/// writes this frame's — which temporal accumulation and temporal antialiasing need, and a single
/// <see cref="GraphBuilder.Persistent"/> image can't give.
/// <para>
/// <see cref="Previous"/> is undefined on the graph's first frame, and after a window resize when the image follows the
/// swapchain, so a shader must be told to ignore it then. It is only ever sampled; writing it is an error, as is
/// sampling it in a graph where no pass writes <see cref="Current"/>.
/// </para>
/// <para>
/// Until a pass writes it, <see cref="Current"/> holds the image from two frames ago, so sampling it or blending onto it
/// (<c>.Blends</c>) before then is an error. A compute pass that <c>.ReadWrites</c> it first can't be caught that way,
/// since that is also how it writes: its shader must not read a texel of <see cref="Current"/> it hasn't written.
/// </para>
/// </summary>
/// <param name="Previous">What was written into <paramref name="Current"/> last frame.</param>
/// <param name="Current">This frame's image: written by a raster pass (<c>.Writes</c>) or a compute pass
/// (<c>.ReadWrites</c>), and sampled by any later pass.</param>
public readonly record struct HistoryPair(ColorHandle Previous, ColorHandle Current);
