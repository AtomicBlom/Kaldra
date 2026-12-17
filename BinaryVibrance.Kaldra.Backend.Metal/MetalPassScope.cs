using System.Runtime.CompilerServices;

using BinaryVibrance.Kaldra.Backend.Metal.Interop;

namespace BinaryVibrance.Kaldra.Backend.Metal;

/// <summary>
/// The attachments a raster pass draws into, kept so the pass can be closed and opened again around a draw list's
/// group-opacity layer, which draws in a render pass of its own. A pass opens with each store action left to be decided
/// (<see cref="Mtl.StoreAction.Unknown"/>): closing it for a layer stores everything, since it is opened again with what
/// it held; closing it for good applies <see cref="ColorStores"/> and <see cref="DepthStore"/>, the actions the graph
/// derived.
/// </summary>
internal struct MetalPassScope
{
	public const int MaxColors = 8;

	public ColorBuffer<nint> ColorTextures;
	public ColorBuffer<nint> ResolveTextures;
	public ColorBuffer<int> ColorSlices;
	public ColorBuffer<Mtl.StoreAction> ColorStores;
	public int ColorCount;
	public nint DepthTexture;
	public int DepthSlice;
	public Mtl.StoreAction DepthStore;
	public int Width;
	public int Height;

	/// <summary>One per colour attachment.</summary>
	[InlineArray(MaxColors)]
	public struct ColorBuffer<T>
	{
		private T _element0;
	}
}
